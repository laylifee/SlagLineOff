using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace RamonSlagCurve.Core
{
    /// <summary>
    /// 一次读取的结果：音频样本 + 时间轴锚点。
    ///
    /// 为什么要时间轴锚点：
    /// 现场 txt 的第 1 列是秒级时间戳，而点数与时间并不严格对应——
    ///   · 采集偶尔丢点（某一秒只有 4366 行）
    ///   · 时间戳偶尔跳格（同一秒里塞了 16384 行）
    ///   · 采集中断后时间戳卡死（一句 "818" 里堆了 371 万行）
    /// 如果按「点数 / 采样率」算时长，结果就完全对不上。
    /// 所以这里记下每个时间片（同一秒）从第几个样本开始，
    /// 时间 = 片起点时间 + 片内偏移 / Fs：既能保住片内的采样率语义，又让时间轴跟现场一致。
    /// </summary>
    public class AudioData
    {
        /// <summary>音频样本（已剔除非法点）。</summary>
        public double[] Samples;

        /// <summary>采样率。</summary>
        public double Fs = 8192.0;

        /// <summary>每个时间片的起始样本索引；null 表示没有可用时间轴。</summary>
        public int[] SegStartIndex;

        /// <summary>每个时间片的起始时刻（原始文件里的秒值）。</summary>
        public double[] SegStartSec;

        /// <summary>读取时跳过的非法点个数。</summary>
        public int Skipped;

        /// <summary>读取说明，直接显示在日志里。</summary>
        public string Info = "";

        /// <summary>实际使用的音频列。</summary>
        public int AudioColumnUsed;

        /// <summary>实际使用的时间列，-1 表示没用。</summary>
        public int TimeColumnUsed = -1;

        /// <summary>因时间戳卡死而截断的位置（秒），-1 表示没截断。</summary>
        public double TruncatedAtSec = -1;

        /// <summary>true = 按「最大时长」参数主动截断；false = 因时间戳卡死被动截断。</summary>
        public bool TruncatedByMaxSec;

        /// <summary>样本数。</summary>
        public int Length
        {
            get { return Samples == null ? 0 : Samples.Length; }
        }

        /// <summary>是否有可用的时间轴。</summary>
        public bool HasTimeAxis
        {
            get { return SegStartIndex != null && SegStartIndex.Length > 0 && SegStartSec != null; }
        }

        /// <summary>
        /// 样本索引 → 相对时间（秒，从第一个样本算起）。
        /// 没有时间轴时退化为 index / Fs。
        /// </summary>
        public double TimeAt(int index)
        {
            int n = Length;
            if (n <= 0) return 0.0;

            if (index < 0) index = 0;
            if (index > n - 1) index = n - 1;

            if (!HasTimeAxis) return index / Fs;

            int[] si = SegStartIndex;
            int cnt = si.Length;

            if (index <= si[0]) return (index - si[0]) / Fs;

            int lo = 0, hi = cnt - 1;
            if (si[hi] <= index)
            {
                lo = hi;
            }
            else
            {
                while (hi - lo > 1)
                {
                    int mid = (lo + hi) >> 1;
                    if (si[mid] <= index) lo = mid; else hi = mid;
                }
            }

            // 相对第一个时间片起点，让曲线从 0 min 开始
            return (SegStartSec[lo] - SegStartSec[0]) + (index - si[lo]) / Fs;
        }

        /// <summary>总时长（秒）。</summary>
        public double DurationSec
        {
            get
            {
                int n = Length;
                if (n <= 0) return 0.0;
                return TimeAt(n - 1) + 1.0 / Fs;
            }
        }
    }

    /// <summary>
    /// 炉次音频文本读取器。
    ///
    /// 现场 txt 的格式并不统一：可能是「时间,电压」「电压,时间」「只有电压一列」，
    /// 分隔符可能是逗号 / 制表符 / 分号 / 空格，有时还带表头。所以这里做四件事：
    ///   1. 先扫前 200 行，按「能解析成数字的比例」自动挑出音频列（用户指定列优先）；
    ///   2. 正式读取时用统一的 token 扫描器，不再 Split 出整个数组，千万行也能几秒读完；
    ///   3. 同时解析时间列，记下每个时间片的样本起点，用于还原真实时间轴；
    ///   4. 某个时间片里堆了超过 5 秒的样本，判定为时间戳卡死，就地截断并告警。
    /// </summary>
    public static class SignalIo
    {
        /// <summary>同一时间片允许的最大点数倍数（× Fs），超过判为时间戳卡死。</summary>
        public const double MaxSegSeconds = 5.0;

        /// <summary>判断是不是列分隔符（逗号、分号、制表符、空格）。</summary>
        private static bool IsSep(char c)
        {
            return c == ',' || c == ';' || c == '\t' || c == ' ' || c == '\r';
        }

        /// <summary>取一行里第 index 个 token 的起止位置（0 基）。连续分隔符按一个处理。</summary>
        private static bool TryGetToken(string s, int index, out int start, out int end)
        {
            start = 0;
            end = 0;
            if (index < 0) return false;

            int i = 0, n = s.Length, idx = 0;
            while (i < n)
            {
                while (i < n && IsSep(s[i])) i++;
                if (i >= n) break;
                int st = i;
                while (i < n && !IsSep(s[i])) i++;
                if (idx == index)
                {
                    start = st;
                    end = i;
                    return true;
                }
                idx++;
            }
            return false;
        }

        /// <summary>把 s[start,end) 解析成 double。</summary>
        private static bool TryParseToken(string s, int start, int end, out double value)
        {
            value = 0.0;
            if (end <= start) return false;
            string tok = s.Substring(start, end - start);
            return double.TryParse(tok, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        /// <summary>扫前 probeLines 个有效行，统计每列的可解析比例，选出音频列。</summary>
        private static int DetectColumn(string path, int preferCol, out string note)
        {
            note = "";
            const int probeLines = 200;
            var okCount = new List<int>();
            var totCount = new List<int>();

            using (StreamReader sr = new StreamReader(path, Encoding.Default, true))
            {
                string line;
                int used = 0;
                while (used < probeLines && (line = sr.ReadLine()) != null)
                {
                    if (line.Length == 0 || line[0] == '#') continue;

                    int i = 0, n = line.Length, idx = 0;
                    bool anyToken = false;
                    while (i < n)
                    {
                        while (i < n && IsSep(line[i])) i++;
                        if (i >= n) break;
                        int st = i;
                        while (i < n && !IsSep(line[i])) i++;
                        anyToken = true;

                        while (okCount.Count <= idx) { okCount.Add(0); totCount.Add(0); }
                        totCount[idx]++;
                        double v;
                        if (TryParseToken(line, st, i, out v)) okCount[idx]++;

                        idx++;
                    }
                    if (anyToken) used++;
                }
            }

            if (okCount.Count == 0)
                throw new InvalidDataException("文件里没有读到任何有效数据行，检查文件是否为空或格式异常。");

            int best = -1;
            double bestRatio = -1;
            for (int c = 0; c < okCount.Count; c++)
            {
                double ratio = totCount[c] > 0 ? (double)okCount[c] / totCount[c] : 0;
                if (ratio > bestRatio) { bestRatio = ratio; best = c; }
            }

            if (preferCol >= 0 && preferCol < okCount.Count && totCount[preferCol] > 0)
            {
                double pr = (double)okCount[preferCol] / totCount[preferCol];
                if (pr >= 0.5) return preferCol;

                note = string.Format(CultureInfo.InvariantCulture,
                    "第 {0} 列可解析率仅 {1:P1}，已自动改用第 {2} 列（{3:P1}）",
                    preferCol, pr, best, bestRatio);
                return best;
            }

            note = string.Format(CultureInfo.InvariantCulture,
                "指定列 {0} 超出列数，已自动改用第 {1} 列（可解析率 {2:P1}）", preferCol, best, bestRatio);
            return best;
        }

        /// <summary>
        /// 读取炉次文件。
        /// </summary>
        /// <param name="path">txt / csv 路径</param>
        /// <param name="preferAudioCol">音频列（0 基）</param>
        /// <param name="preferTimeCol">时间列：&gt;=0 指定列；-1 自动（用第 0 列）；-2 不用</param>
        /// <param name="fs">采样率，用于时间片内的偏移换算</param>
        /// <param name="maxSec">只保留从第一个样本起的前这么多秒；&lt;= 0 表示不限（只靠时间戳卡死检测）</param>
        public static AudioData Load(string path, int preferAudioCol, int preferTimeCol, double fs, double maxSec)
        {
            var data = new AudioData();
            data.Fs = fs <= 0 ? 8192.0 : fs;

            string note;
            int audioCol = DetectColumn(path, preferAudioCol, out note);
            data.AudioColumnUsed = audioCol;

            // 时间列：用户指定优先，否则自动用第 0 列；-2 表示禁用
            int timeCol = -1;
            if (preferTimeCol == -1) timeCol = 0;
            else if (preferTimeCol >= 0) timeCol = preferTimeCol;
            if (timeCol == audioCol) timeCol = -1;   // 单列文件不可能是时间轴

            var vals = new List<double>(1 << 22);
            var segIdx = new List<int>();
            var segSec = new List<double>();

            int skipped = 0;
            int curKey = int.MinValue;
            double curSec = 0.0;
            int segBegin = 0;
            double truncAt = -1;
            bool truncByMaxSec = false;

            double maxSegPoints = data.Fs * MaxSegSeconds;
            double maxPoints = maxSec > 0 ? maxSec * data.Fs : 0;

            using (StreamReader sr = new StreamReader(path, Encoding.Default, true, 1 << 16))
            {
                string line;
                while ((line = sr.ReadLine()) != null)
                {
                    if (line.Length == 0) continue;

                    int s, e;
                    if (!TryGetToken(line, audioCol, out s, out e)) { skipped++; continue; }

                    double v;
                    if (!TryParseToken(line, s, e, out v)) { skipped++; continue; }
                    if (double.IsNaN(v) || double.IsInfinity(v)) { skipped++; continue; }

                    // ---- 时间列：时间片变化时记一个锚点 ----
                    if (timeCol >= 0)
                    {
                        int ts, te;
                        double tv;
                        if (TryGetToken(line, timeCol, out ts, out te)
                            && TryParseToken(line, ts, te, out tv)
                            && !double.IsNaN(tv) && !double.IsInfinity(tv))
                        {
                            int key = (int)Math.Round(tv);
                            if (key != curKey)
                            {
                                // 硬截断：超过设定最大时长，后面的直接不要
                                if (maxSec > 0 && segSec.Count > 0 && (tv - segSec[0]) >= maxSec)
                                {
                                    truncAt = tv;
                                    truncByMaxSec = true;
                                    break;
                                }

                                curKey = key;
                                curSec = tv;
                                segBegin = vals.Count;
                                segIdx.Add(vals.Count);
                                segSec.Add(tv);
                            }
                        }
                    }
                    else if (maxPoints > 0 && vals.Count >= maxPoints)
                    {
                        // 没有时间列，就按点数硬截断
                        truncAt = vals.Count / data.Fs;
                        truncByMaxSec = true;
                        break;
                    }

                    vals.Add(v);

                    // ---- 时间戳卡死检测：同一秒里塞了太多点，就地截断 ----
                    if (timeCol >= 0 && segIdx.Count > 0 && (vals.Count - segBegin) > maxSegPoints)
                    {
                        truncAt = curSec;
                        vals.RemoveRange(segBegin, vals.Count - segBegin);
                        segIdx.RemoveAt(segIdx.Count - 1);
                        segSec.RemoveAt(segSec.Count - 1);
                        break;
                    }
                }
            }

            data.Samples = vals.ToArray();
            data.Skipped = skipped;
            data.TruncatedAtSec = truncAt;
            data.TruncatedByMaxSec = truncByMaxSec;

            // ---- 时间轴是否可用：至少 2 片，且总跨度 >= 1 秒 ----
            bool timeOk = timeCol >= 0
                          && segIdx.Count >= 2
                          && segSec[segSec.Count - 1] > segSec[0]
                          && (segSec[segSec.Count - 1] - segSec[0]) >= 1.0;

            if (timeOk)
            {
                data.SegStartIndex = segIdx.ToArray();
                data.SegStartSec = segSec.ToArray();
                data.TimeColumnUsed = timeCol;
            }

            // ---- 说明文本 ----
            var sb = new StringBuilder();
            sb.AppendFormat(CultureInfo.InvariantCulture,
                "第 {0} 列音频，{1:N0} 点", audioCol, data.Length);

            if (data.HasTimeAxis)
            {
                sb.AppendFormat(CultureInfo.InvariantCulture,
                    "；时间轴用第 {0} 列（{1:0.###} → {2:0.###} s，{3} 个时间片，实际 {4:0.0} s）",
                    timeCol, segSec[0], segSec[segSec.Count - 1], segIdx.Count, data.DurationSec);
            }
            else
            {
                sb.AppendFormat(CultureInfo.InvariantCulture,
                    "；无时间轴，按 {0:0.###} Hz 推算 {1:0.0} s", data.Fs, data.DurationSec);
            }

            if (truncAt >= 0)
            {
                if (truncByMaxSec)
                    sb.AppendFormat(CultureInfo.InvariantCulture,
                        "；按「最大时长 {0:0.#} s」截断于 {1:0.###} s，后面的数据未读", maxSec, truncAt);
                else
                    sb.AppendFormat(CultureInfo.InvariantCulture,
                        "；⚠ 时间戳卡在 {0:0.###} s 超过 {1:0.#} 秒，已在该处截断（后面是采集尾部堆积数据）",
                        truncAt, MaxSegSeconds);
            }

            if (skipped > 0)
                sb.AppendFormat(CultureInfo.InvariantCulture, "；跳过 {0:N0} 个非法点", skipped);

            if (!string.IsNullOrEmpty(note))
                sb.Append("；").Append(note);

            data.Info = sb.ToString();
            return data;
        }

        /// <summary>
        /// 线性去趋势 + 去均值（与 py 的 x = x - mean(x); detrend(x,'linear') 等价）。
        /// 用中心化公式求斜率，避免 1e19 量级的中间值吃掉精度。
        /// </summary>
        public static void Detrend(double[] x)
        {
            int n = x.Length;
            if (n < 2) return;

            double sum = 0;
            for (int i = 0; i < n; i++) sum += x[i];
            double ybar = sum / n;
            for (int i = 0; i < n; i++) x[i] -= ybar;

            double xbar = (n - 1) * 0.5;
            double sxx = 0, sxy = 0;
            for (int i = 0; i < n; i++)
            {
                double dx = i - xbar;
                sxx += dx * dx;
                sxy += dx * x[i];
            }
            if (sxx <= 0) return;

            double a = sxy / sxx;
            for (int i = 0; i < n; i++) x[i] -= a * (i - xbar);
        }
    }
}
