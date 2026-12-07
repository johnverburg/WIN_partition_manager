using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace JBPartition.Core
{
    public enum PartitionStyle { Mbr = 0, Gpt = 1, Raw = 2 }

    public enum FsKind
    {
        Unknown, Unformatted, Ntfs, Fat12, Fat16, Fat32, ExFat, Refs, Ext2, Ext3, Ext4,
        BitLocker, Swap, Other
    }

    public static class FsKindExt
    {
        public static string Display(this FsKind k)
        {
            switch (k)
            {
                case FsKind.Ntfs: return "NTFS";
                case FsKind.Fat12: return "FAT12";
                case FsKind.Fat16: return "FAT16";
                case FsKind.Fat32: return "FAT32";
                case FsKind.ExFat: return "exFAT";
                case FsKind.Refs: return "ReFS";
                case FsKind.Ext2: return "Ext2";
                case FsKind.Ext3: return "Ext3";
                case FsKind.Ext4: return "Ext4";
                case FsKind.BitLocker: return "BitLocker";
                case FsKind.Swap: return "Linux swap";
                case FsKind.Unformatted: return "RAW";
                case FsKind.Other: return "?";
                default: return "";
            }
        }

        public static bool IsFat(this FsKind k) => k == FsKind.Fat12 || k == FsKind.Fat16 || k == FsKind.Fat32;

        /// <summary>File systems this tool can grow and shrink. Everything else can only be moved/copied.</summary>
        public static bool IsResizable(this FsKind k) => k == FsKind.Ntfs || k.IsFat();
    }

    public static class GptTypes
    {
        public static readonly Guid BasicData = new Guid("ebd0a0a2-b9e5-4433-87c0-68b6b72699c7");
        public static readonly Guid Efi = new Guid("c12a7328-f81f-11d2-ba4b-00a0c93ec93b");
        public static readonly Guid Msr = new Guid("e3c9e316-0b5c-4db8-817d-f92df00215ae");
        public static readonly Guid Recovery = new Guid("de94bba4-06d1-4d40-a16a-bfd50179d6ac");
        public static readonly Guid LdmMetadata = new Guid("5808c8aa-7e8f-42e0-85d2-e1e90434cfb3");
        public static readonly Guid LdmData = new Guid("af9b60a0-1431-4f62-bc68-3311714a69ad");
        public static readonly Guid StorageSpaces = new Guid("e75caf8f-f680-4cee-afa3-b001e56efc2d");
        public static readonly Guid LinuxData = new Guid("0fc63daf-8483-4772-8e79-3d69d8477de4");
        public static readonly Guid LinuxSwap = new Guid("0657fd6d-a4ab-43c4-84e5-0933c84b4f4f");
        public static readonly Guid LinuxLvm = new Guid("e6d6d379-f507-44c2-a23c-238f2a3df928");
    }

    public sealed class PartitionInfo
    {
        // --- partition table ---
        public int PartitionNumber;          // Windows' number (layout entry)
        public long Offset;                   // bytes
        public long Length;                   // bytes
        public byte MbrType;
        public bool Active;                   // MBR boot indicator
        public bool IsLogical;                // MBR logical (inside extended)
        public bool IsExtendedContainer;      // MBR extended container
        public Guid GptType;
        public Guid GptId;
        public ulong GptAttributes;
        public string GptName = "";

        // --- volume ---
        public FsKind Fs = FsKind.Unknown;
        public string Label = "";
        public string VolumeGuidPath;         // \\?\Volume{...}\  (null when Windows has no volume for it)
        public List<string> MountPoints = new List<string>(); // "C:\", "D:\mnt\x\"
        public long UsedBytes = -1;           // -1 = unknown
        public long FreeBytes = -1;
        public bool IsRunningSystem;          // the Windows we are running from
        public bool HasPagefile;
        public bool ContainsWindows;          // \Windows\System32\config\SYSTEM present (offline or online)
        public bool IsBitLockerLocked;
        public FsKind InnerFs = FsKind.Unknown;   // file system inside an unlocked BitLocker volume

        /// <summary>NTFS, or an unlocked BitLocker volume with NTFS inside: Windows resizes these online (diskpart).</summary>
        public bool ResizeAsNtfs => Fs == FsKind.Ntfs || (Fs == FsKind.BitLocker && !IsBitLockerLocked && InnerFs == FsKind.Ntfs);
        public bool CanResizeFs => ResizeAsNtfs || Fs.IsFat();

        // --- simulation state (UI) ---
        public bool PendingNew;
        public bool PendingChanged;

        public long End => Offset + Length;

        public string Letter
        {
            get
            {
                foreach (var m in MountPoints)
                    if (m.Length == 3 && m[1] == ':') return m.Substring(0, 2);
                return null;
            }
        }

        public bool IsEfi => GptType == GptTypes.Efi || MbrType == 0xEF;
        public bool IsMsr => GptType == GptTypes.Msr;
        public bool IsRecovery => GptType == GptTypes.Recovery || MbrType == 0x27;
        public bool IsDynamic => MbrType == 0x42 || GptType == GptTypes.LdmData || GptType == GptTypes.LdmMetadata;
        public bool IsStorageSpace => GptType == GptTypes.StorageSpaces;

        /// <summary>Volume is busy in the running Windows: cannot be locked, so it can't be moved online.</summary>
        public bool InUse => IsRunningSystem || HasPagefile;

        public PartitionInfo Clone()
        {
            var p = (PartitionInfo)MemberwiseClone();
            p.MountPoints = new List<string>(MountPoints);
            return p;
        }
    }

    public sealed class DiskInfo
    {
        public int Number;
        public string Model = "";
        public string BusType = "";
        public bool Removable;
        public bool? Ssd;
        public long Size;
        public int SectorSize = 512;
        public int PhysicalSectorSize = 512;
        public PartitionStyle Style;
        public uint MbrSignature;
        public Guid GptDiskId;
        public long UsableStart;              // first usable byte
        public long UsableEnd;                // one past last usable byte
        public bool ReadOnly;
        public bool Offline;
        public List<PartitionInfo> Partitions = new List<PartitionInfo>();

        public bool IsSystemDisk => Partitions.Any(p => p.IsRunningSystem);
        public bool IsDynamic => Partitions.Any(p => p.IsDynamic);
        public bool IsStorageSpace => Partitions.Any(p => p.IsStorageSpace);
        public bool Supported => !IsDynamic && !IsStorageSpace;

        public PartitionInfo Find(long offset) => Partitions.FirstOrDefault(p => p.Offset == offset && !p.IsExtendedContainer);
        public PartitionInfo Extended => Partitions.FirstOrDefault(p => p.IsExtendedContainer);

        public DiskInfo Clone()
        {
            var d = (DiskInfo)MemberwiseClone();
            d.Partitions = Partitions.Select(p => p.Clone()).ToList();
            return d;
        }

        public string Title => "Disk " + Number.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>A gap in the partition table.</summary>
    public sealed class FreeRegion
    {
        public long Offset;
        public long Length;
        public bool InsideExtended;
        public long End => Offset + Length;
    }

    public static class Units
    {
        public const long KiB = 1024, MiB = 1024 * 1024, GiB = MiB * 1024, TiB = GiB * 1024;

        public static long AlignUp(long v, long a) => (v + a - 1) / a * a;
        public static long AlignDown(long v, long a) => v / a * a;

        public static string Size(long bytes)
        {
            if (bytes < 0) return "—";
            var c = CultureInfo.CurrentCulture;
            if (bytes >= TiB) return (bytes / (double)TiB).ToString("0.00", c) + " TB";
            if (bytes >= GiB) return (bytes / (double)GiB).ToString(bytes >= 100 * GiB ? "0.0" : "0.00", c) + " GB";
            if (bytes >= MiB) return (bytes / (double)MiB).ToString("0", c) + " MB";
            if (bytes >= KiB) return (bytes / (double)KiB).ToString("0", c) + " KB";
            return bytes.ToString(c) + " B";
        }
    }

    public static class Regions
    {
        /// <summary>Unallocated regions on a disk (ignores gaps smaller than 1 MiB).</summary>
        public static List<FreeRegion> FreeRegions(DiskInfo d)
        {
            var res = new List<FreeRegion>();
            if (d.Style == PartitionStyle.Raw) return res;
            var top = d.Partitions.Where(p => !p.IsLogical).OrderBy(p => p.Offset).ToList();
            Gaps(d.UsableStart, d.UsableEnd, top, false, res);
            var ext = d.Extended;
            if (ext != null)
            {
                var logical = d.Partitions.Where(p => p.IsLogical).OrderBy(p => p.Offset).ToList();
                Gaps(ext.Offset, ext.End, logical, true, res);
            }
            return res.OrderBy(r => r.Offset).ToList();
        }

        static void Gaps(long start, long end, List<PartitionInfo> parts, bool inExt, List<FreeRegion> res)
        {
            long cur = start;
            foreach (var p in parts)
            {
                if (p.Offset - cur >= Units.MiB) res.Add(new FreeRegion { Offset = cur, Length = p.Offset - cur, InsideExtended = inExt });
                cur = Math.Max(cur, p.End);
            }
            if (end - cur >= Units.MiB) res.Add(new FreeRegion { Offset = cur, Length = end - cur, InsideExtended = inExt });
        }

        /// <summary>
        /// The window a partition can occupy after a move/resize: from the end of its left neighbour
        /// to the start of its right neighbour (same nesting level).
        /// </summary>
        public static void Window(DiskInfo d, PartitionInfo p, out long lo, out long hi)
        {
            List<PartitionInfo> sib;
            if (p.IsLogical)
            {
                var ext = d.Extended;
                lo = ext.Offset; hi = ext.End;
                sib = d.Partitions.Where(x => x.IsLogical).ToList();
            }
            else
            {
                lo = d.UsableStart; hi = d.UsableEnd;
                sib = d.Partitions.Where(x => !x.IsLogical).ToList();
            }
            foreach (var s in sib)
            {
                if (ReferenceEquals(s, p) || s.Offset == p.Offset) continue;
                if (s.End <= p.Offset && s.End > lo) lo = s.End;
                if (s.Offset >= p.End && s.Offset < hi) hi = s.Offset;
            }
            if (p.IsLogical)
            {
                // logical partitions need room for their EBR in front: keep 1 MiB
                lo = Math.Max(lo, p.Offset); // logical partitions are only resized at the right side
            }
        }
    }
}
