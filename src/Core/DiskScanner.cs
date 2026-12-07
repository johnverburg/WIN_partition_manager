using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Win32;

namespace JBPartition.Core
{
    /// <summary>Reads disks, partition tables and volumes through plain Win32 IOCTLs (Windows 7 → Server 2025, WinPE).</summary>
    public static class DiskScanner
    {
        sealed class Vol
        {
            public string Guid; public int Disk; public long Offset; public long Length;
        }

        public static List<DiskInfo> Scan(Action<string> log = null)
        {
            Native.SetErrorMode(0x0001 | 0x8000); // no "insert disk" popups
            var vols = EnumVolumes(log);
            var disks = new List<DiskInfo>();
            var pagefileLetters = PagefileLetters();
            string sysRoot = (Path.GetPathRoot(Environment.SystemDirectory) ?? "").ToUpperInvariant();

            for (int n = 0; n < 64; n++)
            {
                WinDisk wd;
                try { wd = new WinDisk(n, false); } catch { continue; }
                using (wd)
                {
                    try { disks.Add(ReadDisk(wd, vols, pagefileLetters, sysRoot, log)); }
                    catch (Exception ex) { log?.Invoke("Disk " + n + ": " + ex.Message); }
                }
            }
            return disks;
        }

        static DiskInfo ReadDisk(WinDisk wd, List<Vol> vols, HashSet<string> pagefile, string sysRoot, Action<string> log)
        {
            var d = new DiskInfo { Number = wd.Number, Size = wd.Length, SectorSize = wd.SectorSize, PhysicalSectorSize = wd.SectorSize };
            ReadDescriptor(wd, d);
            if (!Native.TryIoctl(wd.Handle, Native.IOCTL_DISK_IS_WRITABLE, null, 0, out _)) d.ReadOnly = true;
            if (Native.TryIoctl(wd.Handle, Native.IOCTL_DISK_GET_DISK_ATTRIBUTES, null, 16, out var attr))
            {
                ulong a = BitConverter.ToUInt64(attr, 8);
                d.Offline = (a & 1) != 0; if ((a & 2) != 0) d.ReadOnly = true;
            }

            DriveLayout l;
            try { l = DriveLayout.Read(wd); }
            catch (Exception ex) { log?.Invoke("Disk " + d.Number + " layout: " + ex.Message); d.Style = PartitionStyle.Raw; return d; }

            d.Style = (PartitionStyle)l.Style;
            if (d.Style == PartitionStyle.Mbr)
            {
                d.MbrSignature = l.MbrSignature;
                d.UsableStart = d.SectorSize;            // anything after the MBR sector
                d.UsableEnd = Math.Min(d.Size, 0xFFFFFFFFL * d.SectorSize); // MBR limit: 2^32 sectors
            }
            else if (d.Style == PartitionStyle.Gpt)
            {
                d.GptDiskId = l.DiskId;
                d.UsableStart = l.UsableStart;
                d.UsableEnd = l.UsableStart + l.UsableLength;
            }

            for (int i = 0; i < l.Entries.Count; i++)
            {
                var e = l.Entries[i];
                if (!e.IsUsed || e.Length == 0) continue;
                var p = new PartitionInfo
                {
                    PartitionNumber = e.Number, Offset = e.Offset, Length = e.Length,
                    MbrType = e.MbrType, Active = e.Boot, GptType = e.Type, GptId = e.Id,
                    GptAttributes = e.Attributes, GptName = e.Name ?? "",
                };
                if (l.Style == 0)
                {
                    p.IsExtendedContainer = e.IsExtended;
                    p.IsLogical = !e.IsExtended && i >= 4;
                }
                if (!p.IsExtendedContainer) FillVolume(wd, d, p, vols, pagefile, sysRoot);
                d.Partitions.Add(p);
            }
            // Remove duplicates (MBR: an EBR's "next" link is reported as an extended entry)
            var ext = d.Partitions.Where(p => p.IsExtendedContainer).OrderBy(p => p.Offset).ToList();
            foreach (var x in ext.Skip(1)) d.Partitions.Remove(x);
            d.Partitions = d.Partitions.OrderBy(p => p.Offset).ToList();
            return d;
        }

