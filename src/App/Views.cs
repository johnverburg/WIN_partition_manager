using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using JBPartition.Core;

namespace JBPartition.App
{
    public sealed class Item
    {
        public DiskInfo Disk; public PartitionInfo Part; public FreeRegion Free;
        public bool IsDisk => Part == null && Free == null;
        public long Offset => Part?.Offset ?? Free?.Offset ?? -1;
        public long Length => Part?.Length ?? Free?.Length ?? Disk.Size;
        public string Key => Disk.Number + ":" + (IsDisk ? "disk" : Offset.ToString());

        public static List<Item> Build(List<DiskInfo> disks)
        {
            var res = new List<Item>();
            foreach (var d in disks.OrderBy(x => x.Number))
            {
                res.Add(new Item { Disk = d });
                var parts = d.Partitions.Where(p => !p.IsExtendedContainer).Select(p => new Item { Disk = d, Part = p });
                var free = Regions.FreeRegions(d).Select(f => new Item { Disk = d, Free = f });
                res.AddRange(parts.Concat(free).OrderBy(i => i.Offset));
            }
            return res;
        }
    }

    public static class Describe
    {
        public static string Name(PartitionInfo p)
        {
            string l = p.Letter;
            string label = string.IsNullOrEmpty(p.Label) ? null : p.Label;
            if (l != null) return label != null ? l + "  " + label : l;
            if (label != null) return label;
            if (p.IsEfi) return I18n.T("t_efi");
            if (p.IsMsr) return I18n.T("t_msr");
            if (p.IsRecovery) return I18n.T("t_recovery");
            return p.PartitionNumber > 0 ? I18n.F("part_n", p.PartitionNumber) : "*";
        }

        public static string Type(DiskInfo d, PartitionInfo p)
        {
            if (p.IsEfi) return I18n.T("t_efi");
            if (p.IsMsr) return I18n.T("t_msr");
            if (p.IsRecovery) return I18n.T("t_recovery");
            if (p.IsDynamic) return I18n.T("t_dynamic");
            if (p.IsStorageSpace) return "Storage Spaces";
            if (d.Style == PartitionStyle.Gpt)
            {
                if (p.GptType == GptTypes.BasicData) return I18n.T("t_data");
                if (p.GptType == GptTypes.LinuxData) return "Linux";
                if (p.GptType == GptTypes.LinuxSwap) return "Linux swap";
                if (p.GptType == GptTypes.LinuxLvm) return "Linux LVM";
                if (p.GptType == Executor.GptMoving) return I18n.T("t_moving");
                return "GPT";
            }
            if (p.MbrType == Executor.MbrMoving) return I18n.T("t_moving");
            return p.IsLogical ? I18n.T("t_logical") : I18n.T("t_primary");
        }

        public static string Fs(PartitionInfo p)
        {
            if (p.Fs == FsKind.BitLocker) return p.InnerFs == FsKind.Unknown ? "BitLocker" : "BitLocker (" + p.InnerFs.Display() + ")";
            if (p.Fs == FsKind.Unknown) return p.IsMsr ? "" : I18n.T("fs_unknown");
            if (p.Fs == FsKind.Unformatted) return I18n.T("unformatted");
            return p.Fs.Display();
        }

        public static List<string> Status(PartitionInfo p)
        {
            var s = new List<string>();
            if (p.PendingNew) s.Add(I18n.T("s_new"));
            else if (p.PendingChanged) s.Add(I18n.T("s_changed"));
            if (p.IsRunningSystem) s.Add(I18n.T("s_system"));
            if (p.Active) s.Add(I18n.T("s_active"));
            if (p.IsEfi && !p.IsRunningSystem) s.Add(I18n.T("s_boot"));
            if (p.HasPagefile) s.Add(I18n.T("s_pagefile"));
            if (p.ContainsWindows && !p.IsRunningSystem) s.Add("Windows");
            if (p.IsBitLockerLocked) s.Add(I18n.T("s_locked"));
            return s;
        }

