using System;
using System.IO;

namespace JBPartition.Core
{
    /// <summary>Raw, sector-addressed storage. Offsets and counts must be multiples of SectorSize.</summary>
    public interface IBlockDevice : IDisposable
    {
        int SectorSize { get; }
        long Length { get; }
        void Read(long offset, byte[] buffer, int index, int count);
        void Write(long offset, byte[] buffer, int index, int count);
        void Flush();
    }

    public static class BlockDeviceExt
    {
        public static byte[] ReadBytes(this IBlockDevice d, long offset, int count)
        {
            var b = new byte[count];
            d.Read(offset, b, 0, count);
            return b;
        }

        /// <summary>Reads an arbitrary (unaligned) byte range by reading whole sectors.</summary>
        public static byte[] ReadUnaligned(this IBlockDevice d, long offset, int count)
        {
            int ss = d.SectorSize;
            long start = Units.AlignDown(offset, ss);
            long end = Units.AlignUp(offset + count, ss);
            var tmp = d.ReadBytes(start, (int)(end - start));
            var res = new byte[count];
            Buffer.BlockCopy(tmp, (int)(offset - start), res, 0, count);
            return res;
        }

        /// <summary>Read-modify-write of an arbitrary byte range.</summary>
        public static void WriteUnaligned(this IBlockDevice d, long offset, byte[] data)
        {
            int ss = d.SectorSize;
            long start = Units.AlignDown(offset, ss);
            long end = Units.AlignUp(offset + data.Length, ss);
            var tmp = d.ReadBytes(start, (int)(end - start));
            Buffer.BlockCopy(data, 0, tmp, (int)(offset - start), data.Length);
            d.Write(start, tmp, 0, tmp.Length);
        }
    }

    /// <summary>A window onto another device (e.g. one partition of a disk).</summary>
    public sealed class SubDevice : IBlockDevice
    {
        readonly IBlockDevice _inner; readonly long _base; readonly long _len;
        public SubDevice(IBlockDevice inner, long baseOffset, long length) { _inner = inner; _base = baseOffset; _len = length; }
        public int SectorSize => _inner.SectorSize;
        public long Length => _len;
        void Check(long o, int c) { if (o < 0 || o + c > _len) throw new IOException("Access outside partition bounds (" + o + "+" + c + ")"); }
        public void Read(long o, byte[] b, int i, int c) { Check(o, c); _inner.Read(_base + o, b, i, c); }
        public void Write(long o, byte[] b, int i, int c) { Check(o, c); _inner.Write(_base + o, b, i, c); }
        public void Flush() => _inner.Flush();
        public void Dispose() { }
    }

    /// <summary>Disk image file — used by tests and for imaging.</summary>
    public sealed class FileBlockDevice : IBlockDevice
    {
        readonly FileStream _fs;
        public int SectorSize { get; }
        public FileBlockDevice(string path, int sectorSize = 512, bool writable = true)
        {
            SectorSize = sectorSize;
            _fs = new FileStream(path, FileMode.Open, writable ? FileAccess.ReadWrite : FileAccess.Read, FileShare.ReadWrite);
        }
        public long Length => _fs.Length;
        void Check(long o, int c)
        {
            if (o % SectorSize != 0 || c % SectorSize != 0) throw new IOException("Unaligned I/O");
            if (o < 0 || o + c > Length) throw new IOException("I/O beyond end of device");
        }
        public void Read(long o, byte[] b, int i, int c)
        {
            Check(o, c); _fs.Position = o;
            int got = 0; while (got < c) { int n = _fs.Read(b, i + got, c - got); if (n <= 0) throw new EndOfStreamException(); got += n; }
        }
        public void Write(long o, byte[] b, int i, int c)
        {
            Check(o, c);
            WriteHook?.Invoke(o, c);
            _fs.Position = o; _fs.Write(b, i, c);
        }
        /// <summary>Test hook: called before each write (throw to simulate a power cut).</summary>
        public Action<long, int> WriteHook;
        public void Flush() => _fs.Flush(true);
        public void Dispose() => _fs.Dispose();
    }

    /// <summary>Wraps a device and drops all writes (dry-run / simulation mode).</summary>
    public sealed class DryRunDevice : IBlockDevice
    {
        readonly IBlockDevice _inner;
        public DryRunDevice(IBlockDevice inner) { _inner = inner; }
        public int SectorSize => _inner.SectorSize;
        public long Length => _inner.Length;
        public void Read(long o, byte[] b, int i, int c) => _inner.Read(o, b, i, c);
        public void Write(long o, byte[] b, int i, int c) { }
        public void Flush() { }
        public void Dispose() => _inner.Dispose();
    }
}
