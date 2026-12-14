using System;
using System.Drawing;
using System.IO;
using Microsoft.Win32;

namespace SystemMarket
{
    internal enum ThemeMode { System, Dark, Light }
    internal enum WallPlot { CpuK, MemoryK, MemoryTrend }

    internal sealed class Palette
    {
        public readonly Color Background, CanvasEnd, Panel, PanelAlt, Stroke, Text, Muted, Accent, Focus, Active, Hover, Up, Down;
        public readonly bool IsDark;

        private Palette(bool dark, string bg, string end, string surface, string alt, string border, string ink, string secondary,
            string accent, string focus, string active, string hover, string up, string down)
        {
            IsDark = dark; Background = Hex(bg); CanvasEnd = Hex(end); Panel = Hex(surface); PanelAlt = Hex(alt);
            Stroke = Hex(border); Text = Hex(ink); Muted = Hex(secondary); Accent = Hex(accent); Focus = Hex(focus);
            Active = Hex(active); Hover = Hex(hover); Up = Hex(up); Down = Hex(down);
        }

        private static Color Hex(string s) { return ColorTranslator.FromHtml("#" + s); }

        public static readonly Palette Dark = new Palette(true, "09111D", "112236", "101E2D", "132435", "263D50",
            "EDF6FA", "A8BFD2", "68D6EF", "FFCC82", "19384D", "22425A", "56D7A6", "FA8C86");
        public static readonly Palette Light = new Palette(false, "E8EFF4", "DCE9F0", "F7FAFC", "EDF4F8", "C3D3DD",
            "172D3E", "446476", "06657D", "854700", "D1E8F0", "DBEBF1", "167756", "AE3843");
    }

    // Only the UI thread paints or changes appearance. Data sampling never depends on the palette.
    internal static class Appearance
    {
        public static ThemeMode Mode { get; private set; }
        public static KPeriod Period { get; private set; }
        public static WallPlot Plot { get; private set; }
        public static bool HideProcessNames { get; private set; }
        public static bool Compact { get; private set; }
        public static bool KeepIncident { get; private set; }
        public static bool TemperatureEnabled { get; private set; }
        public static bool TemperatureOnDesktop { get; private set; }
        public static bool NativeTemperatureLive { get; private set; }
        public static bool TemperatureContinuous { get; private set; }
        public static bool DesktopWallpaperRequested { get; private set; }
        public static string TemperatureFolder { get; private set; }
        public static Palette Colors { get; private set; }
        private static string SettingsPath { get { return Path.Combine(DiagnosticsLog.Folder, "appearance.ini"); } }

        static Appearance() { Mode = ThemeMode.System; Period = KPeriod.Minute; Colors = Palette.Dark; TemperatureFolder = ""; }

