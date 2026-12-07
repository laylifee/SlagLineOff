using System;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Xml.Serialization;

namespace RamonSlagCurve.Core
{
    /// <summary>
    /// 参数显示名（只用于字段）。
    ///
    /// 为什么不用 .NET 自带的 DisplayNameAttribute：
    /// 它的 AttributeUsage 只允许 Class / Method / Property / Indexer / Event，
    /// 贴到字段上会报 CS0592。本项目的参数全是公共字段，所以自建一个同名用途的特性。
    ///
    /// 用法：[ParamName("采样率 Fs (Hz)")]
    /// </summary>
    [AttributeUsage(AttributeTargets.Field, AllowMultiple = false, Inherited = false)]
    public sealed class ParamNameAttribute : Attribute
    {
        private readonly string _name;

        public ParamNameAttribute(string name)
        {
            _name = name;
        }

        /// <summary>中文显示名。</summary>
        public string Name
        {
            get { return _name; }
        }
    }

    /// <summary>
    /// 算法参数集。字段与 Python 版 RamonFeat_R_Bands_STFT.py 顶部 1~5 节的常量一一对应，
    /// 现场可对照两套实现。所有字段都能在界面左侧「参数」区改，也可保存 / 加载为 xml。
    /// </summary>
    [Serializable]
    public class SlagParams
    {
        // ==================== 1. 输入 ====================

        [Category("1-输入"), ParamName("采样率 Fs (Hz)"),
         Description("音频采样率。RamonSound 采集卡固定 8192，对应 py 的 FS。")]
        public double Fs = 8192.0;

        [Category("1-输入"), ParamName("音频列 (0基)"),
         Description("音频电压所在列，从 0 开始。py 中 COL=1 即第 2 列。文件只有 1 列时填 0。")]
        public int AudioColumn = 1;

        [Category("1-输入"), ParamName("时间列 (0基, -1自动)"),
         Description("第 1 列若是时间戳（秒）就填 0。默认 -1 = 自动探测（第 0 列单调不减且跨度合理时启用）；" +
                     "-2 = 不用时间列，按 点数/采样率 推时长（丢点、时间戳卡死的文件会算错时长）。")]
        public int TimeColumn = -1;

        [Category("1-输入"), ParamName("最大时长 (s, 0不限)"),
         Description("只保留从文件第一个样本起的前这么多秒，后面的直接丢弃。" +
                     "0 = 不限制，仅靠时间戳判断（同一秒堆积超过 5 秒数据即截断）。" +
                     "现场某炉实际 812 s，就填 812，采集尾部的堆积数据会被直接砍掉。")]
        public double MaxDurationSec = 0.0;

        [Category("1-输入"), ParamName("数据目录"),
         Description("OrgData 目录，点『打开文件』时的初始位置。")]
        public string DataDir = @"C:\Users\liuoulin\Desktop\中天南通3\OrgData";

        // ==================== 2. 频带 ====================

        [Category("2-频带"), ParamName("自动找频带"),
         Description("True = 用加灰结束前的谱自动找三条最强谱线（py 的 AUTO_BANDS）；False = 用手动频带。")]
        public bool UseAutoBands = true;

        [Category("2-频带"), ParamName("频带宽度 (Hz)"),
         Description("自动找到谱线后每段取的宽度，如 150 表示 fc±75，对应 py 的 AUTO_BAND_WIDTH。")]
        public double AutoBandWidth = 150.0;

        [Category("2-频带"), ParamName("找峰下限 (Hz)"),
         Description("只在高于该频率处找谱线，对应 py 的 AUTO_FMIN。")]
        public double AutoFMin = 300.0;

        [Category("2-频带"), ParamName("找峰上限 (Hz)"),
         Description("找谱线上限，对应 py 的 AUTO_FMAX。")]
        public double AutoFMax = 1000.0;

