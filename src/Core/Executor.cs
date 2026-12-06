using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace JBPartition.Core
{
    public sealed class ExecContext
    {
        public bool DryRun;
        public bool Verify = true;
        public Action<string> Log = s => { };
        /// <summary>fraction 0..1 of the current operation (negative = indeterminate), status text.</summary>
        public Action<double, string> Progress = (f, s) => { };
        public Func<bool> PauseRequested = () => false;
        public string JournalDir;
    }

    /// <summary>Runs queued operations against the real disks, re-reading the layout between steps.</summary>
    public sealed class Executor
    {
        readonly ExecContext _c;
        public Executor(ExecContext c) { _c = c; }
        void Log(string s) => _c.Log(s);

        // Placeholder partition types used while a move is in progress, so Windows will not mount
        // (and possibly write to) a half-moved file system after a crash or reboot.
        public static readonly Guid GptMoving = new Guid("4a42504d-6d6f-7665-2d69-6e2d70726f67");
        public const byte MbrMoving = 0x7F;

        DiskInfo Disk(int n)
        {
            var d = DiskScanner.Scan(_c.Log).FirstOrDefault(x => x.Number == n);
            if (d == null) throw new InvalidOperationException(I18n.F("err_nodisk", n));
            return d;
        }

        PartitionInfo Part(int disk, long offset, out DiskInfo d)
        {
            d = Disk(disk);
            var p = d.Find(offset);
            if (p == null) throw new InvalidOperationException(I18n.F("err_nopart", disk, Units.Size(offset)));
            return p;
        }

        public void Execute(Operation op)
        {
            Log("=== " + op.Describe() + (_c.DryRun ? "  [SIMULATION]" : ""));
            if (op is ResizeMoveOp rm) ResizeMove(rm);
            else if (op is CreateOp cr) Create(cr);
            else if (op is DeleteOp de) Delete(de);
            else if (op is FormatOp fo) Format(fo);
            else if (op is LabelOp lo) SetLabel(lo);
            else if (op is LetterOp le) SetLetter(le);
            else if (op is ActiveOp ac) SetActive(ac);
            else if (op is CopyOp co) Copy(co);
            else if (op is InitDiskOp io) Init(io);
            else throw new NotSupportedException(op.GetType().Name);
        }

        // ------------------------------------------------------------------ resize / move

        void ResizeMove(ResizeMoveOp op)
        {
            var p = Part(op.Disk, op.Offset, out var d);
            if (p.Length != op.Length) throw new InvalidOperationException(I18n.T("err_changed"));
            if (!d.Supported) throw new InvalidOperationException(I18n.T("err_dynamic"));
            if (op.NewLength != op.Length && !p.Fs.IsResizable()) throw new InvalidOperationException(I18n.F("err_noresize", p.Fs.Display()));

            long off = op.Offset;
            if (op.NewLength < p.Length) { Resize(d, p, op.NewLength); p = Part(op.Disk, off, out d); }
            if (op.NewOffset != off) { Move(d, p, op.NewOffset); off = op.NewOffset; if (!_c.DryRun) p = Part(op.Disk, off, out d); }
            if (op.NewLength > p.Length) { if (_c.DryRun) p.Offset = off; Resize(d, p, op.NewLength); }

            if (!_c.DryRun)
            {
                var after = Part(op.Disk, op.NewOffset, out _);
                if (after.Length != op.NewLength)
                    throw new InvalidOperationException(I18n.F("err_verify", Units.Size(after.Length), Units.Size(op.NewLength)));
                Log("Verified: offset " + after.Offset + ", length " + after.Length);
            }
        }

        void Resize(DiskInfo d, PartitionInfo p, long newLen)
        {
            _c.Progress(-1, I18n.T("st_resizing"));
            if (p.Fs == FsKind.Ntfs)
            {
                long delta = newLen - p.Length;
                if (delta % Units.MiB != 0) throw new InvalidOperationException("NTFS resize must be a multiple of 1 MB");
                long mb = Math.Abs(delta) / Units.MiB;
                if (_c.DryRun) { Log("[sim] diskpart " + (delta < 0 ? "shrink desired=" : "extend size=") + mb); return; }
                using (var t = new TempMount(p))
                {
                    var lines = new List<string> { "select volume " + t.Letter };
                    lines.Add(delta < 0 ? "shrink desired=" + mb + " minimum=" + mb : "extend size=" + mb);
                    Diskpart.Run(lines, _c.Log);
                }
                return;
            }
            if (p.Fs.IsFat())
            {
                if (p.IsLogical) throw new InvalidOperationException(I18n.T("err_logical"));
                bool grow = newLen > p.Length;
                using (p.VolumeGuidPath != null && !_c.DryRun ? new VolumeLock(p.VolumeGuidPath, _c.Log) : null)
                using (var disk = new WinDisk(d.Number, !_c.DryRun))
                {
                    IBlockDevice dev = _c.DryRun ? (IBlockDevice)new DryRunDevice(disk) : disk;
                    if (grow) { SetLength(disk, d, p.Offset, newLen); }
                    long span = Math.Max(newLen, p.Length);
                    if (_c.DryRun) span = p.Length;
                    var sub = new SubDevice(dev, p.Offset, span);
                    if (_c.DryRun)
                    {
                        var lim = FatResizer.GetLimits(sub);
                        Log(string.Format("[sim] FAT limits {0} – {1}, requested {2}", lim.MinBytes, lim.MaxBytes, newLen));
                        if (newLen < lim.MinBytes || newLen > lim.MaxBytes) throw new InvalidOperationException(I18n.T("err_fatlimits"));
                    }
                    else FatResizer.Resize(sub, newLen, _c.Log);
                    if (!grow) SetLength(disk, d, p.Offset, newLen);
                }
                return;
            }
            throw new InvalidOperationException(I18n.F("err_noresize", p.Fs.Display()));
        }

        void SetLength(WinDisk disk, DiskInfo d, long offset, long newLen)
        {
            if (_c.DryRun) { Log("[sim] partition length → " + newLen); return; }
            var l = DriveLayout.Read(disk);
            var e = l.FindAt(offset) ?? throw new InvalidOperationException(I18n.F("err_nopart", d.Number, Units.Size(offset)));
            e.Length = newLen;
            l.Write(disk);
            Log("Partition table: length " + newLen);
        }

        void Move(DiskInfo d, PartitionInfo p, long newOffset)
        {
            if (p.IsLogical) throw new InvalidOperationException(I18n.T("err_logical"));
            if (p.InUse) throw new InvalidOperationException(I18n.T("err_inuse"));
            if (d.ReadOnly) throw new InvalidOperationException(I18n.T("err_readonly"));
            long len = p.Length, oldOffset = p.Offset;
            if (len % d.SectorSize != 0 || newOffset % d.SectorSize != 0) throw new InvalidOperationException("Unaligned move");

            var journal = new MoveJournal
            {
                Id = "mv-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + "-d" + d.Number,
                DiskKey = DiskScanner.DiskKey(d), DiskNumber = d.Number,
                Source = oldOffset, Target = newOffset, Length = len,
                Chunk = MoveEngine.ChunkFor(oldOffset, newOffset, len, d.SectorSize, true),
                Directory = _c.JournalDir ?? MoveJournal.DefaultDirectory(),
            };
            Log(string.Format("Move {0} bytes from {1} to {2} in chunks of {3}", len, oldOffset, newOffset, journal.Chunk));
            if (_c.DryRun)
            {
                using (var disk = new WinDisk(d.Number, false))
                {
                    // read test of the first and last chunk
                    var b = new byte[journal.Chunk];
                    int n = (int)Math.Min(journal.Chunk, len);
                    disk.Read(oldOffset, b, 0, n);
                    disk.Read(oldOffset + len - n, b, 0, n);
                }
                Log("[sim] read test OK; no data written");
                return;
            }

            var mountPoints = new List<string>(p.MountPoints);
            bool recovery = p.IsRecovery && !WinPe.IsWinPe;
            if (recovery) { Proc.Run(Proc.Sys("reagentc.exe"), "/disable", out string ro); Log("reagentc /disable: " + ro.Trim()); }

            using (var disk = new WinDisk(d.Number, true))
            {
                LayoutEntry original;
                using (p.VolumeGuidPath != null ? new VolumeLock(p.VolumeGuidPath, _c.Log) : null)
                {
                    // 1. hide the partition during the move (stops Windows from mounting it after a crash)
                    var l = DriveLayout.Read(disk);
                    var e = l.FindAt(oldOffset) ?? throw new InvalidOperationException(I18n.F("err_nopart", d.Number, Units.Size(oldOffset)));
                    original = e.Clone();
                    journal.Extra = Serialize(original);
                    journal.Save();
                    if (l.Style == 1) e.Type = GptMoving; else e.MbrType = MbrMoving;
                    l.Write(disk);
                    Log("Partition hidden for the move");
                }
                RunMoveAndFinish(disk, journal, original);
            }
            AfterMove(d, p, oldOffset, newOffset, mountPoints);
            if (recovery) { Proc.Run(Proc.Sys("reagentc.exe"), "/enable", out string ro); Log("reagentc /enable: " + ro.Trim()); }
        }

        void RunMoveAndFinish(WinDisk disk, MoveJournal journal, LayoutEntry original)
        {
            _c.Progress(0, I18n.T("st_moving"));
            MoveEngine.Run(disk, disk, journal, _c.Verify, pr =>
                _c.Progress(pr.Done / (double)pr.Total, I18n.F("st_moving_rate", Units.Size(pr.Done), Units.Size(pr.Total), Units.Size((long)pr.BytesPerSecond))),
                _c.PauseRequested);

            var part = new SubDevice(disk, journal.Target, journal.Length);
            var msg = FsDetect.PatchAfterMove(part, journal.Target, disk.SectorSize);
            if (msg != null) Log(msg);
            disk.Flush();

            var l = DriveLayout.Read(disk);
            var e = l.Entries.FirstOrDefault(x => x.IsUsed && x.Offset == journal.Source && x.Length == journal.Length)
                    ?? l.Entries.FirstOrDefault(x => x.IsUsed && x.Offset == journal.Target && x.Length == journal.Length);
            if (e == null) throw new InvalidOperationException("Partition entry not found after copy");
            e.Offset = journal.Target;
            if (l.Style == 1) e.Type = original.Type;
            else { e.MbrType = original.MbrType; e.Hidden = (uint)Math.Min(uint.MaxValue, journal.Target / disk.SectorSize); }
            l.Write(disk);
            journal.State = "done";
            journal.Save();
            journal.Delete();
            Log("Partition table updated: new offset " + journal.Target);
        }

        static string Serialize(LayoutEntry e) =>
            string.Join(";", e.Style, e.MbrType.ToString(CultureInfo.InvariantCulture), e.Type, e.Id);

        static LayoutEntry Deserialize(string s)
        {
            var a = s.Split(';');
            return new LayoutEntry { Style = int.Parse(a[0]), MbrType = byte.Parse(a[1], CultureInfo.InvariantCulture), Type = new Guid(a[2]), Id = new Guid(a[3]) };
        }

        /// <summary>Finishes an interrupted move (after a crash, power loss or pause).</summary>
        public void Resume(MoveJournal j)
        {
            Log("=== Resume " + j.Id);
            var d = DiskScanner.Scan(_c.Log).FirstOrDefault(x => DiskScanner.DiskKey(x) == j.DiskKey);
            if (d == null)
            {
                // the GPT/MBR id is unchanged by a move, so a mismatch means a different disk
                throw new InvalidOperationException(I18n.T("err_journal_disk"));
            }
            var original = Deserialize(j.Extra);
            using (var disk = new WinDisk(d.Number, true)) RunMoveAndFinish(disk, j, original);
            var p = Volumes.WaitFor(d.Number, j.Target, 20000, _c.Log);
            Log(p?.VolumeGuidPath != null ? "Volume online again" : "Volume did not come online automatically");
            if (d.Style == PartitionStyle.Mbr || p?.IsEfi == true) Log(I18n.T("warn_bootfix"));
        }

        void AfterMove(DiskInfo d, PartitionInfo p, long oldOffset, long newOffset, List<string> mountPoints)
        {
            _c.Progress(-1, I18n.T("st_remount"));
            var now = p.VolumeGuidPath != null ? Volumes.WaitFor(d.Number, newOffset, 20000, _c.Log) : null;
            Volumes.RestoreMountPoints(now, mountPoints, _c.Log);

            if (d.Style == PartitionStyle.Gpt)
            {
                // GPT refers to partitions by GUID; only the firmware's boot entry stores the EFI partition's position.
                if (!p.IsEfi) return;
                var g = Disk(d.Number);
                var wins = g.Partitions.Where(x => x.ContainsWindows).ToList();
                var esp = g.Find(newOffset);
                if (wins.Count == 1 && esp?.VolumeGuidPath != null)
                {
                    try
                    {
                        using (var w = new TempMount(wins[0]))
                        using (var s = new TempMount(esp))
                            BootFix.BcdBoot(Path.Combine(w.Root, "Windows"), s.Root, "UEFI", _c.Log);
                    }
                    catch (Exception ex) { Log("bcdboot: " + ex.Message); }
                }
                else Log(I18n.T("warn_bootfix"));
                return;
            }
            if (d.Style != PartitionStyle.Mbr) return;
            // MBR: Windows' boot configuration and drive letters refer to partitions by byte offset.
            var fresh = Disk(d.Number);
            var windows = fresh.Partitions.Where(x => x.ContainsWindows && !x.IsRunningSystem).ToList();
            foreach (var w in windows)
            {
                try
                {
                    using (var t = new TempMount(w))
                        BootFix.PatchOfflineMountedDevices(t.Root, d.MbrSignature, oldOffset, newOffset, _c.Log);
                }
                catch (Exception ex) { Log("MountedDevices: " + ex.Message); }
            }
            bool bootRelevant = p.ContainsWindows || p.Active;
            if (!bootRelevant) return;
            var allWin = fresh.Partitions.Where(x => x.ContainsWindows).ToList();
            var sys = fresh.Partitions.FirstOrDefault(x => x.Active);
            if (allWin.Count == 1 && sys != null && sys.VolumeGuidPath != null)
            {
                try
                {
                    using (var w = new TempMount(allWin[0]))
                    using (var s = new TempMount(sys))
                        BootFix.BcdBoot(Path.Combine(w.Root, "Windows"), s.Root, "BIOS", _c.Log);
                }
                catch (Exception ex) { Log("bcdboot: " + ex.Message); }
            }
            else Log(I18n.T("warn_bootfix"));
        }

        // ------------------------------------------------------------------ other operations

        void Create(CreateOp op)
        {
            var d = Disk(op.Disk);
            bool ext = op.Fs >= FsKind.Ext2 && op.Fs <= FsKind.Ext4;
            var lines = new List<string> { "select disk " + d.Number };
            string kind = op.Logical ? "logical" : "primary";
            string id = ext ? (d.Style == PartitionStyle.Gpt ? " id=" + GptTypes.LinuxData.ToString() : " id=83") : "";
            lines.Add(string.Format(CultureInfo.InvariantCulture, "create partition {0} offset={1} size={2}{3}", kind, op.Offset / Units.KiB, op.Length / Units.MiB, id));
            string fs = FsArg(op.Fs);
            if (fs != null) lines.Add("format fs=" + fs + " quick" + LabelArg(op.Label));
            if (op.Letter.HasValue && !ext) lines.Add("assign letter=" + op.Letter.Value);
            if (_c.DryRun) { Log("[sim] diskpart:\n  " + string.Join("\n  ", lines)); return; }
            Diskpart.Run(lines, _c.Log);
        }

        static string FsArg(FsKind k)
        {
            switch (k)
            {
                case FsKind.Ntfs: return "ntfs";
                case FsKind.Fat32: return "fat32";
                case FsKind.Fat16: case FsKind.Fat12: return "fat";
                case FsKind.ExFat: return "exfat";
                case FsKind.Refs: return "refs";
                default: return null;
            }
        }

        static string LabelArg(string label)
        {
            if (string.IsNullOrEmpty(label)) return "";
            return " label=\"" + label.Replace("\"", "") + "\"";
        }

        void Delete(DeleteOp op)
        {
            var p = Part(op.Disk, op.Offset, out var d);
            if (p.InUse) throw new InvalidOperationException(I18n.T("err_inuse"));
            if (_c.DryRun) { Log("[sim] delete partition at " + p.Offset); return; }
            if (p.IsLogical)
            {
                using (var t = new TempMount(p))
                    Diskpart.Run(new[] { "select volume " + t.Letter, "delete partition override" }, _c.Log);
                return;
            }
            using (p.VolumeGuidPath != null ? new VolumeLock(p.VolumeGuidPath, _c.Log) : null)
            {
                if (p.VolumeGuidPath != null) foreach (var mp in p.MountPoints) Native.DeleteVolumeMountPoint(mp);
                using (var disk = new WinDisk(d.Number, true))
                {
                    var l = DriveLayout.Read(disk);
                    var e = l.FindAt(p.Offset) ?? throw new InvalidOperationException(I18n.F("err_nopart", d.Number, Units.Size(p.Offset)));
                    if (l.Style == 1) l.Entries.Remove(e);
                    else { e.MbrType = 0; e.Offset = 0; e.Length = 0; e.Boot = false; e.Hidden = 0; e.Number = 0; }
                    l.Write(disk);
                }
            }
            Log("Partition deleted");
        }

        void Format(FormatOp op)
        {
            var p = Part(op.Disk, op.Offset, out var d);
            if (p.InUse) throw new InvalidOperationException(I18n.T("err_inuse"));
            string fs = FsArg(op.Fs) ?? throw new InvalidOperationException(I18n.F("err_noformat", op.Fs.Display()));
            if (_c.DryRun) { Log("[sim] format " + fs); return; }
            if (p.VolumeGuidPath == null)
            {
                // Partition type Windows doesn't mount (Linux, unknown…): change it to a Windows data type first.
                using (var disk = new WinDisk(d.Number, true))
                {
                    var l = DriveLayout.Read(disk);
                    var e = l.FindAt(p.Offset);
                    if (l.Style == 1) e.Type = GptTypes.BasicData; else e.MbrType = 0x07;
                    l.Write(disk);
                }
                p = Volumes.WaitFor(d.Number, p.Offset, 20000, _c.Log);
                if (p?.VolumeGuidPath == null) throw new InvalidOperationException(I18n.T("err_novolume"));
            }
            using (var t = new TempMount(p))
            {
                var cmd = "format fs=" + fs + LabelArg(op.Label) + " quick override";
                if (op.ClusterSize > 0) cmd += " unit=" + op.ClusterSize.ToString(CultureInfo.InvariantCulture);
                Diskpart.Run(new[] { "select volume " + t.Letter, cmd }, _c.Log);
            }
        }

        void SetLabel(LabelOp op)
        {
            var p = Part(op.Disk, op.Offset, out _);
            if (p.VolumeGuidPath == null) throw new InvalidOperationException(I18n.T("err_novolume"));
            if (_c.DryRun) { Log("[sim] label"); return; }
            if (!Native.SetVolumeLabel(p.VolumeGuidPath, op.Label ?? "")) throw Native.Err("SetVolumeLabel");
        }

        void SetLetter(LetterOp op)
        {
            var p = Part(op.Disk, op.Offset, out _);
            if (p.VolumeGuidPath == null) throw new InvalidOperationException(I18n.T("err_novolume"));
            if (p.IsRunningSystem) throw new InvalidOperationException(I18n.T("err_inuse"));
            if (_c.DryRun) { Log("[sim] letter"); return; }
            foreach (var mp in p.MountPoints.Where(m => m.Length == 3)) Native.DeleteVolumeMountPoint(mp);
            if (op.Letter.HasValue && !Native.SetVolumeMountPoint(op.Letter.Value + @":\", p.VolumeGuidPath)) throw Native.Err("SetVolumeMountPoint");
        }

        void SetActive(ActiveOp op)
        {
            var p = Part(op.Disk, op.Offset, out var d);
            if (d.Style != PartitionStyle.Mbr || p.IsLogical) throw new InvalidOperationException(I18n.T("err_active"));
            if (_c.DryRun) { Log("[sim] active"); return; }
            using (var disk = new WinDisk(d.Number, true))
            {
                var l = DriveLayout.Read(disk);
                for (int i = 0; i < l.Entries.Count && i < 4; i++) l.Entries[i].Boot = l.Entries[i].IsUsed && l.Entries[i].Offset == p.Offset;
                l.Write(disk);
            }
        }

        void Copy(CopyOp op)
        {
            var p = Part(op.Disk, op.Offset, out var sd);
            var td = Disk(op.TargetDisk);
            if (td.ReadOnly) throw new InvalidOperationException(I18n.T("err_readonly"));
            if (td.Style == PartitionStyle.Raw) throw new InvalidOperationException(I18n.T("err_raw"));
            if (Regions.FreeRegions(td).All(r => r.InsideExtended || r.Offset > op.TargetOffset || r.End < op.TargetOffset + p.Length))
                throw new InvalidOperationException(I18n.T("err_nospace"));
            if (p.InUse) throw new InvalidOperationException(I18n.T("err_inuse"));
            if (_c.DryRun) { Log("[sim] copy " + p.Length + " bytes"); return; }

            using (p.VolumeGuidPath != null ? new VolumeLock(p.VolumeGuidPath, _c.Log) : null)
            using (var src = new WinDisk(sd.Number, false))
            using (var dst = td.Number == sd.Number ? null : new WinDisk(td.Number, true))
            using (var same = td.Number == sd.Number ? new WinDisk(sd.Number, true) : null)
            {
                var target = dst ?? same;
                var source = same ?? (IBlockDevice)src;
                var j = new MoveJournal
                {
                    Id = "cp-" + Guid.NewGuid().ToString("N"), DiskKey = "", Source = p.Offset, Target = op.TargetOffset, Length = p.Length,
                    Chunk = MoveEngine.MaxChunk, Directory = Path.GetTempPath(),
                };
                _c.Progress(0, I18n.T("st_copying"));
                MoveEngine.Run(source, target, j, _c.Verify, pr =>
                    _c.Progress(pr.Done / (double)pr.Total, I18n.F("st_moving_rate", Units.Size(pr.Done), Units.Size(pr.Total), Units.Size((long)pr.BytesPerSecond))));
                j.Delete();
                FsDetect.PatchAfterMove(new SubDevice(target, op.TargetOffset, p.Length), op.TargetOffset, target.SectorSize);

                var l = DriveLayout.Read(target as WinDisk);
                if (l.Style == 1)
                {
                    l.Entries.Add(new LayoutEntry
                    {
                        Style = 1, Offset = op.TargetOffset, Length = p.Length, Rewrite = true,
                        Type = p.GptType == Guid.Empty ? GptTypes.BasicData : p.GptType, Id = Guid.NewGuid(),
                        Attributes = p.GptAttributes, Name = p.GptName,
                    });
                }
                else
                {
                    var slot = l.Entries.Take(4).FirstOrDefault(e => !e.IsUsed) ?? throw new InvalidOperationException(I18n.T("err_noslot"));
                    slot.Style = 0; slot.Offset = op.TargetOffset; slot.Length = p.Length; slot.Boot = false;
                    slot.MbrType = p.MbrType != 0 ? p.MbrType : (byte)0x07; slot.Recognized = true;
                    slot.Hidden = (uint)Math.Min(uint.MaxValue, op.TargetOffset / target.SectorSize);
                }
                l.Write(target as WinDisk);
            }
            Log("Copy finished");
        }

        void Init(InitDiskOp op)
        {
            var d = Disk(op.Disk);
            if (d.Style != PartitionStyle.Raw || d.Partitions.Count > 0) throw new InvalidOperationException(I18n.T("err_notraw"));
            var lines = new List<string> { "select disk " + d.Number, "attributes disk clear readonly noerr", "online disk noerr", op.Style == PartitionStyle.Gpt ? "convert gpt" : "convert mbr" };
            if (_c.DryRun) { Log("[sim] " + string.Join(" / ", lines)); return; }
            Diskpart.Run(lines, _c.Log);
        }
    }
}
