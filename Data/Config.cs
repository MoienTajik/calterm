using System.Text;

namespace Calterm;

/// <summary>Flat TOML subset: [section] headers and key = value lines. Keys are addressed as "section.key".</summary>
class Config
{
    static readonly (string Key, string Def)[] Defaults =
    [
        ("general.default_view", "month"), ("general.theme", "system"), ("general.week_start", "monday"), ("general.month_start_day", "1"),
        ("general.time_format", "24h"), ("general.week_numbers", "false"), ("general.weekends", "true"), ("general.sidebar", "true"),
        ("general.day_start_hour", "7"), ("general.sync_minutes", "5"), ("general.update_check", "true"),
        .. Provider.All.SelectMany(p => p.ConfigKeys).Select(key => (key, "")),
    ];

    readonly Dictionary<string, string> _v = Defaults.ToDictionary(d => d.Key, d => d.Def);

    public string this[string key] => _v.GetValueOrDefault(key, "");
    public int Int(string key, int fallback) => int.TryParse(this[key], out var n) ? n : fallback;
    public bool Bool(string key) => this[key] == "true";

    public void Put(string key, string value) => _v[key] = value; // without saving
    
    /// <summary>Changes one setting in the file and leaves the others as they are there, also if they were edited meanwhile.</summary>
    public void Set(string key, string value)
    {
        _v[key] = value;
        var now = Load();
        now._v[key] = value;
        now.Save();
    }

    public static Config Load(string? path = null)
    {
        var c = new Config();
        path ??= Paths.Config;
        if (!File.Exists(path)) return c;
        var section = "general."; // also for settings above the first [section]
        foreach (var raw in File.ReadAllLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            if (line[0] == '[') { section = line[1..].Split(']')[0].Trim() + "."; continue; }
            var eq = line.IndexOf('=');
            if (eq < 0) continue;
            c._v[section + line[..eq].Trim()] = Value(line[(eq + 1)..].Trim());
        }
        return c;
    }

    /// <summary>What a setting is set to, without its quotes and without a comment after it.</summary>
    static string Value(string s)
        => s.Length > 0 && s[0] is ('"' or '\'') ? s[1..].Split(s[0])[0] : s.Split('#')[0].TrimEnd();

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
