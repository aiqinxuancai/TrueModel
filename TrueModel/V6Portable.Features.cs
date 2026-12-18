namespace TrueModel;

public static partial class V6Portable
{
    private static double[] PrecomputeCdfMarg99(int[] values)
    {
        var length = values.Length;
        var output = new double[99];
        var pos = 0;
        double[] taus = [16.0, 64.0, 1e9];
        foreach (var tau in taus)
        {
            var w = new double[length];
            var sum = 0.0;
            for (var i = 0; i < length; i++) { w[i] = Math.Exp(-i / tau); sum += w[i]; }
            for (var i = 0; i < length; i++) w[i] /= sum;
            for (var c = 0; c < 29; c++)
            {
                var acc = 0.0;
                for (var i = 0; i < length; i++) acc += w[i] * MargBasis[(values[i] - 1) * 29 + c];
                output[pos++] = acc;
            }
        }
        var jumps = length - 1;
        foreach (var tau in taus)
        {
            var w = new double[Math.Max(jumps, 0)];
            var sum = 0.0;
            for (var i = 0; i < jumps; i++) { w[i] = Math.Exp(-i / tau); sum += w[i]; }
            for (var i = 0; i < jumps; i++) w[i] /= sum;
            for (var power = 1; power <= 4; power++)
            {
                var acc = 0.0;
                for (var i = 0; i < jumps; i++) acc += w[i] * Math.Pow(Math.Abs(values[i + 1] - values[i]) / 355.0, power);
                output[pos++] = acc;
            }
        }
        return output;
    }

