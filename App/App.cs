using System.Globalization;
using Spectre.Console;
using static Calterm.Theme;

namespace Calterm;

enum Screen { Month, Week, Day, Agenda, Accounts, Settings, Form }

/// <summary>
/// The terminal app. This file has its state, main loop, sync, and the keys that move around the calendar;
/// each screen has a file of its own.
/// </summary>
sealed partial class App
{
    Config cfg = new();
    List<Account> accounts = new();
    ICalendars calendars = null!; // set by Open
    bool demo;

    volatile List<Ev> events = new();
    DateTime rangeFrom, rangeTo, lastSync;
    int syncs; // only the newest sync may change the events
    volatile bool syncing, dirty;
    DateTime themeChecked;
    bool osLight;

    Screen screen, calScreen, back; // back: where esc returns to from the agenda
    DateTime sel = DateTime.Today;
    bool quit;
    string? gotoText; // what is typed after pressing g; null = not asking
    string notice = "";    // one-line message in the footer until the next key
    volatile bool busy;    // a change is on its way to the provider
    volatile Action? done; // what to do when it is through; runs on the UI thread

    // ---------------------------------------------------------------- entry

    public int Main(string[] args)
    {
        if (Cli(args) is { } exit) return exit;

        screen = calScreen = Enum.TryParse<Screen>(cfg["general.default_view"], true, out var s) && s <= Screen.Agenda ? s : Screen.Month;
        hourTop = cfg.Int("general.day_start_hour", 7);
        AnsiConsole.AlternateScreen(Loop);
        return 0;
    }

    /// <summary>Loads the settings and accounts.</summary>
    void Open()
    {
        cfg = Config.Load();
        accounts = demo ? DemoCalendars.Accounts() : Store.Load();
        calendars = demo ? new DemoCalendars(accounts) : new LiveCalendars(cfg);
    }

    void Loop()
    {
        Console.CursorVisible = false;
        try
        {
            (int, int) size = default;
            while (!quit || busy) // let a change that is being saved finish
            {
                if (done is { } d) { done = null; busy = false; d(); }
                if (NeedsSync()) Sync();
                if (size != WindowSize()) { size = WindowSize(); Console.Out.Write("\x1b[2J"); }
                if (DateTime.Now - themeChecked > TimeSpan.FromSeconds(9)) { osLight = OsIsLight(); themeChecked = DateTime.Now; }
                Apply(cfg["general.theme"], osLight);
                Draw();
                var until = DateTime.Now.AddSeconds(10); // also picks up an OS theme change
                while (!Console.KeyAvailable && !dirty && size == WindowSize() && DateTime.Now < until) Thread.Sleep(40);
                dirty = false;
                if (Console.KeyAvailable) Key(Console.ReadKey(true));
                while (screen == Screen.Form && ask == null && !quit && Console.KeyAvailable) Key(Console.ReadKey(true)); // pasted text
            }
        }
        finally { Console.CursorVisible = true; }
    }

    static (int, int) WindowSize() => (Console.WindowWidth, Console.WindowHeight);

    // ---------------------------------------------------------------- talking to the providers

    bool NeedsSync() => sel < rangeFrom || sel.AddMonths(1) >= rangeTo
        || DateTime.Now - lastSync > TimeSpan.FromMinutes(cfg.Int("general.sync_minutes", 5));

    void Sync(bool force = false)
    {
        if (syncing && !force) return;
        syncing = true;
        var turn = ++syncs;
        var from = new DateTime(sel.Year, sel.Month, 1).AddMonths(-2);
        var to = from.AddMonths(7);
        rangeFrom = from; rangeTo = to; lastSync = DateTime.Now;
        var snapshot = accounts.ToList();
        Task.Run(async () =>
        {
            var all = new List<Ev>();
            foreach (var a in snapshot)
                try
                {
                    await foreach (var e in calendars.Events(a, a.Cals.Where(c => c.Shown), from, to)) all.Add(e);
                    a.Error = null;
                }
                catch (Exception e) { a.Error = e.Message; }
            if (turn != Volatile.Read(ref syncs)) return;
            events = all.Where(e => e.Cal.Shown).OrderBy(e => e.Start).ToList();
            syncing = false; dirty = true;
        });
    }

    /// <summary>Talks to the provider in the background, then runs ok or fail on the UI thread.</summary>
    void Run(Func<Task> work, Action ok, Action<string> fail)
    {
        busy = true;
        Task.Run(async () =>
        {
            Action then;
            try { await work(); then = ok; }
            catch (Exception e)
            {
                var why = e is TaskCanceledException ? "no answer in time. Try again." : e.Message;
                then = () => fail(why);
            }
            done = then;
            dirty = true;
        });
    }

    // ---------------------------------------------------------------- keys

