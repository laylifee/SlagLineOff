using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using RamonSlagCurve.Core;

namespace RamonSlagCurve.UI
{
    /// <summary>
    /// 渣厚曲线绘制器。
    ///
    /// 单独抽成静态类，是因为要画两处：屏幕上的 CurveChart，和导出的 PNG。
    /// 两处走同一份代码，导出的图和界面看到的完全一致。
    ///
    /// 画面元素与 py 版第 3 张子图对应：
    ///   浅灰原始曲线 + 绿色平滑渣厚曲线 + 黑色返干线（阶梯）
    ///   + 灰色虚线化渣基准 + 灰色点线喷溅线 + 开吹前 2 分钟灰底
    /// </summary>
    public static class PlotRenderer
    {
        // ---- 配色 ----
        private static readonly Color ColBg = Color.White;
        private static readonly Color ColBorder = Color.FromArgb(178, 178, 178);
        private static readonly Color ColGrid = Color.FromArgb(232, 232, 232);
        private static readonly Color ColAxisText = Color.FromArgb(70, 70, 70);
        private static readonly Color ColRaw = Color.FromArgb(206, 206, 206);
        private static readonly Color ColThick = Color.FromArgb(2, 116, 59);      // #02743B
        private static readonly Color ColDry = Color.FromArgb(23, 23, 23);       // #171717
        private static readonly Color ColRef = Color.FromArgb(82, 82, 91);       // #52525B
        private static readonly Color ColShade = Color.FromArgb(242, 242, 244);
        private static readonly Color ColCursor = Color.FromArgb(150, 120, 120, 120);

        // ---- 字体（进程级复用，不释放）----
        private static readonly Font FontTitle = CreateFont(10.5f, FontStyle.Bold);
        private static readonly Font FontAxis = CreateFont(8.5f, FontStyle.Regular);
        private static readonly Font FontTick = CreateFont(8.0f, FontStyle.Regular);
        private static readonly Font FontLegend = CreateFont(8.0f, FontStyle.Regular);
        private static readonly Font FontHint = CreateFont(9.5f, FontStyle.Regular);

        // ---- 画刷（同上，静态复用，避免每次 OnPaint 都 new 一堆 GDI 对象）----
        private static readonly SolidBrush BrAxisText = new SolidBrush(ColAxisText);
        private static readonly SolidBrush BrTitle = new SolidBrush(Color.FromArgb(40, 40, 40));
        private static readonly SolidBrush BrSub = new SolidBrush(Color.FromArgb(120, 120, 120));
        private static readonly SolidBrush BrHint = new SolidBrush(Color.FromArgb(140, 140, 140));
        private static readonly SolidBrush BrLabel = new SolidBrush(Color.FromArgb(60, 60, 60));

        /// <summary>安全创建字体：缺字体时退回默认字体。</summary>
        private static Font CreateFont(float size, FontStyle style)
        {
            try
            {
                var f = new Font("Microsoft YaHei", size, style);
                if (f.Name == "Microsoft YaHei") return f;
                f.Dispose();
            }
            catch { }
            return new Font(FontFamily.GenericSansSerif, size, style);
        }

        /// <summary>
        /// 绘制整张图。
        /// </summary>
        /// <param name="g">绘图对象</param>
        /// <param name="rc">可用区域（控件客户区或位图区域）</param>
        /// <param name="res">分析结果，null 时只画提示文字</param>
        /// <param name="par">参数（用于阴影、线开关、Y 轴手动范围）</param>
        /// <param name="x0">X 轴左端（min）</param>
        /// <param name="x1">X 轴右端（min）</param>
        /// <param name="hasCursor">是否画十字光标</param>
        /// <param name="cursor">光标屏幕坐标</param>
        public static void Draw(Graphics g, Rectangle rc, SlagResult res, SlagParams par,
                                double x0, double x1, bool hasCursor, Point cursor)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(ColBg);

            if (res == null || res.T == null || res.T.Length == 0)
            {
                string hint = "点左上角『打开文件』选择 Data\\OrgData 下的 txt 炉次数据";
                SizeF sz = g.MeasureString(hint, FontHint);
                g.DrawString(hint, FontHint, BrHint,
                    rc.Left + (rc.Width - sz.Width) / 2f, rc.Top + (rc.Height - sz.Height) / 2f);
                return;
            }

