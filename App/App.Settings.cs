using static Calterm.Theme;

namespace Calterm;

/// <summary>The settings screen.</summary>
sealed partial class App
{
    int setIdx;

    static readonly (string Key, string Label, string[] Options, string Hint)[] Settings =
    {
        ("accounts", "Accounts", Array.Empty<string>(), "Add or remove accounts, and choose which calendars to show."),
        ("general.default_view", "Default view", new[] { "month", "week", "day", "agenda" }, "View shown when calterm starts."),
        ("general.theme", "Theme", new[] { "system", "light", "dark" }, "System follows your OS light or dark mode."),
        ("general.week_start", "Week starts on", new[] { "monday", "sunday", "saturday" }, "First column in the month and week views."),
        ("general.month_start_day", "Month starts on day", Enumerable.Range(1, 28).Select(i => i.ToString()).ToArray(), "Use another day for pay or sprint cycles."),
        ("general.time_format", "Time format", new[] { "24h", "12h" }, ""),
        ("general.week_numbers", "Week numbers", new[] { "false", "true" }, "Shown next to each week in the month view."),
        ("general.weekends", "Weekends", new[] { "true", "false" }, "Hide Saturday and Sunday columns."),
        ("general.sidebar", "Sidebar", new[] { "true", "false" }, "Your calendars on the left. Press b in a calendar view to toggle it."),
        ("general.day_start_hour", "Week/day view opens at", Enumerable.Range(0, 13).Select(i => i.ToString()).ToArray(), "Hour at the top of the week and day views. Scroll up for earlier."),
        ("general.sync_minutes", "Sync every (minutes)", new[] { "1", "5", "15", "30" }, ""),
        ("general.update_check", "Check for updates", new[] { "true", "false" }, "Asks GitHub once a day for the newest version. Nothing is installed by itself."),
    };

    void SettingsKey(ConsoleKeyInfo k)
    {
        var (key, _, options, _) = Settings[setIdx];
        var step = k.Key switch { ConsoleKey.LeftArrow => -1, ConsoleKey.RightArrow => 1, _ => 0 };
        if (k.Key == ConsoleKey.Escape) screen = calScreen;
        else if (k.Key == ConsoleKey.UpArrow) setIdx = Math.Max(0, setIdx - 1);
        else if (k.Key == ConsoleKey.DownArrow) setIdx = Math.Min(Settings.Length - 1, setIdx + 1);
        else if (key == "accounts") { if (k.Key == ConsoleKey.Enter) { screen = Screen.Accounts; rowIdx = 0; } }
        else if (step != 0)
        {
            var i = Math.Max(0, Array.IndexOf(options, cfg[key]));
            cfg.Set(key, options[(i + step + options.Length) % options.Length]);
            if (key == "general.day_start_hour") hourTop = cfg.Int(key, 7);
        }
    }

    void SettingsView(Buf b)
    {
        Chrome(b, "Settings", ("↓↑", "move"), setIdx == 0 ? ("enter", "open") : ("←→", "change"), Sep, ("esc", "back"), ("q", "quit"));
        b.Put(2, 3, "GENERAL", Faint, bold: true);
        var visible = Math.Max(1, (b.H - 11) / 2);
        var first = Math.Clamp(setIdx - visible + 1, 0, Math.Max(0, Settings.Length - visible));
        for (var i = first; i < Settings.Length && i < first + visible; i++)
        {
            var y = 5 + (i - first) * 2;
            var (key, label, _, _) = Settings[i];
            var v = cfg[key];
            var broken = accounts.Any(a => a.Error != null);
            if (key == "accounts") v = accounts.Count == 0 ? "none yet" : $"{accounts.Count} connected" + (broken ? ", sync problem" : "");
            var text = v switch { "true" => "on", "false" => "off", _ => v };
            if (i == setIdx)
            {
                b.Fill(1, y, 56, 1, Sel);
                if (key != "accounts") b.Put(31, y, "‹", Dim);
                b.Put(34 + text.Length, y, "›", Dim);
            }
            b.Put(3, y, label, Fg, bold: i == setIdx);
            b.Put(33, y, text, v == "true" ? Grn : v == "false" ? Faint : key == "accounts" && broken ? Org : Acc, bold: i == setIdx);
        }
        b.Put(2, b.H - 5, Settings[setIdx].Hint, Dim);
        b.Put(2, b.H - 4, "Saved to " + Paths.Config.Replace(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "~"), Faint);
    }
}
