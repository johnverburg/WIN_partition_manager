using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace JBPartition.Core
{
    /// <summary>One PARTITION_INFORMATION_EX (144 bytes).</summary>
    public sealed class LayoutEntry
    {
        public int Style;
        public long Offset, Length;
        public int Number;
        public bool Rewrite, Service;
        // MBR
        public byte MbrType; public bool Boot, Recognized; public uint Hidden; public Guid MbrId;
        // GPT
        public Guid Type, Id; public ulong Attributes; public string Name = "";

        public LayoutEntry Clone() => (LayoutEntry)MemberwiseClone();
        public bool IsUsed => Style == 1 ? Type != Guid.Empty : MbrType != 0;
        public bool IsExtended => Style == 0 && (MbrType == 0x05 || MbrType == 0x0F || MbrType == 0x85);
    }

    /// <summary>DRIVE_LAYOUT_INFORMATION_EX, parsed into managed form and serialized back byte-exact.</summary>
    public sealed class DriveLayout
    {
        public const int EntrySize = 144, Header = 48;
        public int Style;                // 0 MBR, 1 GPT, 2 RAW
        public uint MbrSignature, MbrChecksum;
        public Guid DiskId; public long UsableStart, UsableLength; public uint MaxPartitions;
        public List<LayoutEntry> Entries = new List<LayoutEntry>();

        public static DriveLayout Parse(byte[] b)
        {
            var l = new DriveLayout { Style = BitConverter.ToInt32(b, 0) };
            int count = BitConverter.ToInt32(b, 4);
            if (l.Style == 0) { l.MbrSignature = BitConverter.ToUInt32(b, 8); l.MbrChecksum = BitConverter.ToUInt32(b, 12); }
            else if (l.Style == 1)
            {
                l.DiskId = new Guid(Sub(b, 8, 16));
                l.UsableStart = BitConverter.ToInt64(b, 24);
                l.UsableLength = BitConverter.ToInt64(b, 32);
                l.MaxPartitions = BitConverter.ToUInt32(b, 40);
            }
            for (int i = 0; i < count; i++)
            {
                int o = Header + i * EntrySize;
                if (o + EntrySize > b.Length) break;
                var e = new LayoutEntry
                {
                    Style = BitConverter.ToInt32(b, o),
                    Offset = BitConverter.ToInt64(b, o + 8),
                    Length = BitConverter.ToInt64(b, o + 16),
                    Number = BitConverter.ToInt32(b, o + 24),
                    Rewrite = b[o + 28] != 0,
                    Service = b[o + 29] != 0,
                };
                int u = o + 32;
                if (e.Style == 0)
                {
                    e.MbrType = b[u]; e.Boot = b[u + 1] != 0; e.Recognized = b[u + 2] != 0;
                    e.Hidden = BitConverter.ToUInt32(b, u + 4);
                    e.MbrId = new Guid(Sub(b, u + 8, 16));
                }
                else if (e.Style == 1)
                {
                    e.Type = new Guid(Sub(b, u, 16)); e.Id = new Guid(Sub(b, u + 16, 16));
                    e.Attributes = BitConverter.ToUInt64(b, u + 32);
                    e.Name = Encoding.Unicode.GetString(b, u + 40, 72).TrimEnd('\0');
                }
                l.Entries.Add(e);
            }
            return l;
        }

        public byte[] Serialize()
        {
            var b = new byte[Header + Math.Max(1, Entries.Count) * EntrySize];
            Put(b, 0, BitConverter.GetBytes(Style));
            Put(b, 4, BitConverter.GetBytes(Entries.Count));
            if (Style == 0) { Put(b, 8, BitConverter.GetBytes(MbrSignature)); Put(b, 12, BitConverter.GetBytes(MbrChecksum)); }
            else if (Style == 1)
            {
                Put(b, 8, DiskId.ToByteArray());
                Put(b, 24, BitConverter.GetBytes(UsableStart));
                Put(b, 32, BitConverter.GetBytes(UsableLength));
                Put(b, 40, BitConverter.GetBytes(MaxPartitions));
            }
            for (int i = 0; i < Entries.Count; i++)
            {
                var e = Entries[i]; int o = Header + i * EntrySize;
                Put(b, o, BitConverter.GetBytes(e.Style));
                Put(b, o + 8, BitConverter.GetBytes(e.Offset));
                Put(b, o + 16, BitConverter.GetBytes(e.Length));
                Put(b, o + 24, BitConverter.GetBytes(e.Number));
                b[o + 28] = (byte)(e.Rewrite ? 1 : 0);
                b[o + 29] = (byte)(e.Service ? 1 : 0);
                int u = o + 32;
                if (e.Style == 0)
                {
                    b[u] = e.MbrType; b[u + 1] = (byte)(e.Boot ? 1 : 0); b[u + 2] = (byte)(e.Recognized ? 1 : 0);
                    Put(b, u + 4, BitConverter.GetBytes(e.Hidden));
                    Put(b, u + 8, e.MbrId.ToByteArray());
                }
                else if (e.Style == 1)
                {
                    Put(b, u, e.Type.ToByteArray()); Put(b, u + 16, e.Id.ToByteArray());
                    Put(b, u + 32, BitConverter.GetBytes(e.Attributes));
                    var nm = Encoding.Unicode.GetBytes((e.Name ?? "").Length > 36 ? e.Name.Substring(0, 36) : (e.Name ?? ""));
                    Put(b, u + 40, nm);
                }
            }
            return b;
        }

        static byte[] Sub(byte[] b, int o, int n) { var r = new byte[n]; Buffer.BlockCopy(b, o, r, 0, n); return r; }
        static void Put(byte[] b, int o, byte[] v) => Buffer.BlockCopy(v, 0, b, o, v.Length);

        public static DriveLayout Read(WinDisk disk)
        {
            var raw = Native.Ioctl(disk.Handle, Native.IOCTL_DISK_GET_DRIVE_LAYOUT_EX, null, Header + 128 * EntrySize, true);
            return Parse(raw);
        }

        public void Write(WinDisk disk)
        {
            if (Style == 0) foreach (var e in Entries) e.Rewrite = true;
            var b = Serialize();
            Native.Ioctl(disk.Handle, Native.IOCTL_DISK_SET_DRIVE_LAYOUT_EX, b, 0);
            Native.TryIoctl(disk.Handle, Native.IOCTL_DISK_UPDATE_PROPERTIES, null, 0, out _);
        }

        public LayoutEntry FindAt(long offset) => Entries.FirstOrDefault(e => e.IsUsed && !e.IsExtended && e.Offset == offset);

        /// <summary>Index groups of 4 entries: MBR main table is entries 0–3, each EBR is the next group of 4.</summary>
        public bool IsPrimaryIndex(int i) => Style != 0 || i < 4;
    }
}
