using System;

namespace JBPartition.Core
{
    public sealed class FatBpb
    {
        public int BytesPerSector, SecPerClus, RsvdSecCnt, NumFats, RootEntCnt, BkBootSec, FsInfoSec;
        public long TotSec, FatSz;
        public bool UsedTotSec16;
        public uint RootClus;
        public FsKind Kind;

        public long RootDirSectors => ((long)RootEntCnt * 32 + BytesPerSector - 1) / BytesPerSector;
        public long FirstDataSector => RsvdSecCnt + NumFats * FatSz + RootDirSectors;
        public long Clusters => (TotSec - FirstDataSector) / SecPerClus;
        public int EntryBits => Kind == FsKind.Fat12 ? 12 : Kind == FsKind.Fat16 ? 16 : 32;
        public long FatOffset(int copy) => ((long)RsvdSecCnt + copy * FatSz) * BytesPerSector;

        public long CapacityClusters
        {
            get
            {
                long entries = FatSz * BytesPerSector * 8 / EntryBits;
                long typeMax = Kind == FsKind.Fat12 ? 4084 : Kind == FsKind.Fat16 ? 65524 : 0x0FFFFFF4;
                return Math.Min(entries - 2, typeMax);
            }
        }

        public long TypeMinClusters => Kind == FsKind.Fat12 ? 1 : Kind == FsKind.Fat16 ? 4085 : 65525;

        public static FatBpb TryParse(byte[] bs)
        {
            if (bs == null || bs.Length < 512) return null;
            if (!(bs[0] == 0xEB || bs[0] == 0xE9)) return null;
            if (bs[510] != 0x55 || bs[511] != 0xAA) return null;
            var b = new FatBpb();
            b.BytesPerSector = BitConverter.ToUInt16(bs, 11);
            if (b.BytesPerSector != 512 && b.BytesPerSector != 1024 && b.BytesPerSector != 2048 && b.BytesPerSector != 4096) return null;
            b.SecPerClus = bs[13];
            if (b.SecPerClus == 0 || (b.SecPerClus & (b.SecPerClus - 1)) != 0) return null;
            b.RsvdSecCnt = BitConverter.ToUInt16(bs, 14);
            b.NumFats = bs[16];
            if (b.RsvdSecCnt == 0 || b.NumFats == 0 || b.NumFats > 4) return null;
            b.RootEntCnt = BitConverter.ToUInt16(bs, 17);
            int tot16 = BitConverter.ToUInt16(bs, 19);
            uint tot32 = BitConverter.ToUInt32(bs, 32);
            b.UsedTotSec16 = tot16 != 0;
            b.TotSec = tot16 != 0 ? tot16 : tot32;
            int fat16sz = BitConverter.ToUInt16(bs, 22);
            b.FatSz = fat16sz != 0 ? fat16sz : BitConverter.ToUInt32(bs, 36);
            if (b.TotSec == 0 || b.FatSz == 0) return null;
            if (b.FirstDataSector >= b.TotSec) return null;
            long c = b.Clusters;
            b.Kind = c < 4085 ? FsKind.Fat12 : c < 65525 ? FsKind.Fat16 : FsKind.Fat32;
            if (b.Kind == FsKind.Fat32)
            {
                if (fat16sz != 0 || b.RootEntCnt != 0) return null;
                b.RootClus = BitConverter.ToUInt32(bs, 44);
                b.FsInfoSec = BitConverter.ToUInt16(bs, 48);
                b.BkBootSec = BitConverter.ToUInt16(bs, 50);
            }
            return b;
        }
    }

    public sealed class FatLimits
    {
        public long MinBytes, MaxBytes;
        public long HighestUsedCluster;
    }

