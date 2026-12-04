using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using RamonSlagCurve.Core;
using RamonSlagCurve.UI;

namespace RamonSlagCurve
{
    /// <summary>
    /// 主窗体。
    ///
    /// 流程：打开 Data\OrgData 下的 txt → 用 py 同款算法算渣厚曲线 → 画图。
    /// 参数在左侧面板改，改完点「重新计算」。
    /// 支持一次选多个炉次，用工具条上的下拉切换，方便横向对比。
    /// </summary>
    public class FrmMain : Form
    {
        private readonly SlagParams _params = new SlagParams();
        private SlagResult _result;

        private ParamEditor _editor;
        private CurveChart _chart;
        private TextBox _log;
        private ToolStripStatusLabel _status;
        private ToolStripComboBox _cboFiles;
        private ToolStripButton _btnCalc;
        private ToolStripButton _btnCsv;
        private ToolStripButton _btnPng;

        private string[] _files = new string[0];
        private int _index = -1;
        private bool _busy;
        private bool _suppressCombo;

        public FrmMain()
        {
            Text = "Ramon 声纳化渣 · 渣厚曲线查看器";
            Width = 1320;
            Height = 820;
            MinimumSize = new Size(900, 600);
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Microsoft YaHei", 9f);
            KeyPreview = true;

            BuildUi();

            // 载入上次保存的参数
            SlagParams saved = SlagParams.Load(SlagParams.DefaultConfigPath());
            if (saved != null)
            {
                CopyParams(saved, _params);
                AppendLog("已载入参数：" + SlagParams.DefaultConfigPath());
            }

            _editor.Bind(_params);
            _editor.RefreshValues(_params);
        }

        // ==================== 界面 ====================

