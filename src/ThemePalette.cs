using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace CodexUsage
{
    public sealed class ThemePalette
    {
        public bool IsDark { get; private set; }

        public SolidColorBrush BgApp { get; private set; }
        public SolidColorBrush BgHeader { get; private set; }
        public SolidColorBrush BgSurface { get; private set; }
        public SolidColorBrush BgSurfaceHover { get; private set; }
        public SolidColorBrush BgSubtle { get; private set; }
        public SolidColorBrush BgSubtleHover { get; private set; }
        public SolidColorBrush BgInput { get; private set; }
        public SolidColorBrush BgTrack { get; private set; }
        public SolidColorBrush BgActiveRow { get; private set; }
        public SolidColorBrush BgActiveRowHover { get; private set; }

        public SolidColorBrush BorderSubtle { get; private set; }
        public SolidColorBrush BorderStrong { get; private set; }

        public SolidColorBrush TextPrimary { get; private set; }
        public SolidColorBrush TextSecondary { get; private set; }
        public SolidColorBrush TextMuted { get; private set; }

        public SolidColorBrush PrimaryBtnBg { get; private set; }
        public SolidColorBrush PrimaryBtnHover { get; private set; }
        public SolidColorBrush PrimaryBtnFg { get; private set; }

        public SolidColorBrush Accent { get; private set; }
        public SolidColorBrush AccentBg { get; private set; }
        public SolidColorBrush AccentBorder { get; private set; }

        public SolidColorBrush Info { get; private set; }
        public SolidColorBrush InfoSoft { get; private set; }

        public SolidColorBrush Warn { get; private set; }
        public SolidColorBrush WarnSoft { get; private set; }

        public SolidColorBrush Danger { get; private set; }
        public SolidColorBrush DangerSoft { get; private set; }

        public SolidColorBrush Banked { get; private set; }
        public SolidColorBrush BankedBg { get; private set; }
        public SolidColorBrush BankedBorder { get; private set; }

        public static SolidColorBrush Brush(string hex)
        {
            var color = (Color)ColorConverter.ConvertFromString(hex);
            var b = new SolidColorBrush(color);
            b.Freeze();
            return b;
        }

        public static SolidColorBrush Rgba(byte r, byte g, byte b, byte a)
        {
            var br = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            br.Freeze();
            return br;
        }

        public static bool SystemPrefersDark()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (key != null)
                    {
                        object val = key.GetValue("AppsUseLightTheme");
                        if (val != null)
                            return Convert.ToInt32(val) == 0;
                    }
                }
            }
            catch { }
            return true;
        }

        public static ThemePalette ForPreference(string preference)
        {
            bool dark;
            if (string.Equals(preference, "light", StringComparison.OrdinalIgnoreCase))
                dark = false;
            else if (string.Equals(preference, "dark", StringComparison.OrdinalIgnoreCase))
                dark = true;
            else
                dark = SystemPrefersDark();

            return dark ? CreateDark() : CreateLight();
        }

        private static ThemePalette CreateDark()
        {
            return new ThemePalette
            {
                IsDark = true,
                BgApp = Brush("#111214"),
                BgHeader = Brush("#141518"),
                BgSurface = Brush("#181A1F"),
                BgSurfaceHover = Brush("#1F2229"),
                BgSubtle = Brush("#21242B"),
                BgSubtleHover = Brush("#2A2E37"),
                BgInput = Brush("#131519"),
                BgTrack = Rgba(255, 255, 255, 22),
                BgActiveRow = Brush("#192622"),
                BgActiveRowHover = Brush("#1E2E29"),

                BorderSubtle = Rgba(255, 255, 255, 19),
                BorderStrong = Rgba(255, 255, 255, 36),

                TextPrimary = Brush("#F2F3F5"),
                TextSecondary = Brush("#9499A6"),
                TextMuted = Brush("#6E7482"),

                PrimaryBtnBg = Brush("#F2F3F5"),
                PrimaryBtnHover = Brush("#DFE2E7"),
                PrimaryBtnFg = Brush("#111214"),

                Accent = Brush("#34C77B"),
                AccentBg = Rgba(52, 199, 123, 33),
                AccentBorder = Rgba(52, 199, 123, 66),

                Info = Brush("#60A5FA"),
                InfoSoft = Rgba(96, 165, 250, 34),

                Warn = Brush("#E5A93B"),
                WarnSoft = Rgba(229, 169, 59, 36),

                Danger = Brush("#E85D70"),
                DangerSoft = Rgba(232, 93, 112, 36),

                Banked = Brush("#A78BFA"),
                BankedBg = Rgba(167, 139, 250, 34),
                BankedBorder = Rgba(167, 139, 250, 72)
            };
        }

        private static ThemePalette CreateLight()
        {
            return new ThemePalette
            {
                IsDark = false,
                BgApp = Brush("#F5F5F7"),
                BgHeader = Brush("#F9F9FB"),
                BgSurface = Brush("#FFFFFF"),
                BgSurfaceHover = Brush("#F9FAFB"),
                BgSubtle = Brush("#EDEDF0"),
                BgSubtleHover = Brush("#E3E4E9"),
                BgInput = Brush("#F5F5F7"),
                BgTrack = Rgba(15, 23, 42, 22),
                BgActiveRow = Brush("#F1FAF4"),
                BgActiveRowHover = Brush("#E7F6EC"),

                BorderSubtle = Rgba(15, 23, 42, 22),
                BorderStrong = Rgba(15, 23, 42, 38),

                TextPrimary = Brush("#141518"),
                TextSecondary = Brush("#5C606A"),
                TextMuted = Brush("#868B96"),

                PrimaryBtnBg = Brush("#18191C"),
                PrimaryBtnHover = Brush("#2E3036"),
                PrimaryBtnFg = Brush("#FFFFFF"),

                Accent = Brush("#15803D"),
                AccentBg = Rgba(21, 128, 61, 26),
                AccentBorder = Rgba(21, 128, 61, 58),

                Info = Brush("#2563EB"),
                InfoSoft = Rgba(37, 99, 235, 24),

                Warn = Brush("#B45309"),
                WarnSoft = Rgba(180, 83, 9, 26),

                Danger = Brush("#BE123C"),
                DangerSoft = Rgba(190, 18, 60, 24),

                Banked = Brush("#6D28D9"),
                BankedBg = Rgba(109, 40, 217, 22),
                BankedBorder = Rgba(109, 40, 217, 56)
            };
        }

        public SolidColorBrush SwatchBrush(string colorName)
        {
            switch ((colorName ?? "").ToLowerInvariant())
            {
                case "cyan": return Brush("#38BDF8");
                case "blue": return Brush("#5B8DEF");
                case "violet": return Brush("#9B7BF7");
                case "amber": return Brush("#E5A93B");
                case "rose": return Brush("#E85D70");
                case "slate": return Brush("#8B93A5");
                case "emerald":
                default: return Brush("#34C77B");
            }
        }

        public SolidColorBrush HealthBarBrush(HealthTier tier)
        {
            switch (tier)
            {
                case HealthTier.Healthy: return Accent;
                case HealthTier.Warning: return Warn;
                case HealthTier.Critical:
                case HealthTier.Exhausted: return Danger;
                default: return TextMuted;
            }
        }

        public SolidColorBrush HealthTextBrush(HealthTier tier)
        {
            switch (tier)
            {
                case HealthTier.Healthy: return TextPrimary;
                case HealthTier.Warning: return Warn;
                case HealthTier.Critical:
                case HealthTier.Exhausted: return Danger;
                default: return TextMuted;
            }
        }

        [DllImport("dwmapi.dll", PreserveSig = true)]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        public static void ApplyWindowTitleBarTheme(Window window, bool dark)
        {
            if (window == null) return;
            try
            {
                var helper = new WindowInteropHelper(window);
                if (helper.Handle == IntPtr.Zero) return;
                int useDark = dark ? 1 : 0;
                if (DwmSetWindowAttribute(helper.Handle, 20, ref useDark, sizeof(int)) != 0)
                    DwmSetWindowAttribute(helper.Handle, 19, ref useDark, sizeof(int));

                int caption = dark ? ColorRef(0x14, 0x15, 0x18) : ColorRef(0xF9, 0xF9, 0xFB);
                int text = dark ? ColorRef(0xF2, 0xF3, 0xF5) : ColorRef(0x14, 0x15, 0x18);
                int border = dark ? ColorRef(0x14, 0x15, 0x18) : ColorRef(0xE3, 0xE4, 0xE9);
                DwmSetWindowAttribute(helper.Handle, 35, ref caption, sizeof(int));
                DwmSetWindowAttribute(helper.Handle, 36, ref text, sizeof(int));
                DwmSetWindowAttribute(helper.Handle, 34, ref border, sizeof(int));
            }
            catch { }
        }

        private static int ColorRef(byte r, byte g, byte b)
        {
            return r | (g << 8) | (b << 16);
        }
    }
}
