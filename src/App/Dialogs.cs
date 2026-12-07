using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using JBPartition.Core;

namespace JBPartition.App
{
    /// <summary>Themed modal dialog with a simple top-to-bottom layout.</summary>
    public class DialogBase : Form
    {
        protected int Y;
        protected readonly int Pad = Theme.S(18);
        protected int Inner => ClientSize.Width - Pad * 2;
        protected readonly FlatButton OkBtn, CancelBtn;
        readonly Pane _buttons;

        public DialogBase(string title, int width = 560)
        {
            Text = title;
            Font = Theme.Ui;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false; ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Theme.P.Bg; ForeColor = Theme.P.Text;
            ClientSize = new Size(Theme.S(width), Theme.S(200));
            AutoScaleMode = AutoScaleMode.None;
            KeyPreview = true;
            Y = Pad;

            _buttons = new Pane { Dock = DockStyle.Bottom, Height = Theme.S(56), BackColor = Theme.P.Chrome, LineTop = true };
            OkBtn = new FlatButton(I18n.T("ok")) { Primary = true }; OkBtn.Fit();
            CancelBtn = new FlatButton(I18n.T("cancel")); CancelBtn.Fit();
            OkBtn.Click += (s, e) => { if (Validate2()) { DialogResult = DialogResult.OK; Close(); } };
            CancelBtn.Click += (s, e) => { DialogResult = DialogResult.Cancel; Close(); };
            _buttons.Controls.Add(OkBtn); _buttons.Controls.Add(CancelBtn);
            _buttons.Resize += (s, e) => LayoutButtons();
            Controls.Add(_buttons);
        }

        void LayoutButtons()
        {
            int x = _buttons.Width - Pad;
            foreach (var b in new Control[] { OkBtn, CancelBtn })
            {
                if (!b.Visible) continue;
                x -= b.Width; b.Location = new Point(x, (_buttons.Height - b.Height) / 2); x -= Theme.S(8);
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); }
            base.OnKeyDown(e);
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            ClientSize = new Size(ClientSize.Width, Y + Pad + _buttons.Height);
            LayoutButtons();
            Theme.TitleBar(this);
        }

        protected virtual bool Validate2() => true;

        protected Label AddText(string text, Color? color = null, Font font = null)
        {
            var l = new Label
            {
                Text = text, Font = font ?? Theme.Ui, ForeColor = color ?? Theme.P.Text, BackColor = Color.Transparent,
                Location = new Point(Pad, Y), AutoSize = false, Width = Inner,
            };
            using (var g = CreateGraphics())
                l.Height = TextRenderer.MeasureText(g, text, l.Font, new Size(Inner, 2000), TextFormatFlags.WordBreak).Height + Theme.S(2);
            Controls.Add(l); Y = l.Bottom + Theme.S(10);
            return l;
        }

        protected T AddField<T>(string caption, T box, int width = 0, bool newRow = true, int x = -1) where T : Control
        {
            int px = x < 0 ? Pad : x;
            var c = new Caption(caption) { Location = new Point(px, Y) };
            Controls.Add(c);
            box.Location = new Point(px, Y + Theme.S(18));
            box.Width = width > 0 ? width : Inner;
            Controls.Add(box);
            if (newRow) Y = box.Bottom + Theme.S(12);
            return box;
        }

