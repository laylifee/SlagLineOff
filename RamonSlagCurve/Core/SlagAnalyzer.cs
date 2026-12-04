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

            // 历史标定：标定值直接覆盖基准线，其余逻辑不变
            if (p.RefOverride > 0)
            {
                res.Ref = p.RefOverride;
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "化渣基准被『标定值』覆盖为 {0:0.00} dB（本炉自标定为 {1:0.00} dB）",
                    res.Ref, spray + 10.0 * Math.Log10(p.CRef > 0 ? p.CRef : 0.75)));
            }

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

        /// <summary>
        /// 用 ResultData 最近 N 炉的喷溅标记标定化渣基准线。
        ///
        /// 计算方式和 CalcSpray 一致（渣厚 R′ 的均值），区别只有两点：
        ///   1. 参与统计的帧由「是否喷溅」的等级标记挑，不看 90 分位；
        ///   2. 跨多炉汇总后再取均值。
        /// 基准线 = R′ 均值 × CRef。失败返回 0。
        /// </summary>
        public static double Calibrate(SlagParams p, out string logText)
        {
            var sb = new StringBuilder();

            // 等级集合：0正常 1活跃 2预喷 3溢渣 4小喷 5大喷
            var levels = new List<int>();
            if (!string.IsNullOrEmpty(p.SprayValues))
            {
                string[] parts = p.SprayValues.Split(',', ';', ' ', '，');
                for (int i = 0; i < parts.Length; i++)
                {
                    int v;
                    if (int.TryParse(parts[i].Trim(), NumberStyles.Integer,
                            CultureInfo.InvariantCulture, out v) && !levels.Contains(v))
                        levels.Add(v);
                }
            }
            if (levels.Count == 0) { logText = "『算喷溅的等级』没填有效数字，例如 2,4,5。"; return 0; }

            if (string.IsNullOrEmpty(p.ResultDir) || !Directory.Exists(p.ResultDir))
            { logText = "ResultData 目录不存在：" + p.ResultDir; return 0; }
            if (string.IsNullOrEmpty(p.DataDir) || !Directory.Exists(p.DataDir))
            { logText = "OrgData 目录不存在：" + p.DataDir; return 0; }

            // 最近 N 炉：文件名里带日期，按字典序降序即时间降序
            var files = new List<string>(Directory.GetFiles(p.ResultDir, "*.xls"));
            files.Sort(delegate(string a, string b) { return string.CompareOrdinal(b, a); });
            int take = p.HeatCount > 0 ? p.HeatCount : 10;
            if (files.Count > take) files.RemoveRange(take, files.Count - take);

            sb.Append("标定等级：");
            for (int i = 0; i < levels.Count; i++)
            {
                if (i > 0) sb.Append(",");
                sb.Append(levels[i].ToString(CultureInfo.InvariantCulture));
            }
            sb.AppendLine("（0正常 1活跃 2预喷 3溢渣 4小喷 5大喷）");
            sb.AppendLine("扫描 " + files.Count + " 炉：" + p.ResultDir);
            sb.AppendLine();

            double sumR = 0.0;
            int cnt = 0;
            int heats = 0;
            double tEnd = p.TBlowMin > 0 ? p.TBlowMin : 12.0;

            for (int q = 0; q < files.Count; q++)
            {
                string rf = files[q];
                string name = Path.GetFileName(rf);

                string heatNo = name;
                int us = name.IndexOf('_');
                if (us > 0) heatNo = name.Substring(0, us);

                // 找 OrgData 里同炉次音频
                string audio = null;
                string[] cand = Directory.GetFiles(p.DataDir, heatNo + "*.txt");
                if (cand.Length > 0)
                {
                    Array.Sort(cand);
                    audio = cand[cand.Length - 1];
                }
                if (audio == null)
                {
                    sb.AppendLine("  ✗ " + heatNo + "：OrgData 里没有同名音频");
                    continue;
                }

                // 读结果表的喷溅等级列
                double[] ft;
                int[] fl;
                if (!ReadSprayColumn(rf, p.SprayColumnName, out ft, out fl))
                {
                    sb.AppendLine("  ✗ " + heatNo + "：读不到列『" + p.SprayColumnName + "』");
                    continue;
                }

                // 用音频重算 R′
                SlagResult r;
                try
                {
                    string dummy;
                    r = Analyze(audio, p, out dummy);
                }
                catch (Exception ex)
                {
                    sb.AppendLine("  ✗ " + heatNo + "：" + ex.Message);
                    continue;
                }

                // 在 [BenchFromMin, 吹炼结束) 里挑命中喷溅等级的帧
                double s = 0.0;
                int c = 0;
                for (int i = 0; i < r.Frames; i++)
                {
                    double tm = r.T[i];
                    if (tm < p.BenchFromMin || tm >= tEnd) continue;

                    // 该帧时刻对应的等级（二分找最近的一行）
                    double sec = tm * 60.0;
                    int flag;
                    int n = ft.Length;
                    if (sec <= ft[0]) flag = fl[0];
                    else if (sec >= ft[n - 1]) flag = fl[n - 1];
                    else
                    {
                        int lo = 0, hi = n - 1;
                        while (hi - lo > 1)
                        {
                            int mid = (lo + hi) >> 1;
                            if (ft[mid] <= sec) lo = mid; else hi = mid;
                        }
                        flag = (sec - ft[lo] <= ft[hi] - sec) ? fl[lo] : fl[hi];
                    }

                    if (!levels.Contains(flag)) continue;
                    s += r.RPrime[i];
                    c++;
                }

                if (c == 0)
                {
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "  ✗ {0}：窗口 [{1:0.##}, {2:0.##}) min 内没有命中等级", heatNo, p.BenchFromMin, tEnd));
                    continue;
                }

                heats++;
                sumR += s;
                cnt += c;
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  ✓ {0}  {1,5} 帧  R′均值 {2,7:0.00} dB", heatNo, c, s / c));
            }

            if (cnt == 0)
            {
                sb.AppendLine();
                sb.AppendLine("没有任何炉次命中喷溅等级，标定失败。");
                logText = sb.ToString();
                return 0;
            }

            double mean = sumR / cnt;
            double cRef = p.CRef > 0 ? p.CRef : 0.75;
            double bench = mean * cRef;

            sb.AppendLine();
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "汇总：{0} 炉 / {1} 帧，渣厚 R′ 均值 {2:0.000} dB", heats, cnt, mean));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "化渣基准线 = {0:0.000} × {1:0.###} = {2:0.000} dB", mean, cRef, bench));

            logText = sb.ToString();
            return bench;
        }

        /// <summary>
        /// 读 ResultData 结果表里的喷溅等级列 + 时间列（UTF-16 制表符文本）。
        /// times 为相对第一行的秒数，flags 为等级值。
        /// </summary>
        private static bool ReadSprayColumn(string path, string colName, out double[] times, out int[] flags)
        {
            times = null;
            flags = null;

            string[] lines;
            try
            {
                lines = File.ReadAllLines(path, Encoding.Unicode);
            }
            catch
            {
                return false;
            }
            if (lines.Length < 2) return false;

            string[] hdr = lines[0].Split('\t');
            int fc = -1, tc = -1;
            for (int i = 0; i < hdr.Length; i++)
            {
                string h = hdr[i].Trim();
                if (fc < 0 && !string.IsNullOrEmpty(colName) && h.Contains(colName)) fc = i;
                if (tc < 0 && h == "时间") tc = i;
            }
            if (fc < 0) return false;

            var ts = new List<double>();
            var fs = new List<int>();
            DateTime t0 = DateTime.MinValue;

            for (int r = 1; r < lines.Length; r++)
            {
                string ln = lines[r];
                if (ln.Length == 0) continue;

                string[] c = ln.Split('\t');
                if (fc >= c.Length) continue;

                int f;
                if (!int.TryParse(c[fc].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out f)) continue;

                double rel = ts.Count;                  // 没有时间列时按 1 秒/行 兜底
                if (tc >= 0 && tc < c.Length)
                {
                    DateTime t;
                    if (DateTime.TryParseExact(c[tc].Trim(), "yyyy-MM-dd HH:mm:ss:fff",
                            CultureInfo.InvariantCulture, DateTimeStyles.None, out t))
                    {
                        if (t0 == DateTime.MinValue) t0 = t;
                        rel = (t - t0).TotalSeconds;
                    }
                }
                ts.Add(rel);
                fs.Add(f);
            }

            if (ts.Count == 0) return false;
            times = ts.ToArray();
            flags = fs.ToArray();
            return true;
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
