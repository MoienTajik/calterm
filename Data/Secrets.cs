using System.Diagnostics;
using System.Text;

namespace Calterm;

/// <summary>Refresh tokens live in the macOS Keychain; on other systems in a 0600 file.</summary>
static class Secrets
{
    static string FilePath(string key) => Path.Combine(Paths.Dir, "tokens", Convert.ToHexString(Encoding.UTF8.GetBytes(key)));

    // ponytail: uses the `security` CLI, so the token is briefly visible in the process list
    // of this user. Switch to SecItemAdd via P/Invoke before a public release.
    static (int Code, string Out) Security(params string[] args)
    {
        var psi = new ProcessStartInfo("/usr/bin/security") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, o.Trim());
    }

    public static void Set(string key, string secret)
    {
        if (OperatingSystem.IsMacOS())
        {
            if (Security("add-generic-password", "-U", "-s", "calterm", "-a", key, "-w", secret).Code != 0)
                throw new InvalidOperationException("Could not save the token to the Keychain.");
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath(key))!);
        File.WriteAllText(FilePath(key), secret);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(FilePath(key), UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    public static string? Get(string key)
    {
        if (OperatingSystem.IsMacOS())
        {
            var (code, o) = Security("find-generic-password", "-s", "calterm", "-a", key, "-w");
            return code == 0 ? o : null;
        }
        return File.Exists(FilePath(key)) ? File.ReadAllText(FilePath(key)) : null;
    }

    public static void Delete(string key)
    {
        if (OperatingSystem.IsMacOS()) Security("delete-generic-password", "-s", "calterm", "-a", key);
        else File.Delete(FilePath(key));
    }
}
