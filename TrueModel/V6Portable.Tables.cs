namespace TrueModel;

// Port of ModelTrace v6_portable.py / static/fingerprint-core.js at 09a0ae5 (Absolute-Dominance v6).
// See THIRD-PARTY-NOTICES.md. Pure IEEE-754 double arithmetic; no native or Python dependency.
public static partial class V6Portable
{
    public const int Dimension = 355;
    public const double AcceptTauAbs = 0.46, AcceptDomRival = 1.65, AcceptDomU = 1.40;

    public sealed record OperatingPoint(string Id, string Label, double TauAbs, double DomRival, double DomU);
    public static readonly IReadOnlyDictionary<string, OperatingPoint> OperatingPoints = new Dictionary<string, OperatingPoint>
    {
        ["relaxed"] = new("relaxed", "宽松召回档", 0.40, 1.80, 1.20),
        ["default"] = new("default", "默认平衡档", 0.46, 1.65, 1.40),
        ["strict"] = new("strict", "严格高精档", 0.60, 3.50, 2.00),
    };

    private const double GammaCondVmf = 0.38;
    private static readonly double[] VmfWeights6 = [0.22, 0.15, 0.15, 0.15, 0.16, 0.17];
    private const double UUniformWeight = 0.20, USiblingWeight = 0.80, AlphaSibling = 0.65, SiblingClip = 6.0;
    private static readonly double[] DebiasedSibMask = [1, 1, 0, 0, 0, 0, 1, 1, 0, 0, 1, 1, 0];
    private static readonly double[] ResScales = [16.0, 64.0, 1e10];
    private static readonly int[] LagBinsEdge = [1, 2, 4, 8, 16, 32, 64, 128, 256, 400];

    private static int[] Ranges(params (int Lo, int Hi)[] ranges) => ranges.SelectMany(r => Enumerable.Range(r.Lo, r.Hi - r.Lo)).ToArray();
    private static readonly int[] StableCdfCols = Ranges((0, 64), (86, 154), (195, 225));
    private static readonly int[] SubliminalCols = Ranges((0, 12), (22, 44), (54, 64), (86, 96), (96, 104), (113, 125), (125, 133), (142, 154), (195, 225));
    private static readonly int[] MacroCols = Enumerable.Range(0, 225).Where(c => !SubliminalCols.Contains(c)).ToArray();

    // ---------------------------------------------------------------- tensor codec

    private static double[] UnpackF64(System.Text.Json.JsonElement value)
    {
        if (value.ValueKind == System.Text.Json.JsonValueKind.Object && value.TryGetProperty("f32", out var f32))
        {
            var bytes = Convert.FromBase64String(f32.GetString() ?? "");
            var output = new double[bytes.Length / 4];
            for (var i = 0; i < output.Length; i++) output[i] = BitConverter.ToSingle(bytes, i * 4);
            return output;
        }
        var raw = Convert.FromBase64String(value.GetString() ?? "");
        var result = new double[raw.Length / 8];
        for (var i = 0; i < result.Length; i++) result[i] = BitConverter.ToDouble(raw, i * 8);
        return result;
    }

    private static int[] UnpackI32(string? base64)
    {
        if (string.IsNullOrEmpty(base64)) return [];
        var raw = Convert.FromBase64String(base64);
        var result = new int[raw.Length / 4];
        for (var i = 0; i < result.Length; i++) result[i] = BitConverter.ToInt32(raw, i * 4);
        return result;
    }

    // Row-major dense matrix.
    internal sealed class Mat(int rows, int cols, double[] data)
    {
        public int Rows { get; } = rows;
        public int Cols { get; } = cols;
        public double[] Data { get; } = data;
        public double this[int r, int c] => Data[r * Cols + c];
    }

