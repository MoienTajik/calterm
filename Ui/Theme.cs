using System.Diagnostics;
using System.Globalization;
using Spectre.Console;

namespace Calterm;

static class Theme
{
    public static Color Ink, Fg, Dim, Faint, Line, Sel, Acc, Org, Grn, Red;
    public static Color? Paper;                                        // null = keep the terminal's own background
    public static readonly Color OnCal = Hex("#0f1117", Color.Black);  // text on calendar-coloured blocks, both themes
    static bool _light;

    static Theme() => Apply("dark", osLight: false);

    /// <summary>mode is "system", "light" or "dark".</summary>
    public static void Apply(string mode, bool osLight)
    {
        _light = mode == "light" || mode != "dark" && osLight;
        string[] c = _light
            ? ["#ffffff", "#1f2328", "#59636e", "#768089", "#d1d9e0", "#e3edf9", "#0969da", "#9a5b00", "#1a7f37", "#cf222e"]
            : ["#0f1117", "#d5dbe3", "#8b95a3", "#5b6472", "#2b3240", "#1a2130", "#6cb6ff", "#f2a65a", "#7fd99a", "#ff7b84"];
        Color At(int i) => Hex(c[i], Color.Grey);
        (Ink, Fg, Dim, Faint, Line, Sel, Acc, Org, Grn, Red) = (At(0), At(1), At(2), At(3), At(4), At(5), At(6), At(7), At(8), At(9));
        // Dark on a dark OS keeps the terminal's background; any other mix paints its own to stay readable.
        Paper = _light || osLight ? Ink : null;
    }

    /// <summary>Calendar colours are made for blocks; as a small dot on white they need to be darker.</summary>
    public static Color Dot(Color c) => _light ? Darker(c) : c;

    public static bool OsIsLight()
    {
        try
        {
            var psi = OperatingSystem.IsMacOS() ? new ProcessStartInfo("/usr/bin/defaults", ["read", "-g", "AppleInterfaceStyle"])
                : OperatingSystem.IsWindows() ? new ProcessStartInfo("reg", ["query", @"HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "/v", "AppsUseLightTheme"])
                : new ProcessStartInfo("gsettings", ["get", "org.gnome.desktop.interface", "color-scheme"]);
            psi.RedirectStandardOutput = psi.RedirectStandardError = true;
            using var p = Process.Start(psi)!;
            var o = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            return OperatingSystem.IsMacOS() ? !o.Contains("Dark") // the key only exists while dark mode is on
                : OperatingSystem.IsWindows() ? o.Contains("0x1")
                : o.Contains("light");
        }
        catch { return false; } // can't tell: dark
    }

    public static Color Hex(string hex, Color fallback)
    {
        hex = hex.TrimStart('#');
        return hex.Length == 6 && int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var n)
            ? new Color((byte)(n >> 16), (byte)(n >> 8), (byte)n) : fallback;
    }

    public static Color Darker(Color c) => new((byte)(c.R * 3 / 4), (byte)(c.G * 3 / 4), (byte)(c.B * 3 / 4));
}
