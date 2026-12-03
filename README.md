# RamonSlagCurve — 渣厚曲线查看器

读取 RamonSound 采集的炉次音频 txt，按 `RamonFeat_R_Bands_STFT.py` 的算法算出**渣厚曲线 R′**，
并画出返干线、化渣基准线、喷溅线。独立小程序，不依赖、不修改线上运行的 RamonSound。

- 目标框架：**.NET Framework 4.6**，WinForms
- 零第三方依赖（FFT、频谱、找峰、绘图全部自己实现，只需要系统自带的 .NET）
- 现场拷过去就能编译，不会因为少个 DLL 起不来

---

## 一、编译运行

1. 双击 `RamonSlagCurve.sln`（VS2015 / 2017 / 2019 / 2022 都能开）
2. `生成 → 生成解决方案`（F6）
3. 运行 `bin\Debug\RamonSlagCurve.exe`

默认数据目录已经指向：

```
D:\RanmonSoft\binxinSN\RamonSound\bin\x86\Debug\Data\OrgData
```

点「打开文件」时会直接定位到这里。换项目时改左侧参数 `1-输入 → 数据目录` 即可。

> 想先验证程序本身能不能跑：打开 `SampleData\230512001_2026-12-03 15-00-00-000.txt`，
> 这是脚本生成的 3 分钟模拟炉次（两列：时间 秒 / 电压 V，8192 Hz），
> 能画出中间段抬升的渣厚曲线，说明全链路正常。

---

## 二、数据格式

程序对格式做了自适应，下面几种都能读：

| 格式 | 说明 |
|---|---|
| `时间,电压` | 逗号分隔，取第 2 列（默认，对应 py 的 `COL=1`） |
| `电压` | 单列，此时把「音频列」改成 `0` |
| 制表符 / 分号 / 空格分隔 | 自动识别，无需设置 |
| 带表头 | 自动跳过（前 200 行按「能解析成数字的比例」挑列） |

采样率默认 **8192 Hz**，与 RamonSound 采集卡一致。若换设备，改 `采样率 Fs`。

---

## 三、算法（与 py 版逐条对应）

```
x        = 读第 2 列
x        = x - mean(x)          然后线性去趋势
f,t,P    = STFT(hamming, nwin=2^round(log2(0.5*Fs))=4096, hop=2048, PSD density)
           —— 每帧先各自去均值（scipy 的 detrend='constant' 默认行为，不能省）
bands    = 用 t<=2min 的平均谱找 3 条最强谱线，各取 ±75 Hz（自动失败回退手动）
P_L      = P[0~150 Hz] 每帧平均
R_k      = 10lg(P_band_k / P_L)
渣厚 R′   = -R_mid        （中间那段）
返干线    = -R_dry        （第一段，可参数改）
L0       = median(R′_dry[2.083 ~ 2.583 min])
Δ        = max(0.5*(median(R′_dry[4~10min]) - L0), 0.2)
返干线    = L0（全程），[4, 10) min 抬 Δ
喷溅线    = 10lg(mean(P_L) / mean(P_mid))，取 R′ ≥ 90 分位那些帧
化渣基准  = 喷溅线 + 10lg(0.75)
平滑      = rolling(2 s, center=False) 因果平滑
```

### 参数对照表

| 界面参数 | py 常量 | 默认 |
|---|---|---|
| 采样率 Fs | `FS` | 8192 |
| 音频列 (0基) | `COL` | 1 |
| 自动找频带 | `AUTO_BANDS` | True |
| 频带宽度 | `AUTO_BAND_WIDTH` | 150 |
| 找峰下限 / 上限 | `AUTO_FMIN` / `AUTO_FMAX` | 300 / 1000 |
| 峰值突出度 | `AUTO_MIN_PROM_DB` | 3.0 |
| 手动频带 | `MANUAL_BANDS` | `400,500;550,700;700,850` |
| 能量曲线频带 | `BAND_ENERGY` | `0,150;200,500;500,800` |
| 基噪带 | `L_BAND` | 0 ~ 150 |
| 返干线用第几段 | `DRY_BAND_INDEX` | 0 |
| 吹炼时长 | `T_BLOW_MIN` | 12 |
| 加灰结束 | `T_LIME_END_MIN` | 2 |
| 返干台阶时刻 | `T_DRY_STEP_MIN` | 4 |
| L0 窗口起 / 止 | `L0_A_SEC` / `L0_B_SEC` | 5 / 35 |
| L0 有效性下限 | `L0_MIN_VALID` | 0.60 |
| L0 回退偏移 | `L0_FALLBACK_OFFSET` | 0.5 |
| Δ 计算模式 | `DELTA_MODE` | half_rise |
| Δ 固定值 / 分位 / 缩放 / 下限 | `DELTA_FIXED_DB` / `DELTA_Q` / `DELTA_SCALE` / `DELTA_MIN_DB` | 1.0 / 10 / 0.9 / 0.2 |
| 返干线余量 | `DRY_MARGIN_DB` | 0.0 |
| 判定起点 | `JUDGE_FROM_MIN` | 4 |
| 化渣基准系数 c | `C_REF` | 0.75 |
| 喷溅线活跃百分位 | `SPRAY_ACTIVE_PCT` | 90 |
| 分析窗长 | `WIN_SEC` | 0.5 |
| 重叠比 | `OVL_RATIO` | 0.5 |
| 平滑秒数 | `SMOOTH_SEC` | 2.0 |