    private static Mat UnpackMatI16(System.Text.Json.JsonElement obj)
    {
        var shape = obj.GetProperty("shape");
        int rows = shape[0].GetInt32(), cols = shape[1].GetInt32();
        var data = new double[rows * cols];
        if (rows == 0 || cols == 0) return new(rows, cols, data);
        var scales = Convert.FromBase64String(obj.GetProperty("scales").GetString()!);
        var q = Convert.FromBase64String(obj.GetProperty("data").GetString()!);
        var i8 = obj.TryGetProperty("bits", out var bits) && bits.GetInt32() == 8;
        if (scales.Length < rows * 4 || q.Length < rows * cols * (i8 ? 1 : 2)) throw new FormatException("Invalid quantized matrix.");
        for (var r = 0; r < rows; r++)
        {
            double scale = BitConverter.ToSingle(scales, r * 4);
            var offset = r * cols;
            for (var c = 0; c < cols; c++)
                data[offset + c] = (i8 ? (sbyte)q[offset + c] : BitConverter.ToInt16(q, (offset + c) * 2)) * scale;
        }
        return new(rows, cols, data);
    }

    private static Mat Reshape(double[] values, int rows, int cols)
    {
        if (values.Length != rows * cols) throw new FormatException("Invalid tensor shape.");
        return new(rows, cols, values);
    }

    // ---------------------------------------------------------------- static tables

    private static double[] LegPolyMatrix(double[] x, int maxDeg)
    {
        var n = x.Length;
        var output = new double[n * maxDeg];
        var pKm1 = new double[n];
        var pK = new double[n];
        for (var i = 0; i < n; i++)
        {
            pKm1[i] = 1.0; pK[i] = x[i];
            if (maxDeg >= 1) output[i * maxDeg] = x[i];
        }
        for (var k = 1; k < maxDeg; k++)
        {
            var c1 = 2.0 * k + 1.0;
            var invKp1 = 1.0 / (k + 1.0);
            for (var i = 0; i < n; i++)
            {
                var next = (c1 * x[i] * pK[i] - k * pKm1[i]) * invKp1;
                output[i * maxDeg + k] = next;
                pKm1[i] = pK[i]; pK[i] = next;
            }
        }
        return output;
    }

    private static int[][] LexPermutations(int m)
    {
        var result = new List<int[]>();
        var used = new bool[m];
        var current = new List<int>();
        void Dfs()
        {
            if (current.Count == m) { result.Add(current.ToArray()); return; }
            for (var i = 0; i < m; i++)
            {
                if (used[i]) continue;
                used[i] = true; current.Add(i); Dfs(); current.RemoveAt(current.Count - 1); used[i] = false;
            }
        }
        Dfs();
        return result.ToArray();
    }

    private static int[] StableArgSort(int length, Func<int, double> key)
    {
        var indices = Enumerable.Range(0, length).ToArray();
        System.Array.Sort(indices, (a, b) => { var c = key(a).CompareTo(key(b)); return c != 0 ? c : a.CompareTo(b); });
        return indices;
    }

    private static readonly double[] ResBasis; // [355, 32]
    private static readonly double[] MargBasis; // [355, 29]
    private static readonly int[][] CdfPerms, InvCdfPerms;
    private static readonly short[] JumpOrder, InvJumpOrder; // [355, 355]
    private static readonly double[] MarkovB; // [355, 355, 11]
    private static readonly double[] DistMat, DistSqMat; // [355, 355]
    private static readonly sbyte[] LagLut = new sbyte[52];
    private static readonly double[] HCum = new double[Dimension];
    private static readonly int[][] Perms3 = LexPermutations(3), Perms4 = LexPermutations(4);
    private static readonly double[] IsPrime = new double[Dimension], IsRepdigit = new double[Dimension], IsPalin = new double[Dimension], IsAsc = new double[Dimension], IsDesc = new double[Dimension];
    private static readonly int[] Hund = new int[Dimension], Ten = new int[Dimension], Unit = new int[Dimension], DLen = new int[Dimension], DSum = new int[Dimension];
    private static readonly int[] StepLut = new int[709];
    private static readonly int[][] ProxLo, ProxHi;