        public static string DiskLine(DiskInfo d)
        {
            var parts = new List<string>();
            if (!string.IsNullOrEmpty(d.Model)) parts.Add(d.Model);
            if (!string.IsNullOrEmpty(d.BusType)) parts.Add(d.BusType);
            if (d.Ssd == true) parts.Add("SSD"); else if (d.Ssd == false && d.BusType != "USB" && d.BusType != "Virtual") parts.Add("HDD");
            parts.Add(d.Style == PartitionStyle.Raw ? I18n.T("uninit") : d.Style == PartitionStyle.Gpt ? "GPT" : "MBR");
            if (d.Removable) parts.Add(I18n.T("removable"));
            if (d.ReadOnly) parts.Add(I18n.T("readonly"));
            if (d.IsDynamic) parts.Add(I18n.T("t_dynamic"));
            return string.Join(" · ", parts);
        }
    }

    /// <summary>The table, styled like the LAN Scanner's: sticky header, soft row lines, accent wash on selection.</summary>
    public sealed class PartitionList : Control
    {
        public List<Item> Items = new List<Item>();
        public string SelectedKey;
        public event Action SelectionChanged;
        public event Action ItemActivated;
        public event Action<Point> ContextRequested;
        readonly VScrollBar _sb = new VScrollBar();
        int _hover = -1;
        int RowH => Theme.S(28);
        int HeadH => Theme.S(28);

        struct Col { public string Key; public int W; public bool Right; }
        Col[] Cols => new[]
        {
            new Col { Key = "c_part", W = 200 }, new Col { Key = "c_fs", W = 124 }, new Col { Key = "c_cap", W = 92, Right = true },
            new Col { Key = "c_used", W = 92, Right = true }, new Col { Key = "c_free", W = 92, Right = true },
            new Col { Key = "c_type", W = 150 }, new Col { Key = "c_status", W = 0 },
        };

        public PartitionList()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
            _sb.Dock = DockStyle.Right;
            _sb.Scroll += (s, e) => Invalidate();
            Controls.Add(_sb);
        }

        public Item Selected => Items.FirstOrDefault(i => i.Key == SelectedKey);

        public void SetItems(List<Item> items)
        {
            Items = items;
            if (Selected == null) SelectedKey = items.FirstOrDefault(i => !i.IsDisk)?.Key;
            UpdateScroll(); Invalidate();
        }

        void UpdateScroll()
        {
            int visible = Math.Max(1, (Height - HeadH) / RowH);
            _sb.Maximum = Math.Max(0, Items.Count - 1);
            _sb.LargeChange = visible;
            _sb.Visible = Items.Count > visible;
            if (_sb.Value > Math.Max(0, Items.Count - visible)) _sb.Value = Math.Max(0, Items.Count - visible);
        }
        protected override void OnResize(EventArgs e) { base.OnResize(e); UpdateScroll(); }

