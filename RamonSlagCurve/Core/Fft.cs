using System;

namespace RamonSlagCurve.Core
{
    /// <summary>
    /// 原地基-2 FFT（要求长度是 2 的幂）。
    ///
    /// 不引用任何第三方库：现场机器只保证有 .NET Framework，
    /// 少一个 DLL 就少一个部署事故。
    ///
    /// 旋转因子按长度缓存一次，之后每帧只做查表乘法。
    /// </summary>
    public static class Fft
    {
        private static int _n = -1;
        private static double[] _cos;
        private static double[] _sin;

        /// <summary>为长度 n 预计算 n/2 个旋转因子（cos(-2πk/n)、sin(-2πk/n)）。</summary>
        private static void EnsureTables(int n)
        {
            if (_n == n) return;

            _cos = new double[n / 2];
            _sin = new double[n / 2];
            for (int k = 0; k < n / 2; k++)
            {
                double a = -2.0 * Math.PI * k / n;
                _cos[k] = Math.Cos(a);
                _sin[k] = Math.Sin(a);
            }
            _n = n;
        }

        /// <summary>
        /// 原地前向 FFT。输入 re/im 长度 n（2 的幂），输出为未归一化的频谱。
        /// </summary>
        public static void Forward(double[] re, double[] im)
        {
            int n = re.Length;
            if (n < 2 || (n & (n - 1)) != 0)
                throw new ArgumentException("FFT 长度必须是 2 的幂：" + n);

            EnsureTables(n);

            // 1) 位反转重排
            for (int i = 1, j = 0; i < n; i++)
            {
                int bit = n >> 1;
                while ((j & bit) != 0)
                {
                    j ^= bit;
                    bit >>= 1;
                }
                j ^= bit;

                if (i < j)
                {
                    double t = re[i]; re[i] = re[j]; re[j] = t;
                    t = im[i]; im[i] = im[j]; im[j] = t;
                }
            }

            // 2) 蝶形
            for (int len = 2; len <= n; len <<= 1)
            {
                int half = len >> 1;
                int stride = n / len;
                for (int i = 0; i < n; i += len)
                {
                    for (int k = 0; k < half; k++)
                    {
                        double wr = _cos[k * stride];
                        double wi = _sin[k * stride];

                        int u = i + k;
                        int v = u + half;

                        double vr = re[v] * wr - im[v] * wi;
                        double vi = re[v] * wi + im[v] * wr;

                        re[v] = re[u] - vr;
                        im[v] = im[u] - vi;
                        re[u] += vr;
                        im[u] += vi;
                    }
                }
            }
        }
    }
}