    private static double[] FastExtractCdf225(int[] order, double[] marg99, double[] hazard)
    {
        var n = order.Length;
        var output = new double[225];
        var hazardSum = 0.0;
        var wbSum = new double[32];
        var wb2Sum = new double[32];
        for (var z = 0; z < Dimension; z++)
        {
            var hz = hazard[z];
            hazardSum += hz;
            for (var c = 0; c < 32; c++)
            {
                var b = ResBasis[z * 32 + c];
                wbSum[c] += hz * b;
                wb2Sum[c] += hz * b * b;
            }
        }
        var total = new double[n];
        var chosen = 0.0;
        for (var t = 0; t < n; t++) { total[t] = Math.Max(hazardSum - chosen, 1e-9); chosen += hazard[order[t]]; }

        var residual = new double[n * 32];
        var variance = new double[n * 32];
        var already = new double[32];
        var already2 = new double[32];
        for (var t = 0; t < n; t++)
        {
            var z = order[t]; var hz = hazard[z]; var tot = total[t];
            for (var c = 0; c < 32; c++)
            {
                var b = ResBasis[z * 32 + c];
                var ex = (wbSum[c] - already[c]) / tot;
                residual[t * 32 + c] = b - ex;
                variance[t * 32 + c] = Math.Max((wb2Sum[c] - already2[c]) / tot - ex * ex, 0.0);
                already[c] += hz * b;
                already2[c] += hz * b * b;
            }
        }
        var outOffset = 0;
        foreach (var tau in ResScales)
        {
            var w = new double[n];
            var w2 = new double[n];
            for (var t = 0; t < n; t++) { w[t] = Math.Exp(-t / tau); w2[t] = w[t] * w[t]; }
            for (var c = 0; c < 32; c++)
            {
                double num = 0, vsum = 0;
                for (var t = 0; t < n; t++) { num += w[t] * residual[t * 32 + c]; vsum += w2[t] * variance[t * 32 + c]; }
                output[outOffset++] = num / Math.Sqrt(vsum + 0.1);
            }
        }
        for (var i = 0; i < 99; i++) output[outOffset++] = marg99[i];

        var rankPos = new int[Dimension];
        System.Array.Fill(rankPos, n);
        for (var t = 0; t < n; t++) rankPos[order[t]] = t;
        var prob = new double[n * Dimension];
        for (var t = 0; t < n; t++)
        {
            var tot = total[t]; var po = t * Dimension; var sum = 0.0;
            for (var z = 0; z < Dimension; z++)
                if (t <= rankPos[z]) { var pv = hazard[z] / tot; prob[po + z] = pv; sum += pv; }
            for (var z = 0; z < Dimension; z++) prob[po + z] /= sum;
        }
        var hazardPerm = StableArgSort(Dimension, i => hazard[i]);
        var invHazardPerm = new int[Dimension];
        for (var i = 0; i < Dimension; i++) invHazardPerm[hazardPerm[i]] = i;

        var upper = new double[n * 5];
        var selected = new double[n * 5];
        for (var pi = 0; pi < 3; pi++)
        {
            var perm = CdfPerms[pi]; var inv = InvCdfPerms[pi];
            for (var t = 0; t < n; t++)
            {
                var po = t * Dimension; var target = inv[order[t]]; var cs = 0.0;
                for (var j = 0; j <= target; j++) cs += prob[po + perm[j]];
                upper[t * 5 + pi] = cs;
                selected[t * 5 + pi] = prob[po + perm[target]];
            }
        }
        for (var t = 0; t < n; t++)
        {
            var previous = t == 0 ? 177 : order[t - 1];
            var jo = previous * Dimension;
            var target = InvJumpOrder[jo + order[t]];
            var po = t * Dimension; var cs = 0.0;
            for (var j = 0; j <= target; j++) cs += prob[po + JumpOrder[jo + j]];
            upper[t * 5 + 3] = cs;
            selected[t * 5 + 3] = prob[po + JumpOrder[jo + target]];
        }
        for (var t = 0; t < n; t++)
        {
            var po = t * Dimension; var target = invHazardPerm[order[t]]; var cs = 0.0;
            for (var j = 0; j <= target; j++) cs += prob[po + hazardPerm[j]];
            upper[t * 5 + 4] = cs;
            selected[t * 5 + 4] = prob[po + hazardPerm[target]];
        }
        var m5 = n * 5;
        var hi = new double[m5];
        var lo = new double[m5];
        for (var i = 0; i < m5; i++) { hi[i] = 2.0 * upper[i] - 1.0; lo[i] = 2.0 * (upper[i] - selected[i]) - 1.0; }
        var pHi = new List<double[]> { Filled(m5, 1.0), hi };
        var pLo = new List<double[]> { Filled(m5, 1.0), lo };
        for (var k = 1; k < 7; k++)
        {
            var nextHi = new double[m5]; var nextLo = new double[m5];
            var c1 = 2.0 * k + 1.0; var invKp1 = 1.0 / (k + 1.0);
            for (var i = 0; i < m5; i++)
            {
                nextHi[i] = (c1 * hi[i] * pHi[k][i] - k * pHi[k - 1][i]) * invKp1;
                nextLo[i] = (c1 * lo[i] * pLo[k][i] - k * pLo[k - 1][i]) * invKp1;
            }
            pHi.Add(nextHi); pLo.Add(nextLo);
        }
        var w16 = new double[n];
        var w16SqSum = 0.0;
        for (var t = 0; t < n; t++) { w16[t] = Math.Exp(-t / 16.0); w16SqSum += w16[t] * w16[t]; }
        var pit = new double[30];
        for (var degree = 1; degree <= 6; degree++)
        {
            var denominator = 2.0 * (2.0 * degree + 1.0);
            var normalizer = Math.Sqrt(w16SqSum / (2.0 * degree + 1.0) + 0.1);
            for (var pi = 0; pi < 5; pi++)
            {
                var acc = 0.0;
                for (var t = 0; t < n; t++)
                {
                    var idx = t * 5 + pi;
                    var invS = 1.0 / Math.Max(selected[idx], 1e-12);
                    acc += w16[t] * (((pHi[degree + 1][idx] - pHi[degree - 1][idx]) - (pLo[degree + 1][idx] - pLo[degree - 1][idx])) / denominator * invS);
                }
                pit[pi * 6 + degree - 1] = acc / normalizer;
            }
        }
        pit.CopyTo(output, outOffset);
        return output;
    }

    private static double[] Filled(int length, double value) { var a = new double[length]; System.Array.Fill(a, value); return a; }

