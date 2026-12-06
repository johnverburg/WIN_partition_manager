using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using JBPartition.Core;

namespace JBPartition.App
{
    /// <summary>
    /// Drag the block to move it, drag its edges to resize. Positions snap to 1 MiB; sizes change in
    /// whole MiB relative to the original size (what diskpart and the FAT resizer work with).
    /// </summary>
    public sealed class ResizeBar : Control
    {
        public long Lo, Hi;                    // window the partition may occupy
        public long OrigOffset, OrigLength;
        public long MinLen, MaxLen;
        public long Used = -1;
        public bool CanMove = true, CanResize = true, LeftEdge = true;
        public long Offset { get; private set; }
        public long Length { get; private set; }
        public string BlockText = "";
        public event Action Changed;

        const long MiB = Units.MiB;
        enum Drag { None, Body, Left, Right }
        Drag _drag; int _downX; long _downOff, _downLen; Drag _hover;

        public ResizeBar()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            Height = Theme.S(76); TabStop = true;
        }

        public void Init(long lo, long hi, long off, long len, long minLen, long maxLen)
        {
            Lo = lo; Hi = hi; OrigOffset = off; OrigLength = len;
            MinLen = Math.Min(minLen, len); MaxLen = Math.Max(maxLen, len);
            Offset = off; Length = len;
            Invalidate();
        }

        public long Leftmost => Math.Min(Units.AlignUp(Lo, MiB), OrigOffset);

        /// <summary>Clamp a requested state to what is allowed and apply it.</summary>
        public void Set(long off, long len)
        {
            if (!CanResize) len = OrigLength;
            else
            {
                long k = (long)Math.Round((len - OrigLength) / (double)MiB);
                len = OrigLength + k * MiB;
                while (len > MaxLen) len -= MiB;
                while (len < MinLen) len += MiB;
            }
            if (!CanMove) off = OrigOffset;
            else
            {
                off = Math.Abs(off - OrigOffset) < MiB / 2 ? OrigOffset : (long)Math.Round(off / (double)MiB) * MiB;
                if (off < Leftmost) off = Leftmost;
                if (off + len > Hi)
                {
                    long fit = Units.AlignDown(Hi - len, MiB);
                    if (OrigOffset + len <= Hi && OrigOffset > fit) fit = OrigOffset;
                    off = Math.Max(Leftmost, fit);
                }
            }
            if (off + len > Hi && CanResize)
            {
                long k2 = (long)Math.Floor((Hi - off - OrigLength) / (double)MiB);
                len = Math.Max(MinLen, OrigLength + k2 * MiB);
            }
            if (off + len > Hi) { off = OrigOffset; len = OrigLength; }
            if (off == Offset && len == Length) return;
            Offset = off; Length = len;
            Invalidate();
            Changed?.Invoke();
        }

        RectangleF Track => new RectangleF(Theme.Sf(8), Theme.Sf(10), Width - Theme.Sf(16), Height - Theme.Sf(20));
        float X(long b) { var t = Track; return t.X + (float)((b - Lo) / (double)Math.Max(1, Hi - Lo) * t.Width); }
        double BytesPerPx => (Hi - Lo) / (double)Math.Max(1, Track.Width);
        RectangleF Block
        {
            get
            {
                var t = Track;
                float x1 = X(Offset), x2 = X(Offset + Length);
                float w = Math.Max(Theme.Sf(26), x2 - x1);
                if (x1 + w > t.Right) x1 = t.Right - w;
                return new RectangleF(x1, t.Y, w, t.Height);
            }
        }