        static void ReadDescriptor(WinDisk wd, DiskInfo d)
        {
            var q = new byte[12]; // StorageDeviceProperty, PropertyStandardQuery
            if (Native.TryIoctl(wd.Handle, Native.IOCTL_STORAGE_QUERY_PROPERTY, q, 1024, out var o))
            {
                string Str(int off)
                {
                    int p = BitConverter.ToInt32(o, off);
                    if (p <= 0 || p >= o.Length) return "";
                    int e = p; while (e < o.Length && o[e] != 0) e++;
                    return Encoding.ASCII.GetString(o, p, e - p).Trim();
                }
                d.Removable = o[10] != 0;
                string vendor = Str(12), product = Str(16);
                d.Model = (vendor.Length > 0 && !product.StartsWith(vendor, StringComparison.OrdinalIgnoreCase) ? vendor + " " : "") + product;
                int bus = BitConverter.ToInt32(o, 28);
                d.BusType = BusName(bus);
            }
            var sp = new byte[12]; sp[0] = 7; // StorageDeviceSeekPenaltyProperty
            if (Native.TryIoctl(wd.Handle, Native.IOCTL_STORAGE_QUERY_PROPERTY, sp, 12, out var s) && BitConverter.ToInt32(s, 4) >= 9)
                d.Ssd = s[8] == 0;
            var ap = new byte[12]; ap[0] = 6; // StorageAccessAlignmentProperty -> physical sector size
            if (Native.TryIoctl(wd.Handle, Native.IOCTL_STORAGE_QUERY_PROPERTY, ap, 28, out var a) && BitConverter.ToInt32(a, 4) >= 24)
            {
                int phys = BitConverter.ToInt32(a, 20);
                if (phys >= 512 && phys <= 65536) d.PhysicalSectorSize = phys;
            }
        }

        public static string BusName(int bus)
        {
            switch (bus)
            {
                case 1: return "SCSI"; case 2: return "ATAPI"; case 3: return "ATA"; case 4: return "IEEE 1394";
                case 5: return "SSA"; case 6: return "Fibre Channel"; case 7: return "USB"; case 8: return "RAID";
                case 9: return "iSCSI"; case 10: return "SAS"; case 11: return "SATA"; case 12: return "SD";
                case 13: return "MMC"; case 14: return "Virtual"; case 15: return "VHD"; case 16: return "Storage Spaces";
                case 17: return "NVMe"; case 18: return "SCM"; case 19: return "UFS";
                default: return "";
            }
        }