    // Plackett-Luce choice residuals for the first-occurrence order.
    private static void PlResidual(int[] order, double[] hazard, double[] taus, double ridge, double[] output, int offset)
    {
        var n = order.Length;
        var hazardSum = 0.0;
        for (var z = 0; z < Dimension; z++) hazardSum += hazard[z];
        var total = new double[n];
        var cumulative = 0.0;
        for (var t = 0; t < n; t++) { total[t] = Math.Max(hazardSum - cumulative, 1e-12); cumulative += hazard[order[t]]; }
        var steps = new int[Dimension];
        System.Array.Fill(steps, n);
        for (var t = 0; t < n; t++) steps[order[t]] = t + 1;
        foreach (var tau in taus)
        {
            var w = new double[n];
            var a = new double[n + 1]; var b = new double[n + 1]; var c = new double[n + 1];
            for (var t = 0; t < n; t++)
            {
                var wt = Math.Exp(-t / tau); var w2 = wt * wt; var tot = total[t];
                w[t] = wt;
                a[t + 1] = a[t] + wt / tot;
                b[t + 1] = b[t] + w2 / tot;
                c[t + 1] = c[t] + w2 / (tot * tot);
            }
            var num = new double[Dimension];
            for (var z = 0; z < Dimension; z++) num[z] = -hazard[z] * a[steps[z]];
            for (var t = 0; t < n; t++) num[order[t]] += w[t];
            for (var z = 0; z < Dimension; z++)
            {
                var hz = hazard[z]; var ms = steps[z];
                output[offset++] = num[z] / Math.Sqrt(Math.Max(hz * b[ms] - hz * hz * c[ms], 0.0) + ridge);
            }
        }
    }

    private static double[] FastFullResidual(int[] order, double[] hazard)
    {
        var output = new double[Dimension * 3];
        PlResidual(order, hazard, ResScales, 0.1, output, 0);
        return output;
    }

    private static double[] ExtractSiblingOpen(int[] values, double[] hazard)
    {
        var length = Math.Min(values.Length, 360);
        var sub = values[..length];
        var output = new double[2105];
        var pos = 0;
        foreach (var tau in new[] { 3.0, 10.0, 35.0 })
        {
            var w = new double[length];
            var sum = 0.0;
            for (var t = 0; t < length; t++) { w[t] = Math.Exp(-t / tau); sum += w[t]; }
            var token = new double[Dimension]; var b64 = new double[64]; var dec = new double[36]; var m10 = new double[10];
            for (var t = 0; t < length; t++)
            {
                var wn = w[t] / sum; var v = sub[t]; var z = v - 1;
                token[z] += wn; b64[z * 64 / Dimension] += wn; dec[v / 10] += wn; m10[v % 10] += wn;
            }
            foreach (var x in token) output[pos++] = Math.Sqrt(x + 1e-4);
            foreach (var x in b64) output[pos++] = Math.Sqrt(x + 1e-3);
            foreach (var x in dec) output[pos++] = Math.Sqrt(x + 1e-3);
            foreach (var x in m10) output[pos++] = Math.Sqrt(x + 2e-3);
        }
        PlResidual(DistinctOrder(sub), hazard, [4.5, 10.0], 0.08, output, pos);
        return output;
    }

    private static (double[] Cdf, double[] Lex, int[][] Orders) ExtractWindowedCdfLexOrders(int[] values, int[] orderFull, double[] marg99Full, double[] hazard)
    {
        (double[], double[], int[][]) Full() => (FastExtractCdf225(orderFull, marg99Full, hazard), FastFullResidual(orderFull, hazard), [orderFull]);
        if (values.Length <= 460) return Full();
        var windows = Math.Max(2, (int)Math.Floor(values.Length / 325.0 + 0.5));
        var cdfs = new List<double[]>(); var lexes = new List<double[]>(); var orders = new List<int[]>();
        foreach (var chunk in SplitChunks(values, windows))
        {
            if (chunk.Length < 50) continue;
            var order = DistinctOrder(chunk);
            cdfs.Add(FastExtractCdf225(order, PrecomputeCdfMarg99(chunk), hazard));
            lexes.Add(FastFullResidual(order, hazard));
            orders.Add(order);
        }
        if (cdfs.Count == 0) return Full();
        var cdf = new double[225]; var lex = new double[1065]; var invK = 1.0 / cdfs.Count;
        for (var k = 0; k < cdfs.Count; k++)
        {
            for (var j = 0; j < 225; j++) cdf[j] += cdfs[k][j] * invK;
            for (var j = 0; j < 1065; j++) lex[j] += lexes[k][j] * invK;
        }
        return (cdf, lex, orders.ToArray());
    }

    private static double[] Periodogram16(double[] values)
    {
        var power = new double[16];
        var sum = 0.0;
        for (var m = 0; m < 16; m++)
        {
            var frequency = 2.0 * Math.PI * (m + 1) / 34.0;
            double re = 0, im = 0;
            for (var t = 0; t < values.Length; t++) { var angle = frequency * t; re += values[t] * Math.Cos(angle); im += values[t] * Math.Sin(angle); }
            power[m] = re * re + im * im; sum += power[m];
        }
        var den = sum + 1e-9;
        for (var m = 0; m < 16; m++) power[m] /= den;
        return power;
    }