        [Category("2-频带"), ParamName("峰值突出度 (dB)"),
         Description("峰值相对邻域的最小突出度门槛，对应 py 的 AUTO_MIN_PROM_DB。调大找峰更严格。")]
        public double AutoMinPromDb = 3.0;

        [Category("2-频带"), ParamName("手动频带"),
         Description("自动失败或关闭自动时使用。格式 lo,hi;lo,hi;lo,hi，例如 400,500;550,700;700,850。")]
        public string ManualBands = "400,500;550,700;700,850";

        [Category("2-频带"), ParamName("能量曲线频带"),
         Description("上面板三条频带能量曲线用的频带。格式 lo,hi;lo,hi;lo,hi。")]
        public string BandEnergy = "0,150;200,500;500,800";

        [Category("2-频带"), ParamName("基噪带下限 (Hz)"),
         Description("所有 R 曲线共用的分母频带下限，py 的 L_BAND。")]
        public double LBandLo = 0.0;

        [Category("2-频带"), ParamName("基噪带上限 (Hz)"),
         Description("所有 R 曲线共用的分母频带上限，py 的 L_BAND 默认 150。")]
        public double LBandHi = 150.0;

        [Category("2-频带"), ParamName("返干线用第几段"),
         Description("0 基索引。0 = 第一段。渣厚曲线固定用中间那段（mid = 段数/2），对应 py 的 DRY_BAND_INDEX。")]
        public int DryBandIndex = 0;

        // ==================== 3. 工艺时间 ====================

        [Category("3-工艺"), ParamName("吹炼时长 (min)"),
         Description("整炉吹炼时长，决定返干线右端与判据区间，对应 py 的 T_BLOW_MIN。")]
        public double TBlowMin = 12.0;

        [Category("3-工艺"), ParamName("加灰结束 (min)"),
         Description("加灰结束时刻，同时是找谱线窗口的终点，对应 py 的 T_LIME_END_MIN。")]
        public double TLimeEndMin = 2.0;

        [Category("3-工艺"), ParamName("返干加灰时刻 (min)"),
         Description("在这个时刻之前找最后一次加石灰的加料记录，用那一刻的渣厚 R′ 当返干线基准。" +
                     "区间内找不到石灰就不画返干线。默认 2。")]
        public double DryLimeMin = 2.0;

        [Category("3-工艺"), ParamName("返干台阶时刻 (min)"),
         Description("该时刻起返干线乘『返干系数』。默认 4，对应 py 的 T_DRY_STEP_MIN。")]
        public double TDryStepMin = 4.0;

        [Category("3-工艺"), ParamName("返干系数"),
         Description("返干线 = 基准 R′ × 该系数，从『返干台阶时刻』起生效。默认 0.75。")]
        public double DryRatio = 0.75;

        [Category("3-工艺"), ParamName("料种名"),
         Description("算『加灰』的料种名，按名称**精确匹配**。优先读结果表的料种列（2石灰 / 8石灰 这类表头），" +
                     "去掉前导序号后必须完全等于该名字，所以 9石灰石 不会被当成石灰；" +
                     "老格式表没有料种列时才读末尾加料文本，同样精确匹配。")]
        public string LimeTag = "石灰";

        [Category("3-工艺"), ParamName("L0 窗口起点 (s)"),
         Description("L0 取值窗口相对加灰结束的起偏移（秒），对应 py 的 L0_A_SEC。")]
        public double L0ASec = 5.0;

        [Category("3-工艺"), ParamName("L0 窗口终点 (s)"),
         Description("L0 取值窗口相对加灰结束的止偏移（秒），对应 py 的 L0_B_SEC。")]
        public double L0BSec = 35.0;

        [Category("3-工艺"), ParamName("L0 有效性下限"),
         Description("窗口内有效帧比例低于该值就走回退插值，对应 py 的 L0_MIN_VALID。")]
        public double L0MinValid = 0.60;

