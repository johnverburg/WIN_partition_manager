using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using JBPartition.Core;

namespace JBPartition.App
{
    public sealed class MainForm : Form
    {
        readonly bool _demo;
        readonly Settings _set;
        readonly OperationQueue _q = new OperationQueue();
        List<DiskInfo> _preview = new List<DiskInfo>();

        readonly Pane _header = new Pane { Dock = DockStyle.Top, LineBottom = true };
        readonly ProgressStrip _strip = new ProgressStrip { Dock = DockStyle.Top };
        readonly Pane _queuePane = new Pane { Dock = DockStyle.Right, LineLeft = true };
        readonly Pane _status = new Pane { Dock = DockStyle.Bottom, LineTop = true };
        readonly PartitionList _list = new PartitionList { Dock = DockStyle.Fill };
        readonly DiskMap _map = new DiskMap { Dock = DockStyle.Bottom };
        readonly Splitter _split = new Splitter { Dock = DockStyle.Bottom };
        readonly ListBox _queue = new ListBox();
        readonly Label _title = new Label(), _queueTitle = new Label(), _queueCount = new Label(), _statusText = new Label(), _queueHint = new Label();
        readonly Pill _upd = new Pill { Visible = false }, _mode = new Pill(), _lang = new Pill { Arrow = true }, _theme = new Pill { Arrow = true };
        readonly RoundButton _apply = new RoundButton(RoundKind.Apply), _discard = new RoundButton(RoundKind.Discard), _undo = new RoundButton(RoundKind.Undo);
        readonly FlatButton _bResize = new FlatButton(), _bCreate = new FlatButton(), _bDelete = new FlatButton(), _bFormat = new FlatButton(),
                            _bCopy = new FlatButton(), _bMore = new FlatButton { ShowArrow = true }, _bRefresh = new FlatButton();
        readonly ContextMenuStrip _moreMenu = new ContextMenuStrip(), _ctxMenu = new ContextMenuStrip();
        readonly ToolTip _tip = new ToolTip();
        readonly Logo _logo = new Logo();

        public MainForm(bool demo, Settings s)
        {
            _demo = demo; _set = s;
            Text = "Johnny Bravo Partition Manager";
            Font = Theme.Ui;
            AutoScaleMode = AutoScaleMode.None;
            MinimumSize = new Size(Theme.S(980), Theme.S(640));
            var wa = Screen.PrimaryScreen.WorkingArea;
            Size = new Size(Math.Min(Theme.S(1280), wa.Width), Math.Min(Theme.S(820), wa.Height));
            StartPosition = FormStartPosition.CenterScreen;
            if (wa.Width < Theme.S(1100) || wa.Height < Theme.S(700) || WinPe.IsWinPe) WindowState = FormWindowState.Maximized;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            KeyPreview = true;

            BuildHeader();
            BuildQueuePane();
            BuildStatus();
            _map.Height = _set.MapHeight > 80 ? _set.MapHeight : Theme.S(260);
            _split.Height = Theme.S(5); _split.MinExtra = Theme.S(120); _split.MinSize = Theme.S(90);
            _split.SplitterMoved += (o, e) => { _set.MapHeight = _map.Height; };

            Controls.Add(_list);
            Controls.Add(_split);
            Controls.Add(_map);
            Controls.Add(_queuePane);
            Controls.Add(_status);
            Controls.Add(_strip);
            Controls.Add(_header);

            _list.SelectionChanged += () => { _map.SelectedKey = _list.SelectedKey; _map.Invalidate(); UpdateButtons(); };
            _map.Picked += k => { _list.Select(k); _list.Focus(); };
            _list.ItemActivated += DefaultAction;
            _map.Activated += DefaultAction;
            _list.ContextRequested += ShowContext;
            _map.ContextRequested += ShowContext;
            _moreMenu.Renderer = _ctxMenu.Renderer = new MenuRenderer();
            _moreMenu.Opening += (o, e) => FillMenu(_moreMenu, true);
            _ctxMenu.Opening += (o, e) => FillMenu(_ctxMenu, false);

            Theme.Changed += Restyle;
            I18n.Changed += Relabel;
            AppLog.Line += s => { if (IsHandleCreated) BeginInvoke((Action)(() => _statusText.Text = s.Split('\n')[0])); };
            Relabel();
            Restyle();
        }

        // ------------------------------------------------------------------ layout