        static void FillVolume(WinDisk wd, DiskInfo d, PartitionInfo p, List<Vol> vols, HashSet<string> pagefile, string sysRoot)
        {
            // Raw signature first: it also catches BitLocker (Windows reports unlocked BitLocker volumes as NTFS).
            try
            {
                int n = (int)Math.Min(8192, p.Length);
                n = (int)Units.AlignDown(n, wd.SectorSize);
                if (n >= 2048) { var head = new byte[Math.Max(n, 4096)]; wd.Read(p.Offset, head, 0, n); p.Fs = FsDetect.Detect(head); }
            }
            catch { }

            var v = vols.FirstOrDefault(x => x.Disk == d.Number && x.Offset == p.Offset);
            if (v == null) return;
            p.VolumeGuidPath = v.Guid;
            p.MountPoints = MountPoints(v.Guid);
            var label = new StringBuilder(261); var fs = new StringBuilder(261);
            if (Native.GetVolumeInformation(v.Guid, label, label.Capacity, out _, out _, out _, fs, fs.Capacity))
            {
                p.Label = label.ToString();
                var f = fs.ToString().ToUpperInvariant();
                if (p.Fs == FsKind.BitLocker)
                {
                    if (f == "NTFS") p.InnerFs = FsKind.Ntfs;
                    else if (f == "FAT32") p.InnerFs = FsKind.Fat32;
                    else if (f == "EXFAT") p.InnerFs = FsKind.ExFat;
                    else if (f == "RAW") p.IsBitLockerLocked = true;
                }
                else
                {
                    if (f == "NTFS") p.Fs = FsKind.Ntfs;
                    else if (f == "FAT32") p.Fs = FsKind.Fat32;
                    else if (f == "FAT") p.Fs = p.Fs.IsFat() ? p.Fs : FsKind.Fat16;
                    else if (f == "EXFAT") p.Fs = FsKind.ExFat;
                    else if (f == "REFS") p.Fs = FsKind.Refs;
                    else if (f == "RAW" && p.Fs == FsKind.Unknown) p.Fs = FsKind.Unformatted;
                }
                if (Native.GetDiskFreeSpaceEx(v.Guid, out _, out ulong total, out ulong free))
                {
                    p.FreeBytes = (long)free; p.UsedBytes = (long)(total - free);
                }
            }
            else if (p.Fs == FsKind.BitLocker) p.IsBitLockerLocked = true;

            foreach (var mp in p.MountPoints)
            {
                if (mp.Length == 3)
                {
                    if (mp.Equals(sysRoot, StringComparison.OrdinalIgnoreCase) && !WinPe.IsWinPe) p.IsRunningSystem = true;
                    if (pagefile.Contains(mp.Substring(0, 1).ToUpperInvariant())) p.HasPagefile = true;
                }
            }
            try
            {
                string root = p.MountPoints.FirstOrDefault() ?? v.Guid;   // .NET < 4.6.2 can't open \\?\ paths
                p.ContainsWindows = File.Exists(Path.Combine(root, @"Windows\System32\config\SYSTEM"));
            }
            catch { }
        }

        static List<Vol> EnumVolumes(Action<string> log)
        {
            var res = new List<Vol>();
            var sb = new StringBuilder(260);
            IntPtr h = Native.FindFirstVolume(sb, sb.Capacity);
            if (h == new IntPtr(-1)) return res;
            try
            {
                do
                {
                    string name = sb.ToString(); // \\?\Volume{...}\
                    try
                    {
                        using (var vh = Native.Open(name.TrimEnd('\\'), 0))
                        {
                            if (Native.TryIoctl(vh, Native.IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS, null, 8 + 24 * 16, out var o))
                            {
                                int cnt = BitConverter.ToInt32(o, 0);
                                if (cnt == 1)
                                    res.Add(new Vol { Guid = name, Disk = BitConverter.ToInt32(o, 8), Offset = BitConverter.ToInt64(o, 16), Length = BitConverter.ToInt64(o, 24) });
                            }
                        }
                    }
                    catch { }
                    sb.Clear();
                } while (Native.FindNextVolume(h, sb, sb.Capacity));
            }
            finally { Native.FindVolumeClose(h); }
            return res;
        }

        public static List<string> MountPoints(string volGuid)
        {
            var buf = new char[4096];
            if (!Native.GetVolumePathNamesForVolumeName(volGuid, buf, buf.Length, out _)) return new List<string>();
            return new string(buf).Split('\0').Where(s => s.Length > 0).ToList();
        }

        static HashSet<string> PagefileLetters()
        {
            var set = new HashSet<string>();
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management"))
                {
                    var v = k?.GetValue("PagingFiles") as string[];
                    if (v == null) return set;
                    foreach (var s in v)
                    {
                        var t = s.Trim();
                        if (t.Length < 2 || t[1] != ':') continue;
                        if (t[0] == '?') set.Add((Path.GetPathRoot(Environment.SystemDirectory) ?? "C").Substring(0, 1).ToUpperInvariant());
                        else set.Add(t.Substring(0, 1).ToUpperInvariant());
                    }
                }
            }
            catch { }
            return set;
        }

        public static string DiskKey(DiskInfo d) =>
            (d.Style == PartitionStyle.Gpt ? d.GptDiskId.ToString() : d.MbrSignature.ToString("X8")) + "/" + d.Size;
    }
}
