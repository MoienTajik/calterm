using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using Spectre.Console;

namespace Calterm;

/// <summary>End is exclusive: a one-day all-day event ends at midnight of the next day.</summary>
record Ev(string Title, DateTime Start, DateTime End, bool AllDay, Cal Cal, string Where, string Link, string Notes)
{
    public string Id = "", SeriesId = ""; // SeriesId is empty for events that don't repeat
    public string Call = "";              // meeting link; Link is the event's own page
    public bool Mine = true;              // false when someone else is the organizer
    public List<Guest> Guests = new();    // everyone invited except the user
}

record Guest(string Email, string Reply);

/// <summary>What the event form saves. Id is made by calterm, so that a retry can't create the event twice.</summary>
record Draft(string Id, string Title, DateTime Start, DateTime End, bool AllDay, Cal Cal, string Where, string Notes, List<string> Guests, bool Video, string Repeat);

class Cal
{
    public string Id = "", Name = "", Hex = "";
    public bool Shown = true, Writable;
    public Color Color => Theme.Hex(Hex, Theme.Acc);
}

class Account
{
    public string Provider = "", Email = "";
    public List<Cal> Cals = new();
    public string? Error;
    public bool CanEdit => Cals.Any(c => c.Writable);
    public string Key => $"{Provider}:{Email}";
}

static class Paths
{
    public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "calterm");
    public static string Config => Path.Combine(Dir, "config.toml");
    public static string Accounts => Path.Combine(Dir, "accounts.json");
}

/// <summary>Values fixed when the binary was built.</summary>
static class Build
{
    static readonly Assembly Asm = typeof(Build).Assembly;
    public static string Version => Asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];
    public static readonly string GoogleClientId = Meta("GoogleClientId"), GoogleClientSecret = Meta("GoogleClientSecret");
    static string Meta(string key) => Asm.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == key)?.Value ?? "";
}

/// <summary>Flat TOML subset: [section] headers and key = value lines. Keys are addressed as "section.key".</summary>
class Config
{
    public static readonly (string Key, string Def)[] Defaults =
    {
        ("general.default_view", "month"), ("general.theme", "system"), ("general.week_start", "monday"), ("general.month_start_day", "1"),
        ("general.time_format", "24h"), ("general.week_numbers", "false"), ("general.weekends", "true"), ("general.sidebar", "true"),
        ("general.day_start_hour", "7"), ("general.sync_minutes", "5"),
        ("google.client_id", ""), ("google.client_secret", ""), ("outlook.client_id", ""),
    };

    readonly Dictionary<string, string> _v = Defaults.ToDictionary(d => d.Key, d => d.Def);

    public string this[string key] => _v.GetValueOrDefault(key, "");
    public int Int(string key, int fallback) => int.TryParse(this[key], out var n) ? n : fallback;
    public bool Bool(string key) => this[key] == "true";

    public void Put(string key, string value) => _v[key] = value; // without saving
    public void Set(string key, string value) { _v[key] = value; Save(); }

    public static Config Load(string? path = null)
    {
        var c = new Config();
        path ??= Paths.Config;
        if (!File.Exists(path)) return c;
        var section = "";
        foreach (var raw in File.ReadAllLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            if (line[0] == '[') { section = line.Trim('[', ']').Trim() + "."; continue; }
            var eq = line.IndexOf('=');
            if (eq < 0) continue;
            c._v[section + line[..eq].Trim()] = line[(eq + 1)..].Trim().Trim('"');
        }
        return c;
    }

    public void Save(string? path = null)
    {
        path ??= Paths.Config;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var sb = new StringBuilder();
        foreach (var g in _v.GroupBy(kv => kv.Key[..kv.Key.IndexOf('.')]))
        {
            sb.AppendLine($"[{g.Key}]");
            foreach (var (k, v) in g)
            {
                var bare = v is "true" or "false" || int.TryParse(v, out _);
                sb.AppendLine($"{k[(g.Key.Length + 1)..]} = {(bare ? v : $"\"{v}\"")}");
            }
            sb.AppendLine();
        }
        File.WriteAllText(path, sb.ToString());
    }
}

static class Store
{
    public static List<Account> Load()
    {
        var list = new List<Account>();
        if (!File.Exists(Paths.Accounts)) return list;
        foreach (var a in JsonNode.Parse(File.ReadAllText(Paths.Accounts))!.AsArray())
        {
            var acc = new Account { Provider = (string)a!["provider"]!, Email = (string)a["email"]! };
            foreach (var c in a["calendars"]!.AsArray())
                acc.Cals.Add(new Cal { Id = (string)c!["id"]!, Name = (string)c["name"]!, Hex = (string)c["color"]!, Shown = (bool)c["shown"]!, Writable = (bool?)c["writable"] ?? false });
            list.Add(acc);
        }
        return list;
    }

    public static void Save(List<Account> accounts)
    {
        var arr = new JsonArray();
        foreach (var a in accounts)
        {
            var cals = new JsonArray();
            foreach (var c in a.Cals)
                cals.Add((JsonNode)new JsonObject { ["id"] = c.Id, ["name"] = c.Name, ["color"] = c.Hex, ["shown"] = c.Shown, ["writable"] = c.Writable });
            arr.Add((JsonNode)new JsonObject { ["provider"] = a.Provider, ["email"] = a.Email, ["calendars"] = cals });
        }
        Directory.CreateDirectory(Paths.Dir);
        using var file = File.Create(Paths.Accounts);
        using var writer = new System.Text.Json.Utf8JsonWriter(file, new() { Indented = true });
        arr.WriteTo(writer);
    }
}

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
