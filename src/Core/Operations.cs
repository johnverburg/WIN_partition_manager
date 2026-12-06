using System;
using System.Collections.Generic;
using System.Linq;

namespace JBPartition.Core
{
    /// <summary>A queued change. Partitions are identified by (disk, start offset) as they will be when the op runs.</summary>
    public abstract class Operation
    {
        public int Disk;
        public long Offset;
        public abstract string Describe();
        /// <summary>Applies the change to the virtual (preview) layout.</summary>
        public abstract void Simulate(List<DiskInfo> disks);

        protected PartitionInfo Part(List<DiskInfo> disks, out DiskInfo d)
        {
            d = disks.First(x => x.Number == Disk);
            var p = d.Find(Offset);
            if (p == null) throw new InvalidOperationException("Partition not found in preview");
            return p;
        }

        protected static string Name(int disk, PartitionInfo p) =>
            p == null ? "Disk " + disk : (p.Letter ?? (string.IsNullOrEmpty(p.Label) ? "#" + p.PartitionNumber : "\"" + p.Label + "\"")) + " (Disk " + disk + ")";

        public string Target = "";   // filled when queued (display name of the partition)
    }

    public sealed class ResizeMoveOp : Operation
    {
        public long Length, NewOffset, NewLength;
        public override string Describe()
        {
            bool moved = NewOffset != Offset, resized = NewLength != Length;
            string what = moved && resized ? I18n.T("op_resizemove") : moved ? I18n.T("op_move") : I18n.T("op_resize");
            string size = resized ? Units.Size(Length) + " → " + Units.Size(NewLength) : Units.Size(Length);
            return string.Format("{0} {1}: {2}", what, Target, size) + (moved ? " " + I18n.F("op_offset", Units.Size(NewOffset)) : "");
        }
        public override void Simulate(List<DiskInfo> disks)
        {
            var p = Part(disks, out _);
            p.Offset = NewOffset; p.Length = NewLength; p.PendingChanged = true;
            if (p.UsedBytes >= 0) p.FreeBytes = Math.Max(0, NewLength - p.UsedBytes);
        }
    }

    public sealed class CreateOp : Operation
    {
        public long Length;
        public FsKind Fs;
        public string Label = "";
        public char? Letter;
        public bool Logical;
        public override string Describe() =>
            string.Format("{0}: {1} {2} {3}", I18n.T("op_create"), Units.Size(Length), Fs == FsKind.Unformatted ? I18n.T("unformatted") : Fs.Display(), Letter.HasValue ? Letter + ":" : "") + " (Disk " + Disk + ")";
        public override void Simulate(List<DiskInfo> disks)
        {
            var d = disks.First(x => x.Number == Disk);
            var p = new PartitionInfo
            {
                Offset = Offset, Length = Length, Fs = Fs, Label = Label ?? "", PendingNew = true, IsLogical = Logical,
                UsedBytes = Fs == FsKind.Unformatted ? -1 : 0, FreeBytes = Fs == FsKind.Unformatted ? -1 : Length,
                GptType = d.Style == PartitionStyle.Gpt ? (Fs >= FsKind.Ext2 && Fs <= FsKind.Ext4 ? GptTypes.LinuxData : GptTypes.BasicData) : Guid.Empty,
                MbrType = (byte)(d.Style == PartitionStyle.Mbr ? (Fs >= FsKind.Ext2 && Fs <= FsKind.Ext4 ? 0x83 : Fs == FsKind.Fat32 ? 0x0C : 0x07) : 0),
            };
            if (Letter.HasValue) p.MountPoints.Add(Letter + @":\");
            d.Partitions.Add(p);
            d.Partitions = d.Partitions.OrderBy(x => x.Offset).ToList();
        }
    }

    public sealed class DeleteOp : Operation
    {
        public override string Describe() => I18n.T("op_delete") + " " + Target;
        public override void Simulate(List<DiskInfo> disks)
        {
            var p = Part(disks, out var d);
            d.Partitions.Remove(p);
        }
    }

