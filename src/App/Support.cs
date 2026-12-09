using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using JBPartition.Core;

namespace JBPartition.App
{
    public static class AppLog
    {
        public static string File;
        public static event Action<string> Line;
        static readonly object Gate = new object();

        public static void Init()
        {
            string dir = null;
            foreach (var cand in new[] { Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs"),
                                         Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "JohnnyBravoPartition", "logs"),
                                         Path.Combine(Path.GetTempPath(), "JohnnyBravoPartition") })
            {
                try
                {
                    if (cand.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), StringComparison.OrdinalIgnoreCase)) continue;
                    Directory.CreateDirectory(cand);
                    var probe = Path.Combine(cand, ".w"); System.IO.File.WriteAllText(probe, ""); System.IO.File.Delete(probe);
                    dir = cand; break;
                }
                catch { }
            }
            File = dir == null ? null : Path.Combine(dir, "jbpm-" + DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".log");
        }

        public static void Write(string s)
        {
            string line = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "  " + s;
            lock (Gate) { try { if (File != null) System.IO.File.AppendAllText(File, line + Environment.NewLine); } catch { } }
            Line?.Invoke(s);
        }
    }

    public sealed class Settings
    {
        public string Lang, Theme = "auto";
        public bool DryRun, Verify = true, AutoUpdate = true;
        public int MapHeight;
        static string Path_;

        public static Settings Load()
        {
            var s = new Settings();
            string exeDir = AppDomain.CurrentDomain.BaseDirectory;
            string local = Path.Combine(exeDir, "settings.ini");
            bool installed = exeDir.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), StringComparison.OrdinalIgnoreCase)
                || (Environment.GetEnvironmentVariable("ProgramW6432") is string pf && exeDir.StartsWith(pf, StringComparison.OrdinalIgnoreCase));
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            Path_ = installed ? Path.Combine(appData, "JohnnyBravoPartition", "settings.ini") : local;
            // 1.0.3 was called "stack42 Partition Manager" and kept its settings elsewhere
            string s42 = Path.Combine(appData, "stack42PartitionManager", "settings.ini");
            if (installed && System.IO.File.Exists(s42) &&
                (!System.IO.File.Exists(Path_) || System.IO.File.GetLastWriteTimeUtc(s42) > System.IO.File.GetLastWriteTimeUtc(Path_)))
                try { Directory.CreateDirectory(Path.GetDirectoryName(Path_)); System.IO.File.Copy(s42, Path_, true); } catch { }
            try
            {
                if (!System.IO.File.Exists(Path_)) return s;
                foreach (var l in System.IO.File.ReadAllLines(Path_))
                {
                    int i = l.IndexOf('='); if (i < 0) continue;
                    string k = l.Substring(0, i).Trim(), v = l.Substring(i + 1).Trim();
                    if (k == "lang") s.Lang = v;
                    if (k == "theme") s.Theme = v;
                    if (k == "dryrun") s.DryRun = v == "1";
                    if (k == "verify") s.Verify = v != "0";
                    if (k == "autoupdate") s.AutoUpdate = v != "0";
                    if (k == "map") int.TryParse(v, out s.MapHeight);
                }
            }
            catch { }
            return s;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path_));
                System.IO.File.WriteAllLines(Path_, new[]
                {
                    "lang=" + Lang, "theme=" + Theme, "dryrun=" + (DryRun ? 1 : 0), "verify=" + (Verify ? 1 : 0), "autoupdate=" + (AutoUpdate ? 1 : 0), "map=" + MapHeight,
                });
            }
            catch { }
        }
    }

    /// <summary>How far a partition can shrink/grow, from Windows (Storage WMI) or the FAT tables.</summary>
    public static class SizeLimits
    {
        public static void Get(DiskInfo d, PartitionInfo p, bool demo, out long min, out long max, out bool estimated, out string note)
        {
            min = p.Length; max = p.Length; estimated = false; note = null;
            if (!p.CanResizeFs) return;
            max = long.MaxValue;
            if (demo)
            {
                min = Units.AlignUp((long)(Math.Max(0, p.UsedBytes) * 1.05) + 64 * Units.MiB, Units.MiB);
                estimated = true;
                return;
            }
            if (p.ResizeAsNtfs)
            {
                if (TryWmi(d.Number, p.Offset, out long wmin, out long wmax)) { min = wmin; return; }
                long used = Math.Max(0, p.UsedBytes);
                min = Units.AlignUp(used + Math.Max(512 * Units.MiB, used / 10), Units.MiB);
                estimated = true;
                return;
            }
            if (p.Fs.IsFat())
            {
                using (var disk = new WinDisk(d.Number, false))
                {
                    var lim = FatResizer.GetLimits(new SubDevice(disk, p.Offset, p.Length));
                    min = lim.MinBytes; max = lim.MaxBytes;
                    note = I18n.F("note_fatmax", Units.Size(lim.MaxBytes));
                }
            }
        }

        static bool TryWmi(int disk, long offset, out long min, out long max)
        {
            min = max = 0;
            try
            {
                var scope = new System.Management.ManagementScope(@"\\.\root\Microsoft\Windows\Storage");
                var q = new System.Management.ObjectQuery("SELECT * FROM MSFT_Partition WHERE DiskNumber=" + disk + " AND Offset=" + offset);
                using (var s = new System.Management.ManagementObjectSearcher(scope, q))
                    foreach (System.Management.ManagementObject mo in s.Get())
                    {
                        var o = mo.InvokeMethod("GetSupportedSize", null, null);
                        if (o != null && Convert.ToUInt32(o["ReturnValue"]) == 0)
                        {
                            min = (long)Convert.ToUInt64(o["SizeMin"]); max = (long)Convert.ToUInt64(o["SizeMax"]);
                            return min > 0;
                        }
                    }
            }
            catch (Exception ex) { AppLog.Write("Storage WMI not available: " + ex.Message); }
            return false;
        }
    }

    /// <summary>Simulated disks for --demo (and for trying the app safely).</summary>
    public static class DemoData
    {
        public static List<DiskInfo> Disks()
        {
            const long M = Units.MiB, G = Units.GiB;
            var d0 = new DiskInfo { Number = 0, Model = "Samsung SSD 980 PRO 500GB", BusType = "NVMe", Ssd = true, Size = 500107862016, Style = PartitionStyle.Gpt, UsableStart = 17408, UsableEnd = 500107862016 - 16896 };
            d0.Partitions.Add(new PartitionInfo { PartitionNumber = 1, Offset = 1 * M, Length = 100 * M, GptType = GptTypes.Efi, Fs = FsKind.Fat32, UsedBytes = 32 * M, FreeBytes = 68 * M });
            d0.Partitions.Add(new PartitionInfo { PartitionNumber = 2, Offset = 101 * M, Length = 16 * M, GptType = GptTypes.Msr, Fs = FsKind.Unknown });
            d0.Partitions.Add(new PartitionInfo { PartitionNumber = 3, Offset = 117 * M, Length = 380 * G, GptType = GptTypes.BasicData, Fs = FsKind.Ntfs, Label = "Windows", MountPoints = { @"C:\" }, UsedBytes = 182 * G, FreeBytes = 198 * G, IsRunningSystem = true, HasPagefile = true, ContainsWindows = true });
            d0.Partitions.Add(new PartitionInfo { PartitionNumber = 4, Offset = 117 * M + 380 * G, Length = 750 * M, GptType = GptTypes.Recovery, Fs = FsKind.Ntfs, UsedBytes = 610 * M, FreeBytes = 140 * M });

            var d1 = new DiskInfo { Number = 1, Model = "WDC WD10EZEX-00BN5A0", BusType = "SATA", Ssd = false, Size = 1000204886016, Style = PartitionStyle.Mbr, MbrSignature = 0x5A3C11F0, UsableStart = 512, UsableEnd = 1000204886016 };
            d1.Partitions.Add(new PartitionInfo { PartitionNumber = 1, Offset = 1 * M, Length = 500 * G, MbrType = 0x07, Fs = FsKind.Ntfs, Label = "Data", MountPoints = { @"D:\" }, UsedBytes = 311 * G, FreeBytes = 189 * G });
            d1.Partitions.Add(new PartitionInfo { PartitionNumber = 2, Offset = 1 * M + 500 * G, Length = 32 * G, MbrType = 0x0C, Fs = FsKind.Fat32, Label = "BACKUP", MountPoints = { @"E:\" }, UsedBytes = 9 * G, FreeBytes = 23 * G });
            d1.Partitions.Add(new PartitionInfo { PartitionNumber = 3, Offset = 1 * M + 600 * G, Length = 120 * G, MbrType = 0x83, Fs = FsKind.Ext4 });
            d1.Partitions.Add(new PartitionInfo { PartitionNumber = 4, Offset = 1 * M + 720 * G, Length = 80 * G, MbrType = 0x07, Fs = FsKind.BitLocker, InnerFs = FsKind.Ntfs, Label = "Kluis", MountPoints = { @"F:\" }, UsedBytes = 12 * G, FreeBytes = 68 * G });

            var d2 = new DiskInfo { Number = 2, Model = "SanDisk Ultra USB 3.0", BusType = "USB", Removable = true, Size = 30752636928, Style = PartitionStyle.Mbr, MbrSignature = 0x0012AB34, UsableStart = 512, UsableEnd = 30752636928 };
            d2.Partitions.Add(new PartitionInfo { PartitionNumber = 1, Offset = 1 * M, Length = 30752636928 - M, MbrType = 0x07, Fs = FsKind.ExFat, Label = "STICK", MountPoints = { @"G:\" }, UsedBytes = 4 * G, FreeBytes = 24 * G, Active = true });

            var d3 = new DiskInfo { Number = 3, Model = "Msft Virtual Disk", BusType = "Virtual", Size = 100 * G, Style = PartitionStyle.Raw };
            return new List<DiskInfo> { d0, d1, d2, d3 };
        }
    }

    /// <summary>Menus in the palette colours.</summary>
    public sealed class MenuColors : ProfessionalColorTable
    {
        Palette P => Theme.P;
        public override Color ToolStripDropDownBackground => P.Field;
        public override Color ImageMarginGradientBegin => P.Field;
        public override Color ImageMarginGradientMiddle => P.Field;
        public override Color ImageMarginGradientEnd => P.Field;
        public override Color MenuBorder => P.Line;
        public override Color MenuItemBorder => P.BlondeWash;
        public override Color MenuItemSelected => P.BlondeWash;
        public override Color MenuItemSelectedGradientBegin => P.BlondeWash;
        public override Color MenuItemSelectedGradientEnd => P.BlondeWash;
        public override Color SeparatorDark => P.LineSoft;
        public override Color SeparatorLight => P.LineSoft;
        public override Color CheckBackground => P.Blonde;
        public override Color CheckSelectedBackground => P.Blonde;
        public override Color CheckPressedBackground => P.Blonde;
    }

    public sealed class MenuRenderer : ToolStripProfessionalRenderer
    {
        public MenuRenderer() : base(new MenuColors()) { RoundedEdges = false; }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Theme.P.Text : Palette.Blend(Theme.P.Muted, Theme.P.Field, 0.6);
            base.OnRenderItemText(e);
        }
        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var r = e.ImageRectangle; var g = e.Graphics; Theme.Hq(g);
            using (var b = new SolidBrush(Theme.P.Blonde)) using (var path = Theme.Round(r, Theme.Sf(3))) g.FillPath(b, path);
            using (var pen = new Pen(Theme.P.BlondeInk, Theme.Sf(1.6f)))
                g.DrawLines(pen, new[] { new PointF(r.X + r.Width * 0.25f, r.Y + r.Height * 0.52f), new PointF(r.X + r.Width * 0.43f, r.Y + r.Height * 0.7f), new PointF(r.X + r.Width * 0.76f, r.Y + r.Height * 0.3f) });
        }
        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e) { e.ArrowColor = Theme.P.Muted; base.OnRenderArrow(e); }
    }

    /// <summary>Runs the queue (or a resume) on a worker thread with live progress.</summary>
    public sealed class ProgressDialog : DialogBase
    {
        readonly ProgressStrip _bar = new ProgressStrip();
        readonly Label _step, _status;
        readonly TextBox _log;
        volatile bool _pause, _running;
        public int Completed { get; private set; }
        public bool Failed { get; private set; }
        readonly Action<Executor, Action<int>> _work;
        readonly int _total;

        public ProgressDialog(string title, int total, ExecContext ctx, Action<Executor, Action<int>> work) : base(title, 640)
        {
            _work = work; _total = total;
            AddText(title, null, Theme.Title);
            _step = AddText(" ");
            _bar.Location = new Point(Pad, Y); _bar.Size = new Size(Inner, Theme.S(6)); Controls.Add(_bar); Y = _bar.Bottom + Theme.S(8);
            _status = AddText(" ", Theme.P.Muted, Theme.Small);
            _log = new TextBox
            {
                Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Font = Theme.Mono, WordWrap = false,
                BackColor = Theme.P.Chrome, ForeColor = Theme.P.Text, BorderStyle = BorderStyle.FixedSingle,
                Location = new Point(Pad, Y), Size = new Size(Inner, Theme.S(220)),
            };
            Controls.Add(_log); Y = _log.Bottom + Theme.S(4);
            OkBtn.Text = I18n.T("close"); OkBtn.Fit(); OkBtn.Enabled = false;
            CancelBtn.Text = I18n.T("pause"); CancelBtn.Fit();
            ctx.Log = s => { AppLog.Write(s); Ui(() => { _log.AppendText(s.Replace("\n", Environment.NewLine) + Environment.NewLine); }); };
            ctx.Progress = (f, s) => Ui(() => { if (f < 0) _bar.Indeterminate = true; else _bar.Value = f; _status.Text = s; });
            ctx.PauseRequested = () => _pause;
            _ctx = ctx;
        }
        readonly ExecContext _ctx;

        void Ui(Action a) { if (IsHandleCreated && !IsDisposed) BeginInvoke(a); }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            _running = true;
            var t = new Thread(() =>
            {
                try
                {
                    var ex = new Executor(_ctx);
                    _work(ex, i => Ui(() => { _step.Text = I18n.F("step", i + 1, _total); Completed = i; }));
                    Completed = _total;
                    Ui(() => { _step.Text = I18n.T("done_ok"); _step.ForeColor = Theme.P.Up; _bar.Value = 1; _status.Text = ""; });
                }
                catch (Exception ex)
                {
                    Failed = true;
                    AppLog.Write("ERROR: " + ex);
                    Ui(() =>
                    {
                        _step.Text = (ex is OperationCanceledException ? I18n.T("paused") : I18n.T("done_err")) + "  " + ex.Message;
                        _step.ForeColor = ex is OperationCanceledException ? Theme.P.Text : Theme.P.Down;
                        _bar.Indeterminate = false;
                    });
                }
                finally
                {
                    _running = false;
                    Ui(() => { OkBtn.Enabled = true; CancelBtn.Visible = false; OkBtn.Focus(); });
                }
            }) { IsBackground = true, Name = "executor" };
            t.Start();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_running)
            {
                e.Cancel = true;
                if (!_pause && MessageDialog.Confirm(this, I18n.T("pause"), I18n.T("pause_q"))) { _pause = true; CancelBtn.Enabled = false; }
            }
            base.OnFormClosing(e);
        }
    }
}