    /// <summary>
    /// Grows or shrinks FAT12/16/32 file systems in place, without moving data:
    /// growing is limited by the size of the FAT that was reserved at format time,
    /// shrinking is limited by the highest cluster in use.
    /// The partition must be locked (dismounted) while Resize runs.
    /// </summary>
    public static class FatResizer
    {
        public static FatBpb ReadBpb(IBlockDevice part)
        {
            var bs = part.ReadBytes(0, Math.Max(512, part.SectorSize));
            var b = FatBpb.TryParse(bs);
            if (b == null) throw new InvalidOperationException("No valid FAT boot sector");
            if (b.BytesPerSector % part.SectorSize != 0 && part.SectorSize % b.BytesPerSector != 0)
                throw new InvalidOperationException("Unsupported sector size combination");
            return b;
        }

        public static FatLimits GetLimits(IBlockDevice part)
        {
            var b = ReadBpb(part);
            long high = HighestUsedCluster(part, b, 2, b.Clusters + 2);
            long need = Math.Max(b.TypeMinClusters, Math.Max(1, high - 1));
            if (b.Kind == FsKind.Fat32) need = Math.Max(need, (long)b.RootClus - 1);
            long cap = b.CapacityClusters;
            long maxSec = Math.Min(b.FirstDataSector + cap * b.SecPerClus + b.SecPerClus - 1, uint.MaxValue);
            return new FatLimits
            {
                HighestUsedCluster = high,
                MinBytes = (b.FirstDataSector + need * b.SecPerClus) * b.BytesPerSector,
                MaxBytes = maxSec * b.BytesPerSector,
            };
        }

        /// <summary>Highest cluster number in [from,to) whose FAT entry is non-zero (0 if none).</summary>
        static long HighestUsedCluster(IBlockDevice part, FatBpb b, long from, long to)
        {
            if (b.Kind == FsKind.Fat12)
            {
                var fat = ReadFat(part, b, 0);
                for (long i = to - 1; i >= from; i--) if (Get12(fat, i) != 0) return i;
                return 0;
            }
            int esz = b.EntryBits / 8;
            long fatOff = b.FatOffset(0);
            const int chunk = 1 << 20;
            long lo = from * esz, hi = to * esz;
            for (long end = hi; end > lo;)
            {
                long start = Math.Max(lo, end - chunk);
                var buf = part.ReadUnaligned(fatOff + start, (int)(end - start));
                for (int p = buf.Length - esz; p >= 0; p -= esz)
                {
                    uint v = esz == 2 ? BitConverter.ToUInt16(buf, p) : (BitConverter.ToUInt32(buf, p) & 0x0FFFFFFF);
                    if (v != 0) return (start + p) / esz;
                }
                end = start;
            }
            return 0;
        }

        static byte[] ReadFat(IBlockDevice part, FatBpb b, int copy) =>
            part.ReadUnaligned(b.FatOffset(copy), (int)(b.FatSz * b.BytesPerSector));

        static uint Get12(byte[] fat, long n)
        {
            long o = n + n / 2;
            int v = fat[o] | (fat[o + 1] << 8);
            return (uint)((n & 1) != 0 ? v >> 4 : v & 0xFFF);
        }

        static void Set12(byte[] fat, long n, uint val)
        {
            long o = n + n / 2;
            if ((n & 1) != 0) { fat[o] = (byte)((fat[o] & 0x0F) | ((val << 4) & 0xF0)); fat[o + 1] = (byte)(val >> 4); }
            else { fat[o] = (byte)val; fat[o + 1] = (byte)((fat[o + 1] & 0xF0) | ((val >> 8) & 0x0F)); }
        }