    private static (int[] Index, double[] Count) UniqueSortedCounts(int[] raw)
    {
        if (raw.Length == 0) return ([], []);
        var sorted = raw.ToArray();
        System.Array.Sort(sorted);
        var index = new List<int>(); var count = new List<double>();
        var current = sorted[0]; var c = 1;
        for (var i = 1; i < sorted.Length; i++)
        {
            if (sorted[i] == current) c++;
            else { index.Add(current); count.Add(c); current = sorted[i]; c = 1; }
        }
        index.Add(current); count.Add(c);
        return (index.ToArray(), count.ToArray());
    }

    private static double[] HellingerCounts(double[] counts, double alpha = 0.25)
    {
        var output = new double[counts.Length];
        var sum = 0.0;
        for (var i = 0; i < counts.Length; i++) { output[i] = counts[i] + alpha; sum += output[i]; }
        var inv = 1.0 / sum;
        for (var i = 0; i < counts.Length; i++) output[i] = Math.Sqrt(output[i] * inv);
        return output;
    }

    private static double[] IndepRes2(ReadOnlySpan<int> a, ReadOnlySpan<int> b, int na, int nb)
    {
        var n = a.Length;
        var output = new double[na * nb];
        if (n < 1) return output;
        var invN = 1.0 / n;
        var ca = new double[na]; var cb = new double[nb]; var observed = new double[na * nb];
        for (var t = 0; t < n; t++) { ca[a[t]] += 1; cb[b[t]] += 1; observed[a[t] * nb + b[t]] += 1; }
        var invA = 1.0 / (n + 0.5 * na); var invB = 1.0 / (n + 0.5 * nb);
        var pa = ca.Select(c => (c + 0.5) * invA).ToArray();
        var pb = cb.Select(c => (c + 0.5) * invB).ToArray();
        for (var i = 0; i < na; i++)
            for (var j = 0; j < nb; j++)
            {
                var idx = i * nb + j;
                var ex = pa[i] * pb[j];
                output[idx] = (observed[idx] * invN - ex) / Math.Sqrt(ex * invN + 1e-3);
            }
        return output;
    }

