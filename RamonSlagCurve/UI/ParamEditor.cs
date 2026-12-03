using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Globalization;
using System.Reflection;
using System.Windows.Forms;
using RamonSlagCurve.Core;

namespace RamonSlagCurve.UI
{
    /// <summary>
    /// 参数编辑面板。
    ///
    /// 用反射自动按 SlagParams 的字段生成界面：
    ///   加 [Category] 分组、[ParamName] 显示中文名、[Description] 做悬停提示。
    /// 以后要加参数，只改 SlagParams 就行，这里不用动。
    ///
    /// 用法：
    ///   var ed = new ParamEditor();
    ///   ed.Dock = DockStyle.Fill;
    ///   ed.Bind(myParams);
    ///   ...
    ///   var errs = ed.ApplyTo(myParams);   // 读界面值写回参数
    /// </summary>
    public class ParamEditor : UserControl
    {
        private class FieldBinding
        {
            public FieldInfo Field;
            public Control Input;
        }

        private readonly List<FieldBinding> _bindings = new List<FieldBinding>();
        private readonly ToolTip _tip = new ToolTip();
        private readonly Font _rowFont = new Font("Microsoft YaHei", 8.5f);
        private readonly Font _catFont = new Font("Microsoft YaHei", 9f, FontStyle.Bold);

        private FlowLayoutPanel _flow;

        public ParamEditor()
        {
            BackColor = Color.FromArgb(250, 250, 251);
            Padding = new Padding(2);
            BuildShell();
        }

        private void BuildShell()
        {
            _flow = new FlowLayoutPanel();
            _flow.Dock = DockStyle.Fill;
            _flow.FlowDirection = FlowDirection.TopDown;
            _flow.WrapContents = false;
            _flow.AutoScroll = true;
            _flow.Padding = new Padding(4, 4, 4, 8);
            _flow.BackColor = Color.FromArgb(250, 250, 251);
            Controls.Add(_flow);
        }

        /// <summary>绑定参数对象并生成界面。</summary>
        public void Bind(SlagParams p)
        {
            _flow.SuspendLayout();

            // 清空
            while (_flow.Controls.Count > 0)
            {
                Control c = _flow.Controls[0];
                _flow.Controls.RemoveAt(0);
                c.Dispose();
            }
            _bindings.Clear();

            string curCat = null;
            FieldInfo[] fields = typeof(SlagParams).GetFields(BindingFlags.Public | BindingFlags.Instance);

            for (int i = 0; i < fields.Length; i++)
            {
                FieldInfo f = fields[i];
                if (f.IsStatic || f.IsInitOnly) continue;

                string cat = GetAttr<CategoryAttribute>(f, "Category", "其他");
                string name = GetAttr<ParamNameAttribute>(f, "Name", f.Name);
                string desc = GetAttr<DescriptionAttribute>(f, "Description", "");

                if (cat != curCat)
                {
                    curCat = cat;
                    _flow.Controls.Add(MakeCategoryLabel(cat));
                }

                Control input = MakeInput(f, p);
                _flow.Controls.Add(MakeRow(name, input, desc));

                var b = new FieldBinding();
                b.Field = f;
                b.Input = input;
                _bindings.Add(b);
            }

            _flow.ResumeLayout();
            _flow.PerformLayout();
        }

        /// <summary>把参数值刷新到界面（不触发事件）。</summary>
        public void RefreshValues(SlagParams p)
        {
            if (p == null) return;
            for (int i = 0; i < _bindings.Count; i++)
            {
                FieldBinding b = _bindings[i];
                object v = b.Field.GetValue(p);
                TextBox tb = b.Input as TextBox;
                CheckBox cb = b.Input as CheckBox;

                if (cb != null) { cb.Checked = v is bool && (bool)v; continue; }
                if (tb == null) continue;

                if (v is double)
                    tb.Text = ((double)v).ToString("0.####", CultureInfo.InvariantCulture);
                else if (v is float)
                    tb.Text = ((float)v).ToString("0.####", CultureInfo.InvariantCulture);
                else if (v is int)
                    tb.Text = ((int)v).ToString(CultureInfo.InvariantCulture);
                else
                    tb.Text = v == null ? "" : v.ToString();
            }
        }