    static V6Portable()
    {
        var coord = new double[Dimension];
        var xGrid = new double[Dimension];
        var hundGrid = new double[Dimension];
        for (var i = 0; i < Dimension; i++)
        {
            var v = i + 1;
            coord[i] = 2.0 * (v - 0.5) / 355.0 - 1.0;
            xGrid[i] = 2.0 * (v - 1.0) / 354.0 - 1.0;
            hundGrid[i] = 2.0 * (v / 100) / 3.0 - 1.0;
        }
        var leg12 = LegPolyMatrix(coord, 12);
        ResBasis = new double[Dimension * 32];
        for (var i = 0; i < Dimension; i++)
        {
            var v = i + 1;
            for (var k = 0; k < 12; k++) ResBasis[i * 32 + k] = leg12[i * 12 + k];
            ResBasis[i * 32 + 12 + v % 10] = 1.0;
            ResBasis[i * 32 + 22 + v / 10 % 10] = 1.0;
        }
        var leg8 = LegPolyMatrix(xGrid, 8);
        var legH3 = LegPolyMatrix(hundGrid, 3);
        MargBasis = new double[Dimension * 29];
        for (var i = 0; i < Dimension; i++)
        {
            var v = i + 1; var u = v % 10; var t = v / 10 % 10;
            var p = i * 29;
            for (var k = 0; k < 8; k++) MargBasis[p++] = leg8[i * 8 + k];
            for (var k = 1; k <= 5; k++) MargBasis[p++] = Math.Cos(2.0 * Math.PI * k * u / 10.0);
            for (var k = 1; k <= 4; k++) MargBasis[p++] = Math.Sin(2.0 * Math.PI * k * u / 10.0);
            for (var k = 1; k <= 5; k++) MargBasis[p++] = Math.Cos(2.0 * Math.PI * k * t / 10.0);
            for (var k = 1; k <= 4; k++) MargBasis[p++] = Math.Sin(2.0 * Math.PI * k * t / 10.0);
            for (var k = 0; k < 3; k++) MargBasis[p++] = legH3[i * 3 + k];
        }
        CdfPerms =
        [
            Enumerable.Range(0, Dimension).ToArray(),
            StableArgSort(Dimension, a => (a + 1) % 10 * 1000 + a),
            StableArgSort(Dimension, a => (a + 1) / 10 % 10 * 1000 + a),
        ];
        InvCdfPerms = CdfPerms.Select(perm => { var inv = new int[Dimension]; for (var i = 0; i < Dimension; i++) inv[perm[i]] = i; return inv; }).ToArray();
        JumpOrder = new short[Dimension * Dimension];
        InvJumpOrder = new short[Dimension * Dimension];
        for (var pv = 0; pv < Dimension; pv++)
        {
            var previous = pv;
            var order = StableArgSort(Dimension, a => Math.Abs(a - previous) * 1000 + a);
            for (var j = 0; j < Dimension; j++)
            {
                JumpOrder[pv * Dimension + j] = (short)order[j];
                InvJumpOrder[pv * Dimension + order[j]] = (short)j;
            }
        }
        MarkovB = new double[Dimension * Dimension * 11];
        DistMat = new double[Dimension * Dimension];
        DistSqMat = new double[Dimension * Dimension];
        for (var u = 0; u < Dimension; u++)
            for (var v = 0; v < Dimension; v++)
            {
                var d = Math.Abs(v - u);
                var dn = d / 355.0;
                var uv = u * Dimension + v;
                DistMat[uv] = dn; DistSqMat[uv] = dn * dn;
                var b = uv * 11;
                MarkovB[b] = d == 0 ? 1 : 0;
                MarkovB[b + 1] = d == 1 ? 1 : 0;
                MarkovB[b + 2] = d == 2 ? 1 : 0;
                MarkovB[b + 3] = d is >= 3 and <= 5 ? 1 : 0;
                MarkovB[b + 4] = d is >= 6 and <= 12 ? 1 : 0;
                MarkovB[b + 5] = d is >= 13 and <= 30 ? 1 : 0;
                MarkovB[b + 6] = dn;
                MarkovB[b + 7] = v > u ? 1 : 0;
                MarkovB[b + 8] = v % 10 == u % 10 ? 1 : 0;
                MarkovB[b + 9] = v % 10 == (u + 1) % 10 ? 1 : 0;
                MarkovB[b + 10] = v / 100 == u / 100 ? 1 : 0;
            }
        LagLut[2] = 1; LagLut[3] = 2;
        for (var i = 4; i < 7; i++) LagLut[i] = 3;
        for (var i = 7; i < 13; i++) LagLut[i] = 4;
        for (var i = 13; i < 25; i++) LagLut[i] = 5;
        for (var i = 25; i < 51; i++) LagLut[i] = 6;
        var harmonic = 0.0;
        for (var i = 0; i < Dimension; i++) { harmonic += 1.0 / (355.0 - i); HCum[i] = harmonic; }
        for (var i = 0; i < Dimension; i++)
        {
            var v = i + 1;
            IsPrime[i] = v >= 2 ? 1 : 0;
            for (var d = 2; d <= (int)Math.Sqrt(v); d++) if (v % d == 0) { IsPrime[i] = 0; break; }
            Hund[i] = v / 100; Ten[i] = v / 10 % 10; Unit[i] = v % 10;
            DLen[i] = (v >= 10 ? 1 : 0) + (v >= 100 ? 1 : 0);
            DSum[i] = Hund[i] + Ten[i] + Unit[i];
            var s = v.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (s.Length < 2) continue;
            if (s.Distinct().Count() == 1) IsRepdigit[i] = 1;
            bool palindrome = true, ascending = true, descending = true;
            for (var k = 0; k < s.Length - 1; k++)
            {
                if (s[k] != s[s.Length - 1 - k]) palindrome = false;
                if (!(s[k] < s[k + 1])) ascending = false;
                if (!(s[k] > s[k + 1])) descending = false;
            }
            if (palindrome) IsPalin[i] = 1;
            if (ascending) IsAsc[i] = 1;
            if (descending) IsDesc[i] = 1;
        }
        int[] stepEdges = [-200, -135, -90, -60, -40, -26, -17, -11, -7, -4, -3, -2, -1, 0, 1, 2, 3, 5, 8, 12, 18, 27, 41, 61, 91, 136, 201];
        for (var d = -354; d <= 354; d++)
        {
            var b = 0;
            while (b < stepEdges.Length && stepEdges[b] <= d) b++;
            StepLut[d + 354] = b;
        }
        int[] radii = [1, 2, 5, 12, 25];
        ProxLo = radii.Select(r => Enumerable.Range(0, Dimension).Select(z => Math.Max(z - r, 0)).ToArray()).ToArray();
        ProxHi = radii.Select(r => Enumerable.Range(0, Dimension).Select(z => Math.Min(z + r + 1, Dimension)).ToArray()).ToArray();
    }

