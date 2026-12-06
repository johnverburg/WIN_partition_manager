using System;
using System.Text;

namespace JBPartition.Core
{
    /// <summary>Recognises file systems from raw sectors and patches boot sectors after a move.</summary>
    public static class FsDetect
    {
        static string Ascii(byte[] b, int o, int n) => Encoding.ASCII.GetString(b, o, n);

        /// <summary>Detect from the first 4 KiB of a partition (plus the ext superblock at 1024).</summary>
        public static FsKind Detect(byte[] head)
        {
            if (head == null || head.Length < 2048) return FsKind.Unknown;
            string oem = Ascii(head, 3, 8);
            if (oem == "-FVE-FS-") return FsKind.BitLocker;
            if (oem == "NTFS    ") return FsKind.Ntfs;
            if (oem == "EXFAT   ") return FsKind.ExFat;
            if (head[0] == 0 && head[1] == 0 && head[2] == 0 && Ascii(head, 3, 4) == "ReFS") return FsKind.Refs;
            if (Ascii(head, 3, 4) == "ReFS") return FsKind.Refs;
            // ext2/3/4: superblock at 1024, magic at +56
            if (BitConverter.ToUInt16(head, 1024 + 56) == 0xEF53)
            {
                uint compat = BitConverter.ToUInt32(head, 1024 + 92);
                uint incompat = BitConverter.ToUInt32(head, 1024 + 96);
                if ((incompat & 0x40) != 0 || (incompat & 0x80) != 0 || (incompat & 0x200) != 0) return FsKind.Ext4; // extents / 64bit / flex_bg
                if ((compat & 0x4) != 0) return FsKind.Ext3;  // has_journal
                return FsKind.Ext2;
            }
            if (head.Length >= 4096 && Ascii(head, 4096 - 10, 10) == "SWAPSPACE2") return FsKind.Swap;
            var fat = FatBpb.TryParse(head);
            if (fat != null) return fat.Kind;
            bool allZero = true;
            for (int i = 0; i < 1024; i++) if (head[i] != 0) { allZero = false; break; }
            return allZero ? FsKind.Unformatted : FsKind.Unknown;
        }

        /// <summary>
        /// After a partition moved, fix the fields in its boot sector(s) that store the partition's
        /// absolute position (NTFS/FAT "hidden sectors", exFAT "PartitionOffset").
        /// Needed for booting from the partition; harmless otherwise.
        /// </summary>
        public static string PatchAfterMove(IBlockDevice part, long newOffsetBytes, int diskSectorSize)
        {
            var bs = part.ReadBytes(0, Math.Max(4096, part.SectorSize));
            var kind = Detect(bs);
            long lba = newOffsetBytes / diskSectorSize;
            switch (kind)
            {
                case FsKind.Ntfs:
                {
                    if (lba > uint.MaxValue) return "hidden sectors not updated (offset > 2 TB)";
                    int bps = BitConverter.ToUInt16(bs, 11);
                    long total = BitConverter.ToInt64(bs, 0x28);
                    SetHidden(part, 0, (uint)lba);
                    long backup = total * bps;  // backup boot sector sits right after the last volume sector
                    if (backup + 512 <= part.Length)
                    {
                        var b2 = part.ReadUnaligned(backup, 512);
                        if (Ascii(b2, 3, 8) == "NTFS    ") SetHidden(part, backup, (uint)lba);
                    }
                    return "NTFS boot sector updated";
                }
                case FsKind.Fat12:
                case FsKind.Fat16:
                case FsKind.Fat32:
                {
                    if (lba > uint.MaxValue) return "hidden sectors not updated";
                    var bpb = FatBpb.TryParse(bs);
                    SetHidden(part, 0, (uint)lba);
                    if (bpb.Kind == FsKind.Fat32 && bpb.BkBootSec > 0 && bpb.BkBootSec < bpb.RsvdSecCnt)
                    {
                        long bo = (long)bpb.BkBootSec * bpb.BytesPerSector;
                        var b2 = part.ReadUnaligned(bo, 512);
                        if (FatBpb.TryParse(Pad(b2)) != null) SetHidden(part, bo, (uint)lba);
                    }
                    return "FAT boot sector updated";
                }
                case FsKind.ExFat:
                    ExFatSetPartitionOffset(part, (ulong)lba);
                    return "exFAT boot region updated";
            }
            return null;
        }

        static byte[] Pad(byte[] b) { if (b.Length >= 2048) return b; var r = new byte[2048]; Buffer.BlockCopy(b, 0, r, 0, b.Length); return r; }

        static void SetHidden(IBlockDevice part, long bootOffset, uint lba)
        {
            var s = part.ReadUnaligned(bootOffset, 512);
            Array.Copy(BitConverter.GetBytes(lba), 0, s, 0x1C, 4);
            part.WriteUnaligned(bootOffset, s);
        }

        /// <summary>exFAT keeps a checksum of the 11 boot sectors in sector 11; main region 0-11, backup 12-23.</summary>
        public static void ExFatSetPartitionOffset(IBlockDevice part, ulong lba)
        {
            var bs0 = part.ReadUnaligned(0, 512);
            int bpsShift = bs0[108];
            int bps = 1 << bpsShift;
            foreach (int region in new[] { 0, 12 })
            {
                long ro = (long)region * bps;
                var r = part.ReadUnaligned(ro, 12 * bps);
                if (Ascii(r, 3, 8) != "EXFAT   ") continue;
                Array.Copy(BitConverter.GetBytes(lba), 0, r, 0x40, 8);
                uint sum = ExFatBootChecksum(r, bps);
                for (int i = 0; i < bps; i += 4) Array.Copy(BitConverter.GetBytes(sum), 0, r, 11 * bps + i, 4);
                part.WriteUnaligned(ro, r);
            }
        }

        public static uint ExFatBootChecksum(byte[] region, int bps)
        {
            uint sum = 0;
            int n = 11 * bps;
            for (int i = 0; i < n; i++)
            {
                if (i == 106 || i == 107 || i == 112) continue;
                sum = ((sum & 1) != 0 ? 0x80000000u : 0u) + (sum >> 1) + region[i];
            }
            return sum;
        }
    }
}
