using System;
using System.Collections.Generic;

namespace RamonSlagCurve.Core
{
    /// <summary>
    /// 峰值查找，对应 scipy.signal.find_peaks(y, prominence=..., distance=...)。
    ///
    /// 只实现本项目用到的两个约束：
    ///   prominence —— 峰值相对两侧鞍点的突出度（dB）
    ///   distance   —— 两个峰之间的最小间隔（采样点数），冲突时保留更高的那个
    ///
    /// 返回的索引按升序排列。
    /// </summary>
    public static class PeakFinder
    {
        /// <summary>
        /// 查找局部极大值。
        /// </summary>
        /// <param name="y">输入序列</param>
        /// <param name="prominence">最小突出度，&lt;= 0 表示不限制</param>
        /// <param name="distance">最小峰间距（点数），&lt;= 1 表示不限制</param>
        public static int[] FindPeaks(double[] y, double prominence, int distance)
        {
            if (y == null || y.Length < 3) return new int[0];
            int n = y.Length;

            // 1) 找所有严格局部极大（不含首尾，与 scipy 一致）
            var raw = new List<int>();
            for (int i = 1; i < n - 1; i++)
            {
                if (y[i] > y[i - 1] && y[i] > y[i + 1]) raw.Add(i);
            }
            if (raw.Count == 0) return new int[0];

            // 2) 突出度过滤
            var passed = new List<int>();
            for (int q = 0; q < raw.Count; q++)
            {
                int i = raw[q];
                if (prominence > 0)
                {
                    double leftMin = y[i];
                    for (int j = i - 1; j >= 0; j--)
                    {
                        if (y[j] > y[i]) break;
                        if (y[j] < leftMin) leftMin = y[j];
                    }
                    double rightMin = y[i];
                    for (int j = i + 1; j < n; j++)
                    {
                        if (y[j] > y[i]) break;
                        if (y[j] < rightMin) rightMin = y[j];
                    }
                    double prom = y[i] - Math.Max(leftMin, rightMin);
                    if (prom < prominence) continue;
                }
                passed.Add(i);
            }
            if (passed.Count == 0) return new int[0];

            // 3) 间距过滤：从高到低贪心保留
            if (distance > 1 && passed.Count > 1)
            {
                passed.Sort(delegate(int a, int b)
                {
                    int c = y[b].CompareTo(y[a]);   // 高度降序
                    if (c != 0) return c;
                    return a.CompareTo(b);          // 等高时靠前的优先，保证结果稳定
                });

                var keep = new List<int>();
                for (int q = 0; q < passed.Count; q++)
                {
                    int i = passed[q];
                    bool ok = true;
                    for (int k = 0; k < keep.Count; k++)
                    {
                        if (Math.Abs(i - keep[k]) < distance) { ok = false; break; }
                    }
                    if (ok) keep.Add(i);
                }
                keep.Sort();
                return keep.ToArray();
            }

            passed.Sort();
            return passed.ToArray();
        }

        /// <summary>
        /// 百分位数（线性插值，与 numpy.percentile 默认算法一致）。
        /// </summary>
        public static double Percentile(double[] values, double pct)
        {
            if (values == null || values.Length == 0) return double.NaN;

            var v = (double[])values.Clone();
            Array.Sort(v);

            if (v.Length == 1) return v[0];
            if (pct <= 0) return v[0];
            if (pct >= 100) return v[v.Length - 1];

            double pos = (v.Length - 1) * pct / 100.0;
            int lo = (int)Math.Floor(pos);
            int hi = lo + 1;
            if (hi >= v.Length) return v[v.Length - 1];
            double f = pos - lo;
            return v[lo] * (1.0 - f) + v[hi] * f;
        }

        /// <summary>
        /// 中位数。
        /// </summary>
        public static double Median(double[] values)
        {
            if (values == null || values.Length == 0) return double.NaN;
            var v = (double[])values.Clone();
            Array.Sort(v);
            int n = v.Length;
            if ((n & 1) == 1) return v[n / 2];
            return 0.5 * (v[n / 2 - 1] + v[n / 2]);
        }

        /// <summary>
        /// 滑动平均，对应 pandas rolling(window, center=?, min_periods=1).mean()。
        ///
        /// center = false（因果平滑，与 py 版 smooth 函数的 center=False 一致）：
        ///   窗口为 [i-window+1, i]，只用当前点与历史点，曲线不引入未来信息，但会滞后。
        /// center = true：
        ///   窗口居中，left = (window-1)//2，right = window-left-1。
        /// </summary>
        public static double[] RollingMean(double[] v, int window, bool center)
        {
            if (v == null) return null;
            int n = v.Length;
            double[] outv = new double[n];
            if (window <= 1)
            {
                Array.Copy(v, outv, n);
                return outv;
            }

            int left, right;
            if (center)
            {
                left = (window - 1) / 2;
                right = window - left - 1;
            }
            else
            {
                left = window - 1;
                right = 0;
            }

            double[] prefix = new double[n + 1];
            for (int i = 0; i < n; i++) prefix[i + 1] = prefix[i] + v[i];

            for (int i = 0; i < n; i++)
            {
                int a = i - left;
                int b = i + right;
                if (a < 0) a = 0;
                if (b > n - 1) b = n - 1;
                int cnt = b - a + 1;
                outv[i] = (prefix[b + 1] - prefix[a]) / cnt;
            }
            return outv;
        }
    }
}