        [Category("3-工艺"), ParamName("L0 回退偏移 (dB)"),
         Description("走回退时在插值基础上加的偏置，对应 py 的 L0_FALLBACK_OFFSET。")]
        public double L0FallbackOffset = 0.5;

        [Category("3-工艺"), ParamName("Δ 计算模式"),
         Description("half_rise = 0.5×(中间段中位 − L0)；quantile = 分位法；fixed = 固定值。对应 py 的 DELTA_MODE。")]
        public string DeltaMode = "half_rise";

        [Category("3-工艺"), ParamName("Δ 固定值 (dB)"),
         Description("DeltaMode=fixed 时使用，对应 py 的 DELTA_FIXED_DB。")]
        public double DeltaFixedDb = 1.0;

        [Category("3-工艺"), ParamName("Δ 分位数"),
         Description("DeltaMode=quantile 时使用的百分位，对应 py 的 DELTA_Q。")]
        public double DeltaQ = 10.0;

        [Category("3-工艺"), ParamName("Δ 分位缩放"),
         Description("分位法结果的缩放系数，对应 py 的 DELTA_SCALE。")]
        public double DeltaScale = 0.9;

        [Category("3-工艺"), ParamName("Δ 下限 (dB)"),
         Description("Δ 不小于该值，对应 py 的 DELTA_MIN_DB。")]
        public double DeltaMinDb = 0.2;

        [Category("3-工艺"), ParamName("判定起点 (min)"),
         Description("低于返干线的统计从这个时刻开始，对应 py 的 JUDGE_FROM_MIN。")]
        public double JudgeFromMin = 4.0;

        // ==================== 4. 基线 ====================

        [Category("4-基线"), ParamName("化渣基准系数 c"),
         Description("化渣基准 = 喷溅线 + 10lg(c)，py 的 C_REF 默认 0.75。")]
        public double CRef = 0.75;

        [Category("4-基线"), ParamName("喷溅线活跃百分位"),
         Description("取渣厚曲线的高分位段作为强活跃段来标定喷溅线，py 的 SPRAY_ACTIVE_PCT。")]
        public double SprayActivePct = 90.0;

        // ==================== 5. 估计 ====================

        [Category("5-估计"), ParamName("分析窗长 (s)"),
         Description("STFT 窗长秒数，会先取整到 2 的幂。0.5 s @8192 → nwin=4096，Δf=2 Hz。py 的 WIN_SEC。")]
        public double WinSec = 0.5;

        [Category("5-估计"), ParamName("重叠比"),
         Description("相邻窗重叠比例，0.5 表示 hop = nwin/2，py 的 OVL_RATIO。")]
        public double OvlRatio = 0.5;

        [Category("5-估计"), ParamName("平滑秒数"),
         Description("曲线滑动平均的窗长（秒），py 的 SMOOTH_SEC。因果平滑（center=False，只用历史点），0 = 不平滑。")]
        public double SmoothSec = 2.0;

        // ==================== 6. 显示 ====================

        [Category("6-显示"), ParamName("X 轴起点 (min)"),
         Description("横轴最小时间。0 表示自动取数据起点。")]
        public double XMin = 0.0;

        [Category("6-显示"), ParamName("X 轴终点 (min)"),
         Description("横轴最大时间。0 表示自动取采样总时长。")]
        public double XMax = 0.0;

        [Category("6-显示"), ParamName("Y 轴自动"),
         Description("True = 按曲线自动算纵轴范围；False = 用下面的 Y 起止值。")]
        public bool YAuto = true;

        [Category("6-显示"), ParamName("Y 轴起点 (dB)"),
         Description("YAuto = False 时生效。")]
        public double YMin = -10.0;

        [Category("6-显示"), ParamName("Y 轴终点 (dB)"),
         Description("YAuto = False 时生效。")]
        public double YMax = 10.0;

        [Category("6-显示"), ParamName("显示原始曲线"),
         Description("True = 平滑曲线下面再画一条浅色未平滑曲线（py 图里的灰线）。")]
        public bool ShowRaw = true;

