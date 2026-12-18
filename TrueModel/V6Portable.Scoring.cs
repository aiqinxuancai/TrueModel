using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TrueModel;

public static partial class V6Portable
{
    private static double[] ExtractArFisher(int[] values, V6Bank bank)
    {
        var length = values.Length;
        var z0 = values.Select(v => v - 1).ToArray();
        var occurrences = new int[Dimension];
        var lastSeen = new int[Dimension];
        System.Array.Fill(lastSeen, -10000);
        var occ = new sbyte[length * Dimension];
        var lagBucket = new sbyte[length * Dimension];
        for (var t = 0; t < length; t++)
        {
            var ro = t * Dimension;
            for (var c = 0; c < Dimension; c++)
            {
                occ[ro + c] = (sbyte)Math.Min(occurrences[c], 2);
                lagBucket[ro + c] = LagLut[Math.Min(Math.Max(t - lastSeen[c], 0), 51)];
            }
            occurrences[z0[t]]++;
            lastSeen[z0[t]] = t;
        }
        var aHi = bank.ArA0.AsSpan(11);
        double[] lagWeight = [0.0, aHi[0], aHi[1], aHi[2], aHi[3], aHi[4], aHi[5]];
        double[] occWeight = [0.0, aHi[6], aHi[6] + aHi[7]];
        var aAp = aHi[8];

        var p = new double[length * Dimension];
        var cPad = new double[length * (Dimension + 1)];
        var surprisal = new double[length]; var stepEntropy = new double[length]; var uMid = new double[length]; var xPit = new double[length];
        var apLo = new int[Math.Max(length - 2, 0)]; var apHi = new int[Math.Max(length - 2, 0)];
        for (var t = 2; t < length; t++)
        {
            var target = 2 * z0[t - 1] - z0[t - 2];
            apLo[t - 2] = Math.Min(355, Math.Max(0, target - 2));
            apHi[t - 2] = Math.Min(355, Math.Max(0, target + 3));
        }
        var logits = new double[Dimension];
        for (var t = 0; t < length; t++)
        {
            var ro = t * Dimension;
            var previous = t > 0 ? z0[t - 1] * Dimension : -1;
            for (var c = 0; c < Dimension; c++)
                logits[c] = lagWeight[lagBucket[ro + c]] + occWeight[occ[ro + c]] + (t == 0 ? bank.ArB0[c] : bank.ArMBase[previous + c]);
            if (t >= 2 && aAp != 0.0)
            {
                var target = 2 * z0[t - 1] - z0[t - 2];
                for (var c = Math.Max(0, target - 2); c < Math.Min(355, target + 3); c++) logits[c] += aAp;
            }
            var lse = LogSumExp(logits);
            double entropy = 0, cs = 0;
            var co = t * (Dimension + 1);
            for (var c = 0; c < Dimension; c++)
            {
                var pv = Math.Exp(logits[c] - lse);
                p[ro + c] = pv; cs += pv; cPad[co + c + 1] = cs;
                entropy -= pv * Math.Log(Math.Max(pv, 1e-12));
            }
            var chosen = p[ro + z0[t]];
            surprisal[t] = -Math.Log(Math.Max(chosen, 1e-12));
            stepEntropy[t] = entropy;
            uMid[t] = cPad[co + z0[t] + 1] - 0.5 * chosen;
            xPit[t] = 2.0 * uMid[t] - 1.0;
        }
        double RangeSum(int t, int lo, int hi) =>
            Math.Max(cPad[t * 356 + Math.Min(355, Math.Max(0, hi))] - cPad[t * 356 + Math.Min(355, Math.Max(0, lo))], 0.0);

        var observed = new double[length * 20]; var expected = new double[length * 20]; var variance = new double[length * 20];
        for (var t = 0; t < length; t++)
        {
            var ro = t * Dimension; var d = t * 20; var zt = z0[t];
            if (t >= 1)
            {
                var u = z0[t - 1];
                var bo = (u * Dimension + zt) * 11;
                for (var k = 0; k < 11; k++) observed[d + k] = MarkovB[bo + k];
                expected[d] = p[ro + u];
                expected[d + 1] = RangeSum(t, u - 1, u) + RangeSum(t, u + 1, u + 2);
                expected[d + 2] = RangeSum(t, u - 2, u - 1) + RangeSum(t, u + 2, u + 3);
                expected[d + 3] = RangeSum(t, u - 5, u - 2) + RangeSum(t, u + 3, u + 6);
                expected[d + 4] = RangeSum(t, u - 12, u - 5) + RangeSum(t, u + 6, u + 13);
                expected[d + 5] = RangeSum(t, u - 30, u - 12) + RangeSum(t, u + 13, u + 31);
                double eDist = 0, eDist2 = 0;
                var pm10 = new double[10]; var pd100 = new double[4];
                for (var c = 0; c < Dimension; c++)
                {
                    var pv = p[ro + c];
                    eDist += pv * DistMat[u * Dimension + c]; eDist2 += pv * DistSqMat[u * Dimension + c];
                    pm10[c % 10] += pv; pd100[c / 100] += pv;
                }
                expected[d + 6] = eDist;
                expected[d + 7] = RangeSum(t, u + 1, 355);
                expected[d + 8] = pm10[u % 10];
                expected[d + 9] = pm10[(u + 1) % 10];
                expected[d + 10] = pd100[u / 100];
                for (var k = 0; k < 11; k++)
                {
                    var em = expected[d + k];
                    variance[d + k] = Math.Max((k == 6 ? eDist2 : em) - em * em, 0.0);
                }
            }
            var lagChosen = lagBucket[ro + zt]; var occChosen = occ[ro + zt];
            for (var b = 1; b <= 6; b++) observed[d + 10 + b] = lagChosen == b ? 1 : 0;
            observed[d + 17] = occChosen >= 1 ? 1 : 0;
            observed[d + 18] = occChosen >= 2 ? 1 : 0;
            var lagGrid = new double[7]; var occGrid = new double[3];
            for (var c = 0; c < Dimension; c++) { lagGrid[lagBucket[ro + c]] += p[ro + c]; occGrid[occ[ro + c]] += p[ro + c]; }
            for (var b = 1; b <= 6; b++) expected[d + 10 + b] = lagGrid[b];
            expected[d + 17] = occGrid[1] + occGrid[2];
            expected[d + 18] = occGrid[2];
            if (t >= 2)
            {
                var lo = apLo[t - 2]; var hi = apHi[t - 2];
                observed[d + 19] = zt >= lo && zt < hi ? 1 : 0;
                expected[d + 19] = cPad[t * 356 + hi] - cPad[t * 356 + lo];
            }
            for (var k = 11; k < 20; k++) { var eh = expected[d + k]; variance[d + k] = Math.Max(eh * (1.0 - eh), 0.0); }
        }

        var output = new double[355 * 3 + 20 * 3 + 23];
        var pos = 0;
        var dynamic = new List<double[]>();
        foreach (var tau in new[] { 32.0, 128.0, 1e10 })
        {
            var w = new double[length]; var w2 = new double[length];
            for (var t = 0; t < length; t++) { w[t] = Math.Exp(-t / tau); w2[t] = w[t] * w[t]; }
            var obsTw = new double[Dimension]; var expTw = new double[Dimension]; var varTw = new double[Dimension];
            for (var t = 0; t < length; t++)
            {
                obsTw[z0[t]] += w[t];
                var ro = t * Dimension;
                for (var c = 0; c < Dimension; c++) { var pv = p[ro + c]; expTw[c] += w[t] * pv; varTw[c] += w2[t] * pv * (1.0 - pv); }
            }
            for (var c = 0; c < Dimension; c++) output[pos++] = (obsTw[c] - expTw[c]) / Math.Sqrt(varTw[c] + 0.10);
            var vector = new double[20];
            for (var k = 0; k < 20; k++)
            {
                double rs = 0, vs = 0;
                for (var t = 0; t < length; t++) { var idx = t * 20 + k; rs += w[t] * (observed[idx] - expected[idx]); vs += w2[t] * variance[idx]; }
                vector[k] = rs / Math.Sqrt(vs + 0.05);
            }
            dynamic.Add(vector);
        }
        foreach (var vector in dynamic) { vector.CopyTo(output, pos); pos += 20; }
        var sStd = Std(surprisal);
        var sQ = QuantileLinear(surprisal, [0.1, 0.25, 0.5, 0.75, 0.9]);
        var sTail = new[] { 4.5, 5.5, 6.5, 7.5 }.Select(threshold => surprisal.Count(s => s > threshold) / (double)length).ToArray();
        double p1 = 0, p2 = 0, p3 = 0, p4 = 0; int below = 0, above = 0;
        var sMinusE = new double[length];
        for (var t = 0; t < length; t++)
        {
            sMinusE[t] = surprisal[t] - stepEntropy[t];
            var xp = xPit[t]; var xp2 = xp * xp;
            p1 += xp; p2 += 0.5 * (3.0 * xp2 - 1.0); p3 += 0.5 * (5.0 * xp2 * xp - 3.0 * xp); p4 += 0.125 * (35.0 * xp2 * xp2 - 30.0 * xp2 + 3.0);
            if (uMid[t] < 0.05) below++;
            if (uMid[t] > 0.95) above++;
        }
        double[] tail =
        [
            Mean(surprisal), sStd, .. sQ, .. sTail, Mean(stepEntropy), Std(stepEntropy), Mean(sMinusE),
            p1 / length, p2 / length, p3 / length, p4 / length, below / (double)length, above / (double)length,
            length >= 4 && sStd > 1e-8 ? Corrcoef(surprisal.AsSpan(0, length - 1), surprisal.AsSpan(1)) : 0.0,
            length >= 4 && Std(xPit) > 1e-8 ? Corrcoef(xPit.AsSpan(0, length - 1), xPit.AsSpan(1)) : 0.0,
            Math.Log(length / 300.0),
        ];
        tail.CopyTo(output, pos);
        return output;
    }

