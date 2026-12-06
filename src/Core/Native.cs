using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace JBPartition.Core
{
    internal static class Native
    {
        public const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000;
        public const uint FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2;
        public const uint OPEN_EXISTING = 3;
        public const uint FILE_FLAG_NO_BUFFERING = 0x20000000, FILE_FLAG_WRITE_THROUGH = 0x80000000;

        public const uint IOCTL_DISK_GET_DRIVE_GEOMETRY_EX = 0x000700A0;
        public const uint IOCTL_DISK_GET_DRIVE_LAYOUT_EX = 0x00070050;
        public const uint IOCTL_DISK_SET_DRIVE_LAYOUT_EX = 0x0007C054;
        public const uint IOCTL_DISK_UPDATE_PROPERTIES = 0x00070140;
        public const uint IOCTL_DISK_IS_WRITABLE = 0x00070024;
        public const uint IOCTL_DISK_GET_LENGTH_INFO = 0x0007405C;
        public const uint IOCTL_DISK_GET_DISK_ATTRIBUTES = 0x000700F0;
        public const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;
        public const uint IOCTL_STORAGE_GET_DEVICE_NUMBER = 0x002D1080;
        public const uint IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS = 0x00560000;
        public const uint FSCTL_LOCK_VOLUME = 0x00090018, FSCTL_UNLOCK_VOLUME = 0x0009001C, FSCTL_DISMOUNT_VOLUME = 0x00090020;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] inBuf, int inSize, byte[] outBuf, int outSize, out int returned, IntPtr overlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool SetFilePointerEx(SafeFileHandle h, long distance, out long newPos, uint method);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool ReadFile(SafeFileHandle h, IntPtr buffer, int count, out int read, IntPtr overlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool WriteFile(SafeFileHandle h, IntPtr buffer, int count, out int written, IntPtr overlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool FlushFileBuffers(SafeFileHandle h);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr VirtualAlloc(IntPtr addr, UIntPtr size, uint type, uint protect);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool VirtualFree(IntPtr addr, UIntPtr size, uint type);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr FindFirstVolume(StringBuilder name, int len);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool FindNextVolume(IntPtr h, StringBuilder name, int len);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool FindVolumeClose(IntPtr h);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool GetVolumePathNamesForVolumeName(string volume, char[] names, int len, out int needed);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool GetVolumeInformation(string root, StringBuilder label, int labelLen, out uint serial,
            out uint maxComp, out uint flags, StringBuilder fs, int fsLen);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool GetDiskFreeSpaceEx(string dir, out ulong freeToCaller, out ulong total, out ulong totalFree);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool SetVolumeMountPoint(string mountPoint, string volumeName);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool DeleteVolumeMountPoint(string mountPoint);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool GetVolumeNameForVolumeMountPoint(string mountPoint, StringBuilder volumeName, int len);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool SetVolumeLabel(string root, string label);

        [DllImport("kernel32.dll")]
        public static extern uint GetLogicalDrives();

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern uint SetErrorMode(uint mode);

        public static Win32Exception Err(string what) => new Win32Exception(Marshal.GetLastWin32Error(), what + ": " + new Win32Exception(Marshal.GetLastWin32Error()).Message);

        public static SafeFileHandle Open(string path, uint access, uint flags = 0)
        {
            var h = CreateFile(path, access, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, flags, IntPtr.Zero);
            if (h.IsInvalid) throw Err("Open " + path);
            return h;
        }

        public static byte[] Ioctl(SafeFileHandle h, uint code, byte[] input, int outSize, bool growOnFail = false)
        {
            for (int attempt = 0; ; attempt++)
            {
                var o = new byte[outSize];
                if (DeviceIoControl(h, code, input, input?.Length ?? 0, o, o.Length, out int ret, IntPtr.Zero))
                {
                    if (ret < o.Length && !growOnFail) Array.Resize(ref o, Math.Max(ret, 0));
                    return o;
                }
                int e = Marshal.GetLastWin32Error();
                // ERROR_INSUFFICIENT_BUFFER 122, ERROR_MORE_DATA 234
                if (growOnFail && (e == 122 || e == 234) && attempt < 8) { outSize *= 4; continue; }
                throw new Win32Exception(e, string.Format("DeviceIoControl 0x{0:X8}: {1}", code, new Win32Exception(e).Message));
            }
        }

        public static bool TryIoctl(SafeFileHandle h, uint code, byte[] input, int outSize, out byte[] output)
        {
            output = new byte[outSize];
            bool ok = DeviceIoControl(h, code, input, input?.Length ?? 0, output, output.Length, out int ret, IntPtr.Zero);
            return ok;
        }
    }

    /// <summary>\\.\PhysicalDriveN as an IBlockDevice (unbuffered, write-through, page-aligned buffer).</summary>
    public sealed class WinDisk : IBlockDevice
    {
        readonly SafeFileHandle _h;
        IntPtr _buf; int _bufSize;
        public int SectorSize { get; }
        public long Length { get; }
        public int Number { get; }

        public WinDisk(int number, bool writable)
        {
            Number = number;
            uint access = Native.GENERIC_READ | (writable ? Native.GENERIC_WRITE : 0);
            _h = Native.Open(@"\\.\PhysicalDrive" + number, access, Native.FILE_FLAG_NO_BUFFERING | Native.FILE_FLAG_WRITE_THROUGH);
            var g = Native.Ioctl(_h, Native.IOCTL_DISK_GET_DRIVE_GEOMETRY_EX, null, 256);
            SectorSize = BitConverter.ToInt32(g, 20);
            Length = BitConverter.ToInt64(g, 24);
            if (Native.TryIoctl(_h, Native.IOCTL_DISK_GET_LENGTH_INFO, null, 8, out var li)) Length = BitConverter.ToInt64(li, 0);
        }

        internal SafeFileHandle Handle => _h;

        void Ensure(int n)
        {
            if (_bufSize >= n) return;
            if (_buf != IntPtr.Zero) Native.VirtualFree(_buf, UIntPtr.Zero, 0x8000);
            _bufSize = Math.Max(n, 1 << 20);
            _buf = Native.VirtualAlloc(IntPtr.Zero, (UIntPtr)(uint)_bufSize, 0x3000, 0x04);
            if (_buf == IntPtr.Zero) throw Native.Err("VirtualAlloc");
        }

        void Check(long o, int c)
        {
            if (o % SectorSize != 0 || c % SectorSize != 0) throw new IOException("Unaligned disk I/O");
            if (o < 0 || o + c > Length) throw new IOException("Disk I/O beyond end of disk");
        }

        public void Read(long o, byte[] b, int i, int c)
        {
            Check(o, c); Ensure(c);
            if (!Native.SetFilePointerEx(_h, o, out _, 0)) throw Native.Err("Seek");
            if (!Native.ReadFile(_h, _buf, c, out int n, IntPtr.Zero) || n != c) throw Native.Err("Read disk @" + o);
            Marshal.Copy(_buf, b, i, c);
        }

        public void Write(long o, byte[] b, int i, int c)
        {
            Check(o, c); Ensure(c);
            Marshal.Copy(b, i, _buf, c);
            if (!Native.SetFilePointerEx(_h, o, out _, 0)) throw Native.Err("Seek");
            if (!Native.WriteFile(_h, _buf, c, out int n, IntPtr.Zero) || n != c) throw Native.Err("Write disk @" + o);
        }

        public void Flush() { Native.FlushFileBuffers(_h); }

        public void Dispose()
        {
            if (_buf != IntPtr.Zero) { Native.VirtualFree(_buf, UIntPtr.Zero, 0x8000); _buf = IntPtr.Zero; }
            _h.Dispose();
        }
    }

    public static class WinPe
    {
        static bool? _is;
        public static bool IsWinPe
        {
            get
            {
                if (_is == null)
                {
                    try
                    {
                        using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\MiniNT"))
                            _is = k != null;
                    }
                    catch { _is = false; }
                }
                return _is.Value;
            }
        }
    }
}
