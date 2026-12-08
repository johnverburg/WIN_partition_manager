using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace JBPartition.Core
{
    public static class Proc
    {
        public static int Run(string exe, string args, out string output, int timeoutMs = 30 * 60 * 1000)
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
            };
            var sb = new StringBuilder();
            using (var p = new Process { StartInfo = psi })
            {
                p.OutputDataReceived += (s, e) => { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
                p.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
                p.Start(); p.BeginOutputReadLine(); p.BeginErrorReadLine();
                if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } output = sb.ToString(); return -1; }
                p.WaitForExit();
                output = sb.ToString();
                return p.ExitCode;
            }
        }

        public static string Sys(string exe) => Path.Combine(Environment.SystemDirectory, exe);
    }

    public static class Diskpart
    {
        /// <summary>Runs a diskpart script; throws with diskpart's own output when any command fails.</summary>
        public static string Run(IEnumerable<string> lines, Action<string> log)
        {
            var script = string.Join("\r\n", lines) + "\r\nexit\r\n";
            string file = Path.Combine(Path.GetTempPath(), "s42pm-dp-" + Guid.NewGuid().ToString("N") + ".txt");
            File.WriteAllText(file, script, Encoding.ASCII);
            try
            {
                log?.Invoke("diskpart:\n  " + string.Join("\n  ", lines));
                int code = Proc.Run(Proc.Sys("diskpart.exe"), "/s \"" + file + "\"", out string output);
                var tail = string.Join("\n", output.Split('\n').Select(l => l.TrimEnd()).Where(l => l.Length > 0).Reverse().Take(8).Reverse());
                if (code != 0)
                {
                    log?.Invoke("diskpart exit " + code + "\n" + output);
                    throw new InvalidOperationException("diskpart (" + code + "): " + tail);
                }
                return output;
            }
            finally { try { File.Delete(file); } catch { } }
        }
    }

    /// <summary>Exclusive lock + dismount of a volume. Fails when the volume is in use (system, pagefile, open files).</summary>
    public sealed class VolumeLock : IDisposable
    {
        SafeFileHandle _h;
        public VolumeLock(string volumeGuidPath, Action<string> log, int attempts = 10)
        {
            string path = volumeGuidPath.TrimEnd('\\');
            _h = Native.Open(path, Native.GENERIC_READ | Native.GENERIC_WRITE);
            for (int i = 0; ; i++)
            {
                if (Native.TryIoctl(_h, Native.FSCTL_LOCK_VOLUME, null, 0, out _)) break;
                if (i >= attempts) { _h.Dispose(); throw new InvalidOperationException(I18n.T("err_lock")); }
                Thread.Sleep(500);
            }
            Native.TryIoctl(_h, Native.FSCTL_DISMOUNT_VOLUME, null, 0, out _);
            log?.Invoke("Volume locked and dismounted: " + volumeGuidPath);
        }
        public void Dispose()
        {
            if (_h == null) return;
            Native.TryIoctl(_h, Native.FSCTL_UNLOCK_VOLUME, null, 0, out _);
            _h.Dispose(); _h = null;
        }
    }

    /// <summary>Gives a volume a drive letter for the duration of an operation (diskpart/format need one).</summary>
    public sealed class TempMount : IDisposable
    {
        public string Root { get; private set; }   // "Z:\"
        public string Letter => Root.Substring(0, 1);
        readonly bool _temporary;

        public TempMount(PartitionInfo p)
        {
            if (p.VolumeGuidPath == null) throw new InvalidOperationException(I18n.T("err_novolume"));
            var existing = DiskScanner.MountPoints(p.VolumeGuidPath).FirstOrDefault(m => m.Length == 3);
            if (existing != null) { Root = existing; return; }
            char l = FreeLetter();
            Root = l + @":\";
            if (!Native.SetVolumeMountPoint(Root, p.VolumeGuidPath)) throw Native.Err("SetVolumeMountPoint " + Root);
            _temporary = true;
        }

        public static char FreeLetter()
        {
            uint used = Native.GetLogicalDrives();
            for (char c = 'Z'; c >= 'D'; c--) if ((used & (1u << (c - 'A'))) == 0) return c;
            throw new InvalidOperationException("No free drive letter");
        }

        public static List<char> FreeLetters()
        {
            uint used = Native.GetLogicalDrives();
            var r = new List<char>();
            for (char c = 'C'; c <= 'Z'; c++) if ((used & (1u << (c - 'A'))) == 0) r.Add(c);
            return r;
        }

        public void Dispose()
        {
            if (_temporary && Root != null) { Native.DeleteVolumeMountPoint(Root); Root = null; }
        }
    }

    public static class Volumes
    {
        /// <summary>Wait until Windows exposes a volume at (disk, offset) again.</summary>
        public static PartitionInfo WaitFor(int disk, long offset, int timeoutMs, Action<string> log)
        {
            var sw = Stopwatch.StartNew();
            PartitionInfo last = null;
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                var d = DiskScanner.Scan().FirstOrDefault(x => x.Number == disk);
                last = d?.Find(offset);
                if (last?.VolumeGuidPath != null) return last;
                Thread.Sleep(1000);
            }
            return last;
        }

        public static void RestoreMountPoints(PartitionInfo now, List<string> wanted, Action<string> log)
        {
            if (now?.VolumeGuidPath == null || wanted == null || wanted.Count == 0) return;
            var current = DiskScanner.MountPoints(now.VolumeGuidPath);
            foreach (var mp in wanted)
            {
                if (current.Any(c => c.Equals(mp, StringComparison.OrdinalIgnoreCase))) continue;
                var sb = new StringBuilder(260);
                if (Native.GetVolumeNameForVolumeMountPoint(mp, sb, sb.Capacity)) continue; // taken by someone else
                if (Native.SetVolumeMountPoint(mp, now.VolumeGuidPath)) log?.Invoke("Mount point restored: " + mp);
                else log?.Invoke("Could not restore " + mp);
            }
            foreach (var c in DiskScanner.MountPoints(now.VolumeGuidPath))
                if (c.Length == 3 && !wanted.Any(w => w.Equals(c, StringComparison.OrdinalIgnoreCase)) && wanted.Any(w => w.Length == 3))
                {
                    Native.DeleteVolumeMountPoint(c);
                    log?.Invoke("Removed automatic letter " + c);
                }
        }
    }

    /// <summary>Boot fixes needed after moving partitions on MBR disks (BCD and MountedDevices store byte offsets there).</summary>
    public static class BootFix
    {
        public static bool BcdBoot(string windowsDir, string systemRoot, string firmware, Action<string> log)
        {
            string exe = Proc.Sys("bcdboot.exe");
            string args = "\"" + windowsDir.TrimEnd('\\') + "\" /s " + systemRoot.Substring(0, 2);
            int code = Proc.Run(exe, args + (firmware != null ? " /f " + firmware : ""), out string o);
            if (code != 0 && firmware != null) code = Proc.Run(exe, args, out o); // Windows 7 bcdboot has no /f
            log?.Invoke("bcdboot " + args + " → " + code + "\n" + o.Trim());
            return code == 0;
        }

        /// <summary>Rewrites HKLM\SYSTEM\MountedDevices entries (signature + offset) of an offline Windows.</summary>
        public static int PatchOfflineMountedDevices(string windowsRoot, uint signature, long oldOffset, long newOffset, Action<string> log)
        {
            string hive = Path.Combine(windowsRoot, @"Windows\System32\config\SYSTEM");
            if (!File.Exists(hive)) return 0;
            const string mount = @"HKLM\S42PM_OFFLINE";
            if (Proc.Run(Proc.Sys("reg.exe"), "load " + mount + " \"" + hive + "\"", out string o) != 0) { log?.Invoke("reg load failed: " + o); return 0; }
            int n = 0;
            try
            {
                using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"S42PM_OFFLINE\MountedDevices", true))
                {
                    if (k != null)
                        foreach (var name in k.GetValueNames())
                        {
                            if (!(k.GetValue(name) is byte[] v) || v.Length != 12) continue;
                            if (BitConverter.ToUInt32(v, 0) != signature || BitConverter.ToInt64(v, 4) != oldOffset) continue;
                            Array.Copy(BitConverter.GetBytes(newOffset), 0, v, 4, 8);
                            k.SetValue(name, v, Microsoft.Win32.RegistryValueKind.Binary);
                            n++;
                            log?.Invoke("MountedDevices " + name + " → offset " + newOffset);
                        }
                }
            }
            finally
            {
                GC.Collect(); GC.WaitForPendingFinalizers();
                Proc.Run(Proc.Sys("reg.exe"), "unload " + mount, out _);
            }
            return n;
        }
    }
}