    private static (double[] Classes, double Population) ScorePlRank(V6Bank bank, int[] order)
    {
        var unobserved = new bool[Dimension];
        System.Array.Fill(unobserved, true);
        foreach (var z in order) unobserved[z] = false;
        var anyUnobserved = unobserved.Any(u => u);
        var m = bank.M; var n = order.Length;
        var scores = new double[m + 1];
        for (var r = 0; r <= m; r++)
        {
            var row = r < m ? bank.RvCoefs.AsSpan(r * Dimension, Dimension) : bank.RvShared.AsSpan();
            var outside = double.NegativeInfinity;
            if (anyUnobserved)
            {
                var mx = double.NegativeInfinity;
                for (var z = 0; z < Dimension; z++) if (unobserved[z] && row[z] > mx) mx = row[z];
                var s = 0.0;
                for (var z = 0; z < Dimension; z++) if (unobserved[z]) s += Math.Exp(row[z] - mx);
                outside = mx + Math.Log(s);
            }
            var suffix = row[order[n - 1]];
            var loss = LogAddExp(suffix, outside) - suffix;
            for (var t = n - 2; t >= 0; t--)
            {
                var chosen = row[order[t]];
                suffix = LogAddExp(suffix, chosen);
                loss += LogAddExp(suffix, outside) - chosen;
            }
            scores[r] = -(loss / n);
        }
        return (scores[..m], scores[m]);
    }

    // ---------------------------------------------------------------- bank decoding

    internal sealed record Spline(double XMax, double[] Y, double[] Dy);
    internal sealed record PairView(double[] Mu0, double[] Sc, double[] UCot, double DampC, Mat W1, Mat Q1, double[] B1, double R1, Mat W3, Mat Q3, double[] B3, double R3);
    internal sealed record VmfChannel(int R, Spline Spline, double[] Mu0, double[] Sc, Mat PProj, double[] OffsetSub, double[] MUnitBase, double[] KappaC, double[] RhoC,
        double[] RhoSib, double[] EffN, IReadOnlyDictionary<string, double[]> OpenEst);
    internal sealed record Krr(int NLm, double Bw, double[] Mu, double[] Sd, Mat PKrr, Mat ZLm, double[] AlphaRbf, double[] AlphaLap, Mat HRbf, Mat HLap);
    internal sealed record RefPair(int A, int B, double[] W1, double[] M1, Dictionary<int, double> WMap, double Emid, double[] W2, double[] M2, double[] MuA, double[] MuB, double[] Var2, double Rel);
    internal sealed record RefEt(double[] MuC, double[] ScC, double[] MuG, double[] ScG, RefPair[] Pairs);
    internal sealed record Scaler(double[] Mu, double[] Sc, double[] Uc, double[] Dmps, int Rc);
    internal sealed record SiblingPair(int A, int B, double[][] Ws, double[][] Mids, Dictionary<int, double> WMap, double EmidS, double Bias, double Rel);