            Rectangle plot = new Rectangle(rc.Left + 66, rc.Top + 38, rc.Width - 66 - 20, rc.Height - 38 - 48);
            if (plot.Width < 60 || plot.Height < 50) return;

            // ---- 轴范围 ----
            if (x1 <= x0)
            {
                x0 = par.XMin;
                x1 = res.T[res.T.Length - 1];
                if (x1 <= x0) x1 = x0 + 1.0;
            }

            double yMin, yMax;
            CalcYRange(res, par, out yMin, out yMax);

            Func<double, float> fx = delegate(double t)
            {
                return (float)(plot.Left + (t - x0) / (x1 - x0) * plot.Width);
            };
            Func<double, float> fy = delegate(double v)
            {
                return (float)(plot.Top + (yMax - v) / (yMax - yMin) * plot.Height);
            };

            // ---- 网格 ----
            using (var penGrid = new Pen(ColGrid, 1f))
            {
                double yStep = NiceStep(yMax - yMin, 6);
                double yStart = Math.Ceiling(yMin / yStep) * yStep;
                for (double v = yStart; v <= yMax + 1e-9; v += yStep)
                {
                    float yy = fy(v);
                    if (yy < plot.Top - 0.5f || yy > plot.Bottom + 0.5f) continue;
                    g.DrawLine(penGrid, plot.Left, yy, plot.Right, yy);
                }

                double xStep = NiceStep(x1 - x0, 8);
                double xStart = Math.Ceiling(x0 / xStep) * xStep;
                for (double v = xStart; v <= x1 + 1e-9; v += xStep)
                {
                    float xx = fx(v);
                    if (xx < plot.Left - 0.5f || xx > plot.Right + 0.5f) continue;
                    g.DrawLine(penGrid, xx, plot.Top, xx, plot.Bottom);
                }
            }

            // ---- 开吹 / 加灰阶段灰底 ----
            float shadeX = fx(Math.Min(par.TLimeEndMin, x1));
            if (shadeX > plot.Left)
            {
                using (var br = new SolidBrush(ColShade))
                    g.FillRectangle(br, plot.Left, plot.Top, shadeX - plot.Left, plot.Height);
            }

            // ---- 曲线 ----
            Region oldClip = g.Clip;
            g.SetClip(plot, CombineMode.Intersect);

            // 原始渣厚曲线
            if (par.ShowRaw && res.RPrime != null)
            {
                using (var pen = new Pen(ColRaw, 0.8f))
                    DrawSeries(g, res.T, res.RPrime, x0, x1, plot, fy, pen);
            }

            // 平滑渣厚曲线
            if (res.RPrimeSmooth != null)
            {
                using (var pen = new Pen(ColThick, 2.0f))
                {
                    pen.LineJoin = LineJoin.Round;
                    DrawSeries(g, res.T, res.RPrimeSmooth, x0, x1, plot, fy, pen);
                }
            }

            // 喷溅线 / 化渣基准
            if (par.ShowRefLine)
            {
                float ys = fy(res.Spray);
                if (ys >= plot.Top - 1 && ys <= plot.Bottom + 1)
                {
                    using (var pen = new Pen(ColRef, 1.2f))
                    {
                        pen.DashStyle = DashStyle.Dot;
                        g.DrawLine(pen, plot.Left, ys, plot.Right, ys);
                    }
                }

                float yr = fy(res.Ref);
                if (yr >= plot.Top - 1 && yr <= plot.Bottom + 1)
                {
                    using (var pen = new Pen(ColRef, 1.3f))
                    {
                        pen.DashStyle = DashStyle.Dash;
                        g.DrawLine(pen, plot.Left, yr, plot.Right, yr);
                    }
                }
            }

            // 返干线（阶梯：只有两段水平 + 一个竖直跳变）
            if (par.ShowDryLine && res.DryLine != null && res.DryLine.Length > 0)
            {
                using (var pen = new Pen(ColDry, 2.0f))
                    DrawStep(g, res.T, res.DryLine, x0, x1, plot, fx, fy, pen);
            }

            g.Clip = oldClip;
            oldClip.Dispose();

            // ---- 边框 ----
            using (var pen = new Pen(ColBorder, 1f))
                g.DrawRectangle(pen, plot);

