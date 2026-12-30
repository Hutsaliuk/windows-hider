using System;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using WindowsHider.Native;

namespace WindowsHider.Services
{
    public static class ThemeService
    {
        public const string ThemeSystem = "system";
        public const string ThemeLight = "light";
        public const string ThemeDark = "dark";

        public static string NormalizeTheme(string theme)
        {
            if (string.IsNullOrEmpty(theme))
            {
                return ThemeSystem;
            }

            string t = theme.Trim().ToLowerInvariant();
            if (t == ThemeLight)
            {
                return ThemeLight;
            }
            if (t == ThemeDark)
            {
                return ThemeDark;
            }
            return ThemeSystem;
        }

        public static bool IsSystemDarkTheme()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false))
                {
                    if (key != null)
                    {
                        object val = key.GetValue("AppsUseLightTheme");
                        if (val is int)
                        {
                            return ((int)val) == 0;
                        }
                    }
                }
            }
            catch
            {
            }

            return false;
        }

        public static bool ResolveIsDark(string themePreference)
        {
            string norm = NormalizeTheme(themePreference);
            if (norm == ThemeDark)
            {
                return true;
            }
            if (norm == ThemeLight)
            {
                return false;
            }
            return IsSystemDarkTheme();
        }

        public static void ApplyWindowTitleBarDarkMode(IntPtr hwnd, bool isDark)
        {
            if (hwnd == IntPtr.Zero)
            {
                return;
            }

            try
            {
                int useDark = isDark ? 1 : 0;
                int hr = NativeMethods.DwmSetWindowAttribute(
                    hwnd,
                    NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE,
                    ref useDark,
                    sizeof(int));

                if (hr != 0)
                {
                    NativeMethods.DwmSetWindowAttribute(
                        hwnd,
                        NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1,
                        ref useDark,
                        sizeof(int));
                }
            }
            catch
            {
            }
        }

        public static void ApplyThemeToWindow(Window window, IntPtr hwnd, bool isDark)
        {
            if (window == null)
            {
                return;
            }

            ResourceDictionary res = window.Resources;

            if (isDark)
            {
                SetBrush(res, "WindowBg", 17, 24, 39);           // #111827
                SetBrush(res, "CardBg", 31, 41, 55);             // #1F2937
                SetBrush(res, "CardBorder", 55, 65, 81);         // #374151
                SetBrush(res, "RowBg", 24, 33, 47);              // #18212F
                SetBrush(res, "RowBorder", 55, 65, 81);          // #374151
                SetBrush(res, "RowMarkedBg", 30, 48, 80);        // #1E3050
                SetBrush(res, "RowMarkedBorder", 59, 130, 246);  // #3B82F6
                SetBrush(res, "IconBoxBg", 39, 50, 66);          // #273242

                SetBrush(res, "TextPrimary", 243, 244, 246);     // #F3F4F6
                SetBrush(res, "TextSecondary", 156, 163, 175);   // #9CA3AF
                SetBrush(res, "TextMuted", 156, 163, 175);       // #9CA3AF
                SetBrush(res, "TextClosed", 107, 114, 128);      // #6B7280
                SetBrush(res, "TextHiddenStatus", 96, 165, 250); // #60A5FA

                SetBrush(res, "AccentBlue", 59, 130, 246);       // #3B82F6
                SetBrush(res, "AccentBlueHover", 37, 99, 235);   // #2563EB

                SetBrush(res, "InputBg", 39, 50, 66);            // #273242
                SetBrush(res, "InputHoverBg", 51, 65, 85);       // #334155
                SetBrush(res, "InputPressedBg", 30, 41, 59);     // #1E293B
                SetBrush(res, "InputBorder", 75, 85, 99);        // #4B5563
                SetBrush(res, "InputBorderHover", 107, 114, 128);// #6B7280
                SetBrush(res, "PopupBg", 31, 41, 55);            // #1F2937
                SetBrush(res, "ComboItemHoverBg", 55, 65, 81);   // #374151
                SetBrush(res, "ComboItemSelectedBg", 30, 58, 138); // #1E3A8A

                SetBrush(res, "KeycapHideBg", 30, 58, 138);      // #1E3A8A
                SetBrush(res, "KeycapHideBorder", 59, 130, 246); // #3B82F6
                SetBrush(res, "KeycapHideFg", 191, 219, 254);    // #BFDBFE
                SetBrush(res, "KeycapShowBg", 39, 50, 66);       // #273242
                SetBrush(res, "KeycapShowBorder", 75, 85, 99);   // #4B5563
                SetBrush(res, "KeycapShowFg", 243, 244, 246);    // #F3F4F6
                SetBrush(res, "KeycapCloseBg", 69, 26, 26);      // #451A1A
                SetBrush(res, "KeycapCloseBorder", 220, 38, 38); // #DC2626
                SetBrush(res, "KeycapCloseFg", 254, 202, 202);   // #FECACA

                SetBrush(res, "ToggleTrackOff", 75, 85, 99);     // #4B5563
                SetBrush(res, "BadgeBg", 30, 58, 138);           // #1E3A8A
                SetBrush(res, "BadgeFg", 191, 219, 254);         // #BFDBFE

                SetBrush(res, "AdminWarnBg", 69, 44, 15);        // #452C0F
                SetBrush(res, "AdminWarnBorder", 146, 64, 14);   // #92400E
                SetBrush(res, "AdminWarnFg", 253, 230, 138);     // #FDE68A
                SetBrush(res, "AdminOkBg", 6, 78, 59);           // #064E3B
                SetBrush(res, "AdminOkBorder", 5, 150, 105);     // #059669
                SetBrush(res, "AdminOkFg", 167, 243, 208);       // #A7F3D0

                SetBrush(res, "ErrorBannerBg", 69, 10, 10);      // #450A0A
                SetBrush(res, "ErrorBannerBorder", 153, 27, 27); // #991B1B
                SetBrush(res, "ErrorBannerFg", 254, 202, 202);   // #FECACA

                SetBrushArgb(res, "ScrollThumbBg", 95, 156, 163, 175);
                SetBrushArgb(res, "ScrollThumbHoverBg", 155, 156, 163, 175);
                SetBrushArgb(res, "ScrollThumbDragBg", 210, 209, 213, 219);

                window.Background = CreateFrozenBrush(17, 24, 39);
            }
            else
            {
                SetBrush(res, "WindowBg", 243, 244, 246);        // #F3F4F6
                SetBrush(res, "CardBg", 255, 255, 255);          // #FFFFFF
                SetBrush(res, "CardBorder", 229, 231, 235);      // #E5E7EB
                SetBrush(res, "RowBg", 250, 250, 250);           // #FAFAFA
                SetBrush(res, "RowBorder", 229, 231, 235);       // #E5E7EB
                SetBrush(res, "RowMarkedBg", 239, 246, 255);     // #EFF6FF
                SetBrush(res, "RowMarkedBorder", 147, 197, 253); // #93C5FD
                SetBrush(res, "IconBoxBg", 255, 255, 255);       // #FFFFFF

                SetBrush(res, "TextPrimary", 17, 24, 39);        // #111827
                SetBrush(res, "TextSecondary", 75, 85, 99);      // #4B5563
                SetBrush(res, "TextMuted", 107, 114, 128);       // #6B7280
                SetBrush(res, "TextClosed", 156, 163, 175);      // #9CA3AF
                SetBrush(res, "TextHiddenStatus", 29, 78, 216);  // #1D4ED8

                SetBrush(res, "AccentBlue", 37, 99, 235);        // #2563EB
                SetBrush(res, "AccentBlueHover", 29, 78, 216);   // #1D4ED8

                SetBrush(res, "InputBg", 255, 255, 255);         // #FFFFFF
                SetBrush(res, "InputHoverBg", 249, 250, 251);    // #F9FAFB
                SetBrush(res, "InputPressedBg", 243, 244, 246);  // #F3F4F6
                SetBrush(res, "InputBorder", 209, 213, 219);     // #D1D5DB
                SetBrush(res, "InputBorderHover", 156, 163, 175);// #9CA3AF
                SetBrush(res, "PopupBg", 255, 255, 255);         // #FFFFFF
                SetBrush(res, "ComboItemHoverBg", 243, 244, 246);// #F3F4F6
                SetBrush(res, "ComboItemSelectedBg", 219, 234, 254); // #DBEAFE

                SetBrush(res, "KeycapHideBg", 239, 246, 255);    // #EFF6FF
                SetBrush(res, "KeycapHideBorder", 191, 219, 254);// #BFDBFE
                SetBrush(res, "KeycapHideFg", 30, 64, 175);      // #1E40AF
                SetBrush(res, "KeycapShowBg", 243, 244, 246);    // #F3F4F6
                SetBrush(res, "KeycapShowBorder", 209, 213, 219);// #D1D5DB
                SetBrush(res, "KeycapShowFg", 17, 24, 39);       // #111827
                SetBrush(res, "KeycapCloseBg", 254, 242, 242);   // #FEF2F2
                SetBrush(res, "KeycapCloseBorder", 254, 202, 202);// #FECACA
                SetBrush(res, "KeycapCloseFg", 153, 27, 27);     // #991B1B

                SetBrush(res, "ToggleTrackOff", 209, 213, 219);  // #D1D5DB
                SetBrush(res, "BadgeBg", 219, 234, 254);         // #DBEAFE
                SetBrush(res, "BadgeFg", 30, 64, 175);           // #1E40AF

                SetBrush(res, "AdminWarnBg", 255, 251, 235);     // #FFFBEB
                SetBrush(res, "AdminWarnBorder", 253, 230, 138); // #FDE68A
                SetBrush(res, "AdminWarnFg", 146, 64, 14);       // #92400E
                SetBrush(res, "AdminOkBg", 236, 253, 245);       // #ECFDF5
                SetBrush(res, "AdminOkBorder", 167, 243, 208);   // #A7F3D0
                SetBrush(res, "AdminOkFg", 6, 95, 70);           // #065F46

                SetBrush(res, "ErrorBannerBg", 254, 242, 242);   // #FEF2F2
                SetBrush(res, "ErrorBannerBorder", 254, 202, 202);// #FECACA
                SetBrush(res, "ErrorBannerFg", 153, 27, 27);     // #991B1B

                SetBrushArgb(res, "ScrollThumbBg", 95, 107, 114, 128);
                SetBrushArgb(res, "ScrollThumbHoverBg", 155, 75, 85, 99);
                SetBrushArgb(res, "ScrollThumbDragBg", 210, 55, 65, 81);

                window.Background = CreateFrozenBrush(243, 244, 246);
            }

            if (hwnd != IntPtr.Zero)
            {
                ApplyWindowTitleBarDarkMode(hwnd, isDark);
            }
        }

        private static void SetBrush(ResourceDictionary res, string key, byte r, byte g, byte b)
        {
            res[key] = CreateFrozenBrush(r, g, b);
        }

        private static void SetBrushArgb(ResourceDictionary res, string key, byte a, byte r, byte g, byte b)
        {
            SolidColorBrush brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            brush.Freeze();
            res[key] = brush;
        }

        private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
        {
            SolidColorBrush brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }
    }
}