    internal sealed class V6Bank
    {
        public required int M { get; init; }
        public required string[] PresentSources { get; init; }
        public required double[] Hazard { get; init; }
        public required double[] ArB0 { get; init; }
        public required double[] ArA0 { get; init; }
        public required double[] ArMBase { get; init; }
        public required double[] RvCoefs { get; init; }
        public required double[] RvShared { get; init; }
        public required PairView[] Pvs { get; init; }
        public required VmfChannel[] Vmfs { get; init; }
        public required Krr KrMm { get; init; }
        public required RefEt RefEt { get; init; }
        public required Scaler[] Scalers { get; init; }
        public required SiblingPair[] SiblingPairs { get; init; }
        public required double[] Theta1 { get; init; }
        public required double[] Theta3 { get; init; }
        public required double Tau1 { get; init; }
        public required double Tau2 { get; init; }
        public required double Tau3 { get; init; }
    }

    private static readonly ConcurrentDictionary<string, V6Bank> DecodedBanks = new(StringComparer.Ordinal);

    internal static V6Bank Decode(JsonElement portable)
    {
        var raw = portable.GetRawText();
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
        if (DecodedBanks.TryGetValue(key, out var cached)) return cached;
        var decoded = DecodeUncached(portable);
        if (DecodedBanks.Count >= 8) DecodedBanks.Clear();
        DecodedBanks[key] = decoded;
        return decoded;
    }

    private static Dictionary<int, double> WeightMap(JsonElement pair)
    {
        var indices = UnpackI32(pair.GetProperty("wi").GetString());
        var values = pair.GetProperty("wv") is { ValueKind: JsonValueKind.String } s && string.IsNullOrEmpty(s.GetString()) ? [] : UnpackF64(pair.GetProperty("wv"));
        if (indices.Length != values.Length) throw new FormatException("Invalid sparse weights.");
        var map = new Dictionary<int, double>(indices.Length);
        for (var i = 0; i < indices.Length; i++) map[indices[i]] = values[i];
        return map;
    }

    private static V6Bank DecodeUncached(JsonElement p)
    {
        var m = p.GetProperty("M").GetInt32();
        if (m < 2) throw new FormatException("v6 bank needs at least two models.");
        var arB0 = UnpackF64(p.GetProperty("ar_b0"));
        var arA0 = UnpackF64(p.GetProperty("ar_a0"));
        if (arB0.Length != Dimension || arA0.Length < 20) throw new FormatException("Invalid AR law.");
        var arMBase = new double[Dimension * Dimension];
        for (var u = 0; u < Dimension; u++)
            for (var v = 0; v < Dimension; v++)
            {
                var bo = (u * Dimension + v) * 11;
                var s = 0.0;
                for (var k = 0; k < 11; k++) s += MarkovB[bo + k] * arA0[k];
                arMBase[u * Dimension + v] = s + arB0[v];
            }
        var splines = p.GetProperty("psi_splines").EnumerateObject().ToDictionary(sp => int.Parse(sp.Name, System.Globalization.CultureInfo.InvariantCulture),
            sp => new Spline(sp.Value.GetProperty("x_max").GetDouble(), UnpackF64(sp.Value.GetProperty("y")), UnpackF64(sp.Value.GetProperty("dy"))));
        var pvs = p.GetProperty("pvs").EnumerateArray().Select(pv =>
        {
            var shared = pv.TryGetProperty("Q", out var q) ? UnpackMatI16(q) : null;
            return new PairView(UnpackF64(pv.GetProperty("mu0")), UnpackF64(pv.GetProperty("sc")), UnpackF64(pv.GetProperty("u_cot")), pv.GetProperty("damp_c").GetDouble(),
                UnpackMatI16(pv.GetProperty("W1")), shared ?? UnpackMatI16(pv.GetProperty("Q1")), UnpackF64(pv.GetProperty("b1")), pv.GetProperty("r1").GetDouble(),
                UnpackMatI16(pv.GetProperty("W3")), shared ?? UnpackMatI16(pv.GetProperty("Q3")), UnpackF64(pv.GetProperty("b3")), pv.GetProperty("r3").GetDouble());
        }).ToArray();
        var vmfs = p.GetProperty("vmfs").EnumerateArray().Select(vm =>
        {
            var r = vm.GetProperty("r").GetInt32();
            var unit = UnpackF64(vm.GetProperty("M_unit_base"));
            if (unit.Length != m * r) throw new FormatException("Invalid vMF centroids.");
            return new VmfChannel(r, splines[r], UnpackF64(vm.GetProperty("mu0")), UnpackF64(vm.GetProperty("sc")), UnpackMatI16(vm.GetProperty("P_proj")),
                UnpackF64(vm.GetProperty("offset_sub")), unit, UnpackF64(vm.GetProperty("kappa_c")), UnpackF64(vm.GetProperty("rho_c")), UnpackF64(vm.GetProperty("rho_sib")),
                UnpackF64(vm.GetProperty("eff_n")), vm.GetProperty("open_est").EnumerateObject().ToDictionary(o => o.Name, o => UnpackF64(o.Value)));
        }).ToArray();
        var kr = p.GetProperty("kr_mm");
        var nLm = kr.GetProperty("n_lm").GetInt32();
        var krr = new Krr(nLm, kr.GetProperty("bw").GetDouble(), UnpackF64(kr.GetProperty("mu")), UnpackF64(kr.GetProperty("sd")), UnpackMatI16(kr.GetProperty("P_krr")),
            UnpackMatI16(kr.GetProperty("Z_lm")), Reshape(UnpackF64(kr.GetProperty("alpha_rbf")), nLm, m).Data, Reshape(UnpackF64(kr.GetProperty("alpha_lap")), nLm, m).Data,
            UnpackMatI16(kr.GetProperty("H_rbf")), UnpackMatI16(kr.GetProperty("H_lap")));
        var re = p.GetProperty("ref_et");
        var refEt = new RefEt(UnpackF64(re.GetProperty("mu_c")), UnpackF64(re.GetProperty("sc_c")), UnpackF64(re.GetProperty("mu_g")), UnpackF64(re.GetProperty("sc_g")),
            re.GetProperty("pairs").EnumerateArray().Select(pm => new RefPair(pm.GetProperty("a").GetInt32(), pm.GetProperty("b").GetInt32(), UnpackF64(pm.GetProperty("w1")),
                UnpackF64(pm.GetProperty("m1")), WeightMap(pm), pm.GetProperty("emid").GetDouble(), UnpackF64(pm.GetProperty("w2")), UnpackF64(pm.GetProperty("m2")),
                UnpackF64(pm.GetProperty("mu_a")), UnpackF64(pm.GetProperty("mu_b")), UnpackF64(pm.GetProperty("var2")), pm.GetProperty("rel").GetDouble())).ToArray());
        var sb4 = p.GetProperty("sref_b4");
        var scalers = sb4.GetProperty("scalers").EnumerateArray().Select(s =>
        {
            var mu = UnpackF64(s.GetProperty("mu")); var sc = UnpackF64(s.GetProperty("sc"));
            if (s.TryGetProperty("rc", out var rcElement))
            {
                var rc = rcElement.GetInt32();
                var uc = rc > 0 ? Reshape(UnpackF64(s.GetProperty("uc")), rc, mu.Length).Data : [];
                return new Scaler(mu, sc, uc, rc > 0 ? UnpackF64(s.GetProperty("dmp")) : [], rc);
            }
            var damp = s.GetProperty("dmp").GetDouble();
            return damp > 0 ? new Scaler(mu, sc, UnpackF64(s.GetProperty("uc")), [damp], 1) : new Scaler(mu, sc, [], [], 0);
        }).ToArray();
        var siblings = sb4.GetProperty("pairs").EnumerateArray().Select(pm => new SiblingPair(pm.GetProperty("a").GetInt32(), pm.GetProperty("b").GetInt32(),
            pm.GetProperty("ws").EnumerateArray().Select(UnpackF64).ToArray(), pm.GetProperty("mids").EnumerateArray().Select(UnpackF64).ToArray(), WeightMap(pm),
            pm.GetProperty("emid_s").GetDouble(), pm.GetProperty("bias").GetDouble(), pm.GetProperty("rel").GetDouble())).ToArray();
        var tau1 = p.GetProperty("tau_1").GetDouble(); var tau3 = p.GetProperty("tau_3").GetDouble();
        var sources = p.GetProperty("present_sources").EnumerateArray().Select(s => s.GetString()!).ToArray();
        var hazard = UnpackF64(p.GetProperty("hazard"));
        var rvCoefs = UnpackF64(p.GetProperty("rv_coefs"));
        if (sources.Length != m || hazard.Length != Dimension || rvCoefs.Length != m * Dimension || pvs.Length != 5 || vmfs.Length != 6)
            throw new FormatException("Invalid v6 bank dimensions.");
        if (vmfs.Any(v => v.KappaC.Length != m || v.EffN.Length != m) || refEt.Pairs.Concat<object>(siblings).Any(pair => pair switch
            {
                RefPair r => r.A < 0 || r.B < 0 || r.A >= m || r.B >= m,
                SiblingPair s => s.A < 0 || s.B < 0 || s.A >= m || s.B >= m || s.Ws.Length < scalers.Length || s.Mids.Length < scalers.Length,
                _ => true,
            }))
            throw new FormatException("Invalid v6 expert dimensions.");
        return new V6Bank
        {
            M = m, PresentSources = sources, Hazard = hazard, ArB0 = arB0, ArA0 = arA0, ArMBase = arMBase, RvCoefs = rvCoefs, RvShared = UnpackF64(p.GetProperty("rv_shared")),
            Pvs = pvs, Vmfs = vmfs, KrMm = krr, RefEt = refEt, Scalers = scalers, SiblingPairs = siblings,
            Theta1 = UnpackF64(p.GetProperty("theta_1")), Theta3 = UnpackF64(p.GetProperty("theta_3")),
            Tau1 = tau1, Tau2 = p.TryGetProperty("tau_2", out var tau2) ? tau2.GetDouble() : 0.5 * (tau1 + tau3), Tau3 = tau3,
        };
    }