            // ---- 刻度与标签 ----
            DrawAxes(g, plot, x0, x1, yMin, yMax, fx, fy);

            // ---- 图例 ----
            DrawLegend(g, plot, res, par);

            // ---- 标题 ----
            string title = string.Format(CultureInfo.InvariantCulture,
                "渣厚曲线 R′   {0}", res.HeatName);
            g.DrawString(title, FontTitle, BrTitle, rc.Left + 12, rc.Top + 8);

            string sub = string.Format(CultureInfo.InvariantCulture,
                "频带 {0}（{1}）  渣厚用第 {2} 段  返干线用第 {3} 段   L0={4:0.00}  Δ={5:0.00}  喷溅={6:0.00}  基准={7:0.00}",
                BandsText(res.Bands), res.BandsSrc,
                res.IThick + 1, res.IDry + 1,
                res.L0, res.Delta, res.Spray, res.Ref);
            g.DrawString(sub, FontAxis, BrSub, rc.Left + 12, rc.Top + 22);

            // ---- 十字光标 ----
            if (hasCursor && plot.Contains(cursor))
            {
                using (var pen = new Pen(ColCursor, 1f))
                {
                    pen.DashStyle = DashStyle.Dot;
                    g.DrawLine(pen, cursor.X, plot.Top, cursor.X, plot.Bottom);
                    g.DrawLine(pen, plot.Left, cursor.Y, plot.Right, cursor.Y);
                }

                double tv = x0 + (cursor.X - plot.Left) * (x1 - x0) / plot.Width;
                double vv = yMax - (cursor.Y - plot.Top) * (yMax - yMin) / plot.Height;

                int idx = NearestIndex(res.T, tv);
                string txt;
                if (idx >= 0)
                {
                    txt = string.Format(CultureInfo.InvariantCulture,
                        "t = {0:0.00} min   光标 {1:0.00} dB   渣厚 {2:0.00} dB",
                        res.T[idx], vv, res.RPrimeSmooth != null ? res.RPrimeSmooth[idx] : res.RPrime[idx]);
                }
                else
                {
                    txt = string.Format(CultureInfo.InvariantCulture, "t = {0:0.00} min   {1:0.00} dB", tv, vv);
                }

                SizeF sz = g.MeasureString(txt, FontTick);
                float bx = cursor.X + 12;
                float by = plot.Top + 8;
                if (bx + sz.Width + 10 > plot.Right) bx = cursor.X - sz.Width - 18;
                using (var br = new SolidBrush(Color.FromArgb(240, 255, 255, 255)))
                    g.FillRectangle(br, bx - 4, by - 2, sz.Width + 8, sz.Height + 4);
                using (var pen = new Pen(Color.FromArgb(200, 200, 200)))
                    g.DrawRectangle(pen, bx - 4, by - 2, sz.Width + 8, sz.Height + 4);
                g.DrawString(txt, FontTick, BrLabel, bx, by);
            }
        }

        /// <summary>算纵轴范围：自动 = 数据 + 三条线的极值，留出和 py 一样的余量。</summary>
        public static void CalcYRange(SlagResult res, SlagParams par, out double yMin, out double yMax)
        {
            if (!par.YAuto)
            {
                yMin = par.YMin;
                yMax = par.YMax;
                if (yMax <= yMin) { yMin = yMin - 1; yMax = yMin + 2; }
                return;
            }

            double lo = double.MaxValue, hi = double.MinValue;

            if (res.RPrimeSmooth != null)
            {
                for (int i = 0; i < res.RPrimeSmooth.Length; i++)
                {
                    double v = res.RPrimeSmooth[i];
                    if (double.IsNaN(v) || double.IsInfinity(v)) continue;
                    if (v < lo) lo = v;
                    if (v > hi) hi = v;
                }
            }

            // 返干线（可能不画）：把它的上下沿也纳入 Y 轴范围
            if (res.DryLine != null)
            {
                for (int i = 0; i < res.DryLine.Length; i++)
                {
                    double v = res.DryLine[i];
                    if (double.IsNaN(v) || double.IsInfinity(v)) continue;
                    if (v < lo) lo = v;
                    if (v > hi) hi = v;
                }
            }
            lo = Math.Min(lo, Math.Min(res.Ref, res.Spray));
            hi = Math.Max(hi, Math.Max(res.Ref, res.Spray));

            if (lo > hi) { lo = -1; hi = 1; }

            yMin = lo - 1.0;
            yMax = hi + 0.5;

            // 防止数据几乎是一条直线时 Y 轴过窄
            if (yMax - yMin < 1.0)
            {
                double c = (yMax + yMin) * 0.5;
                yMin = c - 0.5;
                yMax = c + 0.5;
            }
        }

