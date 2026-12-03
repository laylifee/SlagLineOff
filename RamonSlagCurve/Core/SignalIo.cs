using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace RamonSlagCurve.Core
{
    /// <summary>
    /// 炉次音频文本读取器。
    ///
    /// 现场 txt 的格式并不统一：可能是「时间,电压」「电压,时间」「只有电压一列」，
    /// 分隔符可能是逗号 / 制表符 / 分号 / 空格，有时还带表头。
    /// 所以这里做三件事：
    ///   1. 先扫前若干行，按「能解析成数字的比例」自动挑出音频列（用户指定列优先）；
    ///   2. 正式读取时用统一的 token 扫描器，不再 Split 出整个数组，5~6 百万行也能几秒读完；
    ///   3. 非有限值（NaN / Inf / 空）计入 skipped，与 py 的 isfinite 过滤一致。
    /// </summary>
    public static class SignalIo
    {
        /// <summary>判断是不是列分隔符（逗号、分号、制表符、空格）。</summary>
        private static bool IsSep(char c)
        {
            return c == ',' || c == ';' || c == '\t' || c == ' ' || c == '\r';
        }

        /// <summary>
        /// 取一行里第 index 个 token 的起止位置（0 基）。连续分隔符按一个处理。
        /// </summary>
        private static bool TryGetToken(string s, int index, out int start, out int end)
        {
            start = 0;
            end = 0;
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

        /// <summary>把 s[start,end) 解析成 double，只认普通十进制 / 科学计数法。</summary>
        private static bool TryParseToken(string s, int start, int end, out double value)
        {
            value = 0.0;
            if (end <= start) return false;
            string tok = s.Substring(start, end - start);
            return double.TryParse(tok, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        /// <summary>
        /// 扫前 probeLines 个有效行，统计每列的可解析比例，选出音频列。
        /// 用户指定列可用（比例 >= 0.5）就直接用它，否则选比例最高的列。
        /// </summary>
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
                    // 逐列统计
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
            {
                throw new InvalidDataException("文件里没有读到任何有效数据行，检查文件是否为空或格式异常。");
            }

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
                if (pr >= 0.5)
                {
                    if (Math.Abs(pr - 1.0) > 1e-9)
                        note = string.Format(CultureInfo.InvariantCulture,
                            "第 {0} 列可解析率 {1:P1}，少量行被跳过", preferCol, pr);
                    return preferCol;
                }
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
        /// 读取音频列。
        /// </summary>
        /// <param name="path">txt / csv 路径</param>
        /// <param name="preferColumn">用户指定列（0 基）</param>
        /// <param name="skipped">跳过的非法点个数</param>
        /// <param name="info">读取说明（自动换列时会写原因）</param>
        public static double[] Load(string path, int preferColumn, out int skipped, out string info)
        {
            string note;
            int col = DetectColumn(path, preferColumn, out note);

            var list = new List<double>(1 << 20);
            skipped = 0;

            using (StreamReader sr = new StreamReader(path, Encoding.Default, true, 1 << 16))
            {
                string line;
                while ((line = sr.ReadLine()) != null)
                {
                    if (line.Length == 0) continue;
                    int start, end;
                    if (!TryGetToken(line, col, out start, out end)) { skipped++; continue; }
                    double v;
                    if (!TryParseToken(line, start, end, out v)) { skipped++; continue; }
                    // 过滤 NaN / Inf（double.TryParse 默认不接受 nan/inf，这里再兜一层）
                    if (double.IsNaN(v) || double.IsInfinity(v)) { skipped++; continue; }
                    list.Add(v);
                }
            }

            info = string.Format(CultureInfo.InvariantCulture,
                "使用第 {0} 列，{1:N0} 点，跳过 {2:N0} 个非法点", col, list.Count, skipped);
            if (!string.IsNullOrEmpty(note)) info += "；" + note;

            return list.ToArray();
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