    // ---------------------------------------------------------------- experts

    private static double Psi(Spline sp, double x)
    {
        var n = sp.Y.Length;
        if (x >= sp.XMax) return sp.Y[n - 1] + sp.Dy[n - 1] * (x - sp.XMax);
        var xi = x > 0.0 ? x : 0.0;
        var h = sp.XMax / (n - 1);
        var pos = xi / h;
        var k = Math.Min((int)Math.Floor(pos), n - 2);
        var t = pos - k; var t2 = t * t; var t3 = t2 * t;
        return (2.0 * t3 - 3.0 * t2 + 1.0) * sp.Y[k] + (t3 - 2.0 * t2 + t) * h * sp.Dy[k] + (-2.0 * t3 + 3.0 * t2) * sp.Y[k + 1] + (t3 - t2) * h * sp.Dy[k + 1];
    }

    private static double[] MatVec(Mat mat, ReadOnlySpan<double> vector)
    {
        var output = new double[mat.Rows];
        for (var r = 0; r < mat.Rows; r++)
        {
            var off = r * mat.Cols; var s = 0.0;
            for (var c = 0; c < mat.Cols; c++) s += mat.Data[off + c] * vector[c];
            output[r] = s;
        }
        return output;
    }

    private static double[] CauchyRadial(double[] raw, double radius)
    {
        var safe = Math.Max(radius, 1e-6);
        var u = raw.Select(v => v / safe).ToArray();
        var sq = 0.0;
        foreach (var v in u) sq += v * v;
        var scale = 1.35 / Math.Sqrt(1.0 + 0.65 * (sq / u.Length));
        for (var i = 0; i < u.Length; i++) u[i] *= scale;
        return u;
    }

    private static double[] Standardized(double[] x, double[] mu, double[] sc)
    {
        if (x.Length < mu.Length || sc.Length != mu.Length) throw new FormatException("Feature dimension mismatch.");
        var z = new double[mu.Length];
        for (var j = 0; j < z.Length; j++) z[j] = (x[j] - mu[j]) / sc[j];
        return z;
    }

