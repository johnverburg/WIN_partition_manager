using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using JBPartition.Core;
using Microsoft.Win32;

namespace JBPartition.App
{
    public sealed class ReleaseInfo
    {
        public Version Version;
        public string Tag, Notes, Url;
        public Dictionary<string, string> Assets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    public enum InstallKind { Setup, Msi, Portable, None }

    /// <summary>
    /// Looks for a newer release on GitHub (public, read-only API) and installs it the same way the
    /// running copy was installed: setup.exe, MSI, or by replacing the portable exe.
    /// Every download is checked against the release's SHA256SUMS.txt before it is run.
    /// </summary>
    public static class Updater
    {
        public const string Repo = "johnverburg/WIN_partition_manager";
        const string Api = "https://api.github.com/repos/" + Repo + "/releases/latest";

        public static Version Current
        {
            get { var v = Assembly.GetExecutingAssembly().GetName().Version; return new Version(v.Major, v.Minor, Math.Max(0, v.Build)); }
        }

        [DataContract] sealed class Rel
        {
            [DataMember(Name = "tag_name")] public string Tag;
            [DataMember(Name = "body")] public string Body;
            [DataMember(Name = "html_url")] public string Url;
            [DataMember(Name = "draft")] public bool Draft;
            [DataMember(Name = "prerelease")] public bool Prerelease;
            [DataMember(Name = "assets")] public Asset[] Assets;
        }
        [DataContract] sealed class Asset
        {
            [DataMember(Name = "name")] public string Name;
            [DataMember(Name = "browser_download_url")] public string Url;
        }

        static void Tls()
        {
            // .NET 4.5 does not enable TLS 1.2 by default; GitHub requires it.
            try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; } catch { }
        }

        static HttpWebRequest Request(string url)
        {
            Tls();
            var r = (HttpWebRequest)WebRequest.Create(url);
            r.UserAgent = "stack42-PartitionManager/" + Current;
            r.Accept = "application/vnd.github+json, application/octet-stream, */*";
            r.Timeout = 20000; r.ReadWriteTimeout = 60000;
            r.AllowAutoRedirect = true;
            return r;
        }

        /// <summary>The newest published release, or null when it is not newer than this copy.</summary>
        public static ReleaseInfo CheckNewer()
        {
            var rel = Latest();
            return rel != null && rel.Version > Current ? rel : null;
        }

        public static ReleaseInfo Latest()
        {
            Rel r;
            using (var resp = (HttpWebResponse)Request(Api).GetResponse())
            using (var s = resp.GetResponseStream())
                r = (Rel)new DataContractJsonSerializer(typeof(Rel)).ReadObject(s);
            if (r == null || r.Draft || r.Prerelease || string.IsNullOrEmpty(r.Tag)) return null;
            if (!Version.TryParse(r.Tag.TrimStart('v', 'V'), out var v)) return null;
            var info = new ReleaseInfo { Version = new Version(v.Major, v.Minor, Math.Max(0, v.Build)), Tag = r.Tag, Notes = r.Body ?? "", Url = r.Url };
            foreach (var a in r.Assets ?? new Asset[0]) if (a?.Name != null) info.Assets[a.Name] = a.Url;
            return info;
        }

        public static InstallKind Kind()
        {
            if (WinPe.IsWinPe) return InstallKind.None;
            string exe = Application();
            string dir = Path.GetDirectoryName(exe) ?? "";
            bool programFiles = Under(dir, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles))
                             || Under(dir, Environment.GetEnvironmentVariable("ProgramW6432"))
                             || Under(dir, Environment.GetEnvironmentVariable("ProgramFiles(x86)"));
            if (!programFiles) return InstallKind.Portable;
            try
            {
                // the MSI writes HKLM\Software\stack42PartitionManager\installed (older MSIs: ...\JohnnyBravoPartition); setup.exe does not
                foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                    using (var b = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                        foreach (var name in new[] { @"Software\stack42PartitionManager", @"Software\JohnnyBravoPartition" })
                            using (var k = b.OpenSubKey(name))
                                if (k?.GetValue("installed") != null) return InstallKind.Msi;
            }
            catch { }
            return InstallKind.Setup;
        }

        static bool Under(string dir, string root) =>
            !string.IsNullOrEmpty(root) && dir.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

        public static string Application() => Assembly.GetExecutingAssembly().Location;

        /// <summary>Which release file this copy needs.</summary>
        public static string AssetFor(ReleaseInfo r, InstallKind k)
        {
            Func<string, bool> pick;
            switch (k)
            {
                case InstallKind.Setup: pick = n => n.IndexOf("-Setup-", StringComparison.OrdinalIgnoreCase) >= 0 && n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase); break;
                case InstallKind.Msi:
                    string arch = Environment.Is64BitOperatingSystem ? "-x64.msi" : "-x86.msi";
                    pick = n => n.EndsWith(arch, StringComparison.OrdinalIgnoreCase); break;
                case InstallKind.Portable: pick = n => n.EndsWith("-portable.zip", StringComparison.OrdinalIgnoreCase); break;
                default: return null;
            }
            return r.Assets.Keys.FirstOrDefault(pick);
        }

        static void Download(string url, string file, Action<long, long> progress)
        {
            using (var resp = Request(url).GetResponse())
            using (var s = resp.GetResponseStream())
            using (var f = File.Create(file))
            {
                long total = resp.ContentLength, done = 0;
                var buf = new byte[81920]; int n;
                while ((n = s.Read(buf, 0, buf.Length)) > 0) { f.Write(buf, 0, n); done += n; progress?.Invoke(done, total); }
            }
        }

