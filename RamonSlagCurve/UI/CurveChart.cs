using System;
using System.Drawing;
using System.Windows.Forms;
using RamonSlagCurve.Core;

namespace RamonSlagCurve.UI
{
    /// <summary>
    /// 渣厚曲线显示控件。
    ///
    /// 交互：
    ///   滚轮      —— 以鼠标位置为中心缩放时间轴
    ///   左键拖动  —— 左右平移
    ///   双击      —— 恢复默认视图
    ///   鼠标移动  —— 十字光标 + 该时刻数值
    ///
    /// 绘制逻辑全部在 PlotRenderer，本类只管视图范围和鼠标。
    /// </summary>
    public class CurveChart : Control
    {
        private const int MarginLeft = 66;
        private const int MarginTop = 38;
        private const int MarginRight = 20;
        private const int MarginBottom = 48;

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

        public CurveChart()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint
                     | ControlStyles.OptimizedDoubleBuffer
                     | ControlStyles.UserPaint
                     | ControlStyles.ResizeRedraw, true);
            BackColor = Color.White;
            Cursor = Cursors.Cross;
        }

        /// <summary>当前视图左端（min）。</summary>
        public double ViewX0 { get { return _x0; } }
        /// <summary>当前视图右端（min）。</summary>
        public double ViewX1 { get { return _x1; } }
        /// <summary>当前结果，可能为 null。</summary>
        public SlagResult Result { get { return _res; } }

        /// <summary>换数据后调用。</summary>
        public void SetData(SlagResult res, SlagParams par)
        {
            _res = res;
            if (par != null) _par = par;
            ResetView();
        }

        /// <summary>恢复默认视图。</summary>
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

        /// <summary>参数变了（比如改了 X 轴范围），刷新。</summary>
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

            // 允许最多往左溢出 20% 视图宽度
            double slack = (_x1 - _x0) * 0.2;
            if (_x1 < -slack) { _x1 = -slack; _x0 = _x1 - span; }
            if (_x0 > total + slack) { _x0 = total + slack; _x1 = _x0 + span; }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            PlotRenderer.Draw(e.Graphics, ClientRectangle, _res, _par, _x0, _x1, _tracking, _cursor);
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
