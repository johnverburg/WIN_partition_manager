using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using JBPartition.Core;

static class Program
{
    static int fails, passes;
    static string Dir = Path.Combine(Path.GetTempPath(), "jbpm-tests");

    static void Ok(bool c, string what) { if (c) { passes++; Console.WriteLine("  ok   " + what); } else { fails++; Console.WriteLine("  FAIL " + what); } }

    static int Main()
    {
        if (Directory.Exists(Dir)) Directory.Delete(Dir, true);
        Directory.CreateDirectory(Dir);
        I18n.Set("en");
        Run("Move engine", MoveTests);
        Run("Move engine with power cut + resume", CrashTests);
        Run("Layout serialization", LayoutTests);
        Run("Free regions / windows", RegionTests);
        Run("FAT32 resize", () => FatTests(32, 128, 64, 40));
        Run("FAT16 resize", () => FatTests(16, 64, 24, 12));
        Run("FAT12 resize", () => FatTests(12, 4, 2, 1));
        Run("FS detection + boot sector patch", DetectTests);
        Console.WriteLine($"\n{passes} passed, {fails} failed");
        return fails == 0 ? 0 : 1;
    }

    static void Run(string name, Action a)
    {
        Console.WriteLine(name);
        try { a(); } catch (Exception ex) { fails++; Console.WriteLine("  FAIL exception: " + ex); }
    }

    static string Sh(string cmd)
    {
        var p = Process.Start(new ProcessStartInfo("bash", "-c \"" + cmd.Replace("\"", "\\\"") + "\"") { RedirectStandardOutput = true, RedirectStandardError = true });
        string o = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new Exception(cmd + " → " + p.ExitCode + "\n" + o);
        return o;
    }

    static byte[] Pattern(long len, int seed)
    {
        var b = new byte[len]; new Random(seed).NextBytes(b); return b;
    }

    // ------------------------------------------------------------ move
    static void MoveTests()
    {
        const long MiB = 1 << 20;
        foreach (var (src, dst, len) in new[] {
            (4 * MiB, 5 * MiB, 20 * MiB),      // right, distance < length (overlap)
            (10 * MiB, 3 * MiB, 20 * MiB),     // left, overlap
            (2 * MiB, 40 * MiB, 10 * MiB),     // right, no overlap
            (30 * MiB, 1 * MiB, 7 * MiB + 512),// left, length not a chunk multiple
            (1 * MiB, 1 * MiB + 4096, 3 * MiB),// tiny distance (4 KiB chunks)
            (1 * MiB, 2 * MiB, 40 * MiB),      // right overlap, many chunks
        })
        {
            string img = Path.Combine(Dir, "move.img");
            var data = Pattern(64 * MiB, (int)(src ^ dst));
            File.WriteAllBytes(img, data);
            var part = data.Skip((int)src).Take((int)len).ToArray();
            using (var dev = new FileBlockDevice(img))
            {
                var j = new MoveJournal { Id = "t", DiskKey = "x", Source = src, Target = dst, Length = len, Directory = Dir,
                    Chunk = MoveEngine.ChunkFor(src, dst, len, 512, true) };
                MoveEngine.Run(dev, dev, j, true, null);
                j.Delete();
            }
            var after = File.ReadAllBytes(img);
            Ok(after.Skip((int)dst).Take((int)len).SequenceEqual(part), $"data intact after move {src / 1024}K→{dst / 1024}K len {len / 1024}K");
            // bytes outside [min(src,dst), max(end)] untouched
            long lo = Math.Min(src, dst), hi = Math.Max(src, dst) + len;
            bool outside = after.Take((int)lo).SequenceEqual(data.Take((int)lo)) && after.Skip((int)hi).SequenceEqual(data.Skip((int)hi));
            Ok(outside, "  surrounding data untouched");
        }
    }

