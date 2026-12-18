namespace TrueModel;

public static partial class V6Portable
{
    private sealed record ModelFreeFeatures(double[] Fh, double[] Fpl, double[] Fdyn, (int[] Index, double[] Value) Events);

    private static ModelFreeFeatures ExtractModelFree(int[] values)
    {
        var length = values.Length;
        var z0 = values.Select(v => v - 1).ToArray();
        var count = new double[Dimension];
        foreach (var z in z0) count[z] += 1;
        var entropy = 0.0;
        for (var z = 0; z < Dimension; z++) if (count[z] > 0) { var p = count[z] / length; entropy -= p * Math.Log(p); }
        entropy /= Math.Log(Dimension);

        var b16 = new int[length];
        var h16 = new double[16]; var hMod10 = new double[10]; var hTens = new double[10]; var hHund = new double[4];
        for (var i = 0; i < length; i++)
        {
            var v = values[i];
            b16[i] = Math.Min(z0[i] * 16 / Dimension, 15);
            h16[b16[i]] += 1; hMod10[v % 10] += 1; hTens[v / 10 % 10] += 1; hHund[v / 100] += 1;
        }
        for (var i = 0; i < 16; i++) h16[i] = Math.Sqrt((h16[i] + 0.10) / (length + 1.6));
        for (var i = 0; i < 10; i++) { hMod10[i] = Math.Sqrt((hMod10[i] + 0.10) / (length + 1.0)); hTens[i] = Math.Sqrt((hTens[i] + 0.10) / (length + 1.0)); }
        for (var i = 0; i < 4; i++) hHund[i] = Math.Sqrt((hHund[i] + 0.10) / (length + 0.4));

        int[] edges = [0, length / 4, 2 * length / 4, 3 * length / 4, length];
        var segH16 = new double[4][]; var segMeans = new double[4]; var segStds = new double[4];
        for (var s = 0; s < 4; s++)
        {
            var sub = z0[edges[s]..edges[s + 1]];
            if (sub.Length > 0)
            {
                var sc = new double[16];
                foreach (var z in sub) sc[Math.Min(z * 16 / Dimension, 15)] += 1;
                segH16[s] = sc.Select(c => Math.Sqrt((c + 0.10) / (sub.Length + 1.6))).ToArray();
                var asDouble = sub.Select(z => (double)z).ToArray();
                segMeans[s] = Mean(asDouble) / Dimension; segStds[s] = Std(asDouble) / Dimension;
            }
            else { segH16[s] = Filled(16, 0.25); segMeans[s] = 0.5; segStds[s] = 0.28; }
        }

        var nDiff = Math.Max(length - 1, 0);
        var diffs = new double[nDiff]; var adiffs = new double[nDiff]; var scaled = new double[nDiff];
        int negative = 0, zero = 0, positive = 0;
        for (var i = 0; i < nDiff; i++)
        {
            double df = values[i + 1] - values[i];
            diffs[i] = df; adiffs[i] = Math.Abs(df); scaled[i] = adiffs[i] / Dimension;
            if (df < 0) negative++; else if (df == 0) zero++; else positive++;
        }
        var nStep = Math.Max(nDiff, 1);
        double[] stepSigns = [negative / (double)nStep, zero / (double)nStep, positive / (double)nStep];
        var dQuant = nDiff > 0 ? QuantileLinear(scaled, [0.1, 0.25, 0.5, 0.75, 0.9, 0.98]) : new double[6];
        var smallSteps = new[] { 1, 2, 3, 5, 10, 20, 50 }.Select(k => nDiff == 0 ? 0.0 : adiffs.Count(a => a <= k) / (double)nDiff).ToArray();

        var markov8 = new double[64];
        for (var i = 0; i < length - 1; i++) markov8[Math.Min(z0[i] * 8 / Dimension, 7) * 8 + Math.Min(z0[i + 1] * 8 / Dimension, 7)] += 1;
        for (var i = 0; i < 64; i++) markov8[i] = Math.Sqrt((markov8[i] + 0.10) / (nStep + 6.4));
        var mod10Tr = new double[100];
        for (var i = 0; i < length - 1; i++) mod10Tr[values[i] % 10 * 10 + values[i + 1] % 10] += 1;
        for (var i = 0; i < 100; i++) mod10Tr[i] = Math.Sqrt((mod10Tr[i] + 0.05) / (nStep + 5.0));

        var asValues = values.Select(v => (double)v).ToArray();
        var mean = Mean(asValues);
        var zc = new double[length]; var zcScaled = new double[length]; var zcDenom = 1e-9;
        for (var i = 0; i < length; i++) { zc[i] = values[i] - mean; zcScaled[i] = zc[i] / Dimension; zcDenom += zc[i] * zc[i]; }
        var acf = new double[8];
        for (var lag = 1; lag <= 8; lag++)
            if (length > lag)
            {
                var s = 0.0;
                for (var i = 0; i < length - lag; i++) s += zc[i] * zc[i + lag];
                acf[lag - 1] = s / zcDenom;
            }

        var seen = new Dictionary<int, int>();
        var repLags = new List<int>();
        var firstDup = 1.0; var foundDup = false;
        for (var i = 0; i < length; i++)
        {
            if (seen.TryGetValue(values[i], out var previous))
            {
                if (!foundDup) { firstDup = i / (double)length; foundDup = true; }
                repLags.Add(i - previous);
            }
            seen[values[i]] = i;
        }
        var unique = seen.Count;
        var expectedUnique = Dimension * (1.0 - Math.Pow((Dimension - 1.0) / Dimension, length));
        var couponExcess = (unique - expectedUnique) / Math.Max(Math.Sqrt(length), 1.0);
        var lagHist = new double[LagBinsEdge.Length + 1];
        if (repLags.Count > 0)
        {
            foreach (var lag in repLags)
            {
                var bin = 0;
                foreach (var edge in LagBinsEdge) { if (lag >= edge) bin++; else break; }
                lagHist[bin] += 1;
            }
            for (var b = 0; b < lagHist.Length; b++) lagHist[b] /= repLags.Count;
        }
        var uGrid = Enumerable.Range(1, 19).Select(i => 0.05 * i).ToArray();
        var empQ = QuantileLinear(values.Select(v => (v - 0.5) / Dimension).ToArray(), uGrid);
        var empCdf = empQ.Select((q, i) => q - uGrid[i]).ToArray();
        var spectrum = Periodogram16(zcScaled);
        var turnRate = 0.5;
        if (diffs.Length >= 2)
        {
            var turns = 0;
            for (var i = 0; i < diffs.Length - 1; i++) if (diffs[i] * diffs[i + 1] < 0) turns++;
            turnRate = turns / (double)(diffs.Length - 1);
        }
        var fh = Concat(h16, hMod10, hTens, hHund, segH16[0], segH16[1], segMeans, segStds, stepSigns, dQuant, smallSteps, markov8, acf,
            [Math.Log(length / 200.0), length / 400.0, unique / (double)length, couponExcess, entropy, firstDup, repLags.Count / (double)length, turnRate],
            lagHist, empCdf, spectrum);

        var order = DistinctOrder(values);
        var m = order.Length;
        var fpl = new double[Dimension + 28];
        var pos = new double[m]; var orderF = new double[m];
        for (var i = 0; i < m; i++)
        {
            pos[i] = i; orderF[i] = order[i];
            fpl[order[i]] = 1.0 - i / (double)Math.Max(m, 1) - 0.5 * m / Dimension;
        }
        double diffAbs = 0; int plusOne = 0, minusOne = 0, within5 = 0;
        for (var i = 0; i < m - 1; i++)
        {
            var df = order[i + 1] - order[i];
            diffAbs += Math.Abs(df);
            if (df == 1) plusOne++;
            if (df == -1) minusOne++;
            if (Math.Abs(df) <= 5) within5++;
        }
        double[] tail =
        [
            m / (double)Dimension, (Dimension - m) / (double)Dimension, Math.Log((m + 1.0) / 200.0),
            Mean(orderF) / Dimension - 0.5, Std(orderF) / Dimension, orderF[0] / Dimension - 0.5, orderF[m - 1] / Dimension - 0.5,
            Mean(orderF.AsSpan(0, Math.Min(10, m))) / Dimension - 0.5, Mean(orderF.AsSpan(0, Math.Min(30, m))) / Dimension - 0.5,
            Mean(orderF.AsSpan(Math.Max(0, m - 30))) / Dimension - 0.5,
            m >= 3 ? Corrcoef(pos, orderF) : 0.0,
            m >= 2 ? diffAbs / (m - 1) / Dimension : 0.0,
            m >= 2 ? plusOne / (double)(m - 1) : 0.0, m >= 2 ? minusOne / (double)(m - 1) : 0.0, m >= 2 ? within5 / (double)(m - 1) : 0.0,
            HCum[m - 1] / 6.5,
        ];
        tail.CopyTo(fpl, Dimension);
        for (var q = 0; q < 12; q++)
        {
            var lo = (int)Math.Floor(q * m / 12.0);
            var hi = q < 11 ? (int)Math.Floor((q + 1) * m / 12.0) : m;
            fpl[Dimension + 16 + q] = hi > lo ? Mean(orderF.AsSpan(lo, hi - lo)) / Dimension - 0.5 : 0.0;
        }

        var tr32 = new double[1024];
        for (var i = 0; i < length - 1; i++) tr32[Math.Min(z0[i] * 32 / Dimension, 31) * 32 + Math.Min(z0[i + 1] * 32 / Dimension, 31)] += 1;
        var tr32Sub = Enumerable.Range(0, 256).Select(i => Math.Sqrt((tr32[i * 4] + 0.02) / (nStep + 1024 * 0.02))).ToArray();
        var tr16 = new double[256];
        for (var i = 0; i < length - 2; i++) tr16[b16[i] * 16 + b16[i + 2]] += 1;
        var denominator = Math.Max(length - 2, 1) + 256 * 0.05;
        var tr16Sub = Enumerable.Range(0, 128).Select(i => Math.Sqrt((tr16[i * 2] + 0.05) / denominator)).ToArray();
        var countSub = Enumerable.Range(0, 23).Select(i => Math.Sqrt((count[i * 16] + 0.1) / (length + 35.5))).ToArray();
        var fdyn = Concat(tr32Sub, tr16Sub, mod10Tr, segH16[2], segH16[3], countSub);
        return new(fh, fpl, fdyn, ExtractSparseSeqEvents(values));
    }