    // ---------------------------------------------------------------- helpers

    private static double Mean(ReadOnlySpan<double> a)
    {
        if (a.Length == 0) return 0;
        var s = 0.0;
        foreach (var v in a) s += v;
        return s / a.Length;
    }

    private static double Std(ReadOnlySpan<double> a)
    {
        if (a.Length == 0) return 0;
        var m = Mean(a);
        var s = 0.0;
        foreach (var v in a) { var d = v - m; s += d * d; }
        return Math.Sqrt(s / a.Length);
    }

    private static double Variance(ReadOnlySpan<double> a)
    {
        var sd = Std(a);
        return sd * sd;
    }

    private static double Dot(ReadOnlySpan<double> a, ReadOnlySpan<double> b)
    {
        var s = 0.0;
        for (var i = 0; i < a.Length; i++) s += a[i] * b[i];
        return s;
    }

    private static double Norm(ReadOnlySpan<double> a) => Math.Sqrt(Dot(a, a));

    private static double Corrcoef(ReadOnlySpan<double> a, ReadOnlySpan<double> b)
    {
        var n = a.Length;
        if (n < 2) return 0;
        var ma = Mean(a); var mb = Mean(b);
        double sab = 0, saa = 0, sbb = 0;
        for (var i = 0; i < n; i++)
        {
            var da = a[i] - ma; var db = b[i] - mb;
            sab += da * db; saa += da * da; sbb += db * db;
        }
        var den = Math.Sqrt(saa * sbb);
        return den > 1e-12 ? sab / den : 0;
    }