        static string Sha256(string file)
        {
            using (var h = SHA256.Create()) using (var f = File.OpenRead(file))
                return BitConverter.ToString(h.ComputeHash(f)).Replace("-", "").ToLowerInvariant();
        }

        /// <summary>
        /// Downloads and verifies the right file, then starts the installer (or swaps the portable exe)
        /// and relaunches the program. Returns true when the caller should exit now.
        /// </summary>
        public static bool Install(ReleaseInfo r, Action<string> status)
        {
            var kind = Kind();
            string name = AssetFor(r, kind) ?? throw new InvalidOperationException(I18n.T("upd_noasset"));
            if (!r.Assets.TryGetValue("SHA256SUMS.txt", out var sumsUrl)) throw new InvalidOperationException(I18n.T("upd_nosums"));

            string dir = Path.Combine(Path.GetTempPath(), "stack42-PartitionManager-update-" + r.Version);
            Directory.CreateDirectory(dir);
            string sumsFile = Path.Combine(dir, "SHA256SUMS.txt");
            string file = Path.Combine(dir, name);
            status(I18n.F("upd_downloading", name));
            Download(sumsUrl, sumsFile, null);
            Download(r.Assets[name], file, (d, t) => status(I18n.F("upd_downloading", name) + (t > 0 ? "  " + (d * 100 / t) + "%" : "")));

            status(I18n.T("upd_verifying"));
            string expected = File.ReadAllLines(sumsFile)
                .Select(l => l.Trim().Split(new[] { ' ', '\t', '*' }, StringSplitOptions.RemoveEmptyEntries))
                .Where(p => p.Length >= 2 && p[1].Equals(name, StringComparison.OrdinalIgnoreCase)).Select(p => p[0].ToLowerInvariant()).FirstOrDefault();
            if (expected == null) throw new InvalidOperationException(I18n.T("upd_nosums"));
            if (Sha256(file) != expected) throw new InvalidOperationException(I18n.T("upd_badsum"));
            AppLog.Write("Update " + r.Tag + ": " + name + " verified (" + expected + ")");

            string exe = Application();
            status(I18n.T("upd_installing"));
            switch (kind)
            {
                case InstallKind.Setup:
                    RunAfterExit("start \"\" /wait \"" + file + "\" /S & start \"\" \"" + exe + "\"");
                    return true;
                case InstallKind.Msi:
                    RunAfterExit("start \"\" /wait msiexec.exe /i \"" + file + "\" /qb /norestart & start \"\" \"" + exe + "\"");
                    return true;
                case InstallKind.Portable:
                    using (var zip = ZipFile.OpenRead(file))
                    {
                        var entry = zip.Entries.FirstOrDefault(e => e.FullName.Count(c => c == '/') == 1 &&
                                         (e.FullName.EndsWith("/stack42-PartitionManager.exe", StringComparison.OrdinalIgnoreCase)
                                       || e.FullName.EndsWith("/JohnnyBravoPartition.exe", StringComparison.OrdinalIgnoreCase)))
                                    ?? throw new InvalidOperationException(I18n.T("upd_noasset"));
                        string fresh = exe + ".new", old = exe + ".old";
                        entry.ExtractToFile(fresh, true);
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(exe, old);          // a running exe may be renamed, not overwritten
                        File.Move(fresh, exe);
                    }
                    Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe) });
                    return true;
            }
            return false;
        }

        /// <summary>Runs a command once this process has exited (so files can be replaced).</summary>
        static void RunAfterExit(string command)
        {
            int pid = Process.GetCurrentProcess().Id;
            string script = Path.Combine(Path.GetTempPath(), "s42pm-update-" + pid + ".cmd");
            File.WriteAllText(script,
                "@echo off\r\n:wait\r\ntasklist /fi \"PID eq " + pid + "\" | find \"" + pid + "\" >nul && (ping -n 2 127.0.0.1 >nul & goto wait)\r\n" +
                command + "\r\ndel \"%~f0\"\r\n", Encoding.ASCII);
            Process.Start(new ProcessStartInfo("cmd.exe", "/c \"" + script + "\"") { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden });
        }

        /// <summary>Removes the previous exe left behind by a portable update.</summary>
        public static void CleanupOld()
        {
            try { var old = Application() + ".old"; if (File.Exists(old)) File.Delete(old); } catch { }
        }
    }

    public sealed class UpdateDialog : DialogBase
    {
        public UpdateDialog(ReleaseInfo r, InstallKind kind) : base(I18n.T("upd_title"), 560)
        {
            AddText(I18n.F("upd_available", r.Version, Updater.Current), null, Theme.Title);
            var notes = new System.Windows.Forms.TextBox
            {
                Multiline = true, ReadOnly = true, ScrollBars = System.Windows.Forms.ScrollBars.Vertical, WordWrap = true,
                Text = (r.Notes ?? "").Replace("\r\n", "\n").Replace("\n", Environment.NewLine).Replace("**", ""),
                BackColor = Theme.P.Chrome, ForeColor = Theme.P.Text, Font = Theme.Ui, BorderStyle = System.Windows.Forms.BorderStyle.FixedSingle,
                Location = new System.Drawing.Point(Pad, Y), Size = new System.Drawing.Size(Inner, Theme.S(200)),
            };
            Controls.Add(notes); Y = notes.Bottom + Theme.S(10);
            AddText(I18n.T("upd_how_" + kind.ToString().ToLowerInvariant()), Theme.P.Muted, Theme.Small);
            OkBtn.Text = I18n.T("upd_install"); OkBtn.Fit();
            CancelBtn.Text = I18n.T("upd_later"); CancelBtn.Fit();
            OkBtn.Enabled = kind != InstallKind.None;
        }
    }
}
