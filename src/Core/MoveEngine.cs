using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace JBPartition.Core
{
    /// <summary>
    /// Crash-safe journal for a block move. Two alternating slots with a sequence number and SHA-256,
    /// so a power cut while writing the journal never leaves it unreadable (works on FAT USB sticks too).
    /// </summary>
    public sealed class MoveJournal
    {
        public string Id;                 // unique per move
        public string DiskKey;            // identifies the disk (signature/GUID + size)
        public int DiskNumber;
        public long Source, Target, Length, Chunk;
        public long CompletedChunks;
        public string State = "copying";  // copying | copied | done
        public string Extra = "";         // free-form (serialized partition entry etc.)
        long _seq;
        public string Directory;

        public static string DefaultDirectory()
        {
            // Prefer a folder next to the exe (survives reboots when running from the USB stick).
            try
            {
                string exeDir = AppDomain.CurrentDomain.BaseDirectory;
                string root = Path.GetPathRoot(exeDir) ?? "";
                bool ramDisk = root.StartsWith("X:", StringComparison.OrdinalIgnoreCase) && WinPe.IsWinPe;
                bool programFiles = exeDir.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), StringComparison.OrdinalIgnoreCase)
                    || (Environment.GetEnvironmentVariable("ProgramW6432") is string pf && pf.Length > 0 && exeDir.StartsWith(pf, StringComparison.OrdinalIgnoreCase));
                if (!ramDisk && !programFiles)
                {
                    string d = Path.Combine(exeDir, "journal");
                    System.IO.Directory.CreateDirectory(d);
                    string probe = Path.Combine(d, ".w");
                    File.WriteAllText(probe, "x"); File.Delete(probe);
                    return d;
                }
            }
            catch { }
            string pd = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "stack42PartitionManager", "journal");
            System.IO.Directory.CreateDirectory(pd);
            return pd;
        }

        string SlotPath(int s) => Path.Combine(Directory, Id + "." + s + ".jbj");

        public void Save()
        {
            _seq++;
            var sb = new StringBuilder();
            var c = CultureInfo.InvariantCulture;
            sb.Append("seq=").Append(_seq.ToString(c)).Append('\n');
            sb.Append("id=").Append(Id).Append('\n');
            sb.Append("disk=").Append(DiskKey).Append('\n');
            sb.Append("disknr=").Append(DiskNumber.ToString(c)).Append('\n');
            sb.Append("src=").Append(Source.ToString(c)).Append('\n');
            sb.Append("dst=").Append(Target.ToString(c)).Append('\n');
            sb.Append("len=").Append(Length.ToString(c)).Append('\n');
            sb.Append("chunk=").Append(Chunk.ToString(c)).Append('\n');
            sb.Append("done=").Append(CompletedChunks.ToString(c)).Append('\n');
            sb.Append("state=").Append(State).Append('\n');
            sb.Append("extra=").Append(Extra).Append('\n');
            string body = sb.ToString();
            string hash = Hash(body);
            var bytes = Encoding.UTF8.GetBytes(body + "sha=" + hash + "\n");
            using (var fs = new FileStream(SlotPath((int)(_seq % 2)), FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(true);
            }
        }

        static string Hash(string s)
        {
            using (var h = SHA256.Create()) return BitConverter.ToString(h.ComputeHash(Encoding.UTF8.GetBytes(s))).Replace("-", "");
        }

        public void Delete()
        {
            for (int s = 0; s < 2; s++) try { File.Delete(SlotPath(s)); } catch { }
        }

        public static List<MoveJournal> LoadAll(string dir)
        {
            var res = new List<MoveJournal>();
            if (!System.IO.Directory.Exists(dir)) return res;
            var ids = System.IO.Directory.GetFiles(dir, "*.jbj").Select(f => Path.GetFileName(f)).Select(n => n.Substring(0, n.IndexOf('.'))).Distinct();
            foreach (var id in ids)
            {
                var j = Load(dir, id);
                if (j != null && j.State != "done") res.Add(j);
            }
            return res;
        }

        public static MoveJournal Load(string dir, string id)
        {
            MoveJournal best = null;
            for (int s = 0; s < 2; s++)
            {
                string p = Path.Combine(dir, id + "." + s + ".jbj");
                if (!File.Exists(p)) continue;
                try
                {
                    var text = File.ReadAllText(p, Encoding.UTF8);
                    int hi = text.LastIndexOf("sha=", StringComparison.Ordinal);
                    if (hi < 0) continue;
                    string body = text.Substring(0, hi);
                    if (Hash(body) != text.Substring(hi + 4).Trim()) continue;
                    var kv = body.Split('\n').Where(l => l.Contains("=")).ToDictionary(l => l.Substring(0, l.IndexOf('=')), l => l.Substring(l.IndexOf('=') + 1));
                    var c = CultureInfo.InvariantCulture;
                    var j = new MoveJournal
                    {
                        Directory = dir, Id = kv["id"], DiskKey = kv["disk"], DiskNumber = int.Parse(kv["disknr"], c),
                        Source = long.Parse(kv["src"], c), Target = long.Parse(kv["dst"], c), Length = long.Parse(kv["len"], c),
                        Chunk = long.Parse(kv["chunk"], c), CompletedChunks = long.Parse(kv["done"], c), State = kv["state"],
                        Extra = kv.ContainsKey("extra") ? kv["extra"] : "",
                    };
                    j._seq = long.Parse(kv["seq"], c);
                    if (best == null || j._seq > best._seq) best = j;
                }
                catch { }
            }
            return best;
        }
    }

    public sealed class CopyProgress
    {
        public long Done, Total;
        public double BytesPerSecond;
    }

    /// <summary>
    /// Moves (or copies) a byte range on a block device.
    ///
    /// Safety: the chunk size never exceeds the move distance. That guarantees that a chunk's source
    /// is never overwritten before the chunk has been copied, so re-copying the last chunk after a
    /// power cut is always correct ("idempotent resume"). Moving towards lower offsets copies
    /// front-to-back, moving towards higher offsets copies back-to-front.
    /// </summary>
    public static class MoveEngine
    {
        public const int MaxChunk = 16 * 1024 * 1024;

        public static long ChunkFor(long src, long dst, long length, int sectorSize, bool overlapping)
        {
            long chunk = MaxChunk;
            if (overlapping) chunk = Math.Min(chunk, Math.Abs(dst - src));
            chunk = Units.AlignDown(chunk, sectorSize);
            if (chunk <= 0) throw new ArgumentException("Move distance smaller than one sector");
            return chunk;
        }

        /// <param name="target">Device to write to (same as source for a move; another disk for a copy).</param>
        /// <param name="verify">Read every chunk back and compare.</param>
        public static void Run(IBlockDevice source, IBlockDevice target, MoveJournal j, bool verify,
                               Action<CopyProgress> progress, Func<bool> cancelRequested = null)
        {
            int ss = Math.Max(source.SectorSize, target.SectorSize);
            if (j.Source % ss != 0 || j.Target % ss != 0 || j.Length % ss != 0)
                throw new ArgumentException("Offsets and length must be sector aligned");
            if (j.Source + j.Length > source.Length || j.Target + j.Length > target.Length)
                throw new ArgumentException("Range outside of device");

            long n = (j.Length + j.Chunk - 1) / j.Chunk;
            bool forward = j.Target < j.Source || !ReferenceEquals(source, target);
            var buf = new byte[j.Chunk];
            var check = verify ? new byte[j.Chunk] : null;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            long bytesThisRun = 0;

            for (long i = j.CompletedChunks; i < n; i++)
            {
                if (cancelRequested != null && cancelRequested())
                    throw new OperationCanceledException("Paused; the move can be resumed later.");
                long idx = forward ? i : n - 1 - i;
                long off = idx * j.Chunk;
                int len = (int)Math.Min(j.Chunk, j.Length - off);
                source.Read(j.Source + off, buf, 0, len);
                target.Write(j.Target + off, buf, 0, len);
                target.Flush();
                if (verify)
                {
                    target.Read(j.Target + off, check, 0, len);
                    for (int k = 0; k < len; k++)
                        if (buf[k] != check[k]) throw new IOException("Verification failed at offset " + (j.Target + off + k));
                }
                j.CompletedChunks = i + 1;
                j.Save();
                bytesThisRun += len;
                progress?.Invoke(new CopyProgress
                {
                    Done = Math.Min(j.Length, j.CompletedChunks * j.Chunk),
                    Total = j.Length,
                    BytesPerSecond = bytesThisRun / Math.Max(0.001, sw.Elapsed.TotalSeconds),
                });
            }
            j.State = "copied";
            j.Save();
        }
    }
}
