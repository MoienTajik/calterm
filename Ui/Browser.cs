using System.Diagnostics;

namespace Calterm;

static class Browser
{
    public static void Open(string url)
    {
        if (!url.StartsWith("https://") && !url.StartsWith("http://")) return;
        try
        {
            var psi = new ProcessStartInfo(OperatingSystem.IsMacOS() ? "open" : OperatingSystem.IsWindows() ? "explorer" : "xdg-open")
            {
                RedirectStandardError = true, RedirectStandardOutput = true,
            };
            psi.ArgumentList.Add(url);
            Process.Start(psi);
        }
        catch { /* sign-in also shows the URL on screen */ }
    }
}
