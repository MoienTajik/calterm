using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace Calterm;

/// <summary>Refresh tokens live in the macOS Keychain; elsewhere in a file: encrypted for this user on Windows, 0600 on Linux.</summary>
static class Secrets
{
    static string FilePath(string key) => Path.Combine(Paths.Dir, "tokens", Convert.ToHexString(Encoding.UTF8.GetBytes(key)));

    // Through the `security` tool on purpose: the Keychain ties an item to the program that saved it, so calling
    // it directly would make macOS ask for permission again after every calterm update.
    static (int Code, string Out) Security(string[] args, string? input = null)
    {
        var psi = new ProcessStartInfo("/usr/bin/security") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.StandardInput.Write(input);
        p.StandardInput.Close();
        var o = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, o.Trim());
    }

    public static void Set(string key, string secret)
    {
        if (OperatingSystem.IsMacOS())
        {
            // Over stdin, because other programs can see arguments. One line is one command of at most 4096 characters.
            // ponytail: a longer token is refused; split it over several items if a provider ever sends one.
            var line = $"add-generic-password -U -s calterm -a \"{key}\" -w \"{secret}\"\n";
            var safe = line.Length < 4000 && !(key + secret).Any(c => c is '"' or '\\' || char.IsControl(c));
            if (!safe || Security(["-i"], line).Code != 0 || Get(key) != secret)
                throw new InvalidOperationException("Could not save the token to the Keychain.");
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath(key))!);
        var bytes = Encoding.UTF8.GetBytes(secret);
        if (OperatingSystem.IsWindows()) { File.WriteAllBytes(FilePath(key), ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser)); return; }
        // a new file each time, so that nobody else can read it at any moment
        File.Delete(FilePath(key));
        using var file = new FileStream(FilePath(key), new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
        });
        file.Write(bytes);
    }

    public static string? Get(string key)
    {
        if (OperatingSystem.IsMacOS())
        {
            var (code, o) = Security(["find-generic-password", "-s", "calterm", "-a", key, "-w"]);
            return code == 0 ? o : null;
        }
        if (!File.Exists(FilePath(key))) return null;
        var bytes = File.ReadAllBytes(FilePath(key));
        try { return Encoding.UTF8.GetString(OperatingSystem.IsWindows() ? ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser) : bytes); }
        catch (CryptographicException) { return null; } // copied from another computer or user: sign in again
    }

    public static void Delete(string key)
    {
        if (OperatingSystem.IsMacOS()) Security(["delete-generic-password", "-s", "calterm", "-a", key]);
        else File.Delete(FilePath(key));
    }
}