        void BuildHeader()
        {
            _header.Height = Theme.S(40 + 64);
            _logo.Location = new Point(Theme.S(14), Theme.S(9)); _logo.Size = new Size(Theme.S(22), Theme.S(22));
            _title.AutoSize = true; _title.Font = Theme.Title; _title.Location = new Point(Theme.S(42), Theme.S(11)); _title.BackColor = Color.Transparent;
            _mode.Visible = false;
            _header.Controls.AddRange(new Control[] { _logo, _title, _mode, _upd, _lang, _theme });
            _upd.Click += (o, e) => ShowUpdate();
            _lang.Click += (o, e) => PopLang();
            _theme.Click += (o, e) => PopTheme();

            int y = Theme.S(40);
            _apply.Location = new Point(Theme.S(12), y);
            _discard.Location = new Point(_apply.Right + Theme.S(2), y + (_apply.Height - _discard.Height) / 2);
            _undo.Location = new Point(_discard.Right, _discard.Top);
            _header.Controls.AddRange(new Control[] { _apply, _discard, _undo });
            _apply.Click += (o, e) => Apply();
            _discard.Click += (o, e) => { if (_q.Ops.Count > 0 && MessageDialog.Confirm(this, I18n.T("discard"), I18n.T("discard_q"))) { _q.Clear(); Refresh2(); } };
            _undo.Click += (o, e) => { _q.Undo(); Refresh2(); };

            foreach (var b in new[] { _bResize, _bCreate, _bDelete, _bFormat, _bCopy, _bMore, _bRefresh }) _header.Controls.Add(b);
            _bResize.Click += (o, e) => DoResize();
            _bCreate.Click += (o, e) => DoCreate();
            _bDelete.Click += (o, e) => DoDelete();
            _bFormat.Click += (o, e) => DoFormat();
            _bCopy.Click += (o, e) => DoCopy();
            _bMore.Click += (o, e) => _moreMenu.Show(_bMore, new Point(0, _bMore.Height + Theme.S(2)));
            _bRefresh.Click += (o, e) => Rescan();
            _header.Resize += (o, e) => LayoutHeader();
        }

        void LayoutHeader()
        {
            int r = _header.Width - Theme.S(14);
            _lang.Fit(); _theme.Fit(); _mode.Fit();
            _lang.Location = new Point(r - _lang.Width, Theme.S(8)); r = _lang.Left - Theme.S(8);
            _theme.Location = new Point(r - _theme.Width, Theme.S(8)); r = _theme.Left - Theme.S(8);
            if (_upd.Visible) { _upd.Fit(); _upd.Location = new Point(r - _upd.Width, Theme.S(8)); }
            _mode.Location = new Point(_title.Right + Theme.S(12), Theme.S(8));

            int x = _undo.Right + Theme.S(14), y = Theme.S(40) + (_apply.Height - Theme.S(28)) / 2;
            foreach (var b in new[] { _bResize, _bCreate, _bDelete, _bFormat, _bCopy, _bMore })
            {
                b.Fit(); b.Location = new Point(x, y); x = b.Right + Theme.S(8);
            }
            _bRefresh.Fit();
            _bRefresh.Location = new Point(Math.Max(x + Theme.S(8), _header.Width - Theme.S(14) - _bRefresh.Width), y);
        }