        int Top0 => _sb.Visible ? _sb.Value : 0;
        int IndexAt(int y) { if (y < HeadH) return -1; int i = (y - HeadH) / RowH + Top0; return i < Items.Count ? i : -1; }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (!_sb.Visible) return;
            int v = _sb.Value - Math.Sign(e.Delta) * 3;
            _sb.Value = Math.Max(0, Math.Min(_sb.Maximum - _sb.LargeChange + 1, v));
            Invalidate();
        }
        protected override void OnMouseMove(MouseEventArgs e) { int h = IndexAt(e.Y); if (h != _hover) { _hover = h; Invalidate(); } base.OnMouseMove(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            int i = IndexAt(e.Y);
            if (i >= 0 && !Items[i].IsDisk) Select(Items[i].Key);
            else if (i >= 0 && Items[i].IsDisk) Select(Items[i].Key);
            if (e.Button == MouseButtons.Right && i >= 0) ContextRequested?.Invoke(PointToScreen(e.Location));
            base.OnMouseDown(e);
        }
        protected override void OnDoubleClick(EventArgs e) { if (Selected != null && !Selected.IsDisk) ItemActivated?.Invoke(); base.OnDoubleClick(e); }

        public void Select(string key)
        {
            if (key == SelectedKey) return;
            SelectedKey = key; EnsureVisible(); Invalidate(); SelectionChanged?.Invoke();
        }

        void EnsureVisible()
        {
            int i = Items.FindIndex(x => x.Key == SelectedKey);
            if (i < 0 || !_sb.Visible) return;
            int vis = _sb.LargeChange;
            if (i < _sb.Value) _sb.Value = i;
            else if (i >= _sb.Value + vis) _sb.Value = Math.Min(_sb.Maximum - vis + 1, i - vis + 1);
        }

        protected override bool IsInputKey(Keys k) => k == Keys.Up || k == Keys.Down || k == Keys.Home || k == Keys.End || base.IsInputKey(k);
        protected override void OnKeyDown(KeyEventArgs e)
        {
            int i = Items.FindIndex(x => x.Key == SelectedKey);
            int n = i;
            if (e.KeyCode == Keys.Down) n = Math.Min(Items.Count - 1, i + 1);
            if (e.KeyCode == Keys.Up) n = Math.Max(0, i - 1);
            if (e.KeyCode == Keys.Home) n = 0;
            if (e.KeyCode == Keys.End) n = Items.Count - 1;
            if (e.KeyCode == Keys.Enter && Selected != null && !Selected.IsDisk) ItemActivated?.Invoke();
            if (e.KeyCode == Keys.Apps) ContextRequested?.Invoke(PointToScreen(new Point(Theme.S(40), HeadH + (Math.Max(0, i - Top0) + 1) * RowH)));
            if (n != i && n >= 0) Select(Items[n].Key);
            base.OnKeyDown(e);
        }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; var p = Theme.P;
            g.Clear(p.Bg);
            int width = Width - (_sb.Visible ? _sb.Width : 0);
            var cols = Cols;
            int fixedW0 = cols.Sum(c => Theme.S(c.W));
            // when narrow, give up width from the text columns (name, file system, type), never the numbers
            int over = fixedW0 - (width - Theme.S(110));
            if (over > 0)
            {
                int[] shrink = { 0, 1, 5 };
                int pool = shrink.Sum(i => Theme.S(cols[i].W));
                double k = Math.Max(0.55, 1 - over / (double)pool);
                foreach (int i in shrink) cols[i].W = (int)(cols[i].W * k);
            }
            int fixedW = cols.Sum(c => Theme.S(c.W));
            int pad = Theme.S(10);

            // header
            int x = 0;
            for (int c = 0; c < cols.Length; c++)
            {
                int w = cols[c].W == 0 ? Math.Max(Theme.S(110), width - fixedW) : Theme.S(cols[c].W);
                var r = new Rectangle(x + pad, 0, w - pad * 2, HeadH);
                Theme.Text(g, I18n.T(cols[c].Key), Theme.Small, p.Muted, r, (cols[c].Right ? TextFormatFlags.Right : TextFormatFlags.Left) | TextFormatFlags.VerticalCenter);
                x += w;
            }
            using (var pen = new Pen(p.Line)) g.DrawLine(pen, 0, HeadH - 1, width, HeadH - 1);

            int y = HeadH;
            using (var soft = new Pen(p.LineSoft))
                for (int i = Top0; i < Items.Count && y < Height; i++, y += RowH)
                {
                    var it = Items[i];
                    var row = new Rectangle(0, y, width, RowH);
                    bool sel = it.Key == SelectedKey;
                    if (it.IsDisk)
                    {
                        using (var b = new SolidBrush(sel ? p.BlondeWash : p.Chrome)) g.FillRectangle(b, row);
                        string title = it.Disk.Title + "   " + Units.Size(it.Disk.Size);
                        int tw = TextRenderer.MeasureText(title, Theme.UiBold).Width;
                        Theme.Text(g, title, Theme.UiBold, p.Text, new Rectangle(pad, y, tw + pad, RowH));
                        Theme.Text(g, Describe.DiskLine(it.Disk), Theme.Small, p.Muted, new Rectangle(pad * 2 + tw, y, width - tw - pad * 3, RowH));
                        g.DrawLine(soft, 0, y + RowH - 1, width, y + RowH - 1);
                        continue;
                    }
                    if (sel) using (var b = new SolidBrush(p.BlondeWash)) g.FillRectangle(b, row);
                    else if (i == _hover) using (var b = new SolidBrush(p.RowHover)) g.FillRectangle(b, row);
                    g.DrawLine(soft, 0, y + RowH - 1, width, y + RowH - 1);

                    string[] cells;
                    Color textC = p.Text;
                    if (it.Free != null)
                    {
                        cells = new[] { I18n.T(it.Free.InsideExtended ? "unalloc_ext" : "unalloc"), "", Units.Size(it.Free.Length), "", "", "", "" };
                        textC = p.Muted;
                    }
                    else
                    {
                        var pt = it.Part;
                        cells = new[]
                        {
                            Describe.Name(pt), Describe.Fs(pt), Units.Size(pt.Length),
                            pt.UsedBytes >= 0 ? Units.Size(pt.UsedBytes) : "", pt.FreeBytes >= 0 ? Units.Size(pt.FreeBytes) : "",
                            Describe.Type(it.Disk, pt), "",
                        };
                    }
                    x = 0;
                    for (int c = 0; c < cols.Length; c++)
                    {
                        int w = cols[c].W == 0 ? Math.Max(Theme.S(110), width - fixedW) : Theme.S(cols[c].W);
                        var r = new Rectangle(x + pad, y, w - pad * 2, RowH);
                        if (c == 0 && it.Part != null)
                        {
                            // small colour swatch like the ping dot in the LAN Scanner
                            var sw = new RectangleF(x + pad, y + RowH / 2f - Theme.Sf(5), Theme.Sf(10), Theme.Sf(10));
                            Theme.Hq(g);
                            using (var b = new SolidBrush(Swatch(it.Part))) g.FillEllipse(b, sw);
                            g.SmoothingMode = SmoothingMode.None;
                            r.X += Theme.S(17); r.Width -= Theme.S(17);
                        }
                        if (c == 6 && it.Part != null) DrawTags(g, Describe.Status(it.Part), r);
                        else Theme.Text(g, cells[c], c == 0 && it.Part?.Letter != null ? Theme.UiBold : Theme.Ui, textC, r,
                            (cols[c].Right ? TextFormatFlags.Right : TextFormatFlags.Left) | TextFormatFlags.VerticalCenter);
                        x += w;
                    }
                }
            if (Focused && Selected == null)
                using (var pen = new Pen(p.Focus)) g.DrawRectangle(pen, 0, 0, width - 1, Height - 1);
        }

        void DrawTags(Graphics g, List<string> tags, Rectangle r)
        {
            int x = r.X;
            Theme.Hq(g);
            foreach (var t in tags)
            {
                bool accent = t == I18n.T("s_new") || t == I18n.T("s_changed");
                int w = TextRenderer.MeasureText(t, Theme.Small).Width + Theme.S(6);
                if (x + w > r.Right) break;
                var tr = new RectangleF(x, r.Y + r.Height / 2f - Theme.Sf(8), w, Theme.Sf(16));
                using (var path = Theme.Round(tr, Theme.Sf(4)))
                {
                    if (accent) using (var b = new SolidBrush(Theme.P.Blonde)) g.FillPath(b, path);
                    else using (var pen = new Pen(Theme.P.Line)) g.DrawPath(pen, path);
                }
                Theme.Text(g, t, Theme.Small, accent ? Theme.P.BlondeInk : Theme.P.Muted, Rectangle.Round(tr), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                x += w + Theme.S(5);
            }
            g.SmoothingMode = SmoothingMode.None;
        }

        public static Color Swatch(PartitionInfo p)
        {
            var P = Theme.P;
            if (p.IsEfi || p.IsMsr || p.IsRecovery) return P.Muted;
            if (p.Fs == FsKind.Unknown || p.Fs == FsKind.Unformatted) return P.Line;
            if (p.IsRunningSystem) return P.Up;
            return P.Blonde;
        }
    }

    /// <summary>Graphical disk map: one bar per disk, blocks proportional to size (with a minimum width).</summary>
    public sealed class DiskMap : Control
    {
        readonly VScrollBar _sb = new VScrollBar { Dock = DockStyle.Right };
        public List<Item> Items = new List<Item>();
        public string SelectedKey;
        public event Action<string> Picked;
        public event Action Activated;
        public event Action<Point> ContextRequested;
        readonly List<KeyValuePair<RectangleF, Item>> _hit = new List<KeyValuePair<RectangleF, Item>>();
        string _hoverKey;

        int RowH => Theme.S(62);
        int Gap => Theme.S(10);
        int InfoW => Theme.S(170);

        public DiskMap()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            _sb.Scroll += (s, e) => Invalidate();
            Controls.Add(_sb);
        }

        int ContentH => Items.Count(i => i.IsDisk) * (RowH + Gap) + Gap;

        public void SetItems(List<Item> items)
        {
            Items = items;
            UpdateScroll();
            Invalidate();
        }

        void UpdateScroll()
        {
            _sb.Visible = ContentH > Height;
            _sb.Minimum = 0; _sb.Maximum = Math.Max(0, ContentH); _sb.LargeChange = Math.Max(1, Height); _sb.SmallChange = RowH / 2;
            if (_sb.Value > Math.Max(0, ContentH - Height)) _sb.Value = Math.Max(0, ContentH - Height);
        }
        protected override void OnResize(EventArgs e) { base.OnResize(e); UpdateScroll(); }
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (!_sb.Visible) return;
            _sb.Value = Math.Max(0, Math.Min(ContentH - Height, _sb.Value - Math.Sign(e.Delta) * RowH));
            Invalidate();
        }

        Item HitTest(Point pt)
        {
            foreach (var kv in _hit) if (kv.Key.Contains(pt)) return kv.Value;
            return null;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            var it = HitTest(e.Location);
            string k = it?.Key;
            if (k != _hoverKey) { _hoverKey = k; Invalidate(); }
            base.OnMouseMove(e);
        }
        protected override void OnMouseLeave(EventArgs e) { _hoverKey = null; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            var it = HitTest(e.Location);
            if (it != null) { Picked?.Invoke(it.Key); if (e.Button == MouseButtons.Right) ContextRequested?.Invoke(PointToScreen(e.Location)); }
            base.OnMouseDown(e);
        }
        protected override void OnDoubleClick(EventArgs e) { Activated?.Invoke(); base.OnDoubleClick(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; var p = Theme.P;
            g.Clear(p.Bg); Theme.Hq(g);
            _hit.Clear();
            int y = Gap - (_sb.Visible ? _sb.Value : 0);
            int right = Width - Gap - (_sb.Visible ? _sb.Width : 0);
            foreach (var disk in Items.Where(i => i.IsDisk))
            {
                var d = disk.Disk;
                // info card
                var info = new Rectangle(Gap, y, InfoW, RowH);
                bool dsel = disk.Key == SelectedKey;
                using (var path = Theme.Round(info, Theme.Sf(6)))
                using (var b = new SolidBrush(dsel ? p.BlondeWash : p.Chrome))
                using (var pen = new Pen(dsel ? p.Blonde : p.Line, dsel ? Theme.Sf(2) : 1))
                { g.FillPath(b, path); g.DrawPath(pen, path); }
                DrawDiskIcon(g, new RectangleF(info.X + Theme.S(10), info.Y + Theme.S(12), Theme.S(18), Theme.S(22)), d);
                int tx = info.X + Theme.S(36);
                Theme.Text(g, d.Title, Theme.UiBold, p.Text, new Rectangle(tx, info.Y + Theme.S(7), info.Right - tx - Theme.S(6), Theme.S(18)));
                Theme.Text(g, Units.Size(d.Size), Theme.Small, p.Text, new Rectangle(tx, info.Y + Theme.S(25), info.Right - tx - Theme.S(6), Theme.S(16)));
                Theme.Text(g, (d.Style == PartitionStyle.Raw ? I18n.T("uninit") : d.Style.ToString().ToUpperInvariant()) + (string.IsNullOrEmpty(d.BusType) ? "" : " · " + d.BusType),
                    Theme.Small, p.Muted, new Rectangle(tx, info.Y + Theme.S(41), info.Right - tx - Theme.S(6), Theme.S(16)));
                _hit.Add(new KeyValuePair<RectangleF, Item>(info, disk));

                // partition bar
                var blocks = Items.Where(i => !i.IsDisk && i.Disk.Number == d.Number).ToList();
                float bx = info.Right + Gap, bw = right - bx;
                if (blocks.Count == 0)
                {
                    var r = new RectangleF(bx, y, bw, RowH);
                    using (var path = Theme.Round(r, Theme.Sf(6))) using (var pen = new Pen(p.Line) { DashStyle = DashStyle.Dash }) g.DrawPath(pen, path);
                    Theme.Text(g, d.Style == PartitionStyle.Raw ? I18n.T("uninit_hint") : I18n.T("unalloc"), Theme.Small, p.Muted, Rectangle.Round(r), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                    if (d.Style == PartitionStyle.Raw) _hit.Add(new KeyValuePair<RectangleF, Item>(r, disk));
                }
                else
                {
                    float min = Theme.Sf(44), gap = Theme.Sf(3);
                    float avail = bw - gap * (blocks.Count - 1);
                    var widths = Distribute(blocks.Select(b => (double)b.Length).ToList(), avail, min);
                    float x = bx;
                    for (int i = 0; i < blocks.Count; i++)
                    {
                        var r = new RectangleF(x, y, widths[i], RowH);
                        DrawBlock(g, blocks[i], r);
                        _hit.Add(new KeyValuePair<RectangleF, Item>(r, blocks[i]));
                        x += widths[i] + gap;
                    }
                }
                y += RowH + Gap;
            }
        }

        static List<float> Distribute(List<double> sizes, float avail, float min)
        {
            int n = sizes.Count;
            var w = new float[n];
            if (min * n >= avail) { for (int i = 0; i < n; i++) w[i] = avail / n; return w.ToList(); }
            // iterative: blocks under the minimum get the minimum, the rest share proportionally
            var fixedSet = new bool[n];
            for (int iter = 0; iter < n + 1; iter++)
            {
                double total = 0; float left = avail;
                for (int i = 0; i < n; i++) if (fixedSet[i]) left -= min; else total += sizes[i];
                bool changed = false;
                for (int i = 0; i < n; i++)
                {
                    if (fixedSet[i]) { w[i] = min; continue; }
                    w[i] = (float)(total > 0 ? sizes[i] / total * left : left / n);
                    if (w[i] < min) { fixedSet[i] = true; changed = true; }
                }
                if (!changed) break;
            }
            return w.ToList();
        }

        void DrawBlock(Graphics g, Item it, RectangleF r)
        {
            var p = Theme.P;
            bool sel = it.Key == SelectedKey, hov = it.Key == _hoverKey;
            using (var path = Theme.Round(r, Theme.Sf(6)))
            {
                if (it.Free != null)
                {
                    using (var hb = new HatchBrush(HatchStyle.WideUpwardDiagonal, p.Hatch, sel ? p.BlondeWash : p.Bg)) g.FillPath(hb, path);
                    using (var pen = new Pen(sel ? p.Blonde : hov ? p.Muted : p.Line, sel ? Theme.Sf(2) : 1) { DashStyle = sel ? DashStyle.Solid : DashStyle.Dash }) g.DrawPath(pen, path);
                    var tr = Rectangle.Round(RectangleF.Inflate(r, -Theme.Sf(8), 0));
                    if (r.Width > Theme.S(70))
                    {
                        Theme.Text(g, I18n.T("unalloc"), Theme.Small, p.Muted, new Rectangle(tr.X, (int)r.Y + Theme.S(14), tr.Width, Theme.S(16)));
                        Theme.Text(g, Units.Size(it.Free.Length), Theme.Small, p.Muted, new Rectangle(tr.X, (int)r.Y + Theme.S(30), tr.Width, Theme.S(16)));
                    }
                    return;
                }
                var pt = it.Part;
                using (var b = new SolidBrush(sel ? p.BlondeWash : hov ? p.RowHover : p.Field)) g.FillPath(b, path);
                // usage bar along the bottom (muted), like a fill gauge
                if (pt.UsedBytes > 0 && pt.Length > 0)
                {
                    float frac = (float)Math.Min(1, pt.UsedBytes / (double)pt.Length);
                    var ur = new RectangleF(r.X + Theme.Sf(6), r.Bottom - Theme.Sf(9), (r.Width - Theme.Sf(12)), Theme.Sf(4));
                    using (var bb = new SolidBrush(p.LineSoft)) using (var up = Theme.Round(ur, Theme.Sf(2))) g.FillPath(bb, up);
                    var fr = new RectangleF(ur.X, ur.Y, Math.Max(Theme.Sf(2), ur.Width * frac), ur.Height);
                    using (var bb = new SolidBrush(frac > 0.9f ? p.Down : p.Muted)) using (var up = Theme.Round(fr, Theme.Sf(2))) g.FillPath(bb, up);
                }
                using (var pen = new Pen(sel ? p.Blonde : hov ? p.Muted : p.Line, sel ? Theme.Sf(2) : 1)) g.DrawPath(pen, path);
            }
            // swatch strip on the left edge
            using (var b = new SolidBrush(PartitionList.Swatch(it.Part)))
                g.FillRectangle(b, r.X + Theme.Sf(6), r.Y + Theme.Sf(9), Theme.Sf(3), Theme.Sf(14));
            if (it.Part.PendingNew || it.Part.PendingChanged)
                using (var b = new SolidBrush(p.Blonde)) g.FillEllipse(b, r.Right - Theme.Sf(13), r.Y + Theme.Sf(6), Theme.Sf(7), Theme.Sf(7));
            var t = Rectangle.Round(new RectangleF(r.X + Theme.Sf(13), r.Y + Theme.Sf(6), r.Width - Theme.Sf(22), Theme.Sf(18)));
            if (r.Width >= Theme.S(40))
            {
                Theme.Text(g, Describe.Name(it.Part), Theme.SmallBold, p.Text, t);
                var t2 = new Rectangle((int)(r.X + Theme.Sf(7)), t.Bottom, (int)(r.Width - Theme.Sf(12)), Theme.S(16));
                Theme.Text(g, Units.Size(it.Part.Length), Theme.Small, p.Text, t2);
                var t3 = new Rectangle(t2.X, t2.Bottom, t2.Width, Theme.S(14));
                Theme.Text(g, Describe.Fs(it.Part), Theme.Small, p.Muted, t3);
            }
        }

        static void DrawDiskIcon(Graphics g, RectangleF r, DiskInfo d)
        {
            var p = Theme.P;
            using (var path = Theme.Round(r, Theme.Sf(3)))
            using (var pen = new Pen(p.Muted, Theme.Sf(1.4f))) g.DrawPath(pen, path);
            using (var b = new SolidBrush(d.IsSystemDisk ? p.Blonde : p.Muted))
                g.FillEllipse(b, r.X + r.Width / 2 - Theme.Sf(2.5f), r.Bottom - Theme.Sf(7), Theme.Sf(5), Theme.Sf(5));
            using (var pen = new Pen(p.Muted, Theme.Sf(1.2f)))
                g.DrawLine(pen, r.X + Theme.Sf(4), r.Y + Theme.Sf(5), r.Right - Theme.Sf(4), r.Y + Theme.Sf(5));
        }
    }
}