        public static void Load()
        {
            try
            {
                if (File.Exists(SettingsPath) && new FileInfo(SettingsPath).Length < 2048)
                {
                    foreach (string line in File.ReadAllLines(SettingsPath))
                    {
                        if (line == "theme=Dark") Mode = ThemeMode.Dark;
                        else if (line == "theme=Light") Mode = ThemeMode.Light;
                        else if (line == "theme=System") Mode = ThemeMode.System;
                        else if (line == "compact=1") Compact = true;
                        else if (line == "keepIncident=1") KeepIncident = true;
                        else if (line == "hideRankNames=1") HideProcessNames = true;
                        else if (line == "temperature=1") TemperatureEnabled = true;
                        else if (line == "temperatureDesktop=1") TemperatureOnDesktop = true;
                        else if (line == "nativeTemperatureLive=1") NativeTemperatureLive = true;
                        else if (line == "temperatureContinuous=1") TemperatureContinuous = true;
                        else if (line == "wallpaperRequested=1") DesktopWallpaperRequested = true;
                        else if (line.StartsWith("temperatureFolder=", StringComparison.Ordinal))
                        {
                            try { TemperatureFolder = ThermalCsv.LocalFolder(System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(line.Substring(18)))); }
                            catch (FormatException) { }
                        }
                        else if (line.StartsWith("plot=", StringComparison.Ordinal))
                        {
                            WallPlot p;
                            if (Enum.TryParse(line.Substring(5), out p) && Enum.IsDefined(typeof(WallPlot), p)) Plot = p;
                        }
                        else if (line.StartsWith("period=", StringComparison.Ordinal))
                        {
                            KPeriod stored;
                            if (Enum.TryParse(line.Substring(7), out stored) && Enum.IsDefined(typeof(KPeriod), stored)) Period = stored;
                        }
                    }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            Refresh();
        }

        public static Palette Resolve(ThemeMode mode, bool systemLight)
        { return mode == ThemeMode.Light || (mode == ThemeMode.System && systemLight) ? Palette.Light : Palette.Dark; }

        public static bool Refresh()
        {
            bool systemLight = true;
            if (Mode == ThemeMode.System)
            {
                try
                {
                    // Read the user's Windows app color mode. Do not write this registry value.
                    using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                    {
                        var value = key == null ? null : key.GetValue("AppsUseLightTheme", null);
                        systemLight = !(value is int) || (int)value != 0;
                    }
                }
                catch (System.Security.SecurityException) { }
                catch (UnauthorizedAccessException) { }
                catch (IOException) { }
            }
            var next = Resolve(Mode, systemLight);
            bool changed = next != Colors;
            Colors = next;
            return changed;
        }

        public static string ModeText
        {
            get { return Mode == ThemeMode.Dark ? "黑夜" : Mode == ThemeMode.Light ? "白天" : "跟随系统"; }
        }

        public static void SetMode(ThemeMode mode) { Mode = mode; Refresh(); Save(); }
        public static void ToggleCompact() { Compact = !Compact; Save(); }
        public static void SetPeriod(KPeriod period) { Period = period; Save(); }
        public static void SetPlot(WallPlot plot) { Plot = plot; Save(); }
        public static void ToggleRankNames() { HideProcessNames = !HideProcessNames; Save(); }
        public static string PlotName
        { get { return Plot == WallPlot.CpuK ? "CPU K线" : Plot == WallPlot.MemoryK ? "内存 K线" : "内存趋势"; } }
        public static void SetKeepIncident(bool keep) { KeepIncident = keep; Save(); }
        public static void SetTemperatureEnabled(bool enabled) { TemperatureEnabled = enabled; Save(); }
        public static void SetTemperatureDesktop(bool show) { TemperatureOnDesktop = show; Save(); }
        public static void SetNativeTemperatureLive(bool on) { NativeTemperatureLive = on; Save(); }
        public static void SetTemperatureContinuous(bool on)
        {
            TemperatureContinuous = on;
            if (!on) NativeTemperatureLive = false;
            if (TemperatureFolder.Length != 0) TemperatureEnabled = on;
            Save();
        }
        public static void SetWallpaperRequested(bool on) { DesktopWallpaperRequested = on; Save(); }
        public static void SetTemperatureFolder(string folder)
        { TemperatureFolder = folder; TemperatureEnabled = folder.Length > 0; Save(); }

        private static void Save()
        {
            try
            {
                Directory.CreateDirectory(DiagnosticsLog.Folder);
                // 只保存用户选定的温度目录，不落盘温度、关注应用或进程信息。
                File.WriteAllLines(SettingsPath, new[] { "theme=" + Mode, "compact=" + (Compact ? 1 : 0), "keepIncident=" + (KeepIncident ? 1 : 0),
                    "period=" + Period, "plot=" + Plot, "hideRankNames=" + (HideProcessNames ? 1 : 0), "temperature=" + (TemperatureEnabled ? 1 : 0),
                    "temperatureDesktop=" + (TemperatureOnDesktop ? 1 : 0), "nativeTemperatureLive=" + (NativeTemperatureLive ? 1 : 0),
                    "temperatureContinuous=" + (TemperatureContinuous ? 1 : 0), "wallpaperRequested=" + (DesktopWallpaperRequested ? 1 : 0),
                    "temperatureFolder=" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(TemperatureFolder)) });
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