    private static double[] ExtractFreqAndReplag(int[] values)
    {
        var length = values.Length;
        var all = new double[Dimension];
        foreach (var v in values) all[v - 1] += 1;
        var half = length / 2;
        var c1 = new double[Dimension]; var c2 = new double[Dimension];
        for (var i = 0; i < half; i++) c1[values[i] - 1] += 1;
        for (var i = half; i < length; i++) c2[values[i] - 1] += 1;
        var d1 = Math.Max(half, 1) + 0.05 * Dimension; var d2 = Math.Max(length - half, 1) + 0.05 * Dimension;
        var h1 = new double[Dimension]; var h2 = new double[Dimension]; var diffSq = 0.0;
        for (var z = 0; z < Dimension; z++)
        {
            h1[z] = Math.Sqrt((c1[z] + 0.05) / d1); h2[z] = Math.Sqrt((c2[z] + 0.05) / d2);
            var df = h1[z] - h2[z]; diffSq += df * df;
        }
        var multiplicity = new double[7];
        foreach (var k in all) multiplicity[k >= 6 ? 6 : (int)k] += 1;
        for (var k = 0; k < 7; k++) multiplicity[k] /= Dimension;
        var last = new Dictionary<int, int>();
        var lags = new List<double>();
        var immediate = 0;
        for (var i = 0; i < length; i++)
        {
            if (last.TryGetValue(values[i], out var previous))
            {
                var lag = i - previous;
                lags.Add(lag);
                if (lag <= 3) immediate++;
            }
            last[values[i]] = i;
        }
        var meanLag = 1.0;
        double[] qLag = [1, 1, 1, 1, 1];
        if (lags.Count > 0)
        {
            var scaled = lags.Select(l => l / length).ToArray();
            meanLag = Mean(scaled);
            qLag = QuantileLinear(scaled, [0.1, 0.25, 0.5, 0.75, 0.9]);
        }
        return Concat(all.Select(c => Math.Sqrt((c + 0.10) / (length + 0.10 * Dimension))).ToArray(), multiplicity,
            [Math.Sqrt(diffSq), Dot(h1, h2) / (Norm(h1) * Norm(h2) + 1e-12), lags.Count / (double)Math.Max(length, 1), immediate / (double)Math.Max(length, 1), meanLag], qLag);
    }