    private static (double[] M, double[] C) ScorePairView(PairView pv, IReadOnlyList<double[]> rows)
    {
        var k = rows.Count; var pairs = pv.B1.Length;
        var t1 = new double[k][]; var t3 = new double[k][];
        for (var i = 0; i < k; i++)
        {
            var z = Standardized(rows[i], pv.Mu0, pv.Sc);
            if (pv.DampC > 0.0)
            {
                var projection = pv.DampC * Dot(z, pv.UCot);
                for (var j = 0; j < z.Length; j++) z[j] -= projection * pv.UCot[j];
            }
            var h1 = MatVec(pv.Q1, z);
            var raw1 = MatVec(pv.W1, h1);
            for (var j = 0; j < pairs; j++) raw1[j] += pv.B1[j];
            var h3 = ReferenceEquals(pv.Q1, pv.Q3) ? h1 : MatVec(pv.Q3, z);
            var raw3 = MatVec(pv.W3, h3);
            for (var j = 0; j < pairs; j++) raw3[j] += pv.B3[j];
            t1[i] = CauchyRadial(raw1, pv.R1); t3[i] = CauchyRadial(raw3, pv.R3);
        }
        var mOut = new double[pairs]; var cOut = new double[pairs];
        if (k == 1)
        {
            for (var j = 0; j < pairs; j++) { var tb = 0.72 * t1[0][j] + 0.28 * t3[0][j]; mOut[j] = tb; cOut[j] = Math.Tanh(tb); }
            return (mOut, cOut);
        }
        if (k == 2)
        {
            for (var j = 0; j < pairs; j++)
            {
                var tb0 = 0.50 * t1[0][j] + 0.50 * t3[0][j]; var tb1 = 0.50 * t1[1][j] + 0.50 * t3[1][j];
                mOut[j] = 0.5 * (tb0 + tb1);
                var th0 = Math.Tanh(tb0); var th1 = Math.Tanh(tb1); var mTh = 0.5 * (th0 + th1);
                var vTh = 0.5 * ((th0 - mTh) * (th0 - mTh) + (th1 - mTh) * (th1 - mTh));
                cOut[j] = mTh * Math.Max(0.25, 1.0 - 0.60 * vTh);
            }
            return (mOut, cOut);
        }
        var column = new double[k]; var tanh = new double[k];
        for (var j = 0; j < pairs; j++)
        {
            double sumTb = 0, sumTh = 0;
            for (var i = 0; i < k; i++) { column[i] = 0.30 * t1[i][j] + 0.70 * t3[i][j]; sumTb += column[i]; tanh[i] = Math.Tanh(column[i]); sumTh += tanh[i]; }
            var median = Median(column);
            mOut[j] = 0.65 * (sumTb / k) + 0.35 * median;
            var mTh = sumTh / k; var vTh = 0.0;
            for (var i = 0; i < k; i++) vTh += (tanh[i] - mTh) * (tanh[i] - mTh);
            vTh /= k;
            cOut[j] = mTh * Math.Max(0.25, 1.0 - 0.85 * vTh);
        }
        return (mOut, cOut);
    }

    private static (double[] Coh, double[] Ring, double[] CentAll, double[] CentSelf) ScoreVmf(VmfChannel vm, IReadOnlyList<double[]> rows)
    {
        var k = rows.Count; var r = vm.R; var m = vm.KappaC.Length; var sp = vm.Spline;
        var medianKappa = Median(vm.KappaC);
        var kapU0 = new double[m]; var rhoRing = new double[m];
        for (var c = 0; c < m; c++) { kapU0[c] = Math.Min(vm.KappaC[c], medianKappa * 1.25); rhoRing[c] = Math.Min(vm.RhoSib[c], 0.52 * vm.RhoC[c]); }
        var su = new double[r]; var zbar = new double[r];
        foreach (var row in rows)
        {
            var zw = MatVec(vm.PProj, Standardized(row, vm.Mu0, vm.Sc));
            for (var j = 0; j < r; j++) zw[j] -= vm.OffsetSub[j];
            var norm = Math.Max(Norm(zw), 1e-12);
            for (var j = 0; j < r; j++) { su[j] += zw[j] / norm; zbar[j] += zw[j] / k; }
        }
        var suNorm = Norm(su);
        var llNoNorm = new double[m]; var llc = new double[m]; var lls = new double[m]; var llu0 = new double[m]; var normRing = new double[m];
        for (var c = 0; c < m; c++)
        {
            double nb2 = 0, ns2 = 0, nr2 = 0;
            for (var j = 0; j < r; j++)
            {
                var mj = vm.MUnitBase[c * r + j]; var uq = vm.KappaC[c] * su[j];
                var vb = mj * vm.RhoC[c] + uq; var vs = mj * vm.RhoSib[c] + uq; var vr = mj * rhoRing[c] + uq;
                nb2 += vb * vb; ns2 += vs * vs; nr2 += vr * vr;
            }
            var logNorm = Psi(sp, vm.KappaC[c]);
            llNoNorm[c] = Psi(sp, Math.Sqrt(nb2)) - Psi(sp, vm.RhoC[c]);
            llc[c] = -k * logNorm + llNoNorm[c];
            lls[c] = -k * logNorm + Psi(sp, Math.Sqrt(ns2)) - Psi(sp, vm.RhoSib[c]);
            llu0[c] = -k * Psi(sp, kapU0[c]) + Psi(sp, suNorm * kapU0[c]);
            normRing[c] = Math.Sqrt(nr2);
        }
        var llu = LogAddExp(Math.Log(UUniformWeight / m) + LogSumExp(llu0), Math.Log(USiblingWeight / m) + LogSumExp(lls));
        var coh = new double[m]; var ring = new double[m];
        for (var c = 0; c < m; c++)
        {
            coh[c] = llc[c] - llu;
            ring[c] = llNoNorm[c] - LogAddExp(Math.Log(0.28) + Psi(sp, suNorm * vm.KappaC[c]), Math.Log(0.72) + Psi(sp, normRing[c]) - Psi(sp, rhoRing[c]));
        }
        var zbNorm = Math.Max(Norm(zbar), 1e-12);
        var ubar = zbar.Select(v => v / zbNorm).ToArray();
        var est = vm.OpenEst;
        double[] kapO, lnO, khO, lnhO;
        if (k >= 3) { kapO = est["kap3"]; lnO = est["ln3"]; khO = est["kh3"]; lnhO = est["lnh3"]; }
        else if (k == 2)
        {
            kapO = est["kap1"].Select((v, c) => 0.5 * (v + est["kap3"][c])).ToArray();
            khO = est["kh1"].Select((v, c) => 0.5 * (v + est["kh3"][c])).ToArray();
            lnO = kapO.Select(v => Psi(sp, v)).ToArray(); lnhO = khO.Select(v => Psi(sp, v)).ToArray();
        }
        else { kapO = est["kap1"]; lnO = est["ln1"]; khO = est["kh1"]; lnhO = est["lnh1"]; }
        var llCO = new double[m]; var llHO = new double[m];
        for (var c = 0; c < m; c++)
        {
            var cos = Dot(vm.MUnitBase.AsSpan(c * r, r), ubar);
            llCO[c] = kapO[c] * cos - lnO[c];
            llHO[c] = khO[c] * cos - lnhO[c];
        }
        var aM = Math.Log(0.30);
        var llUMix = LogAddExp(aM, Math.Log(0.70 / m) + LogSumExp(llHO));
        var centAll = new double[m]; var centSelf = new double[m];
        for (var c = 0; c < m; c++) { centAll[c] = llCO[c] - llUMix; centSelf[c] = llCO[c] - LogAddExp(aM, Math.Log(0.70) + llHO[c]); }
        return (coh, ring, centAll, centSelf);
    }