        void BuildQueuePane()
        {
            _queuePane.Width = Theme.S(300);
            _queueTitle.Font = Theme.UiBold; _queueTitle.AutoSize = true; _queueTitle.Location = new Point(Theme.S(16), Theme.S(12));
            _queueCount.Font = Theme.Small; _queueCount.AutoSize = true; _queueCount.TextAlign = ContentAlignment.MiddleRight;
            _queue.BorderStyle = BorderStyle.None; _queue.DrawMode = DrawMode.OwnerDrawVariable; _queue.IntegralHeight = false;
            _queue.Location = new Point(Theme.S(10), Theme.S(40));
            _queue.MeasureItem += (o, e) =>
            {
                var s = _queue.Items[e.Index].ToString();
                var sz = TextRenderer.MeasureText(e.Graphics, s, Theme.Ui, new Size(_queue.Width - Theme.S(42), 1000), TextFormatFlags.WordBreak);
                e.ItemHeight = Math.Max(Theme.S(30), sz.Height + Theme.S(14));
            };
            _queue.DrawItem += (o, e) =>
            {
                if (e.Index < 0) return;
                var p = Theme.P; var g = e.Graphics;
                using (var b = new SolidBrush(p.Bg)) g.FillRectangle(b, e.Bounds);
                Theme.Hq(g);
                var c = new RectangleF(e.Bounds.X + Theme.S(4), e.Bounds.Y + Theme.S(7), Theme.S(18), Theme.S(18));
                using (var b = new SolidBrush(p.Blonde)) g.FillEllipse(b, c);
                TextRenderer.DrawText(g, (e.Index + 1).ToString(), Theme.SmallBold, Rectangle.Round(c), p.BlondeInk, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                var tr = new Rectangle(e.Bounds.X + Theme.S(30), e.Bounds.Y + Theme.S(7), e.Bounds.Width - Theme.S(36), e.Bounds.Height - Theme.S(10));
                TextRenderer.DrawText(g, _queue.Items[e.Index].ToString(), Theme.Ui, tr, p.Text, TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                using (var pen = new Pen(p.LineSoft)) g.DrawLine(pen, e.Bounds.X, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
            };
            _queueHint.Font = Theme.Small; _queueHint.AutoSize = false;
            _queuePane.Controls.AddRange(new Control[] { _queueTitle, _queueCount, _queue, _queueHint });
            Resize += (o, e) => { int w = ClientSize.Width < Theme.S(1200) ? Theme.S(240) : Theme.S(300); if (_queuePane.Width != w) _queuePane.Width = w; };
            _queuePane.Resize += (o, e) =>
            {
                _queueCount.Location = new Point(_queuePane.Width - _queueCount.Width - Theme.S(14), Theme.S(14));
                _queueHint.SetBounds(Theme.S(16), _queuePane.Height - Theme.S(96), _queuePane.Width - Theme.S(28), Theme.S(88));
                _queue.SetBounds(Theme.S(10), Theme.S(40), _queuePane.Width - Theme.S(16), _queueHint.Top - Theme.S(48));
            };
        }

        void BuildStatus()
        {
            _status.Height = Theme.S(26);
            _statusText.Font = Theme.Small; _statusText.AutoSize = false; _statusText.Dock = DockStyle.Fill;
            _statusText.TextAlign = ContentAlignment.MiddleLeft; _statusText.Padding = new Padding(Theme.S(12), 0, 0, 0);
            _statusText.AutoEllipsis = true;
            _status.Controls.Add(_statusText);
        }

        void Relabel()
        {
            _title.Text = "Johnny Bravo Partition Manager";
            _bResize.Text = I18n.T("b_resize"); _bCreate.Text = I18n.T("b_create"); _bDelete.Text = I18n.T("b_delete");
            _bFormat.Text = I18n.T("b_format"); _bCopy.Text = I18n.T("b_copy"); _bMore.Text = I18n.T("b_more"); _bRefresh.Text = I18n.T("b_refresh");
            _lang.Text = I18n.Lang == "en" ? "English" : I18n.Lang == "de" ? "Deutsch" : "Nederlands";
            _theme.Text = I18n.T("theme_" + Theme.Mode);
            _tip.SetToolTip(_apply, I18n.T("tip_apply")); _tip.SetToolTip(_discard, I18n.T("tip_discard")); _tip.SetToolTip(_undo, I18n.T("tip_undo"));
            _queueTitle.Text = I18n.T("queue");
            _queueHint.Text = I18n.T("queue_hint");
            UpdateMode();
            Refresh2(false);
            LayoutHeader();
        }

        void UpdateMode()
        {
            var parts = new List<string>();
            if (_demo) parts.Add(I18n.T("mode_demo"));
            if (WinPe.IsWinPe) parts.Add(I18n.T("mode_winpe"));
            if (_set.DryRun) parts.Add(I18n.T("mode_dry"));
            _mode.Visible = parts.Count > 0;
            _mode.Text = string.Join(" · ", parts);
            _mode.Dot = _set.DryRun || _demo ? Theme.P.Blonde : Theme.P.Up;
            _mode.Fit();
        }

        void Restyle()
        {
            var p = Theme.P;
            BackColor = p.Bg; ForeColor = p.Text;
            _header.BackColor = p.Chrome; _status.BackColor = p.Chrome; _queuePane.BackColor = p.Bg;
            _title.ForeColor = p.Text; _queueTitle.ForeColor = p.Text; _queueCount.ForeColor = p.Muted; _queueHint.ForeColor = p.Muted;
            _statusText.ForeColor = p.Muted; _queue.BackColor = p.Bg; _split.BackColor = p.LineSoft;
            _strip.BackColor = p.Chrome;
            if (IsHandleCreated) Theme.TitleBar(this);
            UpdateMode();
            foreach (Control c in AllControls(this)) c.Invalidate();
            _theme.Text = I18n.T("theme_" + Theme.Mode); _theme.Fit();
            LayoutHeader();
        }

        static IEnumerable<Control> AllControls(Control root)
        {
            foreach (Control c in root.Controls) { yield return c; foreach (var x in AllControls(c)) yield return x; }
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            Theme.TitleBar(this);
            LayoutHeader();
            Rescan();
            if (!_demo) BeginInvoke((Action)CheckJournals);
            if (_set.AutoUpdate && Updater.Kind() != InstallKind.None && Environment.OSVersion.Platform == PlatformID.Win32NT) CheckUpdate(false);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_q.Ops.Count > 0 && e.CloseReason == CloseReason.UserClosing &&
                !MessageDialog.Confirm(this, I18n.T("quit"), I18n.F("quit_q", _q.Ops.Count), true, I18n.T("quit")))
            { e.Cancel = true; return; }
            _set.Save();
            if (WinPe.IsWinPe && e.CloseReason == CloseReason.UserClosing)
            {
                using (var d = new ChoiceDialog(I18n.T("pe_exit"), I18n.T("pe_exit_q"), new object[] { I18n.T("pe_reboot"), I18n.T("pe_shutdown"), I18n.T("pe_cmd") }))
                    if (d.ShowDialog(this) == DialogResult.OK)
                    {
                        if (d.Index == 0) Process.Start("wpeutil", "reboot");
                        else if (d.Index == 1) Process.Start("wpeutil", "shutdown");
                    }
            }
            base.OnFormClosing(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.F5) Rescan();
            if (e.Control && e.KeyCode == Keys.Z) { _q.Undo(); Refresh2(); }
            if (e.KeyCode == Keys.Delete && _list.Focused) DoDelete();
            base.OnKeyDown(e);
        }

        // ------------------------------------------------------------------ data

        void Rescan()
        {
            Cursor = Cursors.WaitCursor;
            _strip.Indeterminate = true;
            try
            {
                _q.Real = _demo ? DemoData.Disks() : DiskScanner.Scan(AppLog.Write);
                if (_q.Ops.Count > 0)
                {
                    try { _q.Preview(); }
                    catch { _q.Clear(); MessageDialog.Info(this, I18n.T("queue"), I18n.T("queue_reset")); }
                }
                AppLog.Write(I18n.F("scanned", _q.Real.Count));
            }
            catch (Exception ex) { AppLog.Write("Scan: " + ex); MessageDialog.Info(this, I18n.T("err"), ex.Message); }
            finally { _strip.Indeterminate = false; _strip.Value = 0; Cursor = Cursors.Default; }
            Refresh2();
        }

        void Refresh2(bool rebuild = true)
        {
            try { _preview = _q.Preview(); }
            catch (Exception ex) { AppLog.Write("Preview: " + ex.Message); _q.Undo(); _preview = _q.Preview(); }
            var items = Item.Build(_preview);
            _list.SetItems(items);
            _map.SetItems(items);
            _map.SelectedKey = _list.SelectedKey;
            _queue.Items.Clear();
            foreach (var op in _q.Ops) _queue.Items.Add(op.Describe());
            _queueCount.Text = I18n.F(_q.Ops.Count == 1 ? "ops_one" : "ops_n", _q.Ops.Count);
            _queueCount.Location = new Point(_queuePane.Width - _queueCount.PreferredWidth - Theme.S(14), Theme.S(14));
            UpdateButtons();
        }

        Item Sel => _list.Selected;
        PartitionInfo SelPart => Sel?.Part;
        DiskInfo SelDisk => Sel?.Disk;
        DiskInfo RealDisk(int n) => _q.Real.FirstOrDefault(d => d.Number == n);

        bool Editable(DiskInfo d) => d != null && d.Supported && !d.ReadOnly && !d.Offline;
        bool CanResize(PartitionInfo p, DiskInfo d) => p != null && Editable(d) && !p.PendingNew && !p.PendingChanged && !p.IsDynamic && !IsHiddenMove(p);
        static bool IsHiddenMove(PartitionInfo p) => p.GptType == Executor.GptMoving || p.MbrType == Executor.MbrMoving;
        bool CanCreate => Sel?.Free != null && Editable(SelDisk);
        bool CanDelete => SelPart != null && Editable(SelDisk) && !SelPart.InUse && !SelPart.PendingNew;
        bool CanFormat => SelPart != null && Editable(SelDisk) && !SelPart.InUse && !SelPart.PendingNew && !SelPart.IsMsr && !SelPart.IsExtendedContainer;
        bool CanCopy => SelPart != null && Editable(SelDisk) && !SelPart.InUse && !SelPart.PendingNew && !SelPart.PendingChanged && !SelPart.IsLogical;
        bool HasVolume(PartitionInfo p) => p != null && (p.VolumeGuidPath != null || _demo) && p.Fs != FsKind.Unknown && p.Fs != FsKind.Ext2 && p.Fs != FsKind.Ext3 && p.Fs != FsKind.Ext4 && !p.IsMsr;

        void UpdateButtons()
        {
            _bResize.Enabled = CanResize(SelPart, SelDisk);
            _bCreate.Enabled = CanCreate;
            _bDelete.Enabled = CanDelete;
            _bFormat.Enabled = CanFormat;
            _bCopy.Enabled = CanCopy;
            _apply.Enabled = _discard.Enabled = _undo.Enabled = _q.Ops.Count > 0;
            _queueHint.Visible = true;
        }

        // ------------------------------------------------------------------ actions

        void DefaultAction()
        {
            if (Sel?.Free != null) DoCreate();
            else if (CanResize(SelPart, SelDisk)) DoResize();
        }

        string Target(PartitionInfo p, DiskInfo d) => Describe.Name(p) + " (" + d.Title + ")";

        void Queue(Operation op, PartitionInfo p, DiskInfo d)
        {
            op.Target = p != null ? Target(p, d) : d.Title;
            _q.Add(op);
            try { _q.Preview(); }
            catch (Exception ex) { _q.Undo(); MessageDialog.Info(this, I18n.T("err"), ex.Message); }
            Refresh2();
            AppLog.Write(I18n.T("queued") + ": " + op.Describe());
        }

        void DoResize()
        {
            var p = SelPart; var d = SelDisk;
            if (!CanResize(p, d)) return;
            if (p.InUse && !p.CanResizeFs)
            { MessageDialog.Info(this, I18n.T("dlg_resize"), I18n.F("note_inuse_fixed", Describe.Fs(p))); return; }
            long min, max; bool est; string note;
            Cursor = Cursors.WaitCursor;
            try { SizeLimits.Get(RealDisk(d.Number) ?? d, p, _demo, out min, out max, out est, out note); }
            catch (Exception ex) { min = max = p.Length; est = false; note = ex.Message; }
            finally { Cursor = Cursors.Default; }
            using (var dlg = new ResizeMoveDialog(d, p, min, max, est, note))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                if (dlg.NewOffset == p.Offset && dlg.NewLength == p.Length) return;
                Queue(new ResizeMoveOp { Disk = d.Number, Offset = p.Offset, Length = p.Length, NewOffset = dlg.NewOffset, NewLength = dlg.NewLength }, p, d);
                _list.Select(d.Number + ":" + dlg.NewOffset);
            }
        }

        void DoCreate()
        {
            if (!CanCreate) return;
            var d = SelDisk; var r = Sel.Free;
            if (d.Style == PartitionStyle.Mbr && !r.InsideExtended && d.Partitions.Count(x => !x.IsLogical) >= 4)
            { MessageDialog.Info(this, I18n.T("dlg_create"), I18n.T("err_mbr4")); return; }
            var used = new HashSet<char>(_preview.SelectMany(x => x.Partitions).Select(x => x.Letter).Where(l => l != null).Select(l => l[0]));
            var letters = (_demo ? Enumerable.Range('H', 19).Select(i => (char)i).ToList() : TempMount.FreeLetters()).Where(c => !used.Contains(c)).ToList();
            using (var dlg = new CreateDialog(d, r, letters))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                Queue(new CreateOp { Disk = d.Number, Offset = dlg.NewOffset, Length = dlg.NewLength, Fs = dlg.Fs, Label = dlg.Label, Letter = dlg.Letter, Logical = r.InsideExtended }, null, d);
                _list.Select(d.Number + ":" + dlg.NewOffset);
            }
        }

