using Spectre.Console;
using static Calterm.Theme;

namespace Calterm;

/// <summary>What every screen has: the header with the tabs and sync status, and the footer with keys and questions.</summary>
sealed partial class App
{
    /// <summary>A question in the footer: ← → picks an option if there are several, enter confirms, esc drops it.</summary>
    record Ask(string Text, string Verb, params (string Label, Action Do)[] Options)
    {
        public int Pick;
        public readonly long Opened = Environment.TickCount64;
    }

    Ask? ask;

    // Footer order, the same on every screen: move around | act and switch view | app, back, quit
    static readonly (string Key, string Label) Sep = ("", "");
    static readonly string[] FootDrop = ["b", "r", "t", "n p", "o", "/", "g", "↓↑", "←→", "enter", "j", "y", "x", "c"]; // hidden first when the window is narrow

    void AskKey(ConsoleKeyInfo k, Ask a)
    {
        a.Pick = (a.Pick + Arrow(k) + a.Options.Length) % a.Options.Length;
        if (k.Key == ConsoleKey.Escape) ask = null;
        // a double press or a pasted line break must not confirm a question nobody has seen yet
        else if (k.Key == ConsoleKey.Enter && Environment.TickCount64 - a.Opened > 250) { ask = null; a.Options[a.Pick].Do(); } // Do may ask the next question
    }

    /// <summary>-1 for ←, 1 for →, 0 for any other key.</summary>
    static int Arrow(ConsoleKeyInfo k) => k.Key switch { ConsoleKey.LeftArrow => -1, ConsoleKey.RightArrow => 1, _ => 0 };

    void Draw()
    {
        int w = Console.WindowWidth, h = Console.WindowHeight;
        var b = new Buf(Math.Max(w, 1), Math.Max(h, 1));
        if (w < 60 || h < 16) b.Put(0, 0, "Make the window larger (60×16 or more).", Dim);
        else
            switch (screen)
            {
                case Screen.Month: Month(b); break;
                case Screen.Week: Week(b, WeekDays(sel).Contains(sel) ? WeekDays(sel) : new() { sel }); break;
                case Screen.Day: Week(b, new() { sel }); break;
                case Screen.Agenda: Agenda(b); break;
                case Screen.Accounts: Accounts(b); break;
                case Screen.Settings: SettingsView(b); break;
                case Screen.Form: FormView(b); break;
            }
        Console.Out.Write("\x1b[H");
        AnsiConsole.Write(b);
    }

    void Chrome(Buf b, string title, params (string Key, string Label)[] foot)
    {
        Header(b, title);
        b.HR(0, 1, b.W);
        b.HR(0, b.H - 2, b.W);
        if (gotoText != null) GotoPrompt(b, gotoText);
        else if (searchText != null) SearchPrompt(b, searchText);
        else if (ask is { } a) AskPrompt(b, a);
        else if (notice != "") b.Put(2, b.H - 1, Cut(notice, b.W - 4), Org);
        else Keys(b, 2, FitFoot(sideIdx is { } at ? SidebarFoot(at) : foot, b.W));
    }

    void Header(Buf b, string title)
    {
        b.Put(2, 0, "📅 calterm", Acc, bold: true);
        b.Put(15, 0, title, Fg, bold: true);
        var titleEnd = 15 + Buf.Cells(title);

        var failed = accounts.Any(a => a.Error != null);
        var (status, color) = busy ? ("saving", Org) : syncing ? ("syncing", Org) : failed ? ("sync problem", Red)
            : accounts.Count == 0 ? ("no accounts", Faint) : (lastSync.ToString("HH:mm"), Grn);
        var x = b.W - status.Length - 2;
        b.Put(x, 0, status, Dim);
        b.Put(x - 2, 0, syncing || busy ? "◐" : "●", color);

        x -= 4;
        Screen[] tabs = [Screen.Agenda, Screen.Day, Screen.Week, Screen.Month];
        if (x - tabs.Sum(t => t.ToString().Length + 3) < titleEnd + 2) tabs = tabs.Where(t => t == screen).ToArray(); // narrow: current view only
        foreach (var s in tabs)
        {
            var name = s.ToString();
            x -= name.Length + 3;
            if (x < titleEnd + 1) break;
            if (s == screen) b.Put(x, 0, $" {name} ", Ink, Acc, true);
            else b.Put(x + 1, 0, name, Dim);
        }

        if (UpdateNotice is not { } v) return;
        string[] texts = [$"{v} is out, run: calterm update", $"{v} is out"];
        if (texts.FirstOrDefault(t => titleEnd + 3 + t.Length < x) is { } text) b.Put(titleEnd + 3, 0, text, Org);
    }

    void GotoPrompt(Buf b, string typed)
    {
        var target = GotoTarget();
        var (hint, color) = typed == "" ? ("24, 24 dec, fri, dec 2027 or 2026-12-24", Faint)
            : target is { } d ? (d.ToString("ddd d MMM yyyy"), Grn) : ("not a date", Org);
        b.Put(2, b.H - 1, "Go to date", Acc, bold: true);
        b.Put(14, b.H - 1, typed + "▏", Fg, bold: true);
        b.Put(14 + Math.Max(typed.Length, 10) + 3, b.H - 1, hint, color);
    }

    void AskPrompt(Buf b, Ask a)
    {
        var several = a.Options.Length > 1;
        var pick = several ? $"‹ {a.Options[a.Pick].Label} ›" : a.Options[0].Label;
        var keys = new List<(string Key, string Label)> { ("enter", a.Verb), ("esc", "back") };
        if (several && b.W >= 80) keys.Insert(0, ("←→", "change"));
        var text = Cut(a.Text, b.W - 4 - Buf.Cells(pick) - 3 - keys.Sum(o => o.Key.Length + o.Label.Length + 3));
        b.Put(2, b.H - 1, text, Org, bold: true);
        var x = 2 + Buf.Cells(text) + 2;
        b.Put(x, b.H - 1, pick, Fg, bold: true);
        Keys(b, x + (pick == "" ? 1 : Buf.Cells(pick) + 3), keys);
    }

    /// <summary>Drops the least needed keys until the footer fits.</summary>
    static List<(string Key, string Label)> FitFoot((string Key, string Label)[] foot, int width)
    {
        var items = foot.ToList();
        int Width() => items.Sum(f => f == Sep ? 3 : f.Key.Length + f.Label.Length + 3) + 2;
        foreach (var drop in FootDrop) if (Width() > width) items.RemoveAll(f => f.Key == drop);
        return items;
    }

    static void Keys(Buf b, int x, List<(string Key, string Label)> items)
    {
        for (var i = 0; i < items.Count; i++)
        {
            var (key, label) = items[i];
            if (items[i] == Sep)
            {
                if (i == 0 || i == items.Count - 1 || items[i + 1] == Sep) continue; // its group was dropped
                b.Put(x, b.H - 1, "│", Line);
                x += 3;
                continue;
            }
            if (x + key.Length + label.Length + 1 > b.W) break;
            b.Put(x, b.H - 1, key, Acc, bold: true);
            b.Put(x + key.Length + 1, b.H - 1, label, Dim);
            x += key.Length + label.Length + 3;
        }
    }
}
