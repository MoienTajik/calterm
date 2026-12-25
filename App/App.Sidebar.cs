using static Calterm.Theme;

namespace Calterm;

/// <summary>The accounts and calendars on the left of the month, week, day and agenda screens.</summary>
sealed partial class App
{
    const int SidebarW = 26;     // columns it takes, with the line on its right
    const int SidebarMin = 100;  // columns a window needs to have room for it
    const int WeekSidebarMin = 104, AgendaSidebarMin = 116; // so that all seven days and the event details stay

    /// <summary>With its keys in use it also shows where it is turned off, or where it takes the place of something else.</summary>
    bool SidebarOn(int width, int min) => sideIdx != null ? width >= SidebarMin : width >= min && cfg.Bool("general.sidebar");

    int ScreenSidebarMin => screen switch { Screen.Week => WeekSidebarMin, Screen.Agenda => AgendaSidebarMin, _ => SidebarMin };

    int? sideIdx; // the selected calendar while the keys go to the sidebar
    List<Cal> SidebarCals => accounts.SelectMany(a => a.Cals).ToList();

    void EnterSidebar()
    {
        if (Console.WindowWidth < SidebarMin) notice = $"The sidebar needs a window of {SidebarMin} columns. Press , and open Accounts instead.";
        else if (SidebarCals.Count == 0) notice = "No accounts yet. Press , and open Accounts to add one.";
        else sideIdx = 0;
    }

    /// <summary>The keys of the sidebar. Any other key leaves it and does what it always does; then this returns false.</summary>
    bool SidebarKey(ConsoleKeyInfo k, int at)
    {
        var cals = SidebarCals;
        at = Math.Min(at, cals.Count - 1); // a sync may have removed some
        sideIdx = null;
        if (at < 0 || Console.WindowWidth < SidebarMin) return false;
        switch (k.Key)
        {
            case ConsoleKey.Escape or ConsoleKey.Tab or ConsoleKey.RightArrow: return true;
            case ConsoleKey.UpArrow: sideIdx = Math.Max(0, at - 1); return true;
            case ConsoleKey.DownArrow: sideIdx = Math.Min(cals.Count - 1, at + 1); return true;
            case ConsoleKey.LeftArrow: sideIdx = at; return true;
            case ConsoleKey.Enter:
                if (screen == Screen.Agenda && Selected is { } ev) focus = (ev.Id, ev.Cal); // stay on it while others come and go
                ToggleCalendar(cals[at]);
                sideIdx = at;
                return true;
            default: return false;
        }
    }

    (string, string)[] SidebarFoot(int at)
        => [("↓↑", "move"), ("enter", SidebarCals.ElementAtOrDefault(at)?.Shown == false ? "show calendar" : "hide calendar"), Sep, ("esc", "back"), ("q", "quit")];

    /// <summary>The accounts with their calendars.</summary>
    void Sidebar(Buf b)
    {
        b.Put(2, 3, "CALENDARS", sideIdx != null ? Acc : Faint, bold: true);
        if (SidebarCals.Count > 0 && sideIdx == null) b.Put(21, 3, "tab", Acc, bold: true);
        // each account after an empty line, then its calendars
        var lines = accounts.SelectMany(a => a.Cals.Select(c => (A: a, C: (Cal?)c)).Prepend((a, null)).Prepend((null!, null))).ToList();
        var on = sideIdx is { } at ? SidebarCals.ElementAtOrDefault(at) : null;
        var room = b.H - 6; // rows 4 to the one above the footer line
        var first = on == null ? 0 : Math.Max(0, lines.FindIndex(l => l.C == on) + 1 - room); // scroll to the selected one
        var y = 3;
        foreach (var (a, c) in lines.Skip(first).Take(room))
        {
            y++;
            if (a == null) continue;
            b.Put(0, y, "▌", a.Provider.Color);
            if (c == null) { b.Put(2, y, Cut(a.Email, 22), a.Error == null ? Dim : Org); continue; }
            if (c == on) b.Fill(1, y, SidebarW - 2, 1, Sel);
            b.Put(2, y, c.Shown ? "●" : "○", c.Shown ? Dot(c.Color) : Faint);
            b.Put(4, y, Cut(c.Name, 20), c.Shown ? Fg : Faint, bold: c == on);
        }
        if (accounts.Count == 0) b.Put(2, 5, "Press , to add one", Dim);
        b.VR(SidebarW - 1, 2, b.H - 4);
    }
}