    private static double[] ExtractTabooFast(int[] values)
    {
        var length = values.Length;
        var channels = new int[11][];
        for (var d = 0; d < 11; d++) channels[d] = new int[length];
        int[] sizes = [Dimension, 32, 16, 8, 10, 10, 4, 3, 2, 5, 8];
        var counts = sizes.Select(s => new double[s]).ToArray();
        for (var t = 0; t < length; t++)
        {
            var v = values[t]; var z = v - 1;
            int[] keys = [z, z * 32 / Dimension, z * 16 / Dimension, z * 8 / Dimension, Unit[z], Ten[z], Hund[z], DLen[z], v & 1, v % 5, v & 7];
            for (var d = 0; d < 11; d++) { channels[d][t] = keys[d]; counts[d][keys[d]] += 1; }
        }
        var cnt355 = counts[0];
        var cs355 = new double[Dimension + 1];
        for (var z = 0; z < Dimension; z++) cs355[z + 1] = cs355[z] + cnt355[z];
        var denomPairs = Math.Max((double)length * (length - 1), 1.0);
        var e0Disc = counts.Select(c => { var s = 0.0; foreach (var x in c) s += x * (x - 1.0); return s / denomPairs; }).ToArray();
        var vbDisc = e0Disc.Select(e => Math.Max(e * (1.0 - e), 1e-4)).ToArray();
        var e0Prox = new double[5]; var vbProx = new double[5];
        for (var r = 0; r < 5; r++)
        {
            var dot = 0.0;
            for (var z = 0; z < Dimension; z++) dot += cnt355[z] * (cs355[ProxHi[r][z]] - cs355[ProxLo[r][z]]);
            e0Prox[r] = Math.Max((dot - length) / denomPairs, 0.0);
            vbProx[r] = Math.Max(e0Prox[r] * (1.0 - e0Prox[r]), 1e-4);
        }
        var maxK = Math.Min(36, length - 1);
        var disc = new double[11 * 18]; var prox = new double[5 * 18]; var window = new double[35];
        if (maxK >= 1)
        {
            var cntD = new double[11 * maxK]; var cntP = new double[5 * maxK];
            int[] radii = [1, 2, 5, 12, 25];
            for (var k = 1; k <= maxK; k++)
            {
                for (var d = 0; d < 11; d++)
                {
                    var ch = channels[d]; var hits = 0;
                    for (var t = k; t < length; t++) if (ch[t] == ch[t - k]) hits++;
                    cntD[d * maxK + k - 1] = hits;
                }
                for (var t = k; t < length; t++)
                {
                    var ad = Math.Abs(values[t] - values[t - k]);
                    for (var r = 0; r < 5; r++) if (ad <= radii[r]) cntP[r * maxK + k - 1] += 1;
                }
            }
            var k16 = Math.Min(16, maxK);
            for (var lk = 0; lk < k16; lk++)
            {
                var invNk = 1.0 / (length - (lk + 1));
                for (var d = 0; d < 11; d++) disc[d * 18 + lk] = (cntD[d * maxK + lk] * invNk - e0Disc[d]) / Math.Sqrt(vbDisc[d] * invNk + 2e-4);
                for (var r = 0; r < 5; r++) prox[r * 18 + lk] = (cntP[r * maxK + lk] * invNk - e0Prox[r]) / Math.Sqrt(vbProx[r] * invNk + 2e-4);
            }
            void Block(int column, int firstLag, int lastLag)
            {
                var sumN = 0.0;
                for (var k = firstLag; k <= lastLag; k++) sumN += length - k;
                var inv = 1.0 / sumN;
                for (var d = 0; d < 11; d++)
                {
                    var s = 0.0;
                    for (var lk = firstLag - 1; lk < lastLag; lk++) s += cntD[d * maxK + lk];
                    disc[d * 18 + column] = (s * inv - e0Disc[d]) / Math.Sqrt(vbDisc[d] * inv + 2e-4);
                }
                for (var r = 0; r < 5; r++)
                {
                    var s = 0.0;
                    for (var lk = firstLag - 1; lk < lastLag; lk++) s += cntP[r * maxK + lk];
                    prox[r * 18 + column] = (s * inv - e0Prox[r]) / Math.Sqrt(vbProx[r] * inv + 2e-4);
                }
            }
            if (maxK >= 17) Block(16, 17, Math.Min(24, maxK));
            if (maxK >= 25) Block(17, 25, maxK);

            var maxW = Math.Min(20, maxK);
            if (maxW >= 3)
            {
                var minHit = new byte[length * 7];
                System.Array.Fill(minHit, (byte)99);
                var z0 = channels[0]; var un = channels[4]; var te = channels[5]; var b16 = channels[2];
                for (var t = 1; t < length; t++)
                {
                    var limit = Math.Min(maxW, t); var ro = t * 7;
                    for (var k = 1; k <= limit; k++)
                    {
                        var previous = t - k; var ad = Math.Abs(values[t] - values[previous]);
                        if (minHit[ro] > k && z0[t] == z0[previous]) minHit[ro] = (byte)k;
                        if (minHit[ro + 1] > k && ad <= 2) minHit[ro + 1] = (byte)k;
                        if (minHit[ro + 2] > k && ad <= 5) minHit[ro + 2] = (byte)k;
                        if (minHit[ro + 3] > k && ad <= 12) minHit[ro + 3] = (byte)k;
                        if (minHit[ro + 4] > k && un[t] == un[previous]) minHit[ro + 4] = (byte)k;
                        if (minHit[ro + 5] > k && te[t] == te[previous]) minHit[ro + 5] = (byte)k;
                        if (minHit[ro + 6] > k && b16[t] == b16[previous]) minHit[ro + 6] = (byte)k;
                    }
                }
                double[] baseEs = [e0Disc[0], e0Prox[1], e0Prox[2], e0Prox[3], e0Disc[4], e0Disc[5], e0Disc[2]];
                var oneMinusE = baseEs.Select(e => 1.0 - Math.Min(0.999, Math.Max(0.0, e))).ToArray();
                var posW = 0;
                foreach (var w in new[] { 3, 5, 8, 12, 20 })
                {
                    if (length > w)
                    {
                        double nw = length - w;
                        for (var ch = 0; ch < 7; ch++)
                        {
                            var hits = 0;
                            for (var t = w; t < length; t++) if (minHit[t * 7 + ch] <= w) hits++;
                            var ew = 1.0 - Math.Pow(oneMinusE[ch], w);
                            var vw = Math.Max(ew * (1.0 - ew), 1e-4);
                            window[posW + ch] = (hits / nw - ew) / Math.Sqrt(vw / nw + 5e-4);
                        }
                    }
                    posW += 7;
                }
            }
        }
        return Concat(disc, prox, window);
    }