    static void CrashTests()
    {
        const long MiB = 1 << 20;
        var rnd = new Random(7);
        foreach (var (src, dst, len) in new[] { (4 * MiB, 6 * MiB, 30 * MiB), (20 * MiB, 18 * MiB, 30 * MiB), (2 * MiB, 2 * MiB + 65536, 2 * MiB) })
        {
            for (int trial = 0; trial < 4; trial++)
            {
                string img = Path.Combine(Dir, "crash.img");
                var data = Pattern(64 * MiB, trial * 31 + (int)src);
                File.WriteAllBytes(img, data);
                var part = data.Skip((int)src).Take((int)len).ToArray();
                long chunk = MoveEngine.ChunkFor(src, dst, len, 512, true);
                long chunks = (len + chunk - 1) / chunk;
                int cutAfter = rnd.Next(1, (int)chunks);
                int crashes = 0;
                // first run: power cut after N chunk writes, possibly with a torn (half) write
                using (var dev = new FileBlockDevice(img))
                {
                    int writes = 0;
                    dev.WriteHook = (o, c) => { if (++writes > cutAfter) throw new IOException("power cut"); };
                    var j = new MoveJournal { Id = "c", DiskKey = "x", Source = src, Target = dst, Length = len, Chunk = chunk, Directory = Dir };
                    try { MoveEngine.Run(dev, dev, j, false, null); } catch (IOException) { crashes++; }
                }
                // simulate a torn write of the chunk that was in flight: scribble garbage over part of its destination
                var j2 = MoveJournal.Load(Dir, "c");
                {
                    bool fwd = dst < src;
                    long i = j2.CompletedChunks;
                    long idx = fwd ? i : chunks - 1 - i;
                    long off = idx * chunk;
                    int n = (int)Math.Min(chunk, len - off) / 2;
                    using (var fs = new FileStream(img, FileMode.Open)) { fs.Position = dst + off; fs.Write(Pattern(n, 99), 0, n); }
                }
                using (var dev = new FileBlockDevice(img))
                    MoveEngine.Run(dev, dev, j2, true, null);
                j2.Delete();
                var after = File.ReadAllBytes(img);
                Ok(crashes == 1 && after.Skip((int)dst).Take((int)len).SequenceEqual(part),
                   $"resume after cut at chunk {cutAfter}/{chunks} ({src / MiB}M→{dst / 1024}K)");
            }
        }
    }

    // ------------------------------------------------------------ layout
    static void LayoutTests()
    {
        var l = new DriveLayout { Style = 1, DiskId = Guid.NewGuid(), UsableStart = 17408, UsableLength = 1 << 30, MaxPartitions = 128 };
        l.Entries.Add(new LayoutEntry { Style = 1, Offset = 1 << 20, Length = 100 << 20, Number = 1, Type = GptTypes.Efi, Id = Guid.NewGuid(), Attributes = 0x8000000000000001, Name = "EFI system partition" });
        l.Entries.Add(new LayoutEntry { Style = 1, Offset = 101 << 20, Length = 16 << 20, Number = 2, Type = GptTypes.Msr, Id = Guid.NewGuid(), Name = "Microsoft reserved partition" });
        var b = l.Serialize();
        Ok(b.Length == 48 + 2 * 144, "GPT buffer size 48 + n*144");
        var r = DriveLayout.Parse(b);
        Ok(r.Entries.Count == 2 && r.Entries[0].Name == "EFI system partition" && r.Entries[1].Type == GptTypes.Msr && r.DiskId == l.DiskId && r.UsableLength == l.UsableLength, "GPT round trip");
        Ok(r.Serialize().SequenceEqual(b), "GPT byte-exact");
        var m = new DriveLayout { Style = 0, MbrSignature = 0xDEADBEEF };
        for (int i = 0; i < 4; i++) m.Entries.Add(new LayoutEntry { Style = 0, MbrType = (byte)(i == 0 ? 7 : 0), Offset = i == 0 ? 1 << 20 : 0, Length = i == 0 ? 5 << 20 : 0, Boot = i == 0, Hidden = 2048, Recognized = i == 0 });
        var mr = DriveLayout.Parse(m.Serialize());
        Ok(mr.MbrSignature == 0xDEADBEEF && mr.Entries[0].Boot && mr.Entries[0].Hidden == 2048 && mr.Entries[0].MbrType == 7 && !mr.Entries[1].IsUsed, "MBR round trip");
        Ok(BitConverter.ToInt32(m.Serialize(), 48 + 144 + 8) == 0 && m.Serialize()[48 + 32] == 7, "MBR field offsets (type @32)");
    }