        protected void Space(int px) { Y += Theme.S(px); }
    }

    public sealed class MessageDialog : DialogBase
    {
        public MessageDialog(string title, string text, bool danger = false, string okText = null, bool showCancel = true, string extra = null)
            : base(title, 520)
        {
            AddText(title, null, Theme.Title);
            AddText(text);
            if (extra != null) AddText(extra, Theme.P.Muted, Theme.Small);
            if (okText != null) { OkBtn.Text = okText; OkBtn.Fit(); }
            if (danger) { OkBtn.Primary = false; OkBtn.Danger = true; }
            CancelBtn.Visible = showCancel;
        }

        public static bool Confirm(IWin32Window owner, string title, string text, bool danger = false, string okText = null)
        {
            using (var d = new MessageDialog(title, text, danger, okText)) return d.ShowDialog(owner) == DialogResult.OK;
        }
        public static void Info(IWin32Window owner, string title, string text)
        {
            using (var d = new MessageDialog(title, text, false, null, false)) d.ShowDialog(owner);
        }
    }

    public sealed class ResizeMoveDialog : DialogBase
    {
        readonly ResizeBar _bar = new ResizeBar();
        readonly NumericUpDown _before, _size, _after;
        bool _sync;
        public long NewOffset => _bar.Offset;
        public long NewLength => _bar.Length;

        public ResizeMoveDialog(DiskInfo d, PartitionInfo p, long minLen, long maxLen, bool minEstimated, string fsNote) : base(I18n.T("dlg_resize"), 620)
        {
            Regions.Window(d, p, out long lo, out long hi);
            AddText(I18n.T("dlg_resize") + " — " + Describe.Name(p) + "  (" + d.Title + ")", null, Theme.Title);
            _bar.CanResize = p.CanResizeFs;
            _bar.CanMove = !p.IsLogical && !p.InUse;
            _bar.LeftEdge = !p.IsLogical;
            _bar.Used = p.UsedBytes;
            _bar.BlockText = Describe.Name(p);
            long start = _bar.CanMove ? Math.Min(Units.AlignUp(lo, Units.MiB), p.Offset) : p.Offset;
            long max = Math.Min(maxLen, hi - start);
            _bar.Init(lo, hi, p.Offset, p.Length, _bar.CanResize ? minLen : p.Length, _bar.CanResize ? max : p.Length);
            _bar.Location = new Point(Pad, Y); _bar.Width = Inner;
            Controls.Add(_bar);
            Y = _bar.Bottom + Theme.S(12);

            int w3 = (Inner - Theme.S(24)) / 3;
            decimal totalMb = (hi - lo) / (decimal)Units.MiB;
            var fb = FieldBox.Number(0, totalMb, 0);
            var fs = FieldBox.Number(0, totalMb, 0);
            var fa = FieldBox.Number(0, totalMb, 0);
            AddField(I18n.T("f_before"), fb, w3, false, Pad);
            AddField(I18n.T("f_size"), fs, w3, false, Pad + w3 + Theme.S(12));
            AddField(I18n.T("f_after"), fa, w3, true, Pad + (w3 + Theme.S(12)) * 2);
            _before = (NumericUpDown)fb.Inner; _size = (NumericUpDown)fs.Inner; _after = (NumericUpDown)fa.Inner;
            _before.Enabled = _bar.CanMove; _size.Enabled = _bar.CanResize; _after.Enabled = _bar.CanMove || _bar.CanResize;

            var info = new List<string>();
            if (_bar.CanResize)
                info.Add(I18n.F("lim_minmax", Units.Size(_bar.MinLen), Units.Size(_bar.MaxLen)) + (minEstimated ? " " + I18n.T("lim_est") : ""));
            if (fsNote != null) info.Add(fsNote);
            if (!_bar.CanResize) info.Add(I18n.F("note_moveonly", Describe.Fs(p)));
            else if (p.Fs == FsKind.BitLocker) info.Add(I18n.T("note_bitlocker"));
            if (p.InUse) info.Add(I18n.T("note_inuse"));
            if (p.IsLogical) info.Add(I18n.T("note_logical"));
            if (d.Style == PartitionStyle.Mbr && (p.ContainsWindows || p.Active) && _bar.CanMove) info.Add(I18n.T("note_mbrboot"));
            AddText(string.Join("\n", info), Theme.P.Muted, Theme.Small);

            _bar.Changed += SyncFields;
            EventHandler h = (s, e) => FromFields(s);
            _before.ValueChanged += h; _size.ValueChanged += h; _after.ValueChanged += h;
            SyncFields();
        }

        void SyncFields()
        {
            _sync = true;
            Set(_before, (_bar.Offset - _bar.Lo) / (decimal)Units.MiB);
            Set(_size, _bar.Length / (decimal)Units.MiB);
            Set(_after, (_bar.Hi - _bar.Offset - _bar.Length) / (decimal)Units.MiB);
            OkBtn.Enabled = _bar.Offset != _bar.OrigOffset || _bar.Length != _bar.OrigLength;
            _sync = false;
        }

        static void Set(NumericUpDown n, decimal v) { v = Math.Round(v, 0); n.Value = Math.Max(n.Minimum, Math.Min(n.Maximum, v)); }

        void FromFields(object sender)
        {
            if (_sync) return;
            long before = (long)_before.Value * Units.MiB, size = (long)_size.Value * Units.MiB, after = (long)_after.Value * Units.MiB;
            if (sender == _before) _bar.Set(_bar.Lo + before, _bar.Length);
            else if (sender == _size) _bar.Set(_bar.Offset, size);
            else
            {
                long end = _bar.Hi - after;
                if (_bar.CanResize) _bar.Set(_bar.Offset, end - _bar.Offset);
                else _bar.Set(end - _bar.Length, _bar.Length);
            }
            SyncFields();
        }
    }

    public sealed class CreateDialog : DialogBase
    {
        readonly ResizeBar _bar = new ResizeBar();
        readonly NumericUpDown _size, _before;
        readonly ComboBox _fs, _letter;
        readonly TextBox _label;
        bool _sync;
        public long NewOffset => _bar.Offset;
        public long NewLength => _bar.Length;
        public FsKind Fs => ((FsChoice)_fs.SelectedItem).Kind;
        public string Label => _label.Text.Trim();
        public char? Letter => _letter.SelectedIndex <= 0 ? (char?)null : _letter.SelectedItem.ToString()[0];

        sealed class FsChoice { public FsKind Kind; public string Text; public override string ToString() => Text; }

        public CreateDialog(DiskInfo d, FreeRegion r, List<char> letters) : base(I18n.T("dlg_create"), 600)
        {
            AddText(I18n.T("dlg_create") + " — " + d.Title, null, Theme.Title);
            long start = Units.AlignUp(r.Offset, Units.MiB);
            long len = Units.AlignDown(r.End - start, Units.MiB);
            if (r.InsideExtended) { start = Units.AlignUp(r.Offset + Units.MiB, Units.MiB); len = Units.AlignDown(r.End - start, Units.MiB); }
            _bar.Init(start, start + len, start, len, Math.Min(len, 8 * Units.MiB), len);
            _bar.Location = new Point(Pad, Y); _bar.Width = Inner;
            Controls.Add(_bar); Y = _bar.Bottom + Theme.S(12);

            int w2 = (Inner - Theme.S(12)) / 2;
            var fs = FieldBox.Number(1, len / Units.MiB, len / Units.MiB);
            var fb = FieldBox.Number(0, len / Units.MiB, 0);
            AddField(I18n.T("f_size"), fs, w2, false, Pad);
            AddField(I18n.T("f_before"), fb, w2, true, Pad + w2 + Theme.S(12));
            _size = (NumericUpDown)fs.Inner; _before = (NumericUpDown)fb.Inner;

            var choices = new List<FsChoice>
            {
                new FsChoice { Kind = FsKind.Ntfs, Text = "NTFS" }, new FsChoice { Kind = FsKind.ExFat, Text = "exFAT" },
                new FsChoice { Kind = FsKind.Fat32, Text = "FAT32 (≤ 32 GB)" }, new FsChoice { Kind = FsKind.Fat16, Text = "FAT (≤ 4 GB)" },
                new FsChoice { Kind = FsKind.Refs, Text = "ReFS" },
                new FsChoice { Kind = FsKind.Ext4, Text = "Ext2/3/4 — " + I18n.T("ext_note") },
                new FsChoice { Kind = FsKind.Unformatted, Text = I18n.T("unformatted") },
            };
            var fc = FieldBox.Combo(choices.Cast<object>().ToArray());
            var lc = FieldBox.Combo(new object[] { I18n.T("none") }.Concat(letters.Select(c => (object)(c + ":"))).ToArray());
            AddField(I18n.T("f_fs"), fc, w2, false, Pad);
            AddField(I18n.T("f_letter"), lc, w2, true, Pad + w2 + Theme.S(12));
            _fs = (ComboBox)fc.Inner; _letter = (ComboBox)lc.Inner;
            if (letters.Count > 0) _letter.SelectedIndex = 1;
            var lb = AddField(I18n.T("f_label"), FieldBox.Input(""));
            _label = (TextBox)lb.Inner; _label.MaxLength = 32;
            if (r.InsideExtended) AddText(I18n.T("note_logical_create"), Theme.P.Muted, Theme.Small);
            _fs.SelectedIndexChanged += (s, e) => { _letter.Enabled = _label.Enabled = Fs != FsKind.Ext4 && Fs != FsKind.Unformatted; };

            _bar.Changed += () => { _sync = true; _size.Value = _bar.Length / Units.MiB; _before.Value = (_bar.Offset - _bar.Lo) / Units.MiB; _sync = false; };
            _size.ValueChanged += (s, e) => { if (!_sync) _bar.Set(_bar.Offset, (long)_size.Value * Units.MiB); };
            _before.ValueChanged += (s, e) => { if (!_sync) _bar.Set(_bar.Lo + (long)_before.Value * Units.MiB, _bar.Length); };
            _bar.OrigOffset = start; // allow aligned positions everywhere
        }

        protected override bool Validate2()
        {
            if (Fs == FsKind.Fat32 && NewLength > 32L * Units.GiB) { MessageDialog.Info(this, I18n.T("dlg_create"), I18n.T("err_fat32_32g")); return false; }
            if (Fs == FsKind.Fat16 && NewLength > 4L * Units.GiB) { MessageDialog.Info(this, I18n.T("dlg_create"), I18n.T("err_fat_4g")); return false; }
            return true;
        }
    }

    public sealed class FormatDialog : DialogBase
    {
        readonly ComboBox _fs, _unit; readonly TextBox _label;
        sealed class Opt { public FsKind K; public override string ToString() => K == FsKind.Fat16 ? "FAT" : K.Display(); }
        public FsKind Fs => ((Opt)_fs.SelectedItem).K;
        public string Label => _label.Text.Trim();
        public int Cluster { get { int i = _unit.SelectedIndex; return i <= 0 ? 0 : 256 << i; } }

        public FormatDialog(PartitionInfo p) : base(I18n.T("dlg_format"), 520)
        {
            AddText(I18n.T("dlg_format") + " — " + Describe.Name(p), null, Theme.Title);
            AddText(I18n.T("warn_format"), Theme.P.Down);
            var opts = new List<object> { new Opt { K = FsKind.Ntfs }, new Opt { K = FsKind.ExFat } };
            if (p.Length <= 32L * Units.GiB) opts.Add(new Opt { K = FsKind.Fat32 });
            if (p.Length <= 4L * Units.GiB) opts.Add(new Opt { K = FsKind.Fat16 });
            opts.Add(new Opt { K = FsKind.Refs });
            var fc = AddField(I18n.T("f_fs"), FieldBox.Combo(opts.ToArray()));
            _fs = (ComboBox)fc.Inner;
            var lb = AddField(I18n.T("f_label"), FieldBox.Input(p.Label));
            _label = (TextBox)lb.Inner; _label.MaxLength = 32;
            var units = new List<object> { I18n.T("default") };
            for (int i = 1; i <= 8; i++) units.Add(Units.Size(256L << i).Replace(" ", " "));
            _unit = (ComboBox)AddField(I18n.T("f_cluster"), FieldBox.Combo(units.ToArray())).Inner;
            OkBtn.Text = I18n.T("btn_format"); OkBtn.Fit();
        }
    }

    public sealed class TextInputDialog : DialogBase
    {
        readonly TextBox _t;
        public string Value => _t.Text.Trim();
        public TextInputDialog(string title, string caption, string value, int maxLen) : base(title, 460)
        {
            AddText(title, null, Theme.Title);
            _t = (TextBox)AddField(caption, FieldBox.Input(value)).Inner;
            _t.MaxLength = maxLen;
        }
    }

    public sealed class ChoiceDialog : DialogBase
    {
        readonly ComboBox _c;
        public int Index => _c.SelectedIndex;
        public object Item => _c.SelectedItem;
        public ChoiceDialog(string title, string caption, IEnumerable<object> items, int selected = 0, string note = null) : base(title, 480)
        {
            AddText(title, null, Theme.Title);
            if (note != null) AddText(note, Theme.P.Muted, Theme.Small);
            _c = (ComboBox)AddField(caption, FieldBox.Combo(items.ToArray())).Inner;
            if (selected >= 0 && selected < _c.Items.Count) _c.SelectedIndex = selected;
        }
    }

    public sealed class ApplyDialog : DialogBase
    {
        readonly CheckBox _backup;
        public ApplyDialog(List<Operation> ops, bool dryRun) : base(I18n.T("dlg_apply"), 600)
        {
            AddText(I18n.F(ops.Count == 1 ? "apply_one" : "apply_n", ops.Count), null, Theme.Title);
            var list = new ListBox
            {
                Location = new Point(Pad, Y), Width = Inner, Height = Theme.S(22) * Math.Min(8, Math.Max(2, ops.Count)) + Theme.S(6),
                BorderStyle = BorderStyle.FixedSingle, BackColor = Theme.P.Field, ForeColor = Theme.P.Text, Font = Theme.Ui,
                IntegralHeight = false, ItemHeight = Theme.S(22), SelectionMode = SelectionMode.None,
            };
            int n = 1;
            foreach (var o in ops) list.Items.Add(n++ + ".  " + o.Describe());
            Controls.Add(list); Y = list.Bottom + Theme.S(12);
            bool risky = ops.Any(o => o is ResizeMoveOp || o is DeleteOp || o is FormatOp || o is CopyOp);
            if (dryRun) AddText(I18n.T("apply_dry"), Theme.P.Muted);
            else if (risky)
            {
                AddText(I18n.T("apply_warn"), Theme.P.Muted, Theme.Small);
                _backup = new CheckBox { Text = I18n.T("apply_backup"), Location = new Point(Pad, Y), AutoSize = true, ForeColor = Theme.P.Text, BackColor = Color.Transparent, Font = Theme.Ui };
                Controls.Add(_backup); Y = _backup.Bottom + Theme.S(8);
                _backup.CheckedChanged += (s, e) => OkBtn.Enabled = _backup.Checked;
                OkBtn.Enabled = false;
            }
            OkBtn.Text = I18n.T("btn_apply"); OkBtn.Fit();
        }
    }

    public sealed class CopyDialog : DialogBase
    {
        sealed class Target { public DiskInfo Disk; public FreeRegion Region; public override string ToString() => Disk.Title + " · " + I18n.T("unalloc") + " " + Units.Size(Region.Length) + " @ " + Units.Size(Region.Offset); }
        readonly ComboBox _c;
        public int TargetDisk => ((Target)_c.SelectedItem).Disk.Number;
        public long TargetOffset => Units.AlignUp(((Target)_c.SelectedItem).Region.Offset, Units.MiB);

        public CopyDialog(PartitionInfo p, List<DiskInfo> disks, out bool any) : base(I18n.T("dlg_copy"), 540)
        {
            AddText(I18n.T("dlg_copy") + " — " + Describe.Name(p) + " (" + Units.Size(p.Length) + ")", null, Theme.Title);
            var targets = new List<object>();
            foreach (var d in disks.Where(x => x.Style != PartitionStyle.Raw && x.Supported && !x.ReadOnly))
                foreach (var r in Regions.FreeRegions(d).Where(r => !r.InsideExtended))
                    if (r.End - Units.AlignUp(r.Offset, Units.MiB) >= p.Length) targets.Add(new Target { Disk = d, Region = r });
            any = targets.Count > 0;
            if (!any) { AddText(I18n.T("copy_none"), Theme.P.Muted); OkBtn.Enabled = false; _c = new ComboBox(); return; }
            _c = (ComboBox)AddField(I18n.T("f_target"), FieldBox.Combo(targets.ToArray())).Inner;
            AddText(I18n.T("copy_note"), Theme.P.Muted, Theme.Small);
        }
    }

    public sealed class BootRepairDialog : DialogBase
    {
        public readonly ComboBox Win, Sys, Fw;
        public BootRepairDialog(List<KeyValuePair<string, PartitionInfo>> windows, List<KeyValuePair<string, PartitionInfo>> systems, bool uefiDefault) : base(I18n.T("dlg_boot"), 520)
        {
            AddText(I18n.T("dlg_boot"), null, Theme.Title);
            AddText(I18n.T("boot_note"), Theme.P.Muted, Theme.Small);
            Win = (ComboBox)AddField(I18n.T("f_windows"), FieldBox.Combo(windows.Select(k => (object)k.Key).ToArray())).Inner;
            Sys = (ComboBox)AddField(I18n.T("f_syspart"), FieldBox.Combo(systems.Select(k => (object)k.Key).ToArray())).Inner;
            Fw = (ComboBox)AddField(I18n.T("f_firmware"), FieldBox.Combo("UEFI", "BIOS", "ALL")).Inner;
            Fw.SelectedIndex = uefiDefault ? 0 : 1;
            OkBtn.Text = I18n.T("btn_repair"); OkBtn.Fit();
        }
    }
}