        private static void DrawSeries(Graphics g, double[] t, double[] v, double x0, double x1,
                                       Rectangle plot, Func<double, float> fy, Pen pen)
        {
            int n = t.Length;
            if (v == null || v.Length < n) return;

            var pts = new List<PointF>(n);
            for (int i = 0; i < n; i++)
            {
                double tt = t[i];
                if (tt < x0) continue;
                if (tt > x1) break;

                double vv = v[i];
                if (double.IsNaN(vv) || double.IsInfinity(vv)) continue;

                float py = fy(vv);
                if (py < -100000f) py = -100000f;
                if (py > 100000f) py = 100000f;

                float px = (float)(plot.Left + (tt - x0) / (x1 - x0) * plot.Width);
                pts.Add(new PointF(px, py));
            }

            if (pts.Count >= 2) g.DrawLines(pen, pts.ToArray());
            else if (pts.Count == 1) g.DrawLine(pen, pts[0], pts[0]);
        }

        /// <summary>画阶梯线：逐帧水平段 + 值变化处的竖直段。</summary>
        private static void DrawStep(Graphics g, double[] t, double[] v, double x0, double x1,
                                     Rectangle plot, Func<double, float> fx, Func<double, float> fy, Pen pen)
        {
            int n = t.Length;
            if (v == null || v.Length < n || n == 0) return;

            var pts = new List<PointF>(n * 2);
            double prevV = double.NaN;

            for (int i = 0; i < n; i++)
            {
                double tt = t[i];
                if (tt < x0) continue;
                if (tt > x1) break;

                float xx = fx(tt);
                float yy = fy(v[i]);

                if (!double.IsNaN(prevV) && Math.Abs(v[i] - prevV) > 1e-9)
                {
                    pts.Add(new PointF(xx, fy(prevV)));
                    pts.Add(new PointF(xx, yy));
                }
                else
                {
                    pts.Add(new PointF(xx, yy));
                }

                prevV = v[i];
            }

            if (pts.Count >= 2) g.DrawLines(pen, pts.ToArray());
        }

        private static void DrawAxes(Graphics g, Rectangle plot, double x0, double x1,
                                     double yMin, double yMax, Func<double, float> fx, Func<double, float> fy)
        {
            using (var penAxis = new Pen(ColAxisText, 1f))
            {
                // X 轴
                g.DrawLine(penAxis, plot.Left, plot.Bottom, plot.Right, plot.Bottom);
                double xStep = NiceStep(x1 - x0, 8);
                double xStart = Math.Ceiling(x0 / xStep) * xStep;
                for (double v = xStart; v <= x1 + 1e-9; v += xStep)
                {
                    float xx = fx(v);
                    if (xx < plot.Left - 0.5f || xx > plot.Right + 0.5f) continue;
                    g.DrawLine(penAxis, xx, plot.Bottom, xx, plot.Bottom + 4);

                    string s = (xStep < 1.0)
                        ? v.ToString("0.0#", CultureInfo.InvariantCulture)
                        : v.ToString("0.#", CultureInfo.InvariantCulture);
                    SizeF sz = g.MeasureString(s, FontTick);
                    g.DrawString(s, FontTick, BrAxisText, xx - sz.Width / 2f, plot.Bottom + 5);
                }

                // Y 轴
                g.DrawLine(penAxis, plot.Left, plot.Top, plot.Left, plot.Bottom);
                double yStep = NiceStep(yMax - yMin, 6);
                double yStart = Math.Ceiling(yMin / yStep) * yStep;
                for (double v = yStart; v <= yMax + 1e-9; v += yStep)
                {
                    float yy = fy(v);
                    if (yy < plot.Top - 0.5f || yy > plot.Bottom + 0.5f) continue;
                    g.DrawLine(penAxis, plot.Left - 4, yy, plot.Left, yy);

                    string s = v.ToString("0.##", CultureInfo.InvariantCulture);
                    SizeF sz = g.MeasureString(s, FontTick);
                    g.DrawString(s, FontTick, BrAxisText, plot.Left - 7 - sz.Width, yy - sz.Height / 2f);
                }

                // 轴标题
                string xl = "时间 / min";
                SizeF xls = g.MeasureString(xl, FontAxis);
                g.DrawString(xl, FontAxis, BrAxisText,
                    plot.Left + (plot.Width - xls.Width) / 2f, plot.Bottom + 20);

                string yl = "R′ / dB（越大越厚）";
                SizeF yls = g.MeasureString(yl, FontAxis);
                var st = g.Save();
                g.TranslateTransform(plot.Left - 46, plot.Top + (plot.Height + yls.Width) / 2f);
                g.RotateTransform(-90);
                g.DrawString(yl, FontAxis, BrAxisText, 0, 0);
                g.Restore(st);
            }
        }