    private static double[] ExtractSeqGrammar(int[] values)
    {
        var length = values.Length;
        var b16 = new int[length]; var un = new int[length]; var te = new int[length]; var hu = new int[length];
        var dl = new int[length]; var ds = new int[length]; var m5 = new int[length]; var m2 = new int[length];
        var cDl = new double[3]; var cHu = new double[4]; var cDs = new double[20];
        var nGe10 = 0;
        for (var t = 0; t < length; t++)
        {
            var v = values[t]; var z = v - 1;
            b16[t] = z * 16 / Dimension; un[t] = Unit[z]; te[t] = Ten[z]; hu[t] = Hund[z]; dl[t] = DLen[z]; ds[t] = DSum[z] - 1;
            m5[t] = v % 5; m2[t] = v & 1;
            cDl[dl[t]] += 1; cHu[hu[t]] += 1; cDs[ds[t]] += 1;
            if (v >= 10) nGe10++;
        }
        var parts = new List<double[]>
        {
            length > 1 ? IndepRes2(b16.AsSpan(0, length - 1), b16.AsSpan(1), 16, 16) : new double[256],
            length > 2 ? IndepRes2(b16.AsSpan(0, length - 2), b16.AsSpan(2), 16, 16) : new double[256],
            length > 1 ? IndepRes2(un.AsSpan(0, length - 1), un.AsSpan(1), 10, 10) : new double[100],
            length > 2 ? IndepRes2(un.AsSpan(0, length - 2), un.AsSpan(2), 10, 10) : new double[100],
        };
        var cntDl3 = new double[27]; var cntHu3 = new double[64];
        double[] Lift(double[] counts, double[] p, int size, double invL2)
        {
            var lift = new double[size * size * size];
            for (var i = 0; i < size; i++)
                for (var j = 0; j < size; j++)
                {
                    var pij = p[i] * p[j];
                    for (var k = 0; k < size; k++)
                    {
                        var idx = (i * size + j) * size + k; var ex = pij * p[k];
                        lift[idx] = (counts[idx] * invL2 - ex) / Math.Sqrt(ex * invL2 + 1e-3);
                    }
                }
            return lift;
        }
        if (length >= 3)
        {
            parts.Add(IndepRes2(dl.AsSpan(0, length - 1), dl.AsSpan(1), 3, 3));
            var invDl = 1.0 / (length + 1.5);
            var pDl = cDl.Select(c => (c + 0.5) * invDl).ToArray();
            for (var t = 0; t < length - 2; t++) cntDl3[(dl[t] * 3 + dl[t + 1]) * 3 + dl[t + 2]] += 1;
            var invL2 = 1.0 / (length - 2);
            parts.Add(Lift(cntDl3, pDl, 3, invL2));
            parts.Add(IndepRes2(hu.AsSpan(0, length - 1), hu.AsSpan(1), 4, 4));
            parts.Add(IndepRes2(hu.AsSpan(0, length - 2), hu.AsSpan(2), 4, 4));
            var invHu = 1.0 / (length + 2.0);
            var pHu = cHu.Select(c => (c + 0.5) * invHu).ToArray();
            for (var t = 0; t < length - 2; t++) cntHu3[(hu[t] * 4 + hu[t + 1]) * 4 + hu[t + 2]] += 1;
            parts.Add(Lift(cntHu3, pHu, 4, invL2));
        }
        else parts.Add(new double[132]);

        var teGe = new int[nGe10]; var unGe = new int[nGe10];
        for (int t = 0, p = 0; t < length; t++) if (values[t] >= 10) { teGe[p] = te[t]; unGe[p] = un[t]; p++; }
        parts.Add(nGe10 >= 5 ? IndepRes2(teGe, unGe, 10, 10) : new double[100]);
        if (length >= 3)
        {
            parts.Add(IndepRes2(m5.AsSpan(0, length - 1), m5.AsSpan(1), 5, 5));
            parts.Add(HellingerCounts(cDs, 0.15));
        }
        else parts.Add(new double[45]);

        var lex18 = new double[18];
        for (var r = 0; r < 9; r++)
        {
            double Indicator(int t)
            {
                var z = values[t] - 1; var isM5 = m5[t] == 0;
                return r switch
                {
                    0 => m2[t], 1 => isM5 ? 1 : 0, 2 => un[t] == 0 ? 1 : 0, 3 => m2[t] == 1 && !isM5 ? 1 : 0,
                    4 => IsPrime[z], 5 => IsRepdigit[z], 6 => IsPalin[z], 7 => IsAsc[z], _ => IsDesc[z],
                };
            }
            var row = new double[length];
            for (var t = 0; t < length; t++) row[t] = Indicator(t);
            var s = 0.0;
            foreach (var x in row) s += x;
            var mv = length > 0 ? s / length : 0.0;
            var ac = 0.0;
            if (length >= 2)
            {
                var sp = 0.0;
                for (var t = 0; t < length - 1; t++) sp += row[t] * row[t + 1];
                var c1 = sp / (length - 1) - mv * mv;
                ac = c1 / Math.Sqrt(Math.Max(mv * (1.0 - mv), 1e-3) / (length - 1) + 1e-3);
            }
            lex18[2 * r] = mv; lex18[2 * r + 1] = ac;
        }
        int allOdd = 0, allEven = 0, unEqTe = 0, ge100Dup = 0, mod25 = 0, mod12 = 0;
        for (var t = 0; t < length; t++)
        {
            var v = values[t]; var uo = un[t] & 1; var to = te[t] & 1; var ho = hu[t] & 1;
            var ao = v >= 100 ? uo & to & ho : v >= 10 ? uo & to : uo;
            var ae = v >= 100 ? (1 - uo) & (1 - to) & (1 - ho) : v >= 10 ? (1 - uo) & (1 - to) : 1 - uo;
            if (ao != 0) allOdd++;
            if (ae != 0) allEven++;
            if (un[t] == te[t]) unEqTe++;
            if (v >= 100 && (hu[t] == te[t] || te[t] == un[t] || hu[t] == un[t])) ge100Dup++;
            if (v % 25 == 0) mod25++;
            if (v % 12 == 0) mod12++;
        }
        var invL = 1.0 / Math.Max(length, 1);
        parts.Add(lex18);
        parts.Add([allOdd * invL, allEven * invL, length > 0 ? unEqTe * invL : 0.0, ge100Dup * invL, mod25 * invL, mod12 * invL]);

        parts.Add(HellingerCounts(cDl, 0.25));
        if (length >= 4)
        {
            var cDl2 = new double[9]; var cDl4 = new double[81];
            for (var t = 0; t < length - 1; t++) cDl2[dl[t] * 3 + dl[t + 1]] += 1;
            for (var t = 0; t < length - 3; t++) cDl4[((dl[t] * 3 + dl[t + 1]) * 3 + dl[t + 2]) * 3 + dl[t + 3]] += 1;
            parts.Add(HellingerCounts(cDl2, 0.20)); parts.Add(HellingerCounts(cntDl3, 0.12)); parts.Add(HellingerCounts(cDl4, 0.06));
        }
        else parts.Add(new double[117]);
        if (length >= 3)
        {
            var lag1 = new double[16]; var lag2 = new double[16];
            for (var t = 0; t < length - 1; t++) lag1[hu[t] * 4 + hu[t + 1]] += 1;
            for (var t = 0; t < length - 2; t++) lag2[hu[t] * 4 + hu[t + 2]] += 1;
            parts.Add(HellingerCounts(lag1, 0.15)); parts.Add(HellingerCounts(lag2, 0.15)); parts.Add(HellingerCounts(cntHu3, 0.08));
        }
        else parts.Add(new double[96]);
        if (nGe10 >= 5)
        {
            var teUn = new double[100];
            for (var i = 0; i < nGe10; i++) teUn[teGe[i] * 10 + unGe[i]] += 1;
            parts.Add(HellingerCounts(teUn, 0.08));
        }
        else parts.Add(Filled(100, 0.1));
        if (length >= 4)
        {
            var c3 = new double[8]; var c4 = new double[16]; var dsDiff = new double[24];
            for (var t = 0; t < length - 2; t++) c3[(m2[t] * 2 + m2[t + 1]) * 2 + m2[t + 2]] += 1;
            for (var t = 0; t < length - 3; t++) c4[((m2[t] * 2 + m2[t + 1]) * 2 + m2[t + 2]) * 2 + m2[t + 3]] += 1;
            var m3 = values.Select(v => v % 3).ToArray(); var m4 = values.Select(v => v & 3).ToArray();
            for (var t = 0; t < length - 1; t++) dsDiff[Math.Min(23, Math.Max(0, ds[t + 1] - ds[t] + 12))] += 1;
            parts.Add(HellingerCounts(c3, 0.20));
            parts.Add(HellingerCounts(c4, 0.15));
            parts.Add(IndepRes2(m3.AsSpan(0, length - 1), m3.AsSpan(1), 3, 3));
            parts.Add(IndepRes2(m4.AsSpan(0, length - 1), m4.AsSpan(1), 4, 4)[..15]);
            parts.Add(HellingerCounts(dsDiff, 0.15));
        }
        else parts.Add(new double[72]);
        return Concat(parts.ToArray());
    }

