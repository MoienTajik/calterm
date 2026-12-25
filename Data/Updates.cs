using System.Diagnostics;

namespace Calterm;

/// <summary>Finds out whether there is a newer calterm, and installs it.</summary>
static class Updates
{
    const string Releases = "https://github.com/MoienTajik/calterm/releases/"; // latest sends the browser on to tag/v1.2.3
    const string Site = "https://moien.dev/calterm/";

    /// <summary>The newest version, or null when this one is as new. Asks GitHub at most once a day, unless asked to look now.</summary>
    public static async Task<string?> Newer(bool now = false)
    {
        var latest = !now && File.GetLastWriteTimeUtc(Paths.Latest) > DateTime.UtcNow.AddDays(-1) ? File.ReadAllText(Paths.Latest) : null;
        if (latest == null)
        {
            latest = (await Rest.LandsOn(Releases + "latest")).Split('/')[^1].TrimStart('v');
            if (!Version.TryParse(latest, out _)) throw new HttpRequestException("GitHub didn't say which version is the newest. Try again later.");
            Directory.CreateDirectory(Paths.Dir);
            File.WriteAllText(Paths.Latest, latest);
        }
        return IsNewer(latest, Build.Version) ? latest : null;
    }

    /// <summary>Of a pre-release, such as 1.2.0-rc.1, only the numbers count.</summary>
    public static bool IsNewer(string latest, string than)
        => Version.TryParse(latest, out var a) && Version.TryParse(than.Split('-')[0], out var b) && a > b;

    /// <summary>Runs the install script for the folder that this calterm is in, and returns its exit code. Without a version it installs what CALTERM_DOWNLOAD has.</summary>
    public static async Task<int> Install(string? version)
    {
        var windows = OperatingSystem.IsWindows();
        var start = windows
            ? new ProcessStartInfo("powershell.exe", ["-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", $"irm {Site}install.ps1 | iex"])
            : new ProcessStartInfo("sh") { RedirectStandardInput = true };
        start.Environment["CALTERM_BIN"] = Path.GetDirectoryName(Environment.ProcessPath);
        // by name, because right after a release GitHub's link to the latest download can still give the one before
        if (version != null) start.Environment["CALTERM_DOWNLOAD"] = $"{Releases}download/v{version}";
        var script = windows ? "" : await Rest.Text(Site + "install.sh"); // before sh starts, so that it never gets half of it
        using var run = Process.Start(start)!;
        if (!windows) { await run.StandardInput.WriteAsync(script); run.StandardInput.Close(); }
        await run.WaitForExitAsync();
        return run.ExitCode;
    }
}