        /// <summary>把界面值写回参数，返回错误列表（空表示全部合法）。</summary>
        public List<string> ApplyTo(SlagParams p)
        {
            var errors = new List<string>();
            if (p == null) return errors;

            for (int i = 0; i < _bindings.Count; i++)
            {
                FieldBinding b = _bindings[i];
                string name = GetAttr<ParamNameAttribute>(b.Field, "Name", b.Field.Name);

                CheckBox cb = b.Input as CheckBox;
                if (cb != null)
                {
                    b.Field.SetValue(p, cb.Checked);
                    continue;
                }

                TextBox tb = b.Input as TextBox;
                if (tb == null) continue;

                Type t = b.Field.FieldType;
                string txt = tb.Text.Trim();

                if (t == typeof(double))
                {
                    double v;
                    if (double.TryParse(txt, NumberStyles.Float, CultureInfo.InvariantCulture, out v))
                        b.Field.SetValue(p, v);
                    else
                        errors.Add("【" + name + "】不是合法数字：" + txt);
                }
                else if (t == typeof(int))
                {
                    int v;
                    if (int.TryParse(txt, NumberStyles.Integer, CultureInfo.InvariantCulture, out v))
                        b.Field.SetValue(p, v);
                    else
                        errors.Add("【" + name + "】不是合法整数：" + txt);
                }
                else
                {
                    b.Field.SetValue(p, txt);
                }
            }

            // 频带串的语义校验
            if (SlagParams.ParseBands(p.ManualBands) == null)
                errors.Add("【手动频带】格式应为 lo,hi;lo,hi;lo,hi，例如 400,500;550,700;700,850");
            if (SlagParams.ParseBands(p.BandEnergy) == null)
                errors.Add("【能量曲线频带】格式应为 lo,hi;lo,hi;lo,hi，例如 0,150;200,500;500,800");

            return errors;
        }

        // ---------------- 界面构造 ----------------

        private Control MakeCategoryLabel(string cat)
        {
            var p = new Panel();
            p.Width = 262;
            p.Height = 26;
            p.Margin = new Padding(0, 8, 0, 2);

            var lb = new Label();
            lb.Text = cat;
            lb.Font = _catFont;
            lb.ForeColor = Color.FromArgb(35, 82, 140);
            lb.AutoSize = false;
            lb.Left = 2;
            lb.Top = 4;
            lb.Width = 256;
            lb.Height = 18;
            lb.TextAlign = ContentAlignment.MiddleLeft;

            var line = new Panel();
            line.Left = 2;
            line.Top = 23;
            line.Width = 256;
            line.Height = 1;
            line.BackColor = Color.FromArgb(215, 220, 228);

            p.Controls.Add(lb);
            p.Controls.Add(line);
            return p;
        }

        private Control MakeInput(FieldInfo f, SlagParams p)
        {
            object v = f.GetValue(p);

            if (f.FieldType == typeof(bool))
            {
                var cb = new CheckBox();
                cb.Text = "";
                cb.Height = 20;
                cb.Checked = v is bool && (bool)v;
                return cb;
            }

            var tb = new TextBox();
            tb.BorderStyle = BorderStyle.FixedSingle;
            tb.Height = 21;

            if (v is double)
                tb.Text = ((double)v).ToString("0.####", CultureInfo.InvariantCulture);
            else if (v is int)
                tb.Text = ((int)v).ToString(CultureInfo.InvariantCulture);
            else
                tb.Text = v == null ? "" : v.ToString();

            return tb;
        }

        private Control MakeRow(string label, Control input, string tip)
        {
            var row = new Panel();
            row.Width = 262;
            row.Height = 25;
            row.Margin = new Padding(0, 1, 0, 1);

            var lb = new Label();
            lb.Text = label;
            lb.Font = _rowFont;
            lb.ForeColor = Color.FromArgb(60, 60, 60);
            lb.AutoSize = false;
            lb.Left = 2;
            lb.Top = 3;
            lb.Width = 118;
            lb.Height = 19;
            lb.TextAlign = ContentAlignment.MiddleLeft;

            input.Left = 122;
            input.Top = 1;
            input.Width = 136;
            if (!(input is CheckBox)) input.Font = _rowFont;
            if (input is CheckBox) input.Left = 122;

            row.Controls.Add(lb);
            row.Controls.Add(input);

            if (!string.IsNullOrEmpty(tip)) _tip.SetToolTip(row, tip);

            return row;
        }

        private static string GetAttr<T>(FieldInfo f, string prop, string fallback) where T : Attribute
        {
            object[] arr = f.GetCustomAttributes(typeof(T), true);
            if (arr == null || arr.Length == 0) return fallback;
            T a = (T)arr[0];

            PropertyInfo pi = typeof(T).GetProperty(prop);
            if (pi == null) return fallback;

            object val = pi.GetValue(a, null);
            string s = val as string;
            return string.IsNullOrEmpty(s) ? fallback : s;
        }
    }
}