改完参数点「重新计算 (F5)」。

---

## 四、和 py 版算得一样吗

同一段信号，用 scipy 的标准实现和本程序的实现逐项对拍（12 分钟模拟炉次，2880 帧）：

| 项目 | 偏差 |
|---|---|
| PSD 矩阵 | 3.5e-11 dB |
| 各频带功率均值 | 1e-16（浮点极限） |
| 自适应频带 | 完全相同（344-494 / 544-694 / 754-904 Hz） |
| L0 | 2.2e-15 |
| Δ | 0 |
| 喷溅线 | 8.9e-16 |
| 化渣基准 | 1.8e-15 |
| 渣厚曲线逐帧 | 8.0e-15 dB |

**结论：数值上等价，可以直接拿 py 的结果对照。**

> 唯一有意的差别：`smooth` 用 `center=False`（因果平滑），这是按你最新的改动实现的，
> 曲线会比原始数据滞后约 1 秒，这是预期行为。

---

## 五、界面操作

| 操作 | 说明 |
|---|---|
| 滚轮 | 以鼠标位置为中心缩放时间轴 |
| 左键拖动 | 左右平移 |
| 双击 | 恢复默认视图 |
| 鼠标移动 | 十字光标 + 该时刻数值 |
| 导出 CSV | 与 py 的 `features.csv` 同名列，Excel 直接打开 |
| 导出 PNG | 按当前视图导出图，和屏幕一致 |
| 保存 / 载入参数 | xml 格式，退出时自动存到 exe 同目录 `SlagParams.xml` |

三根线的含义（纵轴单位 dB，**越大渣越厚**）：

- **绿线**：渣厚 R′ = 10lg(P_0-150 / P_中段)
- **黑阶梯**：返干线（L0，中间段抬 Δ）
- **灰虚线**：化渣基准 = 喷溅线 + 10lg(0.75)
- **灰点线**：喷溅线

---

## 六、常见问题

**Q：频带跑到奇怪的频率上，渣厚曲线很平？**
A：说明前 2 分钟的谱不够"特征"。先看日志里的 `频带  自动 → x-y / ...`：
把「自动找频带」关掉，用手动频带 `400,500;550,700;700,850` 对照一下。
现场若谱线稳定在别的频段，直接把自动算出来的三段抄进手动频带固化。

**Q：渣厚曲线整体比返干线低一截？**
A：两者来自不同频带，本来就有偏置（py 的注释 4 也提到）。
把「返干线用第几段」改成 `1`（中间段），两条线就在同一基准上，日志里的 ⚠ 也会消失。

**Q：读文件很慢？**
A：12 分钟 590 万行约 2~5 秒（含 STFT 和画图）。界面会显示"正在计算"，
计算在后台线程，不会假死。

**Q：提示"有效样本不足 1 秒"？**
A：文件是空的，或者「音频列」指到了非数字列。看一眼文件前几行确认列的位置。

**Q：打开的文件列表里没有我要的 txt？**
A：OrgData 里如果只有 0 字节的占位文件，是采集没真正写出数据。
本机 `bin\x86\Debug\Data\OrgData` 下现在 4 个文件全是 0 字节，需要从现场机器上取。

---

## 七、代码结构

```
RamonSlagCurve/
├── Program.cs                入口
├── FrmMain.cs                主窗体（工具条 / 分栏 / 计算调度 / 导出）
├── Core/
│   ├── SlagParams.cs         全部参数 + xml 存取 + 频带串解析
│   ├── SignalIo.cs           txt 读取（自动探列）、去趋势
│   ├── Fft.cs                基-2 FFT（旋转因子缓存）
│   ├── Spectrogram.cs        STFT + PSD（对齐 scipy 的 density/scaling）
│   ├── PeakFinder.cs         找峰（prominence + distance）、百分位、中位、滑动平均
│   ├── SlagAnalyzer.cs       主算法链
│   ├── SlagResult.cs         结果数据
│   └── CsvExport.cs          CSV 导出
└── UI/
    ├── CurveChart.cs         图表控件（缩放 / 平移 / 十字光标）
    ├── PlotRenderer.cs       绘制（屏幕与导出 PNG 共用同一份代码）
    └── ParamEditor.cs        参数面板（反射按 [Category] 自动生成）
```

加新参数只需在 `SlagParams.cs` 加一个带 `[Category]` / `[ParamName]` / `[Description]` 的字段，
界面会自动多一行，不用动 UI 代码。

> 注意：显示名用的是自定义的 `ParamNameAttribute`，不是 .NET 自带的 `DisplayNameAttribute`。
> 后者只能贴在类 / 方法 / 属性上，贴字段会报 `CS0592`。