    private static double[] ScoreKrr(Krr kr, IReadOnlyList<double[]> rows, int m)
    {
        var k = rows.Count; var nLm = kr.NLm; var sub = kr.PKrr.Rows;
        var output = new double[m];
        var lmN2 = new double[nLm];
        for (var l = 0; l < nLm; l++) lmN2[l] = Dot(kr.ZLm.Data.AsSpan(l * sub, sub), kr.ZLm.Data.AsSpan(l * sub, sub));
        foreach (var row in rows)
        {
            var zq = MatVec(kr.PKrr, Standardized(row, kr.Mu, kr.Sd));
            var qN2 = Dot(zq, zq);
            var kRbf = new double[nLm]; var kLap = new double[nLm];
            for (var l = 0; l < nLm; l++)
            {
                var d2 = Math.Max(qN2 + lmN2[l] - 2.0 * Dot(zq, kr.ZLm.Data.AsSpan(l * sub, sub)), 0.0);
                kRbf[l] = Math.Exp(-d2 / kr.Bw);
                kLap[l] = Math.Exp(-Math.Sqrt(d2 / kr.Bw));
            }
            double exRbf = 0, exLap = 0;
            for (var i = 0; i < nLm; i++)
            {
                double hr = 0, hl = 0;
                for (var j = 0; j < nLm; j++) { hr += kRbf[j] * kr.HRbf.Data[i * nLm + j]; hl += kLap[j] * kr.HLap.Data[i * nLm + j]; }
                exRbf += kRbf[i] * hr; exLap += kLap[i] * hl;
            }
            var denRbf = Math.Sqrt(Math.Max(1.0 - exRbf, 0.0) + 0.08);
            var denLap = Math.Sqrt(Math.Max(1.0 - exLap, 0.0) + 0.08);
            for (var c = 0; c < m; c++)
            {
                double fRbf = 0, fLap = 0;
                for (var l = 0; l < nLm; l++) { fRbf += kRbf[l] * kr.AlphaRbf[l * m + c]; fLap += kLap[l] * kr.AlphaLap[l * m + c]; }
                output[c] += (0.45 * (fRbf / denRbf) + 0.55 * (fLap / denLap)) / k;
            }
        }
        return output;
    }

    // ---------------------------------------------------------------- decision and packet scoring

    public sealed record Decision(string Outcome, string? PredictedSource, string? RejectReason, string? RejectReasonZh, string TopCandidate, double AbsoluteProbability,
        string? RunnerUpCandidate, double RunnerUpProbability, double UnknownProbability, double RivalDominanceRatio, double UnknownDominanceRatio, OperatingPoint Thresholds);

    public static Decision EvaluateSelectiveDecision(IReadOnlyList<double> known, double pU, IReadOnlyList<string> sources, OperatingPoint thresholds)
    {
        var m = sources.Count;
        var top = 0;
        for (var i = 1; i < m; i++) if (known[i] > known[top]) top = i;
        var p1 = known[top];
        double p2 = 0; string? runner = null;
        if (m >= 2)
        {
            var runnerIndex = -1;
            for (var i = 0; i < m; i++) if (i != top && (runnerIndex == -1 || known[i] > known[runnerIndex])) runnerIndex = i;
            p2 = known[runnerIndex]; runner = sources[runnerIndex];
        }
        var rival = p1 / Math.Max(p2, 1e-12);
        var unknown = p1 / Math.Max(pU, 1e-12);
        var ci = System.Globalization.CultureInfo.InvariantCulture;
        if (p1 >= thresholds.TauAbs && rival >= thresholds.DomRival && unknown >= thresholds.DomU)
            return new("accept", sources[top], null, null, sources[top], p1, runner, p2, pU, rival, unknown, thresholds);
        var (reason, zh) = unknown < thresholds.DomU
            ? ("outside_library_or_incompatible", string.Create(ci, $"未知/库外来源概率过高（P(U) = {pU * 100:F1}%，Top-1 / U = {unknown:F2}× < {thresholds.DomU:F1}×），疑似未收录型号或受强系统提示词干扰"))
            : rival < thresholds.DomRival
                ? ("insufficient_margin_over_rival", string.Create(ci, $"候选近亲区分度不足（领先次优 {runner} 仅 {rival:F2}× < {thresholds.DomRival:F1}×），建议提供完整 3 条挑战回答"))
                : ("below_absolute_probability_floor", string.Create(ci, $"最高候选绝对概率不足（P_abs = {p1 * 100:F1}% < {thresholds.TauAbs * 100:F0}%）"));
        return new("reject", null, reason, zh, sources[top], p1, runner, p2, pU, rival, unknown, thresholds);
    }

    public sealed record PacketResult(double[] KnownProbabilities, double UnknownProbability, double[] ConditionalProbabilities, double[] RawScores, Decision Decision);

    private static double SparseEventScore(Dictionary<int, double> weights, List<(int[] Index, double[] Value)> events)
    {
        var sum = 0.0;
        foreach (var (index, value) in events)
            for (var i = 0; i < index.Length; i++)
                if (weights.TryGetValue(index[i], out var w)) sum += value[i] * w;
        return sum;
    }