        private static void DrawLegend(Graphics g, Rectangle plot, SlagResult res, SlagParams par)
        {
            var items = new List<string>();
            var colors = new List<Color>();
            var styles = new List<DashStyle>();

            items.Add("渣厚 R′"); colors.Add(ColThick); styles.Add(DashStyle.Solid);
            if (par.ShowDryLine && res.DryLine != null && res.DryLine.Length > 0)
            { items.Add("返干线"); colors.Add(ColDry); styles.Add(DashStyle.Solid); }
            if (par.ShowRefLine)
            {
                items.Add("化渣基准"); colors.Add(ColRef); styles.Add(DashStyle.Dash);
                items.Add("喷溅线"); colors.Add(ColRef); styles.Add(DashStyle.Dot);
            }

            float rowH = 15f;
            float boxW = 108f;
            float boxH = items.Count * rowH + 10f;
            float bx = plot.Right - boxW - 8;
            float by = plot.Top + 8;

            using (var br = new SolidBrush(Color.FromArgb(235, 255, 255, 255)))
                g.FillRectangle(br, bx, by, boxW, boxH);
            using (var pen = new Pen(Color.FromArgb(215, 215, 215)))
                g.DrawRectangle(pen, bx, by, boxW, boxH);

            for (int i = 0; i < items.Count; i++)
            {
                float y = by + 6 + i * rowH;
                using (var pen = new Pen(colors[i], 2f))
                {
                    pen.DashStyle = styles[i];
                    g.DrawLine(pen, bx + 8, y + 5, bx + 30, y + 5);
                }
                g.DrawString(items[i], FontLegend, BrLabel, bx + 35, y - 1);
            }
        }

        /// <summary>nice 步长：1 / 2 / 2.5 / 5 / 10 × 10^n。</summary>
        public static double NiceStep(double range, int target)
        {
            if (range <= 0 || double.IsNaN(range) || double.IsInfinity(range)) return 1.0;
            double raw = range / Math.Max(1, target);
            double mag = Math.Pow(10.0, Math.Floor(Math.Log10(raw)));
            double norm = raw / mag;

            double step;
            if (norm <= 1.0) step = 1.0;
            else if (norm <= 2.0) step = 2.0;
            else if (norm <= 2.5) step = 2.5;
            else if (norm <= 5.0) step = 5.0;
            else step = 10.0;

            return step * mag;
        }

        private static int NearestIndex(double[] t, double tv)
        {
            if (t == null || t.Length == 0) return -1;
            int lo = 0, hi = t.Length - 1;
            if (tv <= t[0]) return 0;
            if (tv >= t[hi]) return hi;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) / 2;
                if (t[mid] <= tv) lo = mid; else hi = mid;
            }
            return (tv - t[lo] <= t[hi] - tv) ? lo : hi;
        }

        private static string BandsText(double[][] bands)
        {
            if (bands == null) return "-";
            var sb = new System.Text.StringBuilder();
            for (int k = 0; k < bands.Length; k++)
            {
                if (k > 0) sb.Append("/");
                sb.AppendFormat(CultureInfo.InvariantCulture, "{0:0}-{1:0}", bands[k][0], bands[k][1]);
            }
            return sb.ToString();
        }
    }
}