    private static double[] ExtractGeometryFast(int[] values)
    {
        var n = values.Length;
        var u = new double[n]; var x = new double[n]; var count = new double[Dimension];
        for (var i = 0; i < n; i++) { u[i] = (values[i] - 0.5) / 355.0; x[i] = 2.0 * u[i] - 1.0; count[values[i] - 1] += 1; }
        var avgRank = new double[Dimension];
        var cumulative = 0.0;
        for (var z = 0; z < Dimension; z++) { cumulative += count[z]; avgRank[z] = cumulative - count[z] + 0.5 * (count[z] + 1.0); }
        var r = new double[n]; var rx = new double[n];
        for (var i = 0; i < n; i++) { r[i] = (avgRank[values[i] - 1] - 0.5) / n; rx[i] = 2.0 * r[i] - 1.0; }

        var features = new List<double>(1000);
        var leg = LegPolyMatrix(x, 16);
        for (var d = 0; d < 16; d++) { var s = 0.0; for (var i = 0; i < n; i++) s += leg[i * 16 + d]; features.Add(s / n); }
        foreach (var k in new[] { 1, 2, 3, 4, 6, 8, 12, 16, 24, 32 })
        {
            double sc = 0, ss = 0; var f = 2.0 * Math.PI * k;
            for (var i = 0; i < n; i++) { var angle = f * u[i]; sc += Math.Cos(angle); ss += Math.Sin(angle); }
            features.Add(sc / n); features.Add(ss / n);
        }
        var qs = Enumerable.Range(1, 19).Select(i => 0.05 * i).ToArray();
        var uq = QuantileLinear(u, qs);
        for (var i = 0; i < 19; i++) features.Add(uq[i] - qs[i]);
        features.AddRange([Mean(u), Std(u), uq[14] - uq[4], uq[17] - uq[1], u.Count(v => v < 0.05) / (double)n, u.Count(v => v > 0.95) / (double)n,
            u.Count(v => v > 0.45 && v < 0.55) / (double)n, Math.Log(n / 200.0)]);

        var asValues = values.Select(v => (double)v).ToArray();
        var meanA = Mean(asValues); var stdA = Std(asValues) + 1e-9; var meanR = Mean(r); var stdR = Std(r) + 1e-9;
        var zv = asValues.Select(v => (v - meanA) / stdA).ToArray();
        var rz = r.Select(v => (v - meanR) / stdR).ToArray();
        foreach (var lag in new[] { 1, 2, 3, 4, 5, 6, 8, 10, 12, 16, 24, 32 })
        {
            if (n <= lag) { features.AddRange(new double[13]); continue; }
            var m = n - lag;
            double zz = 0, rzz = 0, lr = 0, l2r = 0, lr2 = 0, l2r2 = 0, ad = 0, d2 = 0, d3 = 0, sign = 0, rr = 0; int lt02 = 0, lt10 = 0;
            for (var i = 0; i < m; i++)
            {
                var j = i + lag; var lv = x[i]; var rv = x[j]; var dv = u[j] - u[i]; var adv = Math.Abs(dv);
                zz += zv[i] * zv[j]; rzz += rz[i] * rz[j];
                lr += lv * rv; l2r += lv * lv * rv; lr2 += lv * rv * rv; l2r2 += lv * lv * rv * rv;
                ad += adv; d2 += dv * dv; d3 += dv * dv * dv; sign += Math.Sign(dv);
                if (adv < 0.02) lt02++;
                if (adv < 0.10) lt10++;
                rr += rx[i] * rx[j];
            }
            features.AddRange([zz / m, rzz / m, lr / m, l2r / m, lr2 / m, l2r2 / m, ad / m, d2 / m, d3 / m, sign / m, lt02 / (double)m, lt10 / (double)m, rr / m]);
        }
        foreach (var a in new[] { x, rx })
        {
            foreach (var lag in new[] { 1, 2 })
            {
                if (n <= lag) { features.AddRange(new double[9]); continue; }
                var m = n - lag;
                double lr = 0, l2r = 0, lr2 = 0, l2r2 = 0, ad = 0, d2 = 0, d3 = 0, sign = 0; var lt10 = 0;
                for (var i = 0; i < m; i++)
                {
                    var lv = a[i]; var rv = a[i + lag]; var dv = rv - lv; var adv = Math.Abs(dv);
                    lr += lv * rv; l2r += lv * lv * rv; lr2 += lv * rv * rv; l2r2 += lv * lv * rv * rv;
                    ad += adv; d2 += dv * dv; d3 += dv * dv * dv; sign += Math.Sign(dv);
                    if (adv < 0.1) lt10++;
                }
                features.AddRange([lr / m, l2r / m, lr2 / m, l2r2 / m, ad / m, d2 / m, d3 / m, sign / m, lt10 / (double)m]);
            }
            foreach (var block in SplitChunks(a, 4))
            {
                if (block.Length < 2) { features.AddRange([0, 0, 0, 0]); continue; }
                var ad = 0.0; var up = 0;
                for (var i = 0; i < block.Length - 1; i++) { var df = block[i + 1] - block[i]; ad += Math.Abs(df); if (df > 0) up++; }
                features.AddRange([Mean(block), Std(block), ad / (block.Length - 1), up / (double)(block.Length - 1)]);
            }
            var bins = a.Select(v => Math.Min(3, Math.Max(0, (int)Math.Floor((v + 1.0) * 2.0)))).ToArray();
            var binCount = new double[16];
            for (var i = 0; i < n - 1; i++) binCount[bins[i] * 4 + bins[i + 1]] += 1;
            var den = Math.Max(n - 1, 1);
            foreach (var c in binCount) features.Add(c / den);
        }
        if (n >= 4)
        {
            var n3 = n - 2; var c3 = new int[27]; var tie3 = 0;
            for (var t = 0; t < n3; t++)
            {
                int a0 = values[t], a1 = values[t + 1], a2 = values[t + 2];
                if (a0 == a1 || a1 == a2 || a0 == a2) tie3++;
                int[] triple = [a0, a1, a2];
                var idx = StableArgSort(3, i => triple[i]);
                c3[idx[0] * 9 + idx[1] * 3 + idx[2]]++;
            }
            foreach (var p in Perms3) features.Add(c3[p[0] * 9 + p[1] * 3 + p[2]] / (double)n3);
            features.Add(tie3 / (double)n3);
            var n4 = n - 3; var c4 = new int[256]; var tie4 = 0;
            for (var t = 0; t < n4; t++)
            {
                int b0 = values[t], b1 = values[t + 1], b2 = values[t + 2], b3 = values[t + 3];
                if (b0 == b1 || b0 == b2 || b0 == b3 || b1 == b2 || b1 == b3 || b2 == b3) tie4++;
                int[] quad = [b0, b1, b2, b3];
                var idx = StableArgSort(4, i => quad[i]);
                c4[idx[0] * 64 + idx[1] * 16 + idx[2] * 4 + idx[3]]++;
            }
            foreach (var p in Perms4) features.Add(c4[p[0] * 64 + p[1] * 16 + p[2] * 4 + p[3]] / (double)n4);
            features.Add(tie4 / (double)n4);
        }
        else features.AddRange(new double[32]);
        foreach (var digits in new[] { values.Select(v => v % 10).ToArray(), values.Select(v => v / 10 % 10).ToArray() })
            foreach (var lag in new[] { 1, 2, 4, 8 })
            {
                if (n <= lag) { features.AddRange(Filled(10, 0.1)); continue; }
                var m = n - lag; var bc = new double[10];
                for (var i = 0; i < m; i++) bc[((digits[i + lag] - digits[i]) % 10 + 10) % 10] += 1;
                foreach (var c in bc) features.Add(c / m);
            }
        if (n >= 3)
        {
            var m = n - 2;
            double product = 0, absDiff = 0, sum = 0, sub = 0; var signChange = 0;
            for (var i = 0; i < m; i++)
            {
                var dz0 = zv[i + 1] - zv[i]; var dz1 = zv[i + 2] - zv[i + 1];
                product += dz0 * dz1; absDiff += Math.Abs(dz0) - Math.Abs(dz1);
                if (Math.Sign(dz0) != Math.Sign(dz1)) signChange++;
                sum += Math.Abs(dz1 + dz0); sub += Math.Abs(dz1 - dz0);
            }
            features.AddRange([product / m, absDiff / m, signChange / (double)m, sum / m, sub / m]);
        }
        else features.AddRange(new double[5]);
        return features.ToArray();
    }