    void Key(ConsoleKeyInfo k)
    {
        var ch = k.KeyChar;
        notice = "";
        focusId = null;
        if (k.Key == ConsoleKey.C && k.Modifiers.HasFlag(ConsoleModifiers.Control)) { quit = true; return; }
        if (ask != null) { AskKey(k, ask); return; }
        if (gotoText != null) { GotoKey(k, gotoText); return; }
        if (screen == Screen.Form) { FormKey(k, form!); return; }
        if (ch == 'q') { quit = true; return; }

        if (screen == Screen.Accounts) { AccountsKey(k); return; }
        if (screen == Screen.Settings) { SettingsKey(k); return; }

        switch (ch)
        {
            case 'm': Show(Screen.Month); return;
            case 'w': Show(Screen.Week); return;
            case 'd': Show(Screen.Day); return;
            case 'a': Show(Screen.Agenda); return;
            case ',': screen = Screen.Settings; setIdx = 0; return;
            case 't': sel = DateTime.Today; agendaIdx = 0; return;
            case 'g': gotoText = ""; return;
            case 'r': Sync(); return;
            case 'b' when screen == Screen.Month && Console.WindowWidth >= SidebarMin: cfg.Set("general.sidebar", cfg.Bool("general.sidebar") ? "false" : "true"); return;
            case 'n': Jump(1); return;
            case 'p': Jump(-1); return;
            case 'c' or 'x' when busy:
            case '\r' when busy && screen == Screen.Agenda: notice = "The last change is still being saved."; return;
            case 'c': NewEvent(); return;
            case 'x' when screen == Screen.Agenda && Selected is { } ev: DeleteEvent(ev); return;
            case 'o' when screen == Screen.Agenda && Selected is { } ev: Browser.Open(ev.Link); return;
            case 'j' when screen == Screen.Agenda && Selected is { } ev: Browser.Open(ev.Call); return;
        }
        switch (screen, k.Key)
        {
            case (Screen.Agenda, ConsoleKey.Escape): Show(back); break;
            case (Screen.Agenda, ConsoleKey.Enter): if (Selected is { } on) EditEvent(on); break;
            case (Screen.Agenda, ConsoleKey.UpArrow): agendaIdx = Math.Max(0, agendaIdx - 1); break;
            case (Screen.Agenda, ConsoleKey.DownArrow): agendaIdx = Math.Min(Math.Max(0, agenda.Count - 1), agendaIdx + 1); break;
            case (Screen.Month, ConsoleKey.UpArrow): Move(-7); break;
            case (Screen.Month, ConsoleKey.DownArrow): Move(7); break;
            case (Screen.Week or Screen.Day, ConsoleKey.UpArrow): hourTop = Math.Max(0, hourTop - 1); break;
            case (Screen.Week or Screen.Day, ConsoleKey.DownArrow): hourTop = Math.Min(23, hourTop + 1); break;
            case (_, ConsoleKey.LeftArrow): Move(-1); agendaIdx = 0; break;
            case (_, ConsoleKey.RightArrow): Move(1); agendaIdx = 0; break;
            case (Screen.Month or Screen.Week or Screen.Day, ConsoleKey.Enter): Show(Screen.Agenda); break;
        }
    }

    void GotoKey(ConsoleKeyInfo k, string typed)
    {
        if (k.Key == ConsoleKey.Escape) gotoText = null;
        else if (k.Key == ConsoleKey.Backspace) gotoText = typed[..Math.Max(0, typed.Length - 1)];
        else if (k.Key == ConsoleKey.Enter)
        {
            if (GotoTarget() is not { } d) return; // the footer already says it isn't a date
            sel = d; gotoText = null; agendaIdx = agendaTop = 0;
        }
        else if (typed.Length < 20 && (char.IsAsciiLetterOrDigit(k.KeyChar) || " -/.,".Contains(k.KeyChar))) gotoText = typed + k.KeyChar;
    }

    DateTime? GotoTarget()
    {
        var d = Parse.Date(gotoText!, sel);
        while (d is { } x && !Weekends && IsWeekend(x)) d = x.AddDays(1); // weekends are hidden: use Monday
        return d;
    }

    void Show(Screen s)
    {
        if (calScreen != Screen.Agenda) back = calScreen;
        screen = calScreen = s;
        agendaIdx = agendaTop = 0;
    }

    void Jump(int dir)
    {
        if (screen == Screen.Month) sel = sel.AddMonths(dir);
        else Move(dir * 7);
        agendaIdx = 0;
    }

    void Move(int days)
    {
        sel = sel.AddDays(days);
        while (!Weekends && IsWeekend(sel)) sel = sel.AddDays(Math.Sign(days));
    }

    // ---------------------------------------------------------------- helpers

    DayOfWeek FirstDay => cfg["general.week_start"] switch { "sunday" => DayOfWeek.Sunday, "saturday" => DayOfWeek.Saturday, _ => DayOfWeek.Monday };
    bool Weekends => cfg.Bool("general.weekends");
    static bool IsWeekend(DateTime d) => d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
    DateTime WeekStart(DateTime d) => StartOfWeek(d, FirstDay);
    public static DateTime StartOfWeek(DateTime d, DayOfWeek first) => d.Date.AddDays(-(((int)d.DayOfWeek - (int)first + 7) % 7));

    /// <summary>The "month" containing d when months start on a given day (1 = calendar months).</summary>
    public static (DateTime From, DateTime To) Period(DateTime d, int startDay)
    {
        var from = new DateTime(d.Year, d.Month, startDay);
        if (d.Day < startDay) from = from.AddMonths(-1);
        return (from, from.AddMonths(1));
    }

    List<DateTime> WeekDays(DateTime any) => Enumerable.Range(0, 7).Select(i => WeekStart(any).AddDays(i))
        .Where(d => Weekends || !IsWeekend(d)).ToList();
    List<Ev> On(DateTime day) => events.Where(e => e.Start < day.AddDays(1) && (e.End > day || e.Start >= day))
        .OrderByDescending(e => e.AllDay).ThenBy(e => e.Start).ToList();

    Account? AccountOf(Cal c) => accounts.Find(a => a.Cals.Contains(c));

    string Time(DateTime t) => cfg["general.time_format"] == "12h"
        ? t.ToString("h:mmtt", CultureInfo.InvariantCulture).ToLowerInvariant()
        : t.ToString("HH:mm");
    static string Cut(string s, int n) => Buf.Cut(s, n);
}