    private static (int[] Index, double[] Value) ExtractSparseSeqEvents(int[] values)
    {
        var length = values.Length;
        if (length < 2) return ([], []);
        var z0 = new int[length]; var b32 = new int[length];
        for (var t = 0; t < length; t++) { z0[t] = values[t] - 1; b32[t] = z0[t] * 32 / Dimension; }
        var n1 = length - 1;
        if (length < 4)
        {
            var events = new int[3 * n1];
            for (var t = 0; t < n1; t++)
            {
                events[t] = z0[t] * Dimension + z0[t + 1];
                events[n1 + t] = 126025 + b32[t] * Dimension + z0[t + 1];
                events[2 * n1 + t] = 137385 + z0[t] * 32 + b32[t + 1];
            }
            var (index, count) = UniqueSortedCounts(events);
            return (index, count.Select(c => c / n1).ToArray());
        }
        var b16 = new int[length]; var b8 = new int[length]; var un = new int[length]; var te = new int[length]; var dl = new int[length];
        for (var t = 0; t < length; t++)
        {
            var z = z0[t];
            b16[t] = z * 16 / Dimension; b8[t] = z * 8 / Dimension; un[t] = Unit[z]; te[t] = Ten[z]; dl[t] = DLen[z];
        }
        var g1 = new int[7 * n1];
        for (var t = 0; t < n1; t++)
        {
            var d1 = values[t + 1] - values[t];
            g1[t] = z0[t] * Dimension + z0[t + 1];
            g1[n1 + t] = 126025 + b32[t] * Dimension + z0[t + 1];
            g1[2 * n1 + t] = 137385 + z0[t] * 32 + b32[t + 1];
            g1[3 * n1 + t] = 171465 + b32[t] * 32 + b32[t + 1];
            g1[4 * n1 + t] = 173769 + d1 + 354;
            g1[5 * n1 + t] = 175187 + b32[t] * 28 + StepLut[d1 + 354];
            g1[6 * n1 + t] = 177595 + (te[t] * 10 + un[t]) * 10 + te[t + 1];
        }
        var n2 = length - 2;
        var g2 = new int[7 * n2];
        for (var t = 0; t < n2; t++)
        {
            var d2 = values[t + 2] - values[t];
            g2[t] = 148745 + b32[t] * Dimension + z0[t + 2];
            g2[n2 + t] = 160105 + z0[t] * 32 + b32[t + 2];
            g2[2 * n2 + t] = 172489 + b32[t] * 32 + b32[t + 2];
            g2[3 * n2 + t] = 174478 + d2 + 354;
            g2[4 * n2 + t] = 176083 + (b8[t] * 8 + b8[t + 1]) * 8 + b8[t + 2];
            g2[5 * n2 + t] = 176595 + (un[t] * 10 + un[t + 1]) * 10 + un[t + 2];
            g2[6 * n2 + t] = 178595 + (dl[t] * 3 + dl[t + 1]) * 3 + dl[t + 2];
        }
        var n3 = length - 3;
        var g3 = new int[n3];
        for (var t = 0; t < n3; t++) g3[t] = 173513 + b16[t] * 16 + b16[t + 3];
        var groups = new[] { (UniqueSortedCounts(g1), (double)n1), (UniqueSortedCounts(g2), (double)n2), (UniqueSortedCounts(g3), (double)n3) };
        var merged = groups.SelectMany(g => g.Item1.Index.Select((index, i) => (Index: index, Value: g.Item1.Count[i] / g.Item2)))
            .OrderBy(e => e.Index).ToArray();
        return (merged.Select(e => e.Index).ToArray(), merged.Select(e => e.Value).ToArray());
    }
}