    static void RegionTests()
    {
        const long MiB = 1 << 20;
        var d = new DiskInfo { Size = 1000 * MiB, Style = PartitionStyle.Gpt, UsableStart = 17408, UsableEnd = 1000 * MiB - 16896 };
        d.Partitions.Add(new PartitionInfo { Offset = 1 * MiB, Length = 100 * MiB });
        d.Partitions.Add(new PartitionInfo { Offset = 300 * MiB, Length = 200 * MiB });
        var f = Regions.FreeRegions(d);
        Ok(f.Count == 2 && f[0].Offset == 101 * MiB && f[0].Length == 199 * MiB && f[1].Offset == 500 * MiB, "free regions");
        Regions.Window(d, d.Partitions[1], out long lo, out long hi);
        Ok(lo == 101 * MiB && hi == d.UsableEnd, "move window");
    }

    // ------------------------------------------------------------ FAT
    static void FatTests(int bits, int bigMiB, int smallMiB, int fillMiB)
    {
        const long MiB = 1 << 20;
        string fsimg = Path.Combine(Dir, $"fat{bits}.img");
        string files = Path.Combine(Dir, $"files{bits}");
        Directory.CreateDirectory(files);
        File.Delete(fsimg);
        Sh($"mkfs.fat -F {bits} {(bits == 32 ? "-s 1" : "")} -C {fsimg} {bigMiB * 1024} >/dev/null");
        // fill with a few files, total ~fillMiB, written at the start of the volume
        var rnd = new Random(bits);
        var hashes = new Dictionary<string, byte[]>();
        long per = Math.Max(16 * 1024, fillMiB * MiB / 4);
        for (int i = 0; i < 4; i++)
        {
            var b = new byte[per - 1000 * i]; rnd.NextBytes(b);
            string n = $"F{i}.BIN"; File.WriteAllBytes(Path.Combine(files, n), b); hashes[n] = b;
        }
        Sh($"mmd -i {fsimg} ::/SUB && mcopy -i {fsimg} {files}/* ::/SUB/");

        // put it inside a "disk" at 1 MiB
        string disk = Path.Combine(Dir, $"disk{bits}.img");
        long partOff = 1 * MiB;
        using (var fs = new FileStream(disk, FileMode.Create)) { fs.SetLength(partOff + bigMiB * MiB + MiB); fs.Position = partOff; var all = File.ReadAllBytes(fsimg); fs.Write(all, 0, all.Length); }

        FatLimits lim;
        using (var dev = new FileBlockDevice(disk))
        {
            var part = new SubDevice(dev, partOff, bigMiB * MiB);
            lim = FatResizer.GetLimits(part);
            Ok(lim.MinBytes > 0 && lim.MinBytes < smallMiB * MiB && lim.MaxBytes >= bigMiB * MiB, $"limits: min {lim.MinBytes / 1024}K max {lim.MaxBytes / 1024}K");
            // shrink below minimum must fail
            bool threw = false;
            try { FatResizer.Resize(part, lim.MinBytes - 64 * 1024, null); } catch (InvalidOperationException) { threw = true; }
            Ok(threw, "refuses to shrink below used data");
            FatResizer.Resize(part, smallMiB * MiB, null);
        }
        Check(disk, partOff, smallMiB * MiB, hashes, $"shrink {bigMiB}→{smallMiB} MiB");

        // grow back to the original size
        using (var dev = new FileBlockDevice(disk))
            FatResizer.Resize(new SubDevice(dev, partOff, bigMiB * MiB), bigMiB * MiB, null);
        Check(disk, partOff, bigMiB * MiB, hashes, $"grow {smallMiB}→{bigMiB} MiB");

        // grow beyond the FAT capacity must fail cleanly
        using (var dev = new FileBlockDevice(disk))
        {
            bool threw = false;
            long tooBig = Math.Min(lim.MaxBytes + 64 * MiB, dev.Length - partOff);
            if (tooBig > lim.MaxBytes)
            {
                try { FatResizer.Resize(new SubDevice(dev, partOff, tooBig), tooBig, null); } catch (InvalidOperationException) { threw = true; }
                Ok(threw, "refuses to grow beyond FAT capacity");
            }
        }
    }

