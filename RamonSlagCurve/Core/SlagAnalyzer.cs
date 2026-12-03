using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace RamonSlagCurve.Core
{
    /// <summary>
    /// 渣厚曲线分析主流程。
    ///
    /// 完整复刻 Python 版 RamonFeat_R_Bands_STFT.py 的算法：
    ///   1. 读第 N 列音频 → 去均值 → 线性去趋势
    ///   2. STFT 功率谱（Hamming 窗，50% 重叠，PSD density 归一化）
    ///   3. 用加灰结束前的功率谱自动找三条最强谱线，各取 ±带宽/2 得到三段频带
    ///   4. R_k = 10lg(P_band_k / P_L)，L 带固定 0–150 Hz
    ///   5. 渣厚 R′ = −R_mid（中间那一段），返干线 = −R_dry（第一段）
    ///   6. L0 取「加灰结束 + 5~35 s」窗口的中位；Δ 取 0.5×(中段中位 − L0)
    ///   7. 喷溅线用渣厚曲线强活跃段（90 分位以上）的功率比标定，化渣基准 = 喷溅线 + 10lg(0.75)
    ///   8. 所有曲线按 SMOOTH_SEC 做居中滑动平均
    /// </summary>
    public static class SlagAnalyzer
    {
        /// <summary>分析一个炉次文件。</summary>
        public static SlagResult Analyze(string path, SlagParams p)
        {
            string logText;
            return Analyze(path, p, out logText);
        }

        /// <summary>分析一个炉次文件，并输出可读日志。</summary>
        public static SlagResult Analyze(string path, SlagParams p, out string logText)
        {
            if (p == null) throw new ArgumentNullException("p");
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                throw new FileNotFoundException("文件不存在：" + path, path);

            var sb = new StringBuilder();
            var res = new SlagResult();
            res.FilePath = path;
            res.HeatName = Path.GetFileNameWithoutExtension(path);
            res.Fs = p.Fs;
            res.DryMargin = p.DryMarginDb;

            // ---------- 1. 读取 ----------
            // 同时解析时间列：现场 txt 的第 1 列是秒级时间戳，点数与时间并不严格对应，
            // 必须用它还原真实时间轴，否则时长会算错。
            AudioData data = SignalIo.Load(path, p.AudioColumn, p.TimeColumn, p.Fs, p.MaxDurationSec);
            double[] x = data.Samples;
            res.BadCount = data.Skipped;
            sb.AppendLine("读取  " + data.Info);

            if (x.Length < p.Fs)
                throw new InvalidDataException(string.Format(CultureInfo.InvariantCulture,
                    "有效样本不足 1 秒（{0} 点），检查采样率 Fs 或文件格式。", x.Length));

            // ---------- 2. 去均值 + 去趋势 ----------
            SignalIo.Detrend(x);

            // ---------- 3. STFT ----------
            Spectrogram spec = Spectrogram.Compute(x, p.Fs, p.WinSec, p.OvlRatio);
            res.Nwin = spec.Nwin;
            res.Hop = spec.Hop;
            res.Df = spec.Df;

            double durMin = data.DurationSec / 60.0;
            res.DurationMin = durMin;

            // 帧时间：优先用真实时间戳（段内按采样率偏移），没有时间列才退回 i*hop/fs
            int frames = spec.Frames;
            double[] tMin = new double[frames];
            for (int i = 0; i < frames; i++)
            {
                int center = i * spec.Hop + spec.Nwin / 2;
                if (center > x.Length - 1) center = x.Length - 1;
                tMin[i] = data.TimeAt(center) / 60.0;
            }
            res.T = tMin;

            sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "时长 {0:0.00} min，窗长 {1} 点（{2:0.00} s），帧移 {3}，Δf {4:0.0} Hz，共 {5} 帧",
                durMin, spec.Nwin, (double)spec.Nwin / p.Fs, spec.Hop, spec.Df, frames));

            // ---------- 4. 频带 ----------
            double[][] bands;
            string bandSrc;
            ResolveBands(spec, p, tMin, out bands, out bandSrc);
            res.Bands = bands;
            res.BandsSrc = bandSrc;

            double nyq = p.Fs / 2.0;
            for (int k = 0; k < bands.Length; k++)
            {
                if (bands[k][1] >= nyq)
                    throw new InvalidDataException(string.Format(CultureInfo.InvariantCulture,
                        "频带 {0:0}-{1:0} Hz 达到/超过 Nyquist {2:0} Hz，检查采样率 Fs。",
                        bands[k][0], bands[k][1], nyq));
            }

            sb.AppendLine("频带  " + bandSrc + " → " + BandsText(bands));

            // ---------- 5. PL 与三条 R ----------
            double[] PL = spec.BandMean(p.LBandLo, p.LBandHi);

            double[][] Rbands = new double[bands.Length][];
            double[][] PH = new double[bands.Length][];
            for (int k = 0; k < bands.Length; k++)
            {
                PH[k] = spec.BandMean(bands[k][0], bands[k][1]);
                Rbands[k] = new double[frames];
                for (int i = 0; i < frames; i++)
                    Rbands[k][i] = 10.0 * Math.Log10(PH[k][i] / PL[i]);
            }
            res.RBands = Rbands;

            // ---------- 6. 三条频带能量 ----------
            double[][] eBands = SlagParams.ParseBands(p.BandEnergy);
            if (eBands == null)
            {
                eBands = new double[3][];
                eBands[0] = new double[] { 0, 150 };
                eBands[1] = new double[] { 200, 500 };
                eBands[2] = new double[] { 500, 800 };
            }
            double[][] E = new double[eBands.Length][];
            for (int k = 0; k < eBands.Length; k++)
            {
                double[] es = spec.BandSumTimesDf(eBands[k][0], eBands[k][1]);
                E[k] = new double[frames];
                for (int i = 0; i < frames; i++)
                    E[k][i] = 10.0 * Math.Log10(es[i] > 1e-30 ? es[i] : 1e-30);
            }
            res.E = E;

            // ---------- 7. 渣厚 / 返干线序列 ----------
            int iThick = bands.Length / 2;
            int iDry = p.DryBandIndex;
            if (iDry < 0) iDry = 0;
            if (iDry > bands.Length - 1) iDry = bands.Length - 1;
            res.IThick = iThick;
            res.IDry = iDry;

            double[] rPrime = new double[frames];
            double[] rpDry = new double[frames];
            for (int i = 0; i < frames; i++)
            {
                rPrime[i] = -Rbands[iThick][i];
                rpDry[i] = -Rbands[iDry][i];
            }
            res.RPrime = rPrime;

            double[] phThick = PH[iThick];

            // ---------- 8. L0 ----------
            string l0Note;
            double L0 = CalcL0(tMin, rpDry, p, out l0Note);
            res.L0 = L0;

            // ---------- 9. Δ ----------
            string dMode;
            double delta = CalcDelta(tMin, rpDry, L0, p, out dMode);
            res.Delta = delta;

            // ---------- 10. 返干线 ----------
            double[] dry = BuildDryLine(tMin, L0, delta, p);
            res.DryLine = dry;

            // ---------- 11. 喷溅线 / 基准线 ----------
            double spray = CalcSpray(tMin, rPrime, PL, phThick, p);
            res.Spray = spray;
            res.Ref = spray + 10.0 * Math.Log10(p.CRef > 0 ? p.CRef : 0.75);

            sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "L0 = {0:0.00} dB（{1}）", L0, l0Note));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "Δ  = {0:0.00} dB（{1}）", delta, dMode));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "喷溅线 = {0:0.00} dB，化渣基准 = {1:0.00} dB（c = {2:0.###}）",
                spray, res.Ref, p.CRef));

            // ---------- 12. 统计 ----------
            int judgeFrames = 0, belowFrames = 0, segs = 0, segFrames = 0;
            int run = 0;
            for (int i = 0; i < frames; i++)
            {
                bool judge = tMin[i] >= p.JudgeFromMin;
                if (judge) judgeFrames++;

                bool below = judge && rPrime[i] < dry[i];
                if (below)
                {
                    belowFrames++;
                    run++;
                }
                else
                {
                    if (run >= 3) { segs++; segFrames += run; }
                    run = 0;
                }
            }
            if (run >= 3) { segs++; segFrames += run; }

            res.JudgeFrames = judgeFrames;
            res.BelowFrames = belowFrames;
            res.DrySegments = segs;
            res.DrySegmentFrames = segFrames;

            double frameSec = (double)spec.Hop / p.Fs;
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "可判帧 {0}，低于返干线 {1} 帧；连续≥3 帧的返干段 {2} 段，共 {3} 帧（{4:0} s）",
                judgeFrames, belowFrames, segs, segFrames, segFrames * frameSec));

            // 告警（与 py 的 print 一致）
            if (L0 + delta >= res.Ref)
                sb.AppendLine("⚠ 返干线已达/超过化渣基准线，检查 Δ、C_REF 或频带选择。");
            if (PeakFinder.Median(rPrime) < L0)
                sb.AppendLine("⚠ 渣厚曲线整体低于返干线（两者用不同频带），可把「返干线用第几段」改成中间段对齐。");

            if (Math.Abs(durMin - p.TBlowMin) > 0.5)
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "⚠ 时长 {0:0.00} min 与设定吹炼 {1:0.##} min 不一致。", durMin, p.TBlowMin));

            // ---------- 13. 平滑 ----------
            int nSm = (int)Math.Round(p.SmoothSec * p.Fs / spec.Hop);
            if (nSm < 1) nSm = 1;

            res.RPrimeSmooth = PeakFinder.RollingMean(rPrime, nSm, false);
            res.RBandsSmooth = new double[Rbands.Length][];
            for (int k = 0; k < Rbands.Length; k++)
                res.RBandsSmooth[k] = PeakFinder.RollingMean(Rbands[k], nSm, false);
            res.ESmooth = new double[E.Length][];
            for (int k = 0; k < E.Length; k++)
                res.ESmooth[k] = PeakFinder.RollingMean(E[k], nSm, false);

            logText = sb.ToString();
            return res;
        }

        // ================= 内部实现 =================

        private static string BandsText(double[][] bands)
        {
            var sb = new StringBuilder();
            for (int k = 0; k < bands.Length; k++)
            {
                if (k > 0) sb.Append(" / ");
                sb.AppendFormat(CultureInfo.InvariantCulture, "{0:0}-{1:0}", bands[k][0], bands[k][1]);
            }
            return sb.ToString();
        }

        /// <summary>确定三段频带：自动找峰，失败回退手动。</summary>
        private static void ResolveBands(Spectrogram spec, SlagParams p, double[] tMin,
                                         out double[][] bands, out string src)
        {
            if (p.UseAutoBands)
            {
                bands = DetectBands(spec, p, tMin);
                if (bands != null && bands.Length >= 3)
                {
                    src = "自动";
                    return;
                }
                bands = SlagParams.ParseBands(p.ManualBands);
                src = "回退（谱线不足）";
            }
            else
            {
                bands = SlagParams.ParseBands(p.ManualBands);
                src = "手动";
            }

            if (bands == null || bands.Length == 0)
                throw new InvalidDataException("手动频带格式非法，应为 lo,hi;lo,hi;lo,hi。");
        }

        /// <summary>
        /// 用加灰结束前的平均功率谱找三条最强谱线，各取 ±带宽/2。
        /// tMin 用真实时间轴，避免时间戳跳跃时选错分析窗。
        /// 返回按频率升序的三段频带；不足三条返回 null。
        /// </summary>
        private static double[][] DetectBands(Spectrogram spec, SlagParams p, double[] tMin)
        {
            int frames = spec.Frames;

            var sel = new List<int>();
            for (int i = 0; i < frames; i++)
                if (tMin[i] <= p.TLimeEndMin) sel.Add(i);
            if (sel.Count == 0) return null;

            // 功率域平均
            int nf = spec.F.Length;
            double[] S = new double[nf];
            for (int k = 0; k < nf; k++)
            {
                double s = 0.0;
                float[] col = spec.P[k];
                for (int q = 0; q < sel.Count; q++) s += col[sel[q]];
                S[k] = s / sel.Count;
            }

            double fTop = p.AutoFMax;
            if (fTop > spec.F[nf - 1]) fTop = spec.F[nf - 1];

            int i0 = -1, i1 = -1;
            for (int k = 0; k < nf; k++)
            {
                double f = spec.F[k];
                if (f >= p.AutoFMin && f <= fTop)
                {
                    if (i0 < 0) i0 = k;
                    i1 = k;
                }
            }
            if (i0 < 0 || i1 - i0 + 1 < 5) return null;

            int m = i1 - i0 + 1;
            double[] sub = new double[m];
            for (int k = 0; k < m; k++)
                sub[k] = 10.0 * Math.Log10(S[i0 + k] > 1e-30 ? S[i0 + k] : 1e-30);

            int dist = (int)Math.Round(p.AutoBandWidth / spec.Df);
            if (dist < 1) dist = 1;

            int[] peaks = PeakFinder.FindPeaks(sub, p.AutoMinPromDb, dist);
            if (peaks.Length < 3) return null;

            // 取最强的三条
            var order = new List<int>(peaks);
            order.Sort(delegate(int a, int b)
            {
                int c = sub[b].CompareTo(sub[a]);
                if (c != 0) return c;
                return a.CompareTo(b);
            });
            var top = new List<int>();
            for (int q = 0; q < 3 && q < order.Count; q++) top.Add(order[q]);
            top.Sort();

            var list = new List<double[]>();
            double halfW = p.AutoBandWidth * 0.5;
            for (int q = 0; q < top.Count; q++)
            {
                double fc = spec.F[i0 + top[q]];
                double lo = Math.Floor((fc - halfW) / spec.Df) * spec.Df;
                if (lo < 0) lo = 0;
                double hi = lo + p.AutoBandWidth;
                if (hi >= p.Fs / 2.0) continue;
                list.Add(new double[] { lo, hi });
            }
            if (list.Count < 3) return null;
            return list.ToArray();
        }

        /// <summary>L0：加灰结束后 [L0_A_SEC, L0_B_SEC] 窗口的中位，含两种回退。</summary>
        private static double CalcL0(double[] tMin, double[] rp, SlagParams p, out string note)
        {
            double a = p.TLimeEndMin + p.L0ASec / 60.0;
            double b = p.TLimeEndMin + p.L0BSec / 60.0;

            int nAll = 0, nOk = 0;
            var vals = new List<double>();
            for (int i = 0; i < tMin.Length; i++)
            {
                if (tMin[i] < a || tMin[i] > b) continue;
                nAll++;
                if (!double.IsNaN(rp[i]) && !double.IsInfinity(rp[i]))
                {
                    nOk++;
                    vals.Add(rp[i]);
                }
            }

            if (nAll == 0)
            {
                int best = 0;
                double bd = double.MaxValue;
                for (int i = 0; i < tMin.Length; i++)
                {
                    double d = Math.Abs(tMin[i] - p.TLimeEndMin);
                    if (d < bd) { bd = d; best = i; }
                }
                note = "回退：窗口内无帧";
                return tMin.Length > 0 ? rp[best] : 0.0;
            }

            if ((double)nOk / nAll < p.L0MinValid)
            {
                double r0 = Interp(p.TLimeEndMin, tMin, rp);
                note = string.Format(CultureInfo.InvariantCulture,
                    "回退：有效帧不足 {0}/{1}", nOk, nAll);
                return r0 + p.L0FallbackOffset;
            }

            note = string.Format(CultureInfo.InvariantCulture, "窗口，有效帧 {0}/{1}", nOk, nAll);
            return PeakFinder.Median(vals.ToArray());
        }

        /// <summary>Δ：half_rise / quantile / fixed 三种模式。</summary>
        private static double CalcDelta(double[] tMin, double[] rpDry, double L0, SlagParams p, out string mode)
        {
            mode = p.DeltaMode;
            double tEnd = p.TBlowMin - 2.0;

            var vals = new List<double>();
            for (int i = 0; i < tMin.Length; i++)
            {
                if (tMin[i] < p.TDryStepMin || tMin[i] >= tEnd) continue;
                if (double.IsNaN(rpDry[i]) || double.IsInfinity(rpDry[i])) continue;
                vals.Add(rpDry[i]);
            }
            if (vals.Count == 0) return Math.Max(p.DeltaMinDb, 0.0);

            double v;
            string m = (mode ?? "").Trim().ToLowerInvariant();
            if (m == "fixed")
            {
                v = p.DeltaFixedDb;
            }
            else if (m == "quantile")
            {
                v = (PeakFinder.Percentile(vals.ToArray(), p.DeltaQ) - L0) * p.DeltaScale;
            }
            else
            {
                m = "half_rise";
                v = 0.5 * (PeakFinder.Median(vals.ToArray()) - L0);
            }
            mode = m;
            return Math.Max(v, p.DeltaMinDb);
        }

        /// <summary>返干线：全程 L0，[TDryStepMin, TBlowMin-2) 抬 Δ。</summary>
        private static double[] BuildDryLine(double[] tMin, double L0, double delta, SlagParams p)
        {
            int n = tMin.Length;
            double[] dry = new double[n];
            double baseV = L0 - p.DryMarginDb;
            for (int i = 0; i < n; i++) dry[i] = baseV;

            double tEnd = p.TBlowMin - 2.0;
            if (tEnd > p.TDryStepMin)
            {
                for (int i = 0; i < n; i++)
                {
                    if (tMin[i] >= p.TDryStepMin && tMin[i] < tEnd)
                        dry[i] = baseV + delta;
                }
            }
            return dry;
        }

        /// <summary>喷溅线：渣厚曲线强活跃段（SprayActivePct 分位以上）的功率比。</summary>
        private static double CalcSpray(double[] tMin, double[] rPrime, double[] PL, double[] phThick, SlagParams p)
        {
            double tEnd = p.TBlowMin - 2.0;

            var idx = new List<int>();
            var vals = new List<double>();
            for (int i = 0; i < tMin.Length; i++)
            {
                if (tMin[i] < p.TLimeEndMin || tMin[i] >= tEnd) continue;
                if (double.IsNaN(rPrime[i]) || double.IsInfinity(rPrime[i])) continue;
                idx.Add(i);
                vals.Add(rPrime[i]);
            }
            if (idx.Count == 0) return PeakFinder.Median(rPrime);

            double thr = PeakFinder.Percentile(vals.ToArray(), p.SprayActivePct);

            double sumL = 0.0, sumH = 0.0;
            int cnt = 0;
            for (int q = 0; q < idx.Count; q++)
            {
                int i = idx[q];
                if (rPrime[i] < thr) continue;
                sumL += PL[i];
                sumH += phThick[i];
                cnt++;
            }
            if (cnt == 0 || sumH <= 0.0) return PeakFinder.Median(rPrime);

            return 10.0 * Math.Log10((sumL / cnt) / (sumH / cnt));
        }

        /// <summary>线性插值（t 必须升序）。</summary>
        private static double Interp(double xq, double[] t, double[] y)
        {
            int n = t.Length;
            if (n == 0) return 0.0;
            if (n == 1) return y[0];
            if (xq <= t[0]) return y[0];
            if (xq >= t[n - 1]) return y[n - 1];

            int lo = 0, hi = n - 1;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) / 2;
                if (t[mid] <= xq) lo = mid; else hi = mid;
            }
            double dt = t[hi] - t[lo];
            if (dt <= 0) return y[lo];
            double f = (xq - t[lo]) / dt;
            return y[lo] + f * (y[hi] - y[lo]);
        }
    }
}