        Drag HitTest(Point pt)
        {
            var b = Block;
            float grip = Theme.Sf(9);
            if (!b.Contains(pt)) return Drag.None;
            if (CanResize && pt.X >= b.Right - grip) return Drag.Right;
            if (CanResize && LeftEdge && CanMove && pt.X <= b.X + grip) return Drag.Left;
            return CanMove ? Drag.Body : Drag.None;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            _drag = HitTest(e.Location); _downX = e.X; _downOff = Offset; _downLen = Length;
            base.OnMouseDown(e);
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_drag == Drag.None)
            {
                var h = HitTest(e.Location);
                if (h != _hover) { _hover = h; Invalidate(); }
                Cursor = h == Drag.Left || h == Drag.Right ? Cursors.SizeWE : h == Drag.Body ? Cursors.SizeAll : Cursors.Default;
            }
            else
            {
                long delta = (long)((e.X - _downX) * BytesPerPx);
                if (_drag == Drag.Body) Set(_downOff + delta, _downLen);
                else if (_drag == Drag.Right) Set(_downOff, _downLen + delta);
                else if (_drag == Drag.Left)
                {
                    long newOff = Math.Max(Leftmost, Math.Min(_downOff + _downLen - MinLen, _downOff + delta));
                    newOff = Math.Abs(newOff - OrigOffset) < MiB / 2 ? OrigOffset : (long)Math.Round(newOff / (double)MiB) * MiB;
                    Set(newOff, _downOff + _downLen - newOff);
                }
            }
            base.OnMouseMove(e);
        }
        protected override void OnMouseUp(MouseEventArgs e) { _drag = Drag.None; base.OnMouseUp(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = Drag.None; Invalidate(); base.OnMouseLeave(e); }

        protected override bool IsInputKey(Keys k) => k == Keys.Left || k == Keys.Right || base.IsInputKey(k);
        protected override void OnKeyDown(KeyEventArgs e)
        {
            long step = (e.Control ? 1024 : e.Shift ? 100 : 1) * MiB;
            if (e.KeyCode == Keys.Left) Set(Offset - step, Length);
            if (e.KeyCode == Keys.Right) Set(Offset + step, Length);
            base.OnKeyDown(e);
        }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; var p = Theme.P;
            g.Clear(Parent?.BackColor ?? p.Bg); Theme.Hq(g);
            var t = Track;
            using (var path = Theme.Round(t, Theme.Sf(6)))
            using (var hb = new HatchBrush(HatchStyle.WideUpwardDiagonal, p.Hatch, p.Bg))
            using (var pen = new Pen(p.Line) { DashStyle = DashStyle.Dash })
            { g.FillPath(hb, path); g.DrawPath(pen, path); }

            // ghost of the original position
            if (Offset != OrigOffset || Length != OrigLength)
            {
                var o = new RectangleF(X(OrigOffset), t.Y, Math.Max(Theme.Sf(26), X(OrigOffset + OrigLength) - X(OrigOffset)), t.Height);
                using (var path = Theme.Round(o, Theme.Sf(6)))
                using (var pen = new Pen(p.Muted) { DashStyle = DashStyle.Dot }) g.DrawPath(pen, path);
            }

            var b = Block;
            using (var path = Theme.Round(b, Theme.Sf(6)))
            {
                using (var br = new SolidBrush(p.BlondeWash)) g.FillPath(br, path);
                if (Used > 0)
                {
                    var ur = new RectangleF(b.X, b.Y, b.Width * (float)Math.Min(1, Used / (double)Length), b.Height);
                    var clip = g.Clip; g.SetClip(path, CombineMode.Intersect);
                    using (var br = new SolidBrush(Palette.Blend(p.Blonde, p.Bg, p.Dark ? 0.45 : 0.55))) g.FillRectangle(br, ur);
                    g.Clip = clip;
                }
                using (var pen = new Pen(p.Blonde, Theme.Sf(2))) g.DrawPath(pen, path);
            }
            // grips
            using (var br = new SolidBrush(p.BlondeInk))
            {
                float gy = b.Y + b.Height / 2 - Theme.Sf(9);
                if (CanResize) g.FillRectangle(br, b.Right - Theme.Sf(6), gy, Theme.Sf(2), Theme.Sf(18));
                if (CanResize && LeftEdge && CanMove) g.FillRectangle(br, b.X + Theme.Sf(4), gy, Theme.Sf(2), Theme.Sf(18));
            }
            Theme.Text(g, BlockText.Length > 0 ? BlockText + " · " + Units.Size(Length) : Units.Size(Length), Theme.SmallBold, p.Text,
                Rectangle.Round(RectangleF.Inflate(b, -Theme.Sf(10), 0)), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            if (Focused)
                using (var path = Theme.Round(RectangleF.Inflate(t, Theme.Sf(3), Theme.Sf(3)), Theme.Sf(8)))
                using (var pen = new Pen(p.Focus, Theme.Sf(1.5f))) g.DrawPath(pen, path);
        }
    }
}