    private static double[] QuantileLinear(ReadOnlySpan<double> values, double[] qs)
    {
        var sorted = values.ToArray();
        System.Array.Sort(sorted);
        var n = sorted.Length;
        var output = new double[qs.Length];
        for (var i = 0; i < qs.Length; i++)
        {
            var idx = qs[i] * (n - 1);
            var lo = (int)Math.Floor(idx);
            var hi = Math.Min(lo + 1, n - 1);
            output[i] = sorted[lo] + (idx - lo) * (sorted[hi] - sorted[lo]);
        }
        return output;
    }

    private static int[][] SplitChunks(int[] values, int k)
    {
        var n = values.Length; var baseSize = n / k; var remainder = n % k;
        var output = new int[k][];
        var pos = 0;
        for (var i = 0; i < k; i++)
        {
            var size = baseSize + (i < remainder ? 1 : 0);
            output[i] = values[pos..(pos + size)];
            pos += size;
        }
        return output;
    }

    private static double[][] SplitChunks(double[] values, int k)
    {
        var n = values.Length; var baseSize = n / k; var remainder = n % k;
        var output = new double[k][];
        var pos = 0;
        for (var i = 0; i < k; i++)
        {
            var size = baseSize + (i < remainder ? 1 : 0);
            output[i] = values[pos..(pos + size)];
            pos += size;
        }
        return output;
    }

    private static double LogSumExp(ReadOnlySpan<double> v)
    {
        var m = double.NegativeInfinity;
        foreach (var x in v) if (x > m) m = x;
        if (!double.IsFinite(m)) return m;
        var s = 0.0;
        foreach (var x in v) s += Math.Exp(x - m);
        return m + Math.Log(s);
    }

    private static double LogAddExp(double a, double b)
    {
        if (double.IsNegativeInfinity(a)) return b;
        if (double.IsNegativeInfinity(b)) return a;
        var mx = Math.Max(a, b);
        return mx + Math.Log(Math.Exp(a - mx) + Math.Exp(b - mx));
    }

    private static double LogAddExp0(double value) => value > 0 ? value + LogOnePlus(Math.Exp(-value)) : LogOnePlus(Math.Exp(value));

    // Accurate log(1 + x) for small x, matching math.log1p within rounding.
    private static double LogOnePlus(double x)
    {
        if (Math.Abs(x) > 1e-4) return Math.Log(1 + x);
        var u = 1 + x;
        return u == 1 ? x : Math.Log(u) * x / (u - 1);
    }

    private static double Median(ReadOnlySpan<double> values)
    {
        var sorted = values.ToArray();
        System.Array.Sort(sorted);
        var n = sorted.Length; var mid = n / 2;
        return n % 2 == 1 ? sorted[mid] : 0.5 * (sorted[mid - 1] + sorted[mid]);
    }

    private static int[] DistinctOrder(ReadOnlySpan<int> values)
    {
        var seen = new bool[Dimension];
        var output = new List<int>();
        foreach (var v in values)
        {
            var z = v - 1;
            if (z is >= 0 and < Dimension && !seen[z]) { seen[z] = true; output.Add(z); }
        }
        return output.ToArray();
    }

    private static double[] Concat(params double[][] arrays)
    {
        var output = new double[arrays.Sum(a => a.Length)];
        var pos = 0;
        foreach (var a in arrays) { a.CopyTo(output, pos); pos += a.Length; }
        return output;
    }

    private static double[] Take(double[] values, int[] columns) => columns.Select(c => values[c]).ToArray();
}