    public sealed class FormatOp : Operation
    {
        public FsKind Fs; public string Label = ""; public int ClusterSize;
        public override string Describe() => string.Format("{0} {1} → {2}", I18n.T("op_format"), Target, Fs.Display());
        public override void Simulate(List<DiskInfo> disks)
        {
            var p = Part(disks, out _);
            p.Fs = Fs; p.Label = Label ?? ""; p.UsedBytes = 0; p.FreeBytes = p.Length; p.PendingChanged = true;
            p.IsBitLockerLocked = false;
        }
    }

    public sealed class LabelOp : Operation
    {
        public string Label = "";
        public override string Describe() => string.Format("{0} {1} → \"{2}\"", I18n.T("op_label"), Target, Label);
        public override void Simulate(List<DiskInfo> disks) { var p = Part(disks, out _); p.Label = Label; p.PendingChanged = true; }
    }

    public sealed class LetterOp : Operation
    {
        public char? Letter;
        public override string Describe() => string.Format("{0} {1} → {2}", I18n.T("op_letter"), Target, Letter.HasValue ? Letter + ":" : I18n.T("none"));
        public override void Simulate(List<DiskInfo> disks)
        {
            var p = Part(disks, out _);
            p.MountPoints.RemoveAll(m => m.Length == 3);
            if (Letter.HasValue) p.MountPoints.Insert(0, Letter + @":\");
            p.PendingChanged = true;
        }
    }

    public sealed class ActiveOp : Operation
    {
        public override string Describe() => I18n.T("op_active") + " " + Target;
        public override void Simulate(List<DiskInfo> disks)
        {
            var p = Part(disks, out var d);
            foreach (var x in d.Partitions) x.Active = false;
            p.Active = true; p.PendingChanged = true;
        }
    }

    public sealed class CopyOp : Operation
    {
        public int TargetDisk; public long TargetOffset; public long Length;
        public override string Describe() => string.Format("{0} {1} → Disk {2} @ {3}", I18n.T("op_copy"), Target, TargetDisk, Units.Size(TargetOffset));
        public override void Simulate(List<DiskInfo> disks)
        {
            var src = Part(disks, out _);
            var td = disks.First(x => x.Number == TargetDisk);
            var p = src.Clone();
            p.Offset = TargetOffset; p.PendingNew = true; p.MountPoints.Clear(); p.VolumeGuidPath = null;
            p.IsRunningSystem = false; p.HasPagefile = false; p.Active = false; p.IsLogical = false;
            if (td.Style == PartitionStyle.Gpt && p.GptType == Guid.Empty) p.GptType = GptTypes.BasicData;
            td.Partitions.Add(p);
            td.Partitions = td.Partitions.OrderBy(x => x.Offset).ToList();
        }
    }

    public sealed class InitDiskOp : Operation
    {
        public PartitionStyle Style;
        public override string Describe() => string.Format("{0} Disk {1} ({2})", I18n.T("op_init"), Disk, Style == PartitionStyle.Gpt ? "GPT" : "MBR");
        public override void Simulate(List<DiskInfo> disks)
        {
            var d = disks.First(x => x.Number == Disk);
            d.Style = Style; d.Partitions.Clear();
            if (Style == PartitionStyle.Gpt) { d.UsableStart = 17408; d.UsableEnd = d.Size - 16896; }
            else { d.UsableStart = d.SectorSize; d.UsableEnd = Math.Min(d.Size, 0xFFFFFFFFL * d.SectorSize); }
        }
    }

    /// <summary>Holds the real layout plus the queue and produces the preview.</summary>
    public sealed class OperationQueue
    {
        public List<DiskInfo> Real = new List<DiskInfo>();
        public readonly List<Operation> Ops = new List<Operation>();

        public List<DiskInfo> Preview()
        {
            var v = Real.Select(d => d.Clone()).ToList();
            foreach (var op in Ops) op.Simulate(v);
            return v;
        }

        public void Add(Operation op) { Ops.Add(op); }
        public void Undo() { if (Ops.Count > 0) Ops.RemoveAt(Ops.Count - 1); }
        public void Clear() => Ops.Clear();
    }
}
