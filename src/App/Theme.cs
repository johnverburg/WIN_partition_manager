using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace JBPartition.App
{
    /// <summary>Colours of the Johnny Bravo LAN Scanner: one accent ("de kuif", #ffc629), light and dark.</summary>
    public sealed class Palette
    {
        public Color Bg, Chrome, Field, Line, LineSoft, Text, Muted, Blonde, BlondeInk, BlondeWash, Up, Down, RowHover, Focus, Hatch;
        public bool Dark;

        public static Palette Light() => new Palette
        {
            Bg = Hex("#ffffff"), Chrome = Hex("#f0f0f2"), Field = Hex("#ffffff"), Line = Hex("#d8d8de"), LineSoft = Hex("#ececf0"),
            Text = Hex("#1c1c1e"), Muted = Hex("#696971"), Blonde = Hex("#ffc629"), BlondeInk = Hex("#1c1c1e"),
            BlondeWash = Blend(Hex("#ffc629"), Hex("#ffffff"), 0.20), Up = Hex("#1c9a4a"), Down = Hex("#d63a3a"),
            RowHover = Blend(Color.Black, Hex("#ffffff"), 0.035), Focus = Hex("#b07d00"), Hatch = Hex("#e4e4ea"),
        };

        public static Palette DarkP() => new Palette
        {
            Dark = true,
            Bg = Hex("#1c1c1f"), Chrome = Hex("#27272b"), Field = Hex("#1c1c1f"), Line = Hex("#3b3b42"), LineSoft = Hex("#2c2c31"),
            Text = Hex("#f2f2f4"), Muted = Hex("#a0a0a9"), Blonde = Hex("#ffc629"), BlondeInk = Hex("#1c1c1e"),
            BlondeWash = Blend(Hex("#ffc629"), Hex("#1c1c1f"), 0.16), Up = Hex("#3fd272"), Down = Hex("#ff6161"),
            RowHover = Blend(Color.White, Hex("#1c1c1f"), 0.045), Focus = Hex("#ffc629"), Hatch = Hex("#303036"),
        };

        public static Color Hex(string h) => ColorTranslator.FromHtml(h);
        public static Color Blend(Color a, Color b, double t) =>
            Color.FromArgb((int)(a.R * t + b.R * (1 - t)), (int)(a.G * t + b.G * (1 - t)), (int)(a.B * t + b.B * (1 - t)));
    }

    public static class Theme
    {
        public static Palette P = Palette.Light();
        public static float Scale = 1f;
        public static Font Ui, UiBold, Small, SmallBold, Title, Mono;
        public static event Action Changed;
        public static string Mode = "auto"; // auto | light | dark

        public static int S(int px) => (int)Math.Round(px * Scale);
        public static float Sf(float px) => px * Scale;

        public static void Init()
        {
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) Scale = Math.Max(1f, g.DpiX / 96f);
            string face = FontExists("Segoe UI") ? "Segoe UI" : SystemFonts.MessageBoxFont.FontFamily.Name;
            // sizes in points; 13px ≈ 9.75pt at 96 dpi (GDI scales points with the DPI by itself)
            Ui = new Font(face, 9.25f);
            UiBold = new Font(face, 9.25f, FontStyle.Bold);
            Small = new Font(face, 8.25f);
            SmallBold = new Font(face, 8.25f, FontStyle.Bold);
            Title = new Font(face, 9.75f, FontStyle.Bold);
            Mono = new Font(FontExists("Consolas") ? "Consolas" : FontFamily.GenericMonospace.Name, 8.75f);
        }

        static bool FontExists(string name)
        {
            try { using (var f = new Font(name, 9f)) return f.Name == name; } catch { return false; }
        }

        public static void SetMode(string mode)
        {
            Mode = mode == "light" || mode == "dark" ? mode : "auto";
            bool dark = Mode == "dark" || (Mode == "auto" && SystemPrefersDark());
            P = dark ? Palette.DarkP() : Palette.Light();
            Changed?.Invoke();
        }

        public static bool SystemPrefersDark()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                    return k?.GetValue("AppsUseLightTheme") is int v && v == 0;
            }
            catch { return false; }
        }

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        /// <summary>Dark native title bar on Windows 10 1809+ / 11 (ignored elsewhere).</summary>
        public static void TitleBar(Form f)
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT || Environment.OSVersion.Version.Major < 10) return;
            int v = P.Dark ? 1 : 0;
            try
            {
                if (DwmSetWindowAttribute(f.Handle, 20, ref v, 4) != 0) DwmSetWindowAttribute(f.Handle, 19, ref v, 4);
            }
            catch { }
        }

        public static GraphicsPath Round(RectangleF r, float rad)
        {
            var p = new GraphicsPath();
            float d = Math.Min(rad * 2, Math.Min(r.Width, r.Height));
            if (d <= 0.5f) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void Hq(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        }

        public static void Text(Graphics g, string s, Font f, Color c, Rectangle r, TextFormatFlags flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter)
        {
            TextRenderer.DrawText(g, s ?? "", f, r, c, flags | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        }
    }
}