        [Category("6-显示"), ParamName("显示返干线"),
         Description("是否画返干线（阶梯）。")]
        public bool ShowDryLine = true;

        [Category("6-显示"), ParamName("显示基准/喷溅线"),
         Description("是否画化渣基准线与喷溅线。")]
        public bool ShowRefLine = true;

        // ==================== 7. 基准线标定 ====================

        [Category("7-基准线"), ParamName("标定值 (dB, 0自动)"),
         Description("点工具栏『标定基准线』后写回这里；>0 时化渣基准线直接用这个值，" +
                     "=0 时用本炉自标定（喷溅线 + 10lg(c)）。")]
        public double RefOverride = 0.0;

        [Category("7-基准线"), ParamName("ResultData 目录"),
         Description("RamonSound 的 ResultData 目录，里面是按炉次存的 .xls 结果表（UTF-16 制表符文本）。")]
        public string ResultDir = @"D:\RanmonSoft\binxinSN\RamonSound\bin\x86\Debug\Data\ResultData";

        [Category("7-基准线"), ParamName("最近炉数"),
         Description("取最近多少炉参与标定。每炉要读一次音频重算，10 炉约 1 分钟。")]
        public int HeatCount = 10;

        [Category("7-基准线"), ParamName("喷溅列名"),
         Description("结果表里标记喷溅等级的列名，按表头文字匹配（表头含该字样即命中），默认『是否喷溅』。")]
        public string SprayColumnName = "是否喷溅";

        [Category("7-基准线"), ParamName("算喷溅的等级"),
         Description("哪些等级算喷溅，逗号分隔。0正常 1活跃 2预喷 3溢渣 4小喷 5大喷；" +
                     "各厂不同，可能只填 1，也可能填 2,4,5。")]
        public string SprayValues = "2,4,5";

        [Category("7-基准线"), ParamName("统计起点 (min)"),
         Description("只用该时刻起、到吹炼结束（吹炼时长）之间的帧参与统计。")]
        public double BenchFromMin = 4.0;

        // ==================== 辅助 ====================

        /// <summary>浅拷贝，用于把界面参数交给后台线程，避免计算时又被界面改。</summary>
        public SlagParams Clone()
        {
            return (SlagParams)MemberwiseClone();
        }

        /// <summary>保存为 xml。</summary>
        public void Save(string path)
        {
            XmlSerializer ser = new XmlSerializer(typeof(SlagParams));
            using (FileStream fs = new FileStream(path, FileMode.Create, FileAccess.Write))
            using (StreamWriter sw = new StreamWriter(fs, new UTF8Encoding(false)))
            {
                ser.Serialize(sw, this);
            }
        }

        /// <summary>从 xml 加载；文件不存在或损坏返回 null。</summary>
        public static SlagParams Load(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                XmlSerializer ser = new XmlSerializer(typeof(SlagParams));
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read))
                {
                    return (SlagParams)ser.Deserialize(fs);
                }
            }
            catch
            {
                return null;
            }
        }

        /// <summary>解析 "lo,hi;lo,hi;lo,hi" 形式的频带串，失败返回 null。</summary>
        public static double[][] ParseBands(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            string[] segs = text.Split(';');
            var list = new System.Collections.Generic.List<double[]>();
            foreach (string seg in segs)
            {
                if (string.IsNullOrWhiteSpace(seg)) continue;
                string[] part = seg.Split(',');
                if (part.Length != 2) return null;
                double lo, hi;
                if (!double.TryParse(part[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out lo)) return null;
                if (!double.TryParse(part[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out hi)) return null;
                if (hi <= lo) return null;
                list.Add(new double[] { lo, hi });
            }
            if (list.Count == 0) return null;
            return list.ToArray();
        }

        /// <summary>取默认参数文件路径（与 exe 同目录 SlagParams.xml）。</summary>
        public static string DefaultConfigPath()
        {
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "SlagParams.xml");
        }
    }
}