        /// <param name="part">Device covering the partition; must be at least max(old, new) length.</param>
        public static void Resize(IBlockDevice part, long newLengthBytes, Action<string> log)
        {
            var b = ReadBpb(part);
            long newTot = newLengthBytes / b.BytesPerSector;
            long oldClusters = b.Clusters;
            long newClusters = (newTot - b.FirstDataSector) / b.SecPerClus;
            if (newTot > uint.MaxValue) throw new InvalidOperationException("FAT volume too large");
            if (newClusters < b.TypeMinClusters || newClusters > b.CapacityClusters)
                throw new InvalidOperationException(string.Format("New size needs {0} clusters; this {1} volume supports {2}–{3}.",
                    newClusters, b.Kind.Display(), b.TypeMinClusters, b.CapacityClusters));
            if ((newTot * b.BytesPerSector) > part.Length) throw new InvalidOperationException("Partition is smaller than the requested file system size");

            if (newClusters < oldClusters)
            {
                long high = HighestUsedCluster(part, b, newClusters + 2, oldClusters + 2);
                if (high != 0) throw new InvalidOperationException("Cluster " + high + " is in use beyond the new end; shrink less or defragment first.");
                if (b.Kind == FsKind.Fat32 && b.RootClus >= newClusters + 2) throw new InvalidOperationException("Root directory lies beyond the new end.");
            }
            else if (newClusters > oldClusters)
            {
                log?.Invoke("Clearing FAT entries " + (oldClusters + 2) + "–" + (newClusters + 1));
                for (int copy = 0; copy < b.NumFats; copy++) ClearEntries(part, b, copy, oldClusters + 2, newClusters + 2);
            }

            // boot sector (+ FAT32 backup)
            var bs = part.ReadUnaligned(0, 512);
            WriteTotal(bs, b, newTot);
            part.WriteUnaligned(0, bs);
            if (b.Kind == FsKind.Fat32)
            {
                if (b.BkBootSec > 0 && b.BkBootSec < b.RsvdSecCnt)
                {
                    long bo = (long)b.BkBootSec * b.BytesPerSector;
                    var bk = part.ReadUnaligned(bo, 512);
                    if (bk[510] == 0x55 && bk[511] == 0xAA) { WriteTotal(bk, b, newTot); part.WriteUnaligned(bo, bk); }
                }
                // FSInfo: mark free count / next free as unknown so Windows recomputes it.
                foreach (int sec in new[] { b.FsInfoSec, b.BkBootSec > 0 ? b.BkBootSec + b.FsInfoSec : -1 })
                {
                    if (sec <= 0 || sec >= b.RsvdSecCnt) continue;
                    long fo = (long)sec * b.BytesPerSector;
                    var fi = part.ReadUnaligned(fo, 512);
                    if (BitConverter.ToUInt32(fi, 0) != 0x41615252 || BitConverter.ToUInt32(fi, 484) != 0x61417272) continue;
                    Array.Copy(BitConverter.GetBytes(0xFFFFFFFFu), 0, fi, 488, 4);
                    Array.Copy(BitConverter.GetBytes(0xFFFFFFFFu), 0, fi, 492, 4);
                    part.WriteUnaligned(fo, fi);
                }
            }
            part.Flush();
            log?.Invoke(string.Format("{0}: {1} → {2} clusters", b.Kind.Display(), oldClusters, newClusters));
        }

        static void WriteTotal(byte[] bs, FatBpb b, long newTot)
        {
            if (b.Kind != FsKind.Fat32 && b.UsedTotSec16 && newTot < 0x10000)
            {
                Array.Copy(BitConverter.GetBytes((ushort)newTot), 0, bs, 19, 2);
                Array.Copy(BitConverter.GetBytes(0u), 0, bs, 32, 4);
            }
            else
            {
                Array.Copy(BitConverter.GetBytes((ushort)0), 0, bs, 19, 2);
                Array.Copy(BitConverter.GetBytes((uint)newTot), 0, bs, 32, 4);
            }
        }

        static void ClearEntries(IBlockDevice part, FatBpb b, int copy, long from, long to)
        {
            if (b.Kind == FsKind.Fat12)
            {
                var fat = ReadFat(part, b, copy);
                for (long i = from; i < to; i++) Set12(fat, i, 0);
                part.WriteUnaligned(b.FatOffset(copy), fat);
                return;
            }
            int esz = b.EntryBits / 8;
            long start = from * esz, end = to * esz;
            const int chunk = 1 << 20;
            for (long s = start; s < end; s += chunk)
            {
                int n = (int)Math.Min(chunk, end - s);
                part.WriteUnaligned(b.FatOffset(copy) + s, new byte[n]);
            }
        }
    }
}