        void DoDelete()
        {
            if (!CanDelete) return;
            var p = SelPart; var d = SelDisk;
            string extra = p.IsEfi || p.IsRecovery || p.IsMsr || p.ContainsWindows ? I18n.T("del_special") : null;
            using (var m = new MessageDialog(I18n.T("b_delete"), I18n.F("del_q", Target(p, d)), true, I18n.T("b_delete"), true, extra))
                if (m.ShowDialog(this) != DialogResult.OK) return;
            Queue(new DeleteOp { Disk = d.Number, Offset = p.Offset }, p, d);
        }

        void DoFormat()
        {
            if (!CanFormat) return;
            var p = SelPart; var d = SelDisk;
            using (var dlg = new FormatDialog(p))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                Queue(new FormatOp { Disk = d.Number, Offset = p.Offset, Fs = dlg.Fs, Label = dlg.Label, ClusterSize = dlg.Cluster }, p, d);
            }
        }

        void DoCopy()
        {
            if (!CanCopy) return;
            var p = SelPart; var d = SelDisk;
            using (var dlg = new CopyDialog(p, _preview, out bool any))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK || !any) return;
                Queue(new CopyOp { Disk = d.Number, Offset = p.Offset, Length = p.Length, TargetDisk = dlg.TargetDisk, TargetOffset = dlg.TargetOffset }, p, d);
            }
        }

        void DoLabel()
        {
            var p = SelPart; var d = SelDisk;
            using (var dlg = new TextInputDialog(I18n.T("m_label"), I18n.T("f_label"), p.Label, p.Fs.IsFat() ? 11 : 32))
                if (dlg.ShowDialog(this) == DialogResult.OK && dlg.Value != p.Label)
                    Queue(new LabelOp { Disk = d.Number, Offset = p.Offset, Label = dlg.Value }, p, d);
        }

        void DoLetter()
        {
            var p = SelPart; var d = SelDisk;
            var used = new HashSet<char>(_preview.SelectMany(x => x.Partitions).Where(x => x != p).Select(x => x.Letter).Where(l => l != null).Select(l => l[0]));
            var free = (_demo ? Enumerable.Range('D', 23).Select(i => (char)i).ToList() : TempMount.FreeLetters()).Where(c => !used.Contains(c)).ToList();
            if (p.Letter != null && !free.Contains(p.Letter[0])) free.Insert(0, p.Letter[0]);
            var items = new List<object> { I18n.T("none") }.Concat(free.OrderBy(c => c).Select(c => (object)(c + ":"))).ToList();
            int sel = p.Letter == null ? 0 : items.FindIndex(o => o.ToString() == p.Letter);
            using (var dlg = new ChoiceDialog(I18n.T("m_letter"), I18n.T("f_letter"), items, sel))
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    char? l = dlg.Index <= 0 ? (char?)null : dlg.Item.ToString()[0];
                    if ((l?.ToString() + ":") != (p.Letter ?? ":") ) Queue(new LetterOp { Disk = d.Number, Offset = p.Offset, Letter = l }, p, d);
                }
        }

        void DoInit()
        {
            var d = SelDisk;
            using (var dlg = new ChoiceDialog(I18n.T("m_init"), I18n.T("f_style"), new object[] { "GPT (UEFI)", "MBR (BIOS)" }, 0, I18n.T("init_note")))
                if (dlg.ShowDialog(this) == DialogResult.OK)
                    Queue(new InitDiskOp { Disk = d.Number, Style = dlg.Index == 0 ? PartitionStyle.Gpt : PartitionStyle.Mbr }, null, d);
        }

        void DoCheck()
        {
            var p = SelPart;
            if (_demo || p?.Letter == null && p?.VolumeGuidPath == null) { MessageDialog.Info(this, I18n.T("m_check"), I18n.T("demo_only")); return; }
            string target = p.Letter ?? p.VolumeGuidPath.TrimEnd('\\');
            bool fix = MessageDialog.Confirm(this, I18n.T("m_check"), I18n.F("check_q", Describe.Name(p)), false, I18n.T("check_fix"));
            try { Process.Start(new ProcessStartInfo("cmd.exe", "/k chkdsk " + target + (fix ? " /f" : "")) { UseShellExecute = true }); }
            catch (Exception ex) { MessageDialog.Info(this, I18n.T("err"), ex.Message); }
        }

        void DoBootRepair()
        {
            var all = _q.Real.SelectMany(d => d.Partitions.Select(p => new { d, p })).ToList();
            var wins = all.Where(x => x.p.ContainsWindows).Select(x => new KeyValuePair<string, PartitionInfo>(Describe.Name(x.p) + " — " + x.d.Title + " · " + Units.Size(x.p.Length), x.p)).ToList();
            var syss = all.Where(x => x.p.IsEfi || x.p.Active || x.p.ContainsWindows).Select(x => new KeyValuePair<string, PartitionInfo>(Describe.Name(x.p) + " — " + x.d.Title + " · " + Describe.Type(x.d, x.p), x.p)).ToList();
            if (wins.Count == 0 || syss.Count == 0 || _demo) { MessageDialog.Info(this, I18n.T("dlg_boot"), _demo ? I18n.T("demo_only") : I18n.T("boot_none")); return; }
            using (var dlg = new BootRepairDialog(wins, syss, syss.Any(s => s.Value.IsEfi)))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                var w = wins[dlg.Win.SelectedIndex].Value; var s = syss[dlg.Sys.SelectedIndex].Value; var fw = dlg.Fw.SelectedItem.ToString();
                try
                {
                    using (var tw = new TempMount(w))
                    using (var ts = new TempMount(s))
                    {
                        string log = "";
                        bool ok = BootFix.BcdBoot(Path.Combine(tw.Root, "Windows"), ts.Root, fw, x => { log = x; AppLog.Write(x); });
                        MessageDialog.Info(this, I18n.T("dlg_boot"), (ok ? I18n.T("boot_ok") : I18n.T("boot_fail")) + "\n\n" + log);
                    }
                }
                catch (Exception ex) { MessageDialog.Info(this, I18n.T("err"), ex.Message); }
            }
        }

        void CheckJournals()
        {
            List<MoveJournal> js;
            try { js = MoveJournal.LoadAll(MoveJournal.DefaultDirectory()); } catch { return; }
            foreach (var j in js)
            {
                if (!MessageDialog.Confirm(this, I18n.T("resume_t"), I18n.F("resume_q", j.DiskNumber, Units.Size(j.Length), Units.Size(j.Source), Units.Size(j.Target),
                        Math.Min(100, j.CompletedChunks * j.Chunk * 100 / Math.Max(1, j.Length))), false, I18n.T("resume_b")))
                    continue;
                var ctx = new ExecContext { Verify = _set.Verify, JournalDir = j.Directory };
                using (var pd = new ProgressDialog(I18n.T("resume_t"), 1, ctx, (ex, step) => { step(0); ex.Resume(j); }))
                    pd.ShowDialog(this);
            }
            if (js.Count > 0) Rescan();
        }

        void Apply()
        {
            if (_q.Ops.Count == 0) return;
            using (var a = new ApplyDialog(_q.Ops, _set.DryRun || _demo))
                if (a.ShowDialog(this) != DialogResult.OK) return;
            var ops = _q.Ops.ToList();
            var ctx = new ExecContext { DryRun = _set.DryRun || _demo, Verify = _set.Verify, JournalDir = _demo ? Path.GetTempPath() : null };
            _apply.SetBusy(true);
            using (var pd = new ProgressDialog(I18n.T("applying"), ops.Count, ctx, (ex, step) =>
            {
                for (int i = 0; i < ops.Count; i++)
                {
                    if (ctx.PauseRequested()) throw new OperationCanceledException(I18n.T("paused"));
                    step(i);
                    if (_demo) { ctx.Log("[demo] " + ops[i].Describe()); System.Threading.Thread.Sleep(600); continue; }
                    ex.Execute(ops[i]);
                }
            }))
                pd.ShowDialog(this);
            _apply.SetBusy(false);
            if (_demo && !_set.DryRun)
            {
                // demo: keep the result as the new "real" layout
                _q.Real = _q.Preview(); foreach (var d in _q.Real) foreach (var p in d.Partitions) p.PendingNew = p.PendingChanged = false;
                _q.Clear(); Refresh2(); return;
            }
            _q.Clear();
            Rescan();
        }

        // ------------------------------------------------------------------ updates

        ReleaseInfo _release;

        void CheckUpdate(bool manual)
        {
            System.Threading.ThreadPool.QueueUserWorkItem(_ =>
            {
                ReleaseInfo r = null; Exception err = null;
                try { r = Updater.CheckNewer(); } catch (Exception ex) { err = ex; AppLog.Write("Update check: " + ex.Message); }
                if (!IsHandleCreated) return;
                BeginInvoke((Action)(() =>
                {
                    _release = r;
                    _upd.Visible = r != null;
                    if (r != null) { _upd.Text = I18n.F("upd_pill", r.Version); _upd.Dot = Theme.P.Blonde; _upd.Fit(); LayoutHeader(); }
                    if (manual)
                    {
                        if (err != null) MessageDialog.Info(this, I18n.T("upd_title"), I18n.T("upd_failed") + "\n\n" + err.Message);
                        else if (r == null) MessageDialog.Info(this, I18n.T("upd_title"), I18n.F("upd_none", Updater.Current));
                        else ShowUpdate();
                    }
                }));
            });
        }

        void ShowUpdate()
        {
            if (_release == null) return;
            var kind = Updater.Kind();
            using (var d = new UpdateDialog(_release, kind))
                if (d.ShowDialog(this) != DialogResult.OK) return;
            if (_q.Ops.Count > 0 && !MessageDialog.Confirm(this, I18n.T("upd_title"), I18n.F("quit_q", _q.Ops.Count), true, I18n.T("upd_install"))) return;
            bool exit = false; Exception err = null;
            var r = _release;
            Cursor = Cursors.WaitCursor; _strip.Indeterminate = true;
            var t = new System.Threading.Thread(() =>
            {
                try { exit = Updater.Install(r, s => BeginInvoke((Action)(() => _statusText.Text = s))); }
                catch (Exception ex) { err = ex; AppLog.Write("Update: " + ex); }
            }) { IsBackground = true };
            t.Start();
            while (t.IsAlive) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
            Cursor = Cursors.Default; _strip.Indeterminate = false;
            if (err != null) { MessageDialog.Info(this, I18n.T("upd_title"), I18n.T("upd_failed") + "\n\n" + err.Message); return; }
            if (exit) { _q.Clear(); _set.Save(); Application.Exit(); }
        }

        // ------------------------------------------------------------------ test hooks (screenshots)

        public void Shown2()
        {
            // queue a typical job: move the recovery partition to the end, then grow C:
            var d0 = _preview.FirstOrDefault(d => d.Number == 0);
            var rec = d0?.Partitions.FirstOrDefault(p => p.IsRecovery);
            if (rec != null)
            {
                long newOff = Units.AlignDown(d0.UsableEnd - rec.Length, Units.MiB);
                Queue(new ResizeMoveOp { Disk = 0, Offset = rec.Offset, Length = rec.Length, NewOffset = newOff, NewLength = rec.Length }, rec, d0);
                var c = _preview.First(d => d.Number == 0).Partitions.First(p => p.IsRunningSystem);
                Queue(new ResizeMoveOp { Disk = 0, Offset = c.Offset, Length = c.Length, NewOffset = c.Offset, NewLength = newOff - c.Offset }, c, d0);
                _list.Select("1:" + Units.MiB);
            }
        }

        public Form MakeDialog(string name)
        {
            var d1 = _preview.FirstOrDefault(d => d.Number == 1);
            switch (name)
            {
                case "resize":
                    var p = d1.Partitions[1];
                    return new ResizeMoveDialog(d1, p, 9 * Units.GiB + 400 * Units.MiB, 32 * Units.GiB + 900 * Units.MiB, false, I18n.F("note_fatmax", Units.Size(32 * Units.GiB + 900 * Units.MiB)));
                case "resizebl":
                    var bl = d1.Partitions.First(x => x.Fs == FsKind.BitLocker);
                    return new ResizeMoveDialog(d1, bl, 14 * Units.GiB, long.MaxValue, false, null);
                case "update":
                    var rel = new ReleaseInfo { Version = new Version(1, 0, 2), Tag = "v1.0.2", Notes = "Bug fix release of **Johnny Bravo Partition Manager**.\n\n**Changed**\n- Example change one\n- Example change two" };
                    return new UpdateDialog(rel, InstallKind.Setup);
                case "create": return new CreateDialog(d1, Regions.FreeRegions(d1).Last(), new List<char> { 'H', 'I', 'J' });
                case "apply": return new ApplyDialog(_q.Ops, false);
                case "format": return new FormatDialog(d1.Partitions[0]);
            }
            return null;
        }

        // ------------------------------------------------------------------ menus

        void ShowContext(Point screen) { _ctxMenu.Show(screen); }

        void FillMenu(ContextMenuStrip m, bool more)
        {
            m.Items.Clear();
            var p = SelPart; var d = SelDisk;
            ToolStripMenuItem Add(string key, Action a, bool enabled = true, bool check = false)
            {
                var it = new ToolStripMenuItem(I18n.T(key)) { Enabled = enabled, Checked = check, Font = Theme.Ui };
                it.Click += (o, e) => a();
                m.Items.Add(it); return it;
            }
            if (!more)
            {
                Add("b_resize", DoResize, CanResize(p, d));
                Add("b_create", DoCreate, CanCreate);
                Add("b_delete", DoDelete, CanDelete);
                Add("b_format", DoFormat, CanFormat);
                Add("b_copy", DoCopy, CanCopy);
                m.Items.Add(new ToolStripSeparator());
            }
            bool vol = HasVolume(p) && Editable(d) && !p.PendingNew;
            Add("m_label", DoLabel, vol && p.Fs != FsKind.BitLocker);
            Add("m_letter", DoLetter, vol && !p.IsRunningSystem);
            Add("m_active", () => Queue(new ActiveOp { Disk = d.Number, Offset = p.Offset }, p, d), p != null && Editable(d) && d.Style == PartitionStyle.Mbr && !p.IsLogical && !p.Active && !p.PendingNew);
            Add("m_check", DoCheck, p != null && HasVolume(p) && !p.PendingNew);
            Add("m_explore", () => { try { Process.Start("explorer.exe", p.Letter + "\\"); } catch { } }, !_demo && p?.Letter != null && !p.PendingNew && !WinPe.IsWinPe);
            m.Items.Add(new ToolStripSeparator());
            Add("m_init", DoInit, d != null && d.Style == PartitionStyle.Raw && !d.ReadOnly && !d.Offline);
            if (!more) return;
            Add("m_boot", DoBootRepair);
            Add("m_resume", () => { if (!_demo) CheckJournals(); }, !_demo);
            m.Items.Add(new ToolStripSeparator());
            Add("m_dry", () => { _set.DryRun = !_set.DryRun; _set.Save(); UpdateMode(); LayoutHeader(); _header.Invalidate(); }, !_demo, _set.DryRun || _demo);
            Add("m_verify", () => { _set.Verify = !_set.Verify; _set.Save(); }, true, _set.Verify);
            m.Items.Add(new ToolStripSeparator());
            Add("m_log", () => { try { if (AppLog.File != null) Process.Start("notepad.exe", AppLog.File); } catch { } }, AppLog.File != null);
            Add("m_cmd", () => { try { Process.Start("cmd.exe"); } catch { } });
            m.Items.Add(new ToolStripSeparator());
            Add("m_update", () => CheckUpdate(true), !_demo && Updater.Kind() != InstallKind.None);
            Add("m_autoupdate", () => { _set.AutoUpdate = !_set.AutoUpdate; _set.Save(); }, Updater.Kind() != InstallKind.None, _set.AutoUpdate);
            Add("m_about", () => MessageDialog.Info(this, "Johnny Bravo Partition Manager",
                I18n.F("about", Application.ProductVersion, Environment.Is64BitProcess ? "64-bit" : "32-bit", Environment.OSVersion.VersionString,
                       Environment.Version.ToString(), AppLog.File ?? "-")));
        }

        void PopLang()
        {
            var m = new ContextMenuStrip { Renderer = new MenuRenderer() };
            foreach (var kv in new[] { new[] { "nl", "Nederlands" }, new[] { "en", "English" }, new[] { "de", "Deutsch" } })
            {
                var it = new ToolStripMenuItem(kv[1]) { Checked = I18n.Lang == kv[0], Font = Theme.Ui };
                string code = kv[0];
                it.Click += (o, e) => { _set.Lang = code; _set.Save(); I18n.Set(code); };
                m.Items.Add(it);
            }
            m.Show(_lang, new Point(0, _lang.Height + Theme.S(2)));
        }

        void PopTheme()
        {
            var m = new ContextMenuStrip { Renderer = new MenuRenderer() };
            foreach (var mode in new[] { "auto", "light", "dark" })
            {
                var it = new ToolStripMenuItem(I18n.T("theme_" + mode)) { Checked = Theme.Mode == mode, Font = Theme.Ui };
                string md = mode;
                it.Click += (o, e) => { _set.Theme = md; _set.Save(); Theme.SetMode(md); };
                m.Items.Add(it);
            }
            m.Show(_theme, new Point(0, _theme.Height + Theme.S(2)));
        }

        /// <summary>The app mark: the blond quiff in a circle.</summary>
        sealed class Logo : Control
        {
            public Logo() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true); }
            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics; Theme.Hq(g); g.Clear(Parent.BackColor);
                var r = new RectangleF(1, 1, Width - 2, Height - 2);
                using (var b = new SolidBrush(Theme.P.Blonde)) g.FillEllipse(b, r);
                using (var b = new SolidBrush(Theme.P.BlondeInk))
                {
                    // three partition bars
                    float w = r.Width * 0.56f, x = r.X + (r.Width - w) / 2, h = r.Height * 0.11f;
                    g.FillRectangle(b, x, r.Y + r.Height * 0.30f, w * 0.55f, h);
                    g.FillRectangle(b, x + w * 0.62f, r.Y + r.Height * 0.30f, w * 0.38f, h);
                    g.FillRectangle(b, x, r.Y + r.Height * 0.48f, w, h);
                    g.FillRectangle(b, x, r.Y + r.Height * 0.66f, w * 0.30f, h);
                    g.FillRectangle(b, x + w * 0.38f, r.Y + r.Height * 0.66f, w * 0.62f, h);
                }
            }
        }
    }
}