        private void BuildUi()
        {
            // ---- 图表 ----
            _chart = new CurveChart();
            _chart.Dock = DockStyle.Fill;

            // ---- 日志 ----
            _log = new TextBox();
            _log.Multiline = true;
            _log.ReadOnly = true;
            _log.ScrollBars = ScrollBars.Vertical;
            _log.Dock = DockStyle.Fill;
            _log.BackColor = Color.FromArgb(252, 252, 250);
            _log.Font = new Font("Consolas", 9f);
            _log.BorderStyle = BorderStyle.None;

            var splitRight = new SplitContainer();
            splitRight.Dock = DockStyle.Fill;
            splitRight.Orientation = Orientation.Horizontal;
            splitRight.Size = new Size(1000, 720);        // 先给尺寸，否则设 SplitterDistance 会越界
            splitRight.Panel1MinSize = 150;
            splitRight.Panel2MinSize = 55;
            splitRight.SplitterWidth = 5;
            try { splitRight.SplitterDistance = 520; } catch { }
            splitRight.Panel1.Controls.Add(_chart);
            splitRight.Panel2.Controls.Add(_log);

            // ---- 参数 ----
            _editor = new ParamEditor();
            _editor.Dock = DockStyle.Fill;

            var splitMain = new SplitContainer();
            splitMain.Dock = DockStyle.Fill;
            splitMain.Orientation = Orientation.Vertical;
            splitMain.Size = new Size(1300, 720);         // 同上
            splitMain.Panel1MinSize = 200;
            splitMain.Panel2MinSize = 400;
            splitMain.SplitterWidth = 5;
            splitMain.FixedPanel = FixedPanel.Panel1;
            try { splitMain.SplitterDistance = 282; } catch { }
            splitMain.Panel1.Controls.Add(_editor);
            splitMain.Panel2.Controls.Add(splitRight);

            // ---- 工具条 ----
            ToolStrip ts = new ToolStrip();
            ts.GripStyle = ToolStripGripStyle.Hidden;
            ts.RenderMode = ToolStripRenderMode.System;
            ts.Padding = new Padding(4, 2, 4, 2);
            ts.Font = new Font("Microsoft YaHei", 9f);

            ToolStripButton btnOpen = new ToolStripButton("打开文件");
            btnOpen.DisplayStyle = ToolStripItemDisplayStyle.Text;
            btnOpen.Click += BtnOpen_Click;

            _btnCalc = new ToolStripButton("重新计算 (F5)");
            _btnCalc.DisplayStyle = ToolStripItemDisplayStyle.Text;
            _btnCalc.Click += BtnCalc_Click;

            _btnCsv = new ToolStripButton("导出 CSV");
            _btnCsv.DisplayStyle = ToolStripItemDisplayStyle.Text;
            _btnCsv.Click += BtnCsv_Click;

            _btnPng = new ToolStripButton("导出 PNG");
            _btnPng.DisplayStyle = ToolStripItemDisplayStyle.Text;
            _btnPng.Click += BtnPng_Click;

            ToolStripButton btnBench = new ToolStripButton("标定基准线");
            btnBench.DisplayStyle = ToolStripItemDisplayStyle.Text;
            btnBench.ToolTipText = "读 ResultData 最近 N 炉的喷溅标记，用音频重算并得出化渣基准线";
            btnBench.Click += BtnBench_Click;

            ToolStripButton btnSaveCfg = new ToolStripButton("保存参数");
            btnSaveCfg.DisplayStyle = ToolStripItemDisplayStyle.Text;
            btnSaveCfg.Click += BtnSaveCfg_Click;

            ToolStripButton btnLoadCfg = new ToolStripButton("载入参数");
            btnLoadCfg.DisplayStyle = ToolStripItemDisplayStyle.Text;
            btnLoadCfg.Click += BtnLoadCfg_Click;

            ToolStripLabel lbFile = new ToolStripLabel("炉次：");
            lbFile.ForeColor = Color.FromArgb(90, 90, 90);

            _cboFiles = new ToolStripComboBox();
            _cboFiles.DropDownStyle = ComboBoxStyle.DropDownList;
            _cboFiles.Width = 340;
            _cboFiles.SelectedIndexChanged += CboFiles_SelectedIndexChanged;

            ts.Items.Add(btnOpen);
            ts.Items.Add(new ToolStripSeparator());
            ts.Items.Add(lbFile);
            ts.Items.Add(_cboFiles);
            ts.Items.Add(new ToolStripSeparator());
            ts.Items.Add(_btnCalc);
            ts.Items.Add(new ToolStripSeparator());
            ts.Items.Add(_btnCsv);
            ts.Items.Add(_btnPng);
            ts.Items.Add(new ToolStripSeparator());
            ts.Items.Add(btnBench);
            ts.Items.Add(new ToolStripSeparator());
            ts.Items.Add(btnSaveCfg);
            ts.Items.Add(btnLoadCfg);

            // ---- 状态栏 ----
            StatusStrip ss = new StatusStrip();
            ss.Font = new Font("Microsoft YaHei", 9f);
            _status = new ToolStripStatusLabel("就绪");
            _status.Spring = true;
            _status.TextAlign = ContentAlignment.MiddleLeft;
            ss.Items.Add(_status);

            // 停靠顺序：Fill 先加，Top/Bottom 后加
            Controls.Add(splitMain);
            Controls.Add(ts);
            Controls.Add(ss);

            KeyDown += FrmMain_KeyDown;
            FormClosing += FrmMain_FormClosing;
        }

