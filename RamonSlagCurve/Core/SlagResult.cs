using System;

namespace RamonSlagCurve.Core
{
    /// <summary>
    /// 单炉分析结果。所有数组长度都等于帧数 Frames，T 为帧中心时刻（min）。
    /// </summary>
    public class SlagResult
    {
        /// <summary>源文件全路径。</summary>
        public string FilePath;
        /// <summary>炉次标识（文件名去掉扩展名）。</summary>
        public string HeatName;

        /// <summary>帧中心时刻（min）。</summary>
        public double[] T;
        /// <summary>渣厚曲线 R′（原始，未平滑）。</summary>
        public double[] RPrime;
        /// <summary>渣厚曲线 R′（平滑后，绘图用这条）。</summary>
        public double[] RPrimeSmooth;

        /// <summary>三条 R 曲线（原始）。</summary>
        public double[][] RBands;
        /// <summary>三条 R 曲线（平滑）。</summary>
        public double[][] RBandsSmooth;
        /// <summary>三条频带能量（dB，原始）。</summary>
        public double[][] E;
        /// <summary>三条频带能量（平滑）。</summary>
        public double[][] ESmooth;

        /// <summary>实际使用的三段频带。</summary>
        public double[][] Bands;
        /// <summary>频带来源：自动 / 手动 / 回退。</summary>
        public string BandsSrc = "";
        /// <summary>渣厚用的频带索引。</summary>
        public int IThick;
        /// <summary>返干线用的频带索引。</summary>
        public int IDry;

        /// <summary>返干线基准值 L0（dB）。</summary>
        public double L0;
        /// <summary>返干线台阶增量 Δ（dB）。</summary>
        public double Delta;
        /// <summary>喷溅线（dB）。</summary>
        public double Spray;
        /// <summary>化渣基准线（dB）。</summary>
        public double Ref;
        /// <summary>返干线基准（最后一次加石灰那一刻的 R′）。NaN 表示没算出来。</summary>
        public double DryBase = double.NaN;
        /// <summary>返干线逐帧值（阶梯）。null 表示不画。</summary>
        public double[] DryLine;

        /// <summary>采样总时长（min）。</summary>
        public double DurationMin;
        /// <summary>读取时跳过的非法点个数。</summary>
        public int BadCount;
        /// <summary>采样率。</summary>
        public double Fs;
        /// <summary>频率分辨率。</summary>
        public double Df;
        /// <summary>STFT 窗长点数。</summary>
        public int Nwin;
        /// <summary>帧移点数。</summary>
        public int Hop;

        // ---- 统计 ----
        /// <summary>可判帧数。</summary>
        public int JudgeFrames;
        /// <summary>低于返干线的帧数。</summary>
        public int BelowFrames;
        /// <summary>连续 &gt;= 3 帧的返干段数。</summary>
        public int DrySegments;
        /// <summary>这些段累计的帧数。</summary>
        public int DrySegmentFrames;

        /// <summary>帧数。</summary>
        public int Frames { get { return T == null ? 0 : T.Length; } }
    }
}
