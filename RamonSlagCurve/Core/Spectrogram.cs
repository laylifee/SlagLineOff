using System;
using System.Globalization;

namespace RamonSlagCurve.Core
{
    /// <summary>
    /// STFT 功率谱（PSD）。
    ///
    /// 与 scipy.signal.spectrogram 的对应关系：
    ///   spectrogram(x, fs, window="hamming", nperseg=nwin, noverlap=hop, nfft=nwin,
    ///               scaling="density", mode="psd")
    /// - 单边谱，DC 与 Nyquist 不加倍，其余频点 ×2
    /// - 归一化 Sxx = |X|^2 / (fs * sum(w^2))
    /// - 帧中心时刻 t[i] = (i*hop + nwin/2) / fs
    ///
    /// P 用 float 存：2049 × 帧数 × 4B，12 min 约 24 MB，比 double 省一半且对 dB 无影响。
    /// </summary>
    public class Spectrogram
    {
        /// <summary>频率轴（Hz），长度 nwin/2 + 1。</summary>
        public double[] F;
        /// <summary>帧中心时刻（秒）。</summary>
        public double[] T;
        /// <summary>P[频点][帧] 功率谱密度。</summary>
        public float[][] P;
        /// <summary>窗长点数。</summary>
        public int Nwin;
        /// <summary>帧移点数。</summary>
        public int Hop;
        /// <summary>帧数。</summary>
        public int Frames;
        /// <summary>频率分辨率 = Fs / nwin。</summary>
        public double Df;

        /// <summary>
        /// 计算功率谱。
        /// </summary>
        /// <param name="x">去趋势后的信号</param>
        /// <param name="fs">采样率</param>
        /// <param name="winSec">窗长（秒），会先取整到 2 的幂</param>
        /// <param name="ovlRatio">重叠比 0~0.9</param>
        public static Spectrogram Compute(double[] x, double fs, double winSec, double ovlRatio)
        {
            if (x == null || x.Length < 16)
                throw new ArgumentException("有效样本太少，无法做频谱分析。");

            // nwin = 2 ** round(log2(round(winSec*fs)))，与 py 一致
            int baseN = (int)Math.Round(winSec * fs);
            if (baseN < 32) baseN = 32;
            int lg = (int)Math.Round(Math.Log(baseN, 2));
            int nwin = 1 << lg;
            if (nwin > x.Length)
            {
                // 数据比一个窗还短，退到能容纳的最大 2 次幂
                lg = (int)Math.Floor(Math.Log(x.Length, 2));
                nwin = 1 << lg;
                if (nwin < 32) throw new ArgumentException("数据太短（不足 32 点）。");
            }

            if (ovlRatio < 0) ovlRatio = 0;
            if (ovlRatio > 0.95) ovlRatio = 0.95;
            int hop = nwin - (int)Math.Round(nwin * ovlRatio);
            if (hop < 1) hop = 1;

            int frames = 1 + (x.Length - nwin) / hop;
            if (frames < 1) frames = 1;

            // Hamming 窗（periodic 版本，与 scipy 的 fftbins=True 一致）
            double[] w = new double[nwin];
            double sumW2 = 0.0;
            for (int i = 0; i < nwin; i++)
            {
                w[i] = 0.54 - 0.46 * Math.Cos(2.0 * Math.PI * i / nwin);
                sumW2 += w[i] * w[i];
            }

            double scale = 1.0 / (fs * sumW2);
            int half = nwin / 2;

            var spec = new Spectrogram();
            spec.Nwin = nwin;
            spec.Hop = hop;
            spec.Frames = frames;
            spec.Df = fs / nwin;
            spec.F = new double[half + 1];
            spec.T = new double[frames];
            spec.P = new float[half + 1][];
            for (int k = 0; k <= half; k++) spec.P[k] = new float[frames];

            for (int k = 0; k <= half; k++) spec.F[k] = k * spec.Df;
            for (int i = 0; i < frames; i++) spec.T[i] = (i * hop + nwin * 0.5) / fs;

            double[] re = new double[nwin];
            double[] im = new double[nwin];
            const float tiny = 1e-30f;   // 与 np.finfo(float).tiny 同量级，只为避免 log10(0)

            for (int fi = 0; fi < frames; fi++)
            {
                int off = fi * hop;

                // scipy.signal.spectrogram 默认 detrend='constant'：每个分段先各自去均值，再乘窗。
                // 这一步对 0-150 Hz 基噪带影响最大，不能省。
                double segMean = 0.0;
                for (int i = 0; i < nwin; i++) segMean += x[off + i];
                segMean /= nwin;

                for (int i = 0; i < nwin; i++)
                {
                    re[i] = (x[off + i] - segMean) * w[i];
                    im[i] = 0.0;
                }

                Fft.Forward(re, im);

                for (int k = 0; k <= half; k++)
                {
                    double mag2 = re[k] * re[k] + im[k] * im[k];
                    double p = mag2 * scale;
                    if (k != 0 && k != half) p *= 2.0;   // 单边谱加倍
                    if (p < tiny) p = tiny;
                    spec.P[k][fi] = (float)p;
                }
            }

            return spec;
        }

        /// <summary>
        /// 求某个频带内每帧的平均 PSD（功率域平均，等价于 py 的 P[band_mask].mean(axis=0)）。
        /// 频带边界规则：lo &lt;= f &lt; hi，且排除 f = 0（DC）。
        /// </summary>
        public double[] BandMean(double lo, double hi)
        {
            int k0 = -1, k1 = -1;
            for (int k = 0; k < F.Length; k++)
            {
                double f = F[k];
                if (f <= 0.0) continue;
                if (f >= lo && f < hi)
                {
                    if (k0 < 0) k0 = k;
                    k1 = k;
                }
            }

            double[] outv = new double[Frames];
            if (k0 < 0)
            {
                // 频带内没有频点（带宽太窄），给一个极小值避免除零
                for (int i = 0; i < Frames; i++) outv[i] = 1e-30;
                return outv;
            }

            int cnt = k1 - k0 + 1;
            for (int i = 0; i < Frames; i++)
            {
                double s = 0.0;
                for (int k = k0; k <= k1; k++) s += P[k][i];
                outv[i] = s / cnt;
            }
            return outv;
        }

        /// <summary>
        /// 求某个频带内每帧的能量和 × df（等价于 py 的 P[band].sum(axis=0) * df）。
        /// </summary>
        public double[] BandSumTimesDf(double lo, double hi)
        {
            double[] outv = new double[Frames];
            for (int k = 0; k < F.Length; k++)
            {
                double f = F[k];
                if (f <= 0.0) continue;
                if (f < lo || f >= hi) continue;
                float[] col = P[k];
                for (int i = 0; i < Frames; i++) outv[i] += col[i];
            }
            for (int i = 0; i < Frames; i++) outv[i] *= Df;
            return outv;
        }

        /// <summary>取某频带的名称文本，方便日志输出。</summary>
        public static string BandText(double[] band)
        {
            return string.Format(CultureInfo.InvariantCulture, "{0:0}-{1:0}", band[0], band[1]);
        }
    }
}