    private static double[] RootHist(ReadOnlySpan<int> values, int size)
    {
        var c = Filled(size, 0.5);
        foreach (var v in values) c[v] += 1;
        var total = values.Length + 0.5 * size;
        for (var i = 0; i < size; i++) c[i] = Math.Sqrt(c[i] / total);
        return c;
    }

    private static double[] ExtractMarkov1497(int[] values)
    {
        var length = values.Length;
        var z0 = values.Select(v => v - 1).ToArray();
        var bins = z0.Select(z => z * 16 / 355).ToArray();
        var digits = values.Select(v => v % 10).ToArray();
        var pieces = new List<double[]> { RootHist(z0, 355) };
        foreach (var chunk in SplitChunks(bins, 4)) pieces.Add(RootHist(chunk, 16));
        pieces.Add(RootHist(digits, 10));
        foreach (var lag in new[] { 1, 2, 4 })
        {
            if (length > lag)
            {
                var m = length - lag; var b2 = new int[m]; var d2 = new int[m];
                for (var i = 0; i < m; i++) { b2[i] = 16 * bins[i] + bins[i + lag]; d2[i] = 10 * digits[i] + digits[i + lag]; }
                pieces.Add(RootHist(b2, 256)); pieces.Add(RootHist(d2, 100));
            }
            else { pieces.Add(Filled(256, 1.0 / 16.0)); pieces.Add(Filled(100, 0.1)); }
        }
        return Concat(pieces.ToArray());
    }

    private static double[] ExtractChunk1065(int[] values)
    {
        var chunks = SplitChunks(values.Select(v => v - 1).ToArray(), 3);
        var a = RootHist(chunks[0], 355); var b = RootHist(chunks[1], 355); var c = RootHist(chunks[2], 355);
        var output = new double[1065];
        double s3 = 1.0 / Math.Sqrt(3.0), s2 = 1.0 / Math.Sqrt(2.0), s6 = 1.0 / Math.Sqrt(6.0);
        for (var i = 0; i < 355; i++)
        {
            output[i] = (a[i] + b[i] + c[i]) * s3;
            output[355 + i] = (a[i] - c[i]) * s2;
            output[710 + i] = (a[i] - 2.0 * b[i] + c[i]) * s6;
        }
        return output;
    }
}
