using System;
using System.Drawing;
using System.Windows.Forms;
using RamonSlagCurve.Core;

namespace RamonSlagCurve.UI
{
    /// <summary>
    /// 「频谱 6 线」页控件：上图三条频带能量 E、下图三条 R，共享时间轴。
    ///
    /// 交互与主图 CurveChart 保持一致：
    ///   滚轮缩放 / 左键拖动 / 双击复位 / 十字光标读值
    /// 绘制逻辑在 SpectrumRenderer，本类只管视图范围与鼠标。
    /// </summary>
    public class SpectrumChart : Control
    {
        // 与 SpectrumRenderer.Draw 里的留白保持一致，否则缩放比例会偏
        private const int MarginLeft = 66;
        private const int MarginTop = 34;
        private const int MarginRight = 14;
        private const int MarginBottom = 32;

        private SlagResult _res;
        private SlagParams _par = new SlagParams();

        private double _x0;
        private double _x1;
        private bool _hasView;

        private Point _cursor;
        private bool _tracking;
        private bool _dragging;
        private int _dragStartX;
        private double _dragX0;
        private double _dragX1;

        public SpectrumChart()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint
                     | ControlStyles.OptimizedDoubleBuffer
                     | ControlStyles.UserPaint
                     | ControlStyles.ResizeRedraw, true);
            BackColor = Color.White;
            Cursor = Cursors.Cross;
        }

        public double ViewX0 { get { return _x0; } }
        public double ViewX1 { get { return _x1; } }

        /// <summary>换数据后调用；把主图的视图范围一起带过来，两页缩放同步。</summary>
        public void SetData(SlagResult res, SlagParams par)
        {
            _res = res;
            if (par != null) _par = par;
            ResetView();
        }

        /// <summary>用外部指定的视图范围（与主图同步）。</summary>
        public void SetView(double x0, double x1)
        {
            if (x1 <= x0) { ResetView(); return; }
            _x0 = x0;
            _x1 = x1;
            _hasView = true;
            ClampView();
            Invalidate();
        }

        public void ResetView()
        {
            _hasView = false;

            if (_res != null && _res.T != null && _res.T.Length > 0)
            {
                _x0 = _par.XMin;
                _x1 = _par.XMax > 0 ? _par.XMax : _res.T[_res.T.Length - 1];
                if (_x1 <= _x0) _x1 = _x0 + Math.Max(1.0, _res.DurationMin);
                _hasView = true;
            }
            Invalidate();
        }

        public void RefreshParams(SlagParams par)
        {
            if (par == null) return;
            _par = par;
            ResetView();
        }

        private Rectangle PlotRect()
        {
            int w = Math.Max(1, ClientSize.Width - MarginLeft - MarginRight);
            int h = Math.Max(1, ClientSize.Height - MarginTop - MarginBottom);
            return new Rectangle(MarginLeft, MarginTop, w, h);
        }

        private void ClampView()
        {
            if (_res == null || _res.T == null || _res.T.Length == 0) return;

            double total = _res.T[_res.T.Length - 1];
            double minSpan = 0.2;
            double maxSpan = Math.Max(1.0, total * 1.2);

            double span = _x1 - _x0;
            if (span < minSpan)
            {
                double c = (_x0 + _x1) * 0.5;
                _x0 = c - minSpan * 0.5;
                _x1 = c + minSpan * 0.5;
                span = minSpan;
            }
            if (span > maxSpan)
            {
                double c = (_x0 + _x1) * 0.5;
                _x0 = c - maxSpan * 0.5;
                _x1 = c + maxSpan * 0.5;
            }

            double slack = (_x1 - _x0) * 0.2;
            if (_x1 < -slack) { _x1 = -slack; _x0 = _x1 - span; }
            if (_x0 > total + slack) { _x0 = total + slack; _x1 = _x0 + span; }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            SpectrumRenderer.Draw(e.Graphics, ClientRectangle, _res, _par, _x0, _x1, _tracking, _cursor);
            base.OnPaint(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            _cursor = e.Location;
            _tracking = true;

            if (_dragging && _hasView)
            {
                Rectangle plot = PlotRect();
                int dx = e.X - _dragStartX;
                double span = _dragX1 - _dragX0;
                double shift = -dx * span / Math.Max(1, plot.Width);
                _x0 = _dragX0 + shift;
                _x1 = _dragX1 + shift;
                ClampView();
            }

            Invalidate();
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _tracking = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && _hasView)
            {
                _dragging = true;
                _dragStartX = e.X;
                _dragX0 = _x0;
                _dragX1 = _x1;
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            _dragging = false;
            base.OnMouseUp(e);
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            ResetView();
            base.OnMouseDoubleClick(e);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (!_hasView)
            {
                base.OnMouseWheel(e);
                return;
            }

            double span = _x1 - _x0;
            double k = e.Delta > 0 ? 0.82 : 1.0 / 0.82;
            double newSpan = span * k;

            Rectangle plot = PlotRect();
            double ratio = (e.X - plot.Left) / (double)Math.Max(1, plot.Width);
            if (ratio < 0) ratio = 0;
            if (ratio > 1) ratio = 1;

            double center = _x0 + ratio * span;
            _x0 = center - ratio * newSpan;
            _x1 = _x0 + newSpan;

            ClampView();
            Invalidate();
            base.OnMouseWheel(e);
        }
    }
}
