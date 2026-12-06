using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace JBPartition.App
{
    public class ThemedControl : Control
    {
        protected bool Hover, Down;
        public ThemedControl()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                     ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            Font = Theme.Ui;
            Cursor = Cursors.Default;
        }
        protected override void OnMouseEnter(EventArgs e) { Hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { Hover = false; Down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { Down = true; Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { Down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }
        protected Color Dim(Color c) => Enabled ? c : Palette.Blend(c, BgUnder, 0.45);
        protected Color BgUnder => Parent?.BackColor ?? Theme.P.Bg;

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { OnClick(EventArgs.Empty); e.Handled = true; }
            base.OnKeyDown(e);
        }
    }

    /// <summary>The ".btn" of the LAN Scanner: 28px, 6px radius, 1px border.</summary>
    public class FlatButton : ThemedControl
    {
        public bool Primary, Danger, ShowArrow;
        public FlatButton(string text = "")
        {
            Text = text; Height = Theme.S(28); TabStop = true;
        }
        public override Size GetPreferredSize(Size proposed)
        {
            var w = TextRenderer.MeasureText(Text, Font).Width + Theme.S(28) + (ShowArrow ? Theme.S(14) : 0);
            return new Size(Math.Max(w, Theme.S(64)), Theme.S(28));
        }
        public void Fit() { Size = GetPreferredSize(Size.Empty); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; Theme.Hq(g);
            g.Clear(BgUnder);
            var p = Theme.P;
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            Color fill = Primary ? p.Blonde : p.Field;
            Color border = Primary ? p.Blonde : (Hover && Enabled ? p.Muted : p.Line);
            Color text = Primary ? p.BlondeInk : Danger && Enabled ? p.Down : p.Text;
            if (Down && Enabled) fill = Palette.Blend(p.Text, fill, Primary ? 0.10 : 0.06);
            using (var path = Theme.Round(r, Theme.Sf(6)))
            using (var b = new SolidBrush(Dim(fill)))
            using (var pen = new Pen(Dim(border)))
            {
                g.FillPath(b, path); g.DrawPath(pen, path);
            }
            if (Focused && ShowFocusCues)
                using (var path = Theme.Round(new RectangleF(2, 2, Width - 5, Height - 5), Theme.Sf(5)))
                using (var pen = new Pen(p.Focus, Theme.Sf(1.5f))) g.DrawPath(pen, path);
            var tr = new Rectangle(0, 0, Width - (ShowArrow ? Theme.S(12) : 0), Height);
            TextRenderer.DrawText(g, Text, Primary ? Theme.UiBold : Font, tr, Dim(text), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            if (ShowArrow)
            {
                float cx = Width - Theme.S(14), cy = Height / 2f;
                using (var b = new SolidBrush(Dim(p.Muted)))
                    g.FillPolygon(b, new[] { new PointF(cx - Theme.Sf(3.5f), cy - Theme.Sf(1.5f)), new PointF(cx + Theme.Sf(3.5f), cy - Theme.Sf(1.5f)), new PointF(cx, cy + Theme.Sf(2.5f)) });
            }
        }
    }

    public enum RoundKind { Apply, Discard, Undo }

    /// <summary>The round play/stop transport buttons of the LAN Scanner.</summary>
    public class RoundButton : ThemedControl
    {
        public RoundKind Kind;
        public bool Busy;
        float _spin;
        readonly Timer _t = new Timer { Interval = 30 };
        public RoundButton(RoundKind k)
        {
            Kind = k; TabStop = true;
            int s = Kind == RoundKind.Apply ? Theme.S(44) : Theme.S(36);
            Size = new Size(s + Theme.S(10), s + Theme.S(10));
            _t.Tick += (o, e) => { _spin = (_spin + 12) % 360; Invalidate(); };
        }
        public void SetBusy(bool b) { Busy = b; _t.Enabled = b; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; Theme.Hq(g); g.Clear(BgUnder);
            var p = Theme.P;
            float pad = Theme.Sf(5);
            var r = new RectangleF(pad, pad, Width - pad * 2 - 1, Height - pad * 2 - 1);
            if (Down && Enabled) r.Inflate(-Theme.Sf(1.2f), -Theme.Sf(1.2f));
            float cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2;
            if (Kind == RoundKind.Apply)
            {
                using (var b = new SolidBrush(Busy ? p.Blonde : Dim(p.Blonde))) g.FillEllipse(b, r);
                using (var b = new SolidBrush(Busy ? Palette.Blend(p.BlondeInk, p.Blonde, 0.4) : Dim(p.BlondeInk)))
                {
                    float s = r.Width * 0.22f;
                    g.FillPolygon(b, new[] { new PointF(cx - s * 0.75f, cy - s), new PointF(cx - s * 0.75f, cy + s), new PointF(cx + s * 1.05f, cy) });
                }
                if (Busy)
                    using (var pen = new Pen(p.Blonde, Theme.Sf(2)))
                    {
                        var rr = RectangleF.Inflate(r, Theme.Sf(4), Theme.Sf(4));
                        g.DrawArc(pen, rr, _spin, 270);
                    }
            }
            else
            {
                Color c = Kind == RoundKind.Discard && Enabled ? p.Down : Enabled && Hover ? p.Text : p.Muted;
                if (!Enabled) c = Palette.Blend(p.Muted, BgUnder, 0.45);
                using (var pen = new Pen(Enabled ? (Kind == RoundKind.Discard ? p.Down : Hover ? p.Muted : p.Line) : Palette.Blend(p.Line, BgUnder, 0.5), Theme.Sf(1.5f)))
                    g.DrawEllipse(pen, r);
                float s = r.Width * 0.2f;
                using (var pen = new Pen(c, Theme.Sf(2f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    if (Kind == RoundKind.Discard)
                    {
                        g.DrawLine(pen, cx - s, cy - s, cx + s, cy + s);
                        g.DrawLine(pen, cx + s, cy - s, cx - s, cy + s);
                    }
                    else
                    {
                        // undo arrow
                        var arc = new RectangleF(cx - s, cy - s * 0.8f, s * 2, s * 2);
                        g.DrawArc(pen, arc, 180, 270);
                        g.DrawLine(pen, cx - s, cy + s * 0.2f, cx - s - s * 0.45f, cy - s * 0.35f);
                        g.DrawLine(pen, cx - s, cy + s * 0.2f, cx - s + s * 0.55f, cy - s * 0.3f);
                    }
                }
            }
            if (Focused && ShowFocusCues)
                using (var pen = new Pen(p.Focus, Theme.Sf(1.5f))) g.DrawEllipse(pen, RectangleF.Inflate(r, Theme.Sf(2.5f), Theme.Sf(2.5f)));
        }

        protected override void Dispose(bool d) { if (d) _t.Dispose(); base.Dispose(d); }
    }

    /// <summary>The rounded "net-chip" / language pill.</summary>
    public class Pill : ThemedControl
    {
        public Color? Dot;
        public bool Arrow;
        public Pill() { Height = Theme.S(24); TabStop = true; }
        public void Fit()
        {
            int w = TextRenderer.MeasureText(Text, Theme.Small).Width + Theme.S(22) + (Dot.HasValue ? Theme.S(12) : 0) + (Arrow ? Theme.S(12) : 0);
            Size = new Size(w, Theme.S(24));
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; Theme.Hq(g); g.Clear(BgUnder);
            var p = Theme.P;
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var path = Theme.Round(r, r.Height / 2))
            using (var b = new SolidBrush(p.Field)) using (var pen = new Pen(p.Line)) { g.FillPath(b, path); g.DrawPath(pen, path); }
            int x = Theme.S(11);
            if (Dot.HasValue)
            {
                using (var b = new SolidBrush(Dot.Value)) g.FillEllipse(b, x - Theme.S(2), Height / 2f - Theme.Sf(3.5f), Theme.Sf(7), Theme.Sf(7));
                x += Theme.S(12);
            }
            var tr = new Rectangle(x, 0, Width - x - (Arrow ? Theme.S(18) : Theme.S(8)), Height);
            Theme.Text(g, Text, Theme.Small, Hover ? p.Text : p.Muted, tr);
            if (Arrow)
            {
                float cx = Width - Theme.S(13), cy = Height / 2f;
                using (var b = new SolidBrush(Hover ? p.Text : p.Muted))
                    g.FillPolygon(b, new[] { new PointF(cx - Theme.Sf(3), cy - Theme.Sf(1.5f)), new PointF(cx + Theme.Sf(3), cy - Theme.Sf(1.5f)), new PointF(cx, cy + Theme.Sf(2)) });
            }
            if (Focused && ShowFocusCues)
                using (var path = Theme.Round(new RectangleF(1.5f, 1.5f, Width - 4, Height - 4), (Height - 4) / 2f))
                using (var pen = new Pen(p.Focus, Theme.Sf(1.5f))) g.DrawPath(pen, path);
        }
    }

    /// <summary>3px progress line in the accent colour.</summary>
    public class ProgressStrip : Control
    {
        double _v; bool _ind; float _pos;
        readonly Timer _t = new Timer { Interval = 30 };
        public ProgressStrip()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            Height = Theme.S(3);
            _t.Tick += (s, e) => { _pos = (_pos + 0.015f) % 1.3f; Invalidate(); };
        }
        public double Value { get => _v; set { _v = Math.Max(0, Math.Min(1, value)); _ind = false; _t.Enabled = false; Invalidate(); } }
        public bool Indeterminate { get => _ind; set { _ind = value; _t.Enabled = value; Invalidate(); } }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.Clear(Parent?.BackColor ?? Theme.P.Bg);
            using (var b = new SolidBrush(Theme.P.Blonde))
            {
                if (_ind) { float w = Width * 0.3f; g.FillRectangle(b, (_pos - 0.3f) * Width, 0, w, Height); }
                else g.FillRectangle(b, 0, 0, (float)(Width * _v), Height);
            }
        }
        protected override void Dispose(bool d) { if (d) _t.Dispose(); base.Dispose(d); }
    }

    /// <summary>Wraps a native input control in a rounded 1px border (TextBox, ComboBox, NumericUpDown).</summary>
    public class FieldBox : Panel
    {
        public readonly Control Inner;
        public FieldBox(Control inner)
        {
            Inner = inner;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Height = Theme.S(28);
            Padding = new Padding(Theme.S(8), 0, Theme.S(4), 0);
            inner.Font = inner.Font.Name == Theme.Mono.Name ? Theme.Mono : Theme.Ui;
            Controls.Add(inner);
            inner.GotFocus += (s, e) => Invalidate();
            inner.LostFocus += (s, e) => Invalidate();
            inner.EnabledChanged += (s, e) => Invalidate();
            Restyle();
        }
        public void Restyle()
        {
            BackColor = Theme.P.Field;
            Inner.BackColor = Theme.P.Field; Inner.ForeColor = Theme.P.Text;
            Invalidate();
        }
        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            int h = Inner.Height;
            Inner.SetBounds(Padding.Left, Math.Max(1, (Height - h) / 2), Width - Padding.Left - Padding.Right, h);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; Theme.Hq(g);
            g.Clear(Parent?.BackColor ?? Theme.P.Bg);
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            bool f = Inner.ContainsFocus;
            using (var path = Theme.Round(r, Theme.Sf(6)))
            using (var b = new SolidBrush(Theme.P.Field))
            using (var pen = new Pen(f ? Theme.P.Focus : Theme.P.Line, f ? Theme.Sf(1.5f) : 1f))
            { g.FillPath(b, path); g.DrawPath(pen, path); }
        }

        public static FieldBox Input(string value = "", bool mono = false)
        {
            var t = new TextBox { BorderStyle = BorderStyle.None, Text = value };
            if (mono) t.Font = Theme.Mono;
            return new FieldBox(t);
        }

        public static FieldBox Number(decimal min, decimal max, decimal value)
        {
            var n = new NumericUpDown { BorderStyle = BorderStyle.None, Minimum = min, Maximum = Math.Max(min, max), ThousandsSeparator = true, TextAlign = HorizontalAlignment.Left };
            n.Value = Math.Max(n.Minimum, Math.Min(n.Maximum, value));
            return new FieldBox(n);
        }

        public static FieldBox Combo(params object[] items)
        {
            var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, DrawMode = DrawMode.OwnerDrawFixed };
            c.ItemHeight = Theme.S(20);
            c.Items.AddRange(items);
            c.DrawItem += (s, e) =>
            {
                if (e.Index < 0) return;
                bool sel = (e.State & DrawItemState.Selected) != 0 && (e.State & DrawItemState.ComboBoxEdit) == 0;
                using (var b = new SolidBrush(sel ? Theme.P.BlondeWash : Theme.P.Field)) e.Graphics.FillRectangle(b, e.Bounds);
                var r = e.Bounds; r.X += Theme.S(2);
                Theme.Text(e.Graphics, c.GetItemText(c.Items[e.Index]), Theme.Ui, c.Enabled ? Theme.P.Text : Theme.P.Muted, r);
            };
            if (c.Items.Count > 0) c.SelectedIndex = 0;
            return new FieldBox(c);
        }
    }

    public class Caption : Label
    {
        public Caption(string text, bool muted = true, Font font = null)
        {
            Text = text; AutoSize = true; Font = font ?? Theme.Small;
            ForeColor = muted ? Theme.P.Muted : Theme.P.Text; BackColor = Color.Transparent;
        }
    }

    /// <summary>Panel with optional bottom/top divider line.</summary>
    public class Pane : Panel
    {
        public bool LineBottom, LineTop, LineLeft;
        public Pane()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
            using (var pen = new Pen(Theme.P.Line))
            {
                if (LineBottom) e.Graphics.DrawLine(pen, 0, Height - 1, Width, Height - 1);
                if (LineTop) e.Graphics.DrawLine(pen, 0, 0, Width, 0);
                if (LineLeft) e.Graphics.DrawLine(pen, 0, 0, 0, Height);
            }
        }
    }
}