    internal static PacketResult ScorePacket(IEnumerable<int[]> sequences, V6Bank bank, OperatingPoint thresholds, double piUnknown = 0.5)
    {
        var members = sequences.Select(s => s.Where(v => v is >= 1 and <= Dimension).ToArray()).ToList();
        members.Sort((a, b) =>
        {
            for (var i = 0; i < Math.Min(a.Length, b.Length); i++) if (a[i] != b[i]) return a[i].CompareTo(b[i]);
            return a.Length.CompareTo(b.Length);
        });
        if (members.Count == 0) throw new InvalidOperationException("Empty packet");
        if (members.Any(s => s.Length < 4)) throw new InvalidOperationException("Sequence too short for v6 attribution.");
        var k = members.Count; var m = bank.M;
        var sb4Count = bank.Scalers.Length;
        var hasB5 = bank.SiblingPairs.Length > 0 && sb4Count == 5;
        var hasB6 = bank.SiblingPairs.Length > 0 && sb4Count == 6;
        List<double[]> v1 = [], v2 = [], v3 = [], v4 = [], v5 = [], krrs = [], m14 = [], cdfs = [], stable = [], lexes = [], dgs = [], fulls = [], vms = [], geoms = [], opens = [], hg6 = [], taboos = [], grams = [];
        var events = new List<(int[] Index, double[] Value)>();
        var plSum = new double[m]; var plPop = 0.0;
        foreach (var values in members)
        {
            var order = DistinctOrder(values);
            var free = ExtractModelFree(values);
            var freq = ExtractFreqAndReplag(values);
            var geometry = ExtractGeometryFast(values);
            var marg99 = PrecomputeCdfMarg99(values);
            var markov = ExtractMarkov1497(values);
            var chunk = ExtractChunk1065(values);
            var ar = ExtractArFisher(values, bank);
            var (fc, fl, windows) = ExtractWindowedCdfLexOrders(values, order, marg99, bank.Hazard);
            foreach (var window in windows)
            {
                var (classes, population) = ScorePlRank(bank, window);
                for (var c = 0; c < m; c++) plSum[c] += classes[c] / windows.Length;
                plPop += population / windows.Length;
            }
            v1.Add(fc[..195]);
            v2.Add(Concat(fl, fc[96..195], freq));
            v3.Add(ar);
            v4.Add(Concat(markov, chunk));
            v5.Add(Concat(fc, free.Fdyn, geometry, free.Fpl));
            krrs.Add(Concat(ar[..1088], markov, fc, geometry));
            m14.Add(Concat(markov, freq));
            cdfs.Add(fc);
            stable.Add(Take(fc, StableCdfCols));
            lexes.Add(fl);
            dgs.Add(Concat(free.Fdyn, geometry));
            fulls.Add(Concat(fc, free.Fpl, free.Fh));
            vms.Add(Concat(markov, chunk[355..]));
            geoms.Add(geometry);
            events.Add(free.Events);
            if (hasB5) opens.Add(ExtractSiblingOpen(values, bank.Hazard));
            if (hasB6) { hg6.Add(Concat(free.Fh, geometry)); taboos.Add(ExtractTabooFast(values)); grams.Add(ExtractSeqGrammar(values)); }
        }
        var plGain = plSum.Select(v => v - plPop).ToArray();
        var pairs = new List<(int A, int B)>();
        for (var a = 0; a < m; a++) for (var b = a + 1; b < m; b++) pairs.Add((a, b));
        var pv = new[] { ScorePairView(bank.Pvs[0], v1), ScorePairView(bank.Pvs[1], v2), ScorePairView(bank.Pvs[2], v3), ScorePairView(bank.Pvs[3], v4), ScorePairView(bank.Pvs[4], v5) };
        if (pv.Any(o => o.M.Length != pairs.Count)) throw new FormatException("Pair view size mismatch.");

        var krS = ScoreKrr(bank.KrMm, krrs, m);
        var medianKr = Median(krS); var stdKr = Math.Max(Std(krS), 0.12);
        var krZ = krS.Select(v => (v - medianKr) / stdKr).ToArray();

        var inputs = new[] { v3, stable, dgs, fulls, lexes, vms };
        var cohTot = new double[m]; var ringTot = new double[m]; var centAll = new double[m]; var centSelf = new double[m];
        for (var ch = 0; ch < 6; ch++)
        {
            var (coh, ring, ca, cs) = ScoreVmf(bank.Vmfs[ch], inputs[ch]);
            for (var c = 0; c < m; c++)
            {
                cohTot[c] += VmfWeights6[ch] * coh[c]; ringTot[c] += VmfWeights6[ch] * ring[c];
                centAll[c] += VmfWeights6[ch] * ca[c]; centSelf[c] += VmfWeights6[ch] * cs[c];
            }
        }

        var covered = bank.SiblingPairs.Select(s => (s.A, s.B)).ToHashSet();
        var rVmf0 = cohTot.Select(v => GammaCondVmf * v).ToArray();
        var rVmf = rVmf0.ToArray();
        if (bank.RefEt.Pairs.Length > 0)
        {
            var lse = LogSumExp(rVmf0);
            var q0 = rVmf0.Select(v => Math.Exp(v - lse)).ToArray();
            var zc = new double[225];
            for (var j = 0; j < 225; j++) { var s = 0.0; foreach (var row in cdfs) s += (row[j] - bank.RefEt.MuC[j]) / bank.RefEt.ScC[j]; zc[j] = s / k; }
            var zg = new double[bank.RefEt.MuG.Length];
            for (var j = 0; j < zg.Length; j++) { var s = 0.0; foreach (var row in geoms) s += (row[j] - bank.RefEt.MuG[j]) / bank.RefEt.ScG[j]; zg[j] = s / k; }
            var zSub = Take(zc, SubliminalCols);
            var zMg = Concat(Take(zc, MacroCols), zg);
            var adjustment = new double[m];
            foreach (var pm in bank.RefEt.Pairs)
            {
                if (covered.Contains((pm.A, pm.B)) || q0[pm.A] + q0[pm.B] < 0.01) continue;
                var etScore = (pm.WMap.Count > 0 ? SparseEventScore(pm.WMap, events) : 0.0) / k - pm.Emid;
                var dot1 = 0.0;
                for (var j = 0; j < zSub.Length; j++) dot1 += (zSub[j] - pm.M1[j]) * pm.W1[j];
                var s1 = 0.55 * dot1 + 0.45 * etScore;
                var s2 = 0.0;
                for (var j = 0; j < zMg.Length; j++) s2 += (zMg[j] - pm.M2[j]) * pm.W2[j];
                var va = pm.Var2[0] / k; var vb = pm.Var2[1] / k;
                var lla = -0.5 * ((s1 - pm.MuA[0]) * (s1 - pm.MuA[0]) / va + (s2 - pm.MuA[1]) * (s2 - pm.MuA[1]) / vb);
                var llb = -0.5 * ((s1 - pm.MuB[0]) * (s1 - pm.MuB[0]) / va + (s2 - pm.MuB[1]) * (s2 - pm.MuB[1]) / vb);
                var lambda = Math.Clamp(AlphaSibling * pm.Rel * (lla - llb), -SiblingClip, SiblingClip);
                adjustment[pm.A] += q0[pm.B] * lambda;
                adjustment[pm.B] -= q0[pm.A] * lambda;
            }
            for (var c = 0; c < m; c++) rVmf[c] = rVmf0[c] + adjustment[c];
        }

        var b4 = new double[m * m];
        if (bank.SiblingPairs.Length > 0)
        {
            var kGain = k / (1.0 + (k - 1) * 0.12);
            List<double[]>[] blocks;
            if (hasB6 && bank.Scalers[0].Mu.Length == 96)
                blocks = [cdfs.Select(c => c[..96]).ToList(), stable, m14.Select(x => x[355..1497]).ToList(), m14, taboos, grams];
            else if (hasB6) blocks = [cdfs, hg6, m14, lexes, taboos, grams];
            else if (sb4Count == 4 && bank.Scalers[0].Mu.Length == 96)
                blocks = [cdfs.Select(c => c[..96]).ToList(), stable, m14.Select(x => x[355..1497]).ToList(), m14];
            else if (hasB5) blocks = [cdfs.Select(c => c[..96]).ToList(), cdfs, m14.Select(x => Concat(x[..355], x[1497..])).ToList(), lexes, opens];
            else blocks = [cdfs, dgs, m14, lexes];
            var zBars = new List<double[]>();
            for (var bi = 0; bi < Math.Min(blocks.Length, sb4Count); bi++)
            {
                var scaler = bank.Scalers[bi]; var dims = scaler.Mu.Length;
                var mean = new double[dims];
                foreach (var row in blocks[bi])
                {
                    var z = Standardized(row, scaler.Mu, scaler.Sc);
                    if (scaler.Rc > 0)
                    {
                        var projections = new double[scaler.Rc];
                        for (var r = 0; r < scaler.Rc; r++) projections[r] = scaler.Dmps[r] * Dot(z, scaler.Uc.AsSpan(r * dims, dims));
                        for (var r = 0; r < scaler.Rc; r++) for (var j = 0; j < dims; j++) z[j] -= projections[r] * scaler.Uc[r * dims + j];
                    }
                    for (var j = 0; j < dims; j++) mean[j] += z[j] / k;
                }
                zBars.Add(mean);
            }
            foreach (var pm in bank.SiblingPairs)
            {
                var total = (pm.WMap.Count > 0 ? SparseEventScore(pm.WMap, events) / k - pm.EmidS : 0.0) + pm.Bias;
                for (var bi = 0; bi < zBars.Count; bi++)
                    for (var j = 0; j < zBars[bi].Length; j++) total += (zBars[bi][j] - pm.Mids[bi][j]) * pm.Ws[bi][j];
                var llr = Math.Clamp(pm.Rel * kGain * total, -9.5, 9.5);
                b4[pm.A * m + pm.B] = llr; b4[pm.B * m + pm.A] = -llr;
            }
        }

        double[] theta; double tau;
        if (k >= 3) { theta = bank.Theta3; tau = bank.Tau3; }
        else if (k == 2) { theta = bank.Theta1.Select((v, j) => 0.45 * v + 0.55 * bank.Theta3[j]).ToArray(); tau = bank.Tau2; }
        else { theta = bank.Theta1; tau = bank.Tau1; }
        if (theta.Length < 13) throw new FormatException("Invalid pair weights.");
        double PairFeature(int p, int a, int b, bool debiased) =>
            pv[0].M[p] * theta[0] + pv[0].C[p] * theta[1]
            + (debiased ? 0 : pv[1].M[p] * theta[2] + pv[1].C[p] * theta[3] + pv[2].M[p] * theta[4] + pv[2].C[p] * theta[5])
            + pv[3].M[p] * theta[6] + pv[3].C[p] * theta[7]
            + (debiased ? 0 : pv[4].M[p] * theta[8] + pv[4].C[p] * theta[9])
            + (plGain[a] - plGain[b]) * theta[10] + (rVmf[a] - rVmf[b]) * theta[11]
            + (debiased ? 0 : (krZ[a] - krZ[b]) * theta[12]);
        var lMat = new double[m * m];
        for (var p = 0; p < pairs.Count; p++)
        {
            var (a, b) = pairs[p];
            var logit = PairFeature(p, a, b, false);
            lMat[a * m + b] = logit; lMat[b * m + a] = -logit;
        }
        foreach (var pm in bank.SiblingPairs)
        {
            int a = pm.A, b = pm.B;
            if (pm.Rel >= 0.70)
            {
                var debiased = a < b ? PairFeature(a * m - a * (a + 1) / 2 + (b - a - 1), a, b, true) : -PairFeature(b * m - b * (b + 1) / 2 + (a - b - 1), b, a, true);
                var lo = 0.25 * debiased + 1.20 * b4[a * m + b];
                lMat[a * m + b] = lo; lMat[b * m + a] = -lo;
            }
            else { lMat[a * m + b] += b4[a * m + b]; lMat[b * m + a] -= b4[a * m + b]; }
        }
        var scaled = new double[m]; var negative = new double[m];
        for (var a = 0; a < m; a++)
        {
            for (var b = 0; b < m; b++) negative[b] = -lMat[a * m + b];
            scaled[a] = tau * -LogSumExp(negative);
        }
        var lseCond = LogSumExp(scaled);
        var logQ = scaled.Select(v => v - lseCond).ToArray();
        var topIndex = 0;
        for (var c = 1; c < m; c++) if (scaled[c] > scaled[topIndex]) topIndex = c;

        var logPriorOdds = Math.Log((1.0 - piUnknown) / piUnknown);
        var nTop = bank.Vmfs[3].EffN[topIndex];
        var sizeScale = nTop / (nTop + 4.5);
        var lbfCoh = Math.Max(0.76 * (LogSumExp(cohTot) - Math.Log(m)), -3.60);
        var (tauRing, wKrr, krrFloor, centThreshold) = k >= 3 ? (1.06 * sizeScale, 2.20, 0.12, 1.48 * sizeScale)
            : k == 2 ? (0.75 * sizeScale, 1.75, 0.11, 1.01 * sizeScale) : (0.44 * sizeScale, 1.30, 0.10, 0.54 * sizeScale);
        var lbfRing = 0.85 * (ringTot[topIndex] - tauRing) + wKrr * (krS[topIndex] - krrFloor);
        var centLse = LogSumExp(centAll) - Math.Log(m);
        var lbfCent = 0.45 * (0.45 * centLse + 0.55 * centSelf[topIndex] - centThreshold);
        var lbfKnown = 0.44 * lbfCoh + 0.44 * lbfRing + 0.12 * lbfCent + logPriorOdds;
        var logPU = -LogAddExp0(lbfKnown);
        var logPKnown = -LogAddExp0(-lbfKnown);
        var joint = logQ.Select(v => logPKnown + v).Append(logPU).ToArray();
        var lseJoint = LogSumExp(joint);
        var probabilities = joint.Select(v => Math.Exp(v - lseJoint)).ToArray();
        var probabilitySum = probabilities.Sum();
        for (var i = 0; i < probabilities.Length; i++) probabilities[i] /= probabilitySum;
        var conditional = logQ.Select(Math.Exp).ToArray();
        var conditionalSum = conditional.Sum();
        for (var c = 0; c < m; c++) conditional[c] /= conditionalSum;
        var known = probabilities[..m];
        var pU = probabilities[m];
        return new(known, pU, conditional, scaled, EvaluateSelectiveDecision(known, pU, bank.PresentSources, thresholds));
    }
}