        private void FrmMain_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.F5) { BeginCalc(); e.Handled = true; }
        }

        private void FrmMain_FormClosing(object sender, FormClosingEventArgs e)
        {
            try
            {
                _editor.ApplyTo(_params);
                _params.Save(SlagParams.DefaultConfigPath());
            }
            catch { }
        }

        // ==================== 打开 / 计算 ====================

        private void BtnOpen_Click(object sender, EventArgs e)
        {
            using (OpenFileDialog dlg = new OpenFileDialog())
            {
                dlg.Title = "选择炉次音频文件（可多选）";
                dlg.Filter = "音频数据 (*.txt;*.csv)|*.txt;*.csv|文本文件 (*.txt)|*.txt|所有文件 (*.*)|*.*";
                dlg.Multiselect = true;
                try
                {
                    if (!string.IsNullOrEmpty(_params.DataDir) && Directory.Exists(_params.DataDir))
                        dlg.InitialDirectory = _params.DataDir;
                }
                catch { }

                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                LoadFiles(dlg.FileNames);
            }
        }

        private void LoadFiles(string[] files)
        {
            if (files == null || files.Length == 0) return;

            _files = files;
            _suppressCombo = true;
            _cboFiles.Items.Clear();
            for (int i = 0; i < files.Length; i++)
                _cboFiles.Items.Add(Path.GetFileName(files[i]));
            _suppressCombo = false;

            _cboFiles.SelectedIndex = 0;
        }

        private void CboFiles_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (_suppressCombo) return;
            int idx = _cboFiles.SelectedIndex;
            if (idx < 0 || idx >= _files.Length) return;
            _index = idx;
            BeginCalc();
        }

        private void BtnCalc_Click(object sender, EventArgs e)
        {
            BeginCalc();
        }

        private async void BeginCalc()
        {
            if (_busy) return;
            if (_index < 0 || _index >= _files.Length)
            {
                _status.Text = "先打开一个炉次文件。";
                return;
            }

            List<string> errs = _editor.ApplyTo(_params);
            if (errs.Count > 0)
            {
                MessageBox.Show(this, string.Join("\r\n", errs.ToArray()), "参数有误",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            string path = _files[_index];
            SlagParams snap = _params.Clone();     // 标定值 RefOverride 在参数里，跟着一起过去

            SetBusy(true, "正在计算：" + Path.GetFileName(path) + " …");

            DateTime t0 = DateTime.Now;
            try
            {
                SlagResult res = null;
                string logText = null;

                await Task.Run(delegate
                {
                    res = SlagAnalyzer.Analyze(path, snap, out logText);
                });

                _result = res;
                _chart.SetData(res, _params);

                _log.Clear();
                AppendLog(string.Format(CultureInfo.InvariantCulture,
                    "========== {0} ==========", Path.GetFileName(path)));
                AppendLog(logText);

                double ms = (DateTime.Now - t0).TotalMilliseconds;
                _status.Text = string.Format(CultureInfo.InvariantCulture,
                    "{0}   {1} 帧   {2:0.00} min   耗时 {3:0} ms   {4}",
                    Path.GetFileName(path), res.Frames, res.DurationMin, ms, res.BandsSrc);
            }
            catch (Exception ex)
            {
                _result = null;
                _chart.SetData(null, _params);
                _log.Clear();
                AppendLog("计算失败：" + ex.Message);
                AppendLog(ex.ToString());
                _status.Text = "计算失败：" + ex.Message;
                MessageBox.Show(this, ex.Message, "计算失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                SetBusy(false, null);
            }
        }

        /// <summary>
        /// 标定化渣基准线：读 ResultData 最近 N 炉的喷溅标记，用音频重算 R′ 后取均值 × CRef。
        /// 结果写回参数「标定值」，>0 时计算直接用它。
        /// </summary>
        private async void BtnBench_Click(object sender, EventArgs e)
        {
            if (_busy) return;

            List<string> errs = _editor.ApplyTo(_params);
            if (errs.Count > 0)
            {
                MessageBox.Show(this, string.Join("\r\n", errs.ToArray()), "参数有误",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            SlagParams snap = _params.Clone();
            SetBusy(true, "正在标定基准线（要读最近 " + snap.HeatCount + " 炉音频，约 1 分钟）…");

            try
            {
                double bench = 0.0;
                string logText = null;

                await Task.Run(delegate
                {
                    bench = SlagAnalyzer.Calibrate(snap, out logText);
                });

                _log.Clear();
                AppendLog("========== 化渣基准线标定 ==========");
                AppendLog(logText);

                if (bench <= 0)
                {
                    _status.Text = "标定失败";
                    MessageBox.Show(this, logText, "标定失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                _params.RefOverride = bench;
                _editor.RefreshValues(_params);

                _status.Text = string.Format(CultureInfo.InvariantCulture,
                    "标定完成：基准线 {0:0.00} dB，已写入『标定值』，点『重新计算 (F5)』生效", bench);
                AppendLog(string.Format(CultureInfo.InvariantCulture,
                    "已把 {0:0.00} 写入参数『标定值 (dB, 0自动)』，点『重新计算』生效。", bench));
            }
            catch (Exception ex)
            {
                _status.Text = "标定失败：" + ex.Message;
                _log.Clear();
                AppendLog("标定失败：" + ex.Message);
                MessageBox.Show(this, ex.Message, "标定失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                SetBusy(false, null);
            }
        }

        private void SetBusy(bool busy, string msg)
        {
            _busy = busy;
            UseWaitCursor = busy;
            _btnCalc.Enabled = !busy;
            _btnCsv.Enabled = !busy;
            _btnPng.Enabled = !busy;
            _cboFiles.Enabled = !busy;
            if (!string.IsNullOrEmpty(msg)) _status.Text = msg;
            Application.DoEvents();
        }

        private void AppendLog(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            _log.AppendText(text.Replace("\n", "\r\n").Replace("\r\r\n", "\r\n"));
            if (!text.EndsWith("\n")) _log.AppendText("\r\n");
        }

        // ==================== 导出 ====================

        private void BtnCsv_Click(object sender, EventArgs e)
        {
            if (_result == null) { MessageBox.Show(this, "还没有计算结果。"); return; }

            using (SaveFileDialog dlg = new SaveFileDialog())
            {
                dlg.Title = "导出特征 CSV";
                dlg.Filter = "CSV 文件 (*.csv)|*.csv";
                dlg.FileName = _result.HeatName + "_features.csv";
                if (dlg.ShowDialog(this) != DialogResult.OK) return;

                try
                {
                    CsvExport.Save(dlg.FileName, _result);
                    _status.Text = "已导出：" + dlg.FileName;
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, ex.Message, "导出失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        private void BtnPng_Click(object sender, EventArgs e)
        {
            if (_result == null) { MessageBox.Show(this, "还没有计算结果。"); return; }

            using (SaveFileDialog dlg = new SaveFileDialog())
            {
                dlg.Title = "导出渣厚曲线图";
                dlg.Filter = "PNG 图片 (*.png)|*.png";
                dlg.FileName = _result.HeatName + "_渣厚曲线.png";
                if (dlg.ShowDialog(this) != DialogResult.OK) return;

                try
                {
                    int w = Math.Max(900, _chart.Width);
                    int h = Math.Max(520, _chart.Height);

                    using (Bitmap bmp = new Bitmap(w, h))
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        PlotRenderer.Draw(g, new Rectangle(0, 0, w, h), _result, _params,
                            _chart.ViewX0, _chart.ViewX1, false, Point.Empty);
                        bmp.Save(dlg.FileName, ImageFormat.Png);
                    }
                    _status.Text = "已导出：" + dlg.FileName;
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, ex.Message, "导出失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        // ==================== 参数存取 ====================

        private void BtnSaveCfg_Click(object sender, EventArgs e)
        {
            using (SaveFileDialog dlg = new SaveFileDialog())
            {
                dlg.Title = "保存参数";
                dlg.Filter = "参数文件 (*.xml)|*.xml";
                dlg.FileName = "SlagParams.xml";
                if (dlg.ShowDialog(this) != DialogResult.OK) return;

                try
                {
                    List<string> errs = _editor.ApplyTo(_params);
                    if (errs.Count > 0)
                    {
                        MessageBox.Show(this, string.Join("\r\n", errs.ToArray()), "参数有误",
                            MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    _params.Save(dlg.FileName);
                    _status.Text = "参数已保存：" + dlg.FileName;
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, ex.Message, "保存失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        private void BtnLoadCfg_Click(object sender, EventArgs e)
        {
            using (OpenFileDialog dlg = new OpenFileDialog())
            {
                dlg.Title = "载入参数";
                dlg.Filter = "参数文件 (*.xml)|*.xml|所有文件 (*.*)|*.*";
                if (dlg.ShowDialog(this) != DialogResult.OK) return;

                SlagParams p = SlagParams.Load(dlg.FileName);
                if (p == null)
                {
                    MessageBox.Show(this, "这个 xml 读不出来，可能不是本工具保存的参数文件。",
                        "载入失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }

                CopyParams(p, _params);
                _editor.RefreshValues(_params);
                _chart.RefreshParams(_params);
                _status.Text = "参数已载入：" + dlg.FileName;
            }
        }

        /// <summary>把 src 的每个公共字段复制到 dst（保持 dst 实例不变，界面绑定才不会断）。</summary>
        private static void CopyParams(SlagParams src, SlagParams dst)
        {
            var fields = typeof(SlagParams).GetFields(
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);

            for (int i = 0; i < fields.Length; i++)
            {
                if (fields[i].IsStatic || fields[i].IsInitOnly) continue;
                fields[i].SetValue(dst, fields[i].GetValue(src));
            }
        }
    }
}
