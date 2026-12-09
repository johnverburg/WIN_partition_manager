using System;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using JBPartition.Core;

[assembly: AssemblyTitle("Johnny Bravo Partition Manager")]
[assembly: AssemblyProduct("Johnny Bravo Partition Manager")]
[assembly: AssemblyDescription("Partitions verplaatsen, vergroten en verkleinen")]
[assembly: AssemblyCompany("John Verburg")]
[assembly: AssemblyCopyright("© 2026 John Verburg")]
[assembly: AssemblyVersion("1.0.4.0")]
[assembly: AssemblyFileVersion("1.0.4.0")]
[assembly: AssemblyInformationalVersion("1.0.4")]

namespace JBPartition.App
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            bool windows = Environment.OSVersion.Platform == PlatformID.Win32NT;
            bool demo = args.Contains("--demo") || !windows;
            string shot = Arg(args, "--shot");

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            AppLog.Init();
            Updater.CleanupOld();
            var settings = Settings.Load();
            I18n.Set(Arg(args, "--lang") ?? settings.Lang ?? I18n.DefaultLang());
            Theme.Init();
            Theme.SetMode(Arg(args, "--theme") ?? settings.Theme);
            AppLog.Write("Start " + Application.ProductVersion + (demo ? " (demo)" : "") + (WinPe.IsWinPe ? " (WinPE)" : "") +
                         " on " + Environment.OSVersion.VersionString + ", " + (Environment.Is64BitProcess ? "64" : "32") + "-bit CLR " + Environment.Version);

            Application.ThreadException += (s, e) => Crash(e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Crash(e.ExceptionObject as Exception);

            var form = new MainForm(demo, settings);
            if (shot != null) return Screenshot(form, shot, Arg(args, "--dialog"));
            Application.Run(form);
            return 0;
        }

        static string Arg(string[] a, string name)
        {
            int i = Array.IndexOf(a, name);
            return i >= 0 && i + 1 < a.Length ? a[i + 1] : null;
        }

        static void Crash(Exception ex)
        {
            AppLog.Write("CRASH: " + ex);
            try { MessageDialog.Info(null, I18n.T("err"), ex?.Message ?? "?"); } catch { }
        }

        /// <summary>Test hook: show the window with a sample queue (and optionally a dialog) for screenshots.</summary>
        static int Screenshot(MainForm form, string file, string dialog)
        {
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(0, 0);
            form.Shown += (s, e) =>
            {
                form.Shown2();
                if (dialog != null)
                {
                    var dlg = form.MakeDialog(dialog);
                    if (dlg != null) { dlg.StartPosition = FormStartPosition.Manual; dlg.Location = new Point(60, 60); dlg.Show(form); }
                }
            };
            Application.Run(form);
            return 0;
        }
    }
}