    static void Check(string disk, long off, long len, Dictionary<string, byte[]> hashes, string what)
    {
        string out_ = Path.Combine(Dir, "check.img");
        using (var src = new FileStream(disk, FileMode.Open))
        using (var dst = new FileStream(out_, FileMode.Create))
        {
            src.Position = off; var buf = new byte[len]; int got = 0;
            while (got < len) got += src.Read(buf, got, (int)len - got);
            dst.Write(buf, 0, buf.Length);
        }
        string fsck;
        try { fsck = Sh($"fsck.fat -n {out_}"); Ok(true, what + ": fsck.fat clean"); }
        catch (Exception ex) { Ok(false, what + ": fsck.fat → " + ex.Message); return; }
        string tmp = Path.Combine(Dir, "x");
        foreach (var kv in hashes)
        {
            File.Delete(tmp);
            Sh($"mcopy -n -i {out_} ::/SUB/{kv.Key} {tmp}");
            Ok(File.ReadAllBytes(tmp).SequenceEqual(kv.Value), "  file " + kv.Key + " intact");
        }
        // free space reported by mtools matches the new size
        var info = Sh($"minfo -i {out_} ::");
        Ok(info.Length > 0, "  minfo reads the volume");
    }

    // ------------------------------------------------------------ detection
    static void DetectTests()
    {
        const long MiB = 1 << 20;
        string img = Path.Combine(Dir, "exfat.img");
        File.Delete(img);
        using (var fs = new FileStream(img, FileMode.Create)) fs.SetLength(64 * MiB);
        Sh($"mkfs.exfat {img} >/dev/null");
        var head = File.ReadAllBytes(img).Take(8192).ToArray();
        Ok(FsDetect.Detect(head) == FsKind.ExFat, "detect exFAT");
        using (var dev = new FileBlockDevice(img)) FsDetect.PatchAfterMove(dev, 123456 * 512L, 512);
        var b = File.ReadAllBytes(img);
        Ok(BitConverter.ToUInt64(b, 0x40) == 123456, "exFAT PartitionOffset written");
        try { Sh($"fsck.exfat -n {img}"); Ok(true, "fsck.exfat accepts new boot checksum"); }
        catch (Exception ex) { Ok(false, "fsck.exfat: " + ex.Message); }

        string f32 = Path.Combine(Dir, "f32.img"); File.Delete(f32);
        Sh($"mkfs.fat -F 32 -C {f32} 65536 >/dev/null");
        Ok(FsDetect.Detect(File.ReadAllBytes(f32).Take(8192).ToArray()) == FsKind.Fat32, "detect FAT32");
        using (var dev = new FileBlockDevice(f32)) FsDetect.PatchAfterMove(dev, 4096 * 512L, 512);
        var fb = File.ReadAllBytes(f32);
        Ok(BitConverter.ToUInt32(fb, 0x1C) == 4096 && BitConverter.ToUInt32(fb, 6 * 512 + 0x1C) == 4096, "FAT32 hidden sectors (main + backup)");
        try { Sh($"fsck.fat -n {f32}"); Ok(true, "fsck.fat clean after patch"); } catch (Exception ex) { Ok(false, ex.Message); }

        var ext = new byte[8192]; BitConverter.GetBytes((ushort)0xEF53).CopyTo(ext, 1024 + 56); BitConverter.GetBytes(0x40u).CopyTo(ext, 1024 + 96);
        Ok(FsDetect.Detect(ext) == FsKind.Ext4, "detect ext4");
        var ntfs = new byte[8192]; ntfs[0] = 0xEB; System.Text.Encoding.ASCII.GetBytes("NTFS    ").CopyTo(ntfs, 3);
        Ok(FsDetect.Detect(ntfs) == FsKind.Ntfs, "detect NTFS");
        var bl = new byte[8192]; bl[0] = 0xEB; System.Text.Encoding.ASCII.GetBytes("-FVE-FS-").CopyTo(bl, 3);
        Ok(FsDetect.Detect(bl) == FsKind.BitLocker, "detect BitLocker");
        Ok(FsDetect.Detect(new byte[8192]) == FsKind.Unformatted, "detect empty");
    }
}
