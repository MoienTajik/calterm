using System.Globalization;
using System.Text.RegularExpressions;
using Calterm;
using Spectre.Console;
using static Calterm.Theme;

return new App().Main(args);

enum Screen { Month, Week, Day, Agenda, Accounts, Settings, Form }

sealed partial class App
{
    Config cfg = new();
    List<Account> accounts = new();
    bool demo;

    volatile List<Ev> events = new();
    DateTime rangeFrom, rangeTo, lastSync;
    int syncs; // only the newest sync may change the events
    volatile bool syncing, dirty;
    DateTime themeChecked;
    bool osLight;

    Screen screen, calScreen, back; // back: where esc returns to from the agenda
    DateTime sel = DateTime.Today;
    int hourTop, agendaIdx, agendaTop, rowIdx, setIdx;
    bool quit;
    string? gotoText; // what is typed after pressing g; null = not asking
    List<Ev> agenda = new();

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
        ("general.sidebar", "Sidebar", new[] { "true", "false" }, "Left panel in the month view. Press b there to toggle it."),
        ("general.day_start_hour", "Week/day view opens at", Enumerable.Range(0, 13).Select(i => i.ToString()).ToArray(), "Hour at the top of the week and day views. Scroll up for earlier."),
        ("general.sync_minutes", "Sync every (minutes)", new[] { "1", "5", "15", "30" }, ""),
    };

    // ---------------------------------------------------------------- entry

    public int Main(string[] args)
    {
        if (Cli(args) is { } exit) return exit;

        screen = calScreen = Enum.TryParse<Screen>(cfg["general.default_view"], true, out var s) && s <= Screen.Agenda ? s : Screen.Month;
        hourTop = cfg.Int("general.day_start_hour", 7);
        AnsiConsole.AlternateScreen(Loop);
        return 0;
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
                if (sel < rangeFrom || sel.AddMonths(1) >= rangeTo || DateTime.Now - lastSync > TimeSpan.FromMinutes(cfg.Int("general.sync_minutes", 5))) Sync();
                if (size != (Console.WindowWidth, Console.WindowHeight)) { size = (Console.WindowWidth, Console.WindowHeight); Console.Out.Write("\x1b[2J"); }
                if (DateTime.Now - themeChecked > TimeSpan.FromSeconds(9)) { osLight = OsIsLight(); themeChecked = DateTime.Now; }
                Apply(cfg["general.theme"], osLight);
                Draw();
                var until = DateTime.Now.AddSeconds(10); // also picks up an OS theme change
                while (!Console.KeyAvailable && !dirty && size == (Console.WindowWidth, Console.WindowHeight) && DateTime.Now < until) Thread.Sleep(40);
                dirty = false;
                if (Console.KeyAvailable) Key(Console.ReadKey(true));
                while (screen == Screen.Form && ask == null && !quit && Console.KeyAvailable) Key(Console.ReadKey(true)); // pasted text
            }
        }
        finally { Console.CursorVisible = true; }
    }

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
            if (demo) all = Demo.Events(snapshot, from, to);
            else
                foreach (var a in snapshot)
                    try
                    {
                        var p = Provider.Get(a.Provider);
                        var token = await p.AccessToken(a, cfg);
                        foreach (var c in a.Cals.Where(c => c.Shown)) all.AddRange(await p.Events(token, c, from, to));
                        a.Error = null;
                    }
                    catch (Exception e) { a.Error = e.Message; }
            if (turn != Volatile.Read(ref syncs)) return;
            events = all.Where(e => e.Cal.Shown).OrderBy(e => e.Start).ToList();
            syncing = false; dirty = true;
        });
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

    List<DateTime> WeekDays(DateTime any) => Enumerable.Range(0, 7).Select(i => WeekStart(any).AddDays(i)).Where(d => Weekends || !IsWeekend(d)).ToList();
    List<Ev> On(DateTime day) => events.Where(e => e.Start < day.AddDays(1) && (e.End > day || e.Start >= day))
        .OrderByDescending(e => e.AllDay).ThenBy(e => e.Start).ToList();
    string Time(DateTime t) => cfg["general.time_format"] == "12h" ? t.ToString("h:mmtt", CultureInfo.InvariantCulture).ToLowerInvariant() : t.ToString("HH:mm");
    static string Cut(string s, int n) => Buf.Cut(s, n);
    static Color ProviderColor(Account a) => a.Provider == "google" ? Red : Acc;

    void Move(int days)
    {
        sel = sel.AddDays(days);
        while (!Weekends && IsWeekend(sel)) sel = sel.AddDays(Math.Sign(days));
    }

    static IEnumerable<string> Wrap(string text, int width)
    {
        text = Regex.Replace(Regex.Replace(text, "<[^>]+>", " "), @"\s+", " ").Trim();
        var line = "";
        foreach (var word in text.Split(' '))
        {
            if (line.Length + word.Length + 1 > width && line != "") { yield return line; line = ""; }
            line = line == "" ? Cut(word, width) : line + " " + word;
        }
        if (line != "") yield return line;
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
            case 'x' when screen == Screen.Agenda && agendaIdx < agenda.Count: DeleteEvent(agenda[agendaIdx]); return;
            case 'o' when screen == Screen.Agenda && agendaIdx < agenda.Count: Provider.OpenBrowser(agenda[agendaIdx].Link); return;
            case 'j' when screen == Screen.Agenda && agendaIdx < agenda.Count: Provider.OpenBrowser(agenda[agendaIdx].Call); return;
        }
        switch (screen, k.Key)
        {
            case (Screen.Agenda, ConsoleKey.Escape): Show(back); break;
            case (Screen.Agenda, ConsoleKey.Enter) when agendaIdx < agenda.Count: EditEvent(agenda[agendaIdx]); break;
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
        var d = ParseDate(gotoText!, sel);
        while (d is { } x && !Weekends && IsWeekend(x)) d = x.AddDays(1); // weekends are hidden: use Monday
        return d;
    }

    /// <summary>Reads today, tomorrow, a weekday (the next one), 24, 24 dec, dec 24, dec, dec 2027, 24/12 (day first) or 2026-12-24. Without a year, takes the closest one to near.</summary>
    public static DateTime? ParseDate(string text, DateTime near)
    {
        text = Regex.Replace(text.Trim().ToLowerInvariant(), @"[\s\-/.,]+|(?<=\d)(?=[a-z])|(?<=[a-z])(?=\d)", " ").Trim();
        if (text is "today" or "tomorrow") return DateTime.Today.AddDays(text == "today" ? 0 : 1);
        if (text.Length >= 3)
            for (var i = 0; i < 7; i++)
                if (DateTime.Today.AddDays(i) is var next && (text == next.ToString("ddd").ToLowerInvariant() || text == next.ToString("dddd").ToLowerInvariant())) return next;
        if (text.Length <= 2 && int.TryParse(text, out var day))
            return day >= 1 && day <= DateTime.DaysInMonth(near.Year, near.Month) ? new DateTime(near.Year, near.Month, day) : null;
        string[] formats = ["yyyy M d", "d M yyyy", "d MMM yyyy", "d MMMM yyyy", "MMM d yyyy", "MMMM d yyyy", "MMM yyyy", "MMMM yyyy"];
        DateTime? Try(string s) => DateTime.TryParseExact(s, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) && d.Year is >= 1900 and <= 2100 ? d : null;
        return Try(text) ?? Enumerable.Range(near.Year - 1, 3).Select(y => Try($"{text} {y}")).Where(d => d != null).MinBy(d => (d!.Value - near).Duration());
    }

    void Show(Screen s) { if (calScreen != Screen.Agenda) back = calScreen; screen = calScreen = s; agendaIdx = agendaTop = 0; }

    void Jump(int dir)
    {
        if (screen == Screen.Month) sel = sel.AddMonths(dir);
        else Move(dir * 7);
        agendaIdx = 0;
    }

    List<(Account A, Cal? C)> Rows() => accounts.SelectMany(a => new[] { (a, (Cal?)null) }.Concat(a.Cals.Select(c => (a, (Cal?)c)))).ToList();

    void AccountsKey(ConsoleKeyInfo k)
    {
        var rows = Rows();
        var row = rowIdx < rows.Count ? rows[rowIdx] : default;
        switch (k.Key)
        {
            case ConsoleKey.Escape: screen = Screen.Settings; break;
            case ConsoleKey.UpArrow: rowIdx = Math.Max(0, rowIdx - 1); break;
            case ConsoleKey.DownArrow: rowIdx = Math.Min(Math.Max(0, rows.Count - 1), rowIdx + 1); break;
            case ConsoleKey.Enter when row.C != null:
                row.C.Shown = !row.C.Shown;
                if (!demo) Store.Save(accounts);
                events = events.Where(e => e.Cal.Shown).ToList();
                if (row.C.Shown) Sync(force: true);
                break;
            case ConsoleKey.A when !demo:
                SignIn(null);
                break;
            case ConsoleKey.S when row.A != null && row.C == null && NeedsSignIn(row.A):
                SignIn(row.A);
                break;
            case ConsoleKey.R: Sync(); break;
            case ConsoleKey.X when row.A != null && row.C == null && !demo:
                ask = new Ask($"Remove {row.A.Email} from calterm?", "remove", ("", () => { Remove(row.A); rowIdx = 0; }));
                break;
        }
    }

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

    // ---------------------------------------------------------------- accounts

    bool NeedsSignIn(Account a) => !demo && (a.Error != null || !a.CanEdit);

    void SignIn(Account? again)
    {
        AddAccount(again?.Provider, again);
        Console.CursorVisible = false;
        Console.Out.Write("\x1b[2J");
    }

    void Remove(Account a)
    {
        Secrets.Delete(a.Key);
        accounts.Remove(a);
        Store.Save(accounts);
        events = events.Where(e => !a.Cals.Contains(e.Cal)).ToList();
    }

    void AddAccount(string? providerId, Account? again = null)
    {
        Console.CursorVisible = true;
        AnsiConsole.Clear();
        AnsiConsole.MarkupLine("[bold #6cb6ff]calterm[/]  " + (again == null ? "Add account" : "Sign in again") + "\n");
        try
        {
            var p = Provider.All.FirstOrDefault(x => x.Id == providerId);
            if (p == null)
            {
                var pick = AnsiConsole.Prompt(new SelectionPrompt<string>().Title("Choose a provider").AddChoices(Provider.All.Select(x => x.Label).Append("Cancel")));
                p = Provider.All.FirstOrDefault(x => x.Label == pick);
                if (p == null) return;
            }
            if (p.ClientId(cfg) == "")
            {
                AnsiConsole.MarkupLineInterpolated($"[#f2a65a]No {p.Label} client ID is set.[/]\nAdd [bold]client_id[/] under [bold][[{p.Id}]][/] in {Paths.Config}");
                AnsiConsole.MarkupLine("\n[grey]Press any key.[/]");
                Console.ReadKey(true);
                return;
            }

            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            var token = AnsiConsole.Status().Spinner(Spinner.Known.Dots).Start("Waiting for sign-in in your browser. Ctrl+C to cancel.", _ =>
                p.SignIn(cfg, url => AnsiConsole.MarkupLineInterpolated($"A sign-in page opened in your browser. If not, open this link:\n[#6cb6ff]{url}[/]\n"), cts.Token).GetAwaiter().GetResult());
            var access = token.GetProperty("access_token").GetString()!;
            var (email, cals) = AnsiConsole.Status().Start("Loading calendars", _ =>
                (p.Email(access).GetAwaiter().GetResult(), p.Calendars(access).GetAwaiter().GetResult()));

            var palette = new[] { "#6cb6ff", "#7fd99a", "#f2a65a", "#c3a6ff", "#ff7b84" };
            for (var i = 0; i < cals.Count; i++) if (cals[i].Hex == "") cals[i].Hex = palette[(accounts.Count + i) % palette.Length];

            // Google lets people untick calendar access on its sign-in page
            var scope = token.TryGetProperty("scope", out var sc) ? sc.GetString() ?? "" : "";
            if (!scope.Contains(p.WriteScope, StringComparison.OrdinalIgnoreCase)) foreach (var c in cals) c.Writable = false;

            var known = accounts.Find(a => a.Key == $"{p.Id}:{email}");
            if (known != null) foreach (var c in cals) c.Shown = known.Cals.Find(k => k.Id == c.Id)?.Shown ?? c.Shown;
            if (cals.Count > 1 && (again == null || known == null))
            {
                var prompt = new MultiSelectionPrompt<string>().Title($"Calendars to show for [bold]{Markup.Escape(email)}[/]").NotRequired().AddChoices(cals.Select(c => c.Name).Distinct());
                foreach (var c in cals.Where(c => c.Shown)) prompt.Select(c.Name);
                var chosen = AnsiConsole.Prompt(prompt);
                foreach (var c in cals) c.Shown = chosen.Contains(c.Name);
            }

            var account = new Account { Provider = p.Id, Email = email, Cals = cals };
            Secrets.Set(account.Key, token.GetProperty("refresh_token").GetString()!);
            Provider.Remember(account.Key, token);
            if (known != null) accounts[accounts.IndexOf(known)] = account; else accounts.Add(account);
            Store.Save(accounts);
            Sync(force: true);
            AnsiConsole.MarkupLineInterpolated($"\n[#7fd99a]Connected {email}.[/]");
        }
        catch (Exception e)
        {
            AnsiConsole.MarkupLineInterpolated($"\n[#ff7b84]Could not add the account:[/] {(e is OperationCanceledException ? "sign-in timed out." : e.Message)}");
            AnsiConsole.MarkupLine("[grey]Press any key.[/]");
            Console.ReadKey(true);
        }
    }

    // ---------------------------------------------------------------- drawing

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
        b.Put(2, 0, "📅 calterm", Acc, bold: true);
        b.Put(15, 0, title, Fg, bold: true);
        var failed = accounts.Any(a => a.Error != null);
        var status = busy ? "saving" : syncing ? "syncing" : failed ? "sync problem" : accounts.Count == 0 ? "no accounts" : lastSync.ToString("HH:mm");
        var x = b.W - status.Length - 2;
        b.Put(x, 0, status, Dim);
        b.Put(x - 2, 0, syncing || busy ? "◐" : "●", syncing || busy ? Org : failed ? Red : accounts.Count == 0 ? Faint : Grn);
        x -= 4;
        var tabs = new[] { Screen.Agenda, Screen.Day, Screen.Week, Screen.Month };
        if (x - tabs.Sum(t => t.ToString().Length + 3) < 17 + Buf.Cells(title)) tabs = tabs.Where(t => t == screen).ToArray(); // narrow: current view only
        foreach (var s in tabs)
        {
            var name = s.ToString();
            x -= name.Length + 3;
            if (x < 16 + Buf.Cells(title)) break;
            if (s == screen) b.Put(x, 0, $" {name} ", Ink, Acc, true);
            else b.Put(x + 1, 0, name, Dim);
        }
        b.HR(0, 1, b.W);
        b.HR(0, b.H - 2, b.W);
        x = 2;
        if (gotoText != null)
        {
            b.Put(x, b.H - 1, "Go to date", Acc, bold: true);
            b.Put(x + 12, b.H - 1, gotoText + "▏", Fg, bold: true);
            var target = GotoTarget();
            var hint = gotoText == "" ? "24, 24 dec, fri, dec 2027 or 2026-12-24" : target?.ToString("ddd d MMM yyyy") ?? "not a date";
            b.Put(x + 12 + Math.Max(gotoText.Length, 10) + 3, b.H - 1, hint, gotoText == "" ? Faint : target == null ? Org : Grn);
            return;
        }
        if (ask is { } a)
        {
            var several = a.Options.Length > 1;
            var pick = several ? $"‹ {a.Options[a.Pick].Label} ›" : a.Options[0].Label;
            var keys = new List<(string Key, string Label)> { ("enter", a.Verb), ("esc", screen == Screen.Form ? "back" : "cancel") };
            if (several && b.W >= 80) keys.Insert(0, ("←→", "change"));
            var text = Cut(a.Text, b.W - 4 - Buf.Cells(pick) - 3 - keys.Sum(o => o.Key.Length + o.Label.Length + 3));
            b.Put(x, b.H - 1, text, Org, bold: true);
            x += Buf.Cells(text) + 2;
            b.Put(x, b.H - 1, pick, Fg, bold: true);
            x += pick == "" ? 1 : Buf.Cells(pick) + 3;
            foot = keys.ToArray();
        }
        else if (notice != "") { b.Put(x, b.H - 1, Cut(notice, b.W - 4), Org); return; }
        var items = foot.ToList();
        int Width() => items.Sum(f => f == Sep ? 3 : f.Key.Length + f.Label.Length + 3) + 2;
        if (ask == null) foreach (var drop in FootDrop) if (Width() > b.W) items.RemoveAll(f => f.Key == drop);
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

    // Footer order, the same on every screen: move around | act and switch view | app, back, quit
    static readonly (string Key, string Label) Sep = ("", "");
    static readonly string[] FootDrop = ["b", "r", "t", "n p", "o", "g", "↓↑", "←→", "enter", "j", "x", "c"]; // hidden first when the window is narrow

    const int SidebarMin = 100; // columns needed before the month view has room for the sidebar

    static readonly (string, string)[] Nav =
    [
        ("←↓↑→", "move"), ("n p", "month"), ("t", "today"), ("g", "go to date"), Sep,
        ("c", "new"), ("enter", "open"), ("m w d a", "view"), ("b", "sidebar"), Sep,
        ("r", "sync"), (",", "settings"), ("q", "quit"),
    ];

    void Month(Buf b)
    {
        var startDay = cfg.Int("general.month_start_day", 1);
        var (from, to) = Period(sel, startDay);
        Chrome(b, startDay == 1 ? from.ToString("MMMM yyyy") : $"{from:d MMM} – {to.AddDays(-1):d MMM yyyy}", Nav);
        var weeks = new List<DateTime>();
        for (var d = WeekStart(from); d < to; d = d.AddDays(7)) weeks.Add(d);
        var today = DateTime.Today;

        var side = b.W >= SidebarMin && cfg.Bool("general.sidebar");
        var weekNumbers = cfg.Bool("general.week_numbers");
        var X = side ? 28 : weekNumbers ? 4 : 1;
        if (side)
        {
            var y = 3;
            var upNext = events.Where(e => e.End > DateTime.Now).Take(3).ToList();
            var listEnd = b.H - 3 - (upNext.Count > 0 ? upNext.Count + 3 : 0);
            b.Put(2, y, "CALENDARS", Faint, bold: true);
            y++;
            foreach (var a in accounts)
            {
                if (y + 2 > listEnd) break;
                b.Put(2, ++y, Cut(a.Email, 22), a.Error == null ? Dim : Org);
                b.Put(0, y, "▌", ProviderColor(a));
                foreach (var c in a.Cals)
                {
                    if (++y > listEnd) break;
                    b.Put(0, y, "▌", ProviderColor(a));
                    b.Put(2, y, c.Shown ? "●" : "○", c.Shown ? Dot(c.Color) : Faint);
                    b.Put(4, y, Cut(c.Name, 20), c.Shown ? Fg : Faint);
                }
                y++;
            }
            if (accounts.Count == 0) b.Put(2, y + 1, "Press , to add one", Dim);
            if (upNext.Count > 0)
            {
                y = b.H - 3 - upNext.Count - 1;
                b.Put(2, y - 1, "UP NEXT", Faint, bold: true);
                foreach (var e in upNext)
                {
                    b.Put(2, ++y, e.Start.Date == today ? (e.AllDay ? "today" : Time(e.Start)) : e.Start.ToString("ddd"), Dim);
                    b.Put(8, y, "●", Dot(e.Cal.Color));
                    b.Put(10, y, Cut(e.Title, 14));
                }
            }
            b.VR(25, 2, b.H - 4);
        }

        var cols = WeekDays(weeks[0]).Select(d => (d - weeks[0]).Days).ToList();
        var cw = (b.W - X) / cols.Count;
        var gw = cw * cols.Count - 1;
        const int top = 4;
        // short windows: shrink the selected-day strip before the weeks lose their event lines
        var detail = (b.H - 2 - 6 - top) / weeks.Count >= 3 ? 6 : 3;
        var wh = Math.Max(2, (b.H - 2 - detail - top) / weeks.Count);
        for (var ci = 0; ci < cols.Count; ci++)
        {
            var d = weeks[0].AddDays(cols[ci]);
            b.Put(X + ci * cw + 1, 3, d.ToString("ddd"), IsWeekend(d) ? Faint : Dim);
        }
        for (var wi = 0; wi < weeks.Count; wi++)
        {
            var y0 = top + wi * wh;
            b.HR(X, y0, gw);
            if (weekNumbers) b.Put(X - 2, y0 + 1, $"{ISOWeek.GetWeekOfYear(weeks[wi].AddDays(3)),2}", Faint);
            for (var ci = 0; ci < cols.Count; ci++)
            {
                var d = weeks[wi].AddDays(cols[ci]);
                int x = X + ci * cw, y = y0 + 1;
                var inside = d >= from && d < to;
                if (d == sel) b.Fill(x, y, cw - 1, wh - 1, Sel);
                if (d == today) b.Put(x, y, $" {d.Day} ", Ink, Acc, true);
                else b.Put(x + 1, y, d.Day.ToString(), !inside ? Line : d == sel ? Acc : IsWeekend(d) ? Faint : Fg, bold: d == sel);
                if (!inside) continue;
                var evs = On(d);
                var lines = wh - 2;
                var shown = evs.Count <= lines ? evs.Count : lines == 1 ? 1 : Math.Max(0, lines - 1);
                if (lines == 0) // no room for titles: one dot per event beside the date
                    for (var i = 0; i < Math.Min(evs.Count, 3); i++) b.Put(x + 4 + i, y, "●", Dot(evs[i].Cal.Color));
                else if (lines == 1 && evs.Count > 1) b.Put(x + cw - 4, y, $"+{evs.Count - 1}", Dim);
                for (var i = 0; i < shown; i++)
                    if (evs[i].AllDay) b.Put(x, y + 1 + i, Buf.Pad(" " + Cut(evs[i].Title, cw - 3), cw - 1), OnCal, evs[i].Cal.Color, true);
                    else
                    {
                        b.Put(x + 1, y + 1 + i, "●", Dot(evs[i].Cal.Color));
                        b.Put(x + 3, y + 1 + i, Cut(evs[i].Title, cw - 4));
                    }
                if (evs.Count > shown && lines > 1) b.Put(x + 3, y + lines, $"+{evs.Count - shown} more", Dim);
            }
        }
        var dy = top + weeks.Count * wh;
        if (dy + 1 >= b.H - 2) return; // no room for the selected-day strip
        b.HR(X, dy, gw);
        var todays = On(sel);
        b.Put(X + 1, dy + 1, sel.ToString("ddd d MMM"), Fg, bold: true);
        b.Put(X + 13, dy + 1, (sel == today ? "today · " : "") + (todays.Count == 1 ? "1 event" : $"{todays.Count} events"), Dim);
        // titles take what they need, up to 60%; the location gets the rest
        var titleW = Math.Min(todays.Select(e => Buf.Cells(e.Title)).DefaultIfEmpty(0).Max(), (gw - 21) * 6 / 10);
        for (var i = 0; i < todays.Count && dy + 3 + i < b.H - 2; i++)
        {
            var e = todays[i];
            b.Put(X + 1, dy + 3 + i, e.AllDay ? "all day" : $"{Time(e.Start)} – {Time(e.End)}", Dim);
            b.Put(X + 19, dy + 3 + i, "●", Dot(e.Cal.Color));
            b.Put(X + 21, dy + 3 + i, Cut(e.Title, titleW));
            b.Put(X + 21 + titleW + 3, dy + 3 + i, Cut(e.Where, gw - 21 - titleW - 3), Dim);
        }
    }

    void Week(Buf b, List<DateTime> days)
    {
        var fit = Math.Max(1, (b.W - 8) / 10);
        if (days.Count > fit) days = days.Skip(Math.Clamp(days.IndexOf(sel) - fit / 2, 0, days.Count - fit)).Take(fit).ToList(); // narrow: days around the selection
        var single = days.Count == 1;
        Chrome(b, single ? sel.ToString("ddd d MMMM yyyy") : $"{days[0]:d MMM} – {days[^1]:d MMM yyyy}",
            ("←→", "day"), ("↓↑", "scroll"), ("n p", "week"), ("t", "today"), ("g", "go to date"), Sep,
            ("c", "new"), ("enter", "open"), ("m w d a", "view"), Sep, ("r", "sync"), (",", "settings"), ("q", "quit"));
        const int X = 8, top = 7;
        var cw = (b.W - X) / days.Count;
        var rows = b.H - 2 - top;
        hourTop = Math.Clamp(hourTop, 0, Math.Max(0, 24 - rows / 2));
        var today = DateTime.Today;

        b.Put(1, 5, "all", Faint);
        b.HR(X, 6, cw * days.Count - 1);
        for (var i = 0; i * 2 < rows && hourTop + i < 24; i++)
            b.Put(1, top + i * 2, Time(today.AddHours(hourTop + i)).PadLeft(5), Faint);

        for (var di = 0; di < days.Count; di++)
        {
            var d = days[di];
            var x = X + di * cw;
            var label = d.ToString("ddd d");
            if (d == today) b.Put(x, 3, $" {label} ", Ink, Acc, true);
            else b.Put(x + 1, 3, label, d == sel ? Acc : IsWeekend(d) ? Faint : Dim, bold: d == sel);
            if (d == sel && !single) b.Put(x + 1, 4, new string('─', label.Length), Acc);

            var evs = On(d);
            var allDay = evs.Where(e => e.AllDay || e.Start < d && e.End >= d.AddDays(1)).ToList();
            if (allDay.Count > 0)
                b.Put(x, 5, Buf.Pad(" " + Cut(allDay.Count > 1 ? $"{allDay[0].Title} +{allDay.Count - 1}" : allDay[0].Title, cw - 3), cw - 1), OnCal, allDay[0].Cal.Color, true);

            // ponytail: overlapping events paint over each other; split the column if that bites.
            var origin = d.AddHours(hourTop);
            foreach (var e in evs.Except(allDay))
            {
                var y0 = top + (int)Math.Floor((e.Start - origin).TotalMinutes / 30);
                var y1 = Math.Max(y0 + 1, top + (int)Math.Ceiling((e.End - origin).TotalMinutes / 30));
                if (y1 <= top || y0 >= top + rows) continue;
                var color = b.BgAt(x, y0 - 1) is { } above && above.Equals(e.Cal.Color) ? Darker(e.Cal.Color) : e.Cal.Color;
                b.Fill(x, Math.Max(y0, top), cw - 1, Math.Min(y1, top + rows) - Math.Max(y0, top), color);
                if (y0 >= top) b.Put(x, y0, " " + Cut(e.Title, cw - 3), OnCal, bold: true);
                if (y1 - y0 > 1 && y0 + 1 >= top && y0 + 1 < top + rows) b.Put(x, y0 + 1, " " + Cut($"{Time(e.Start)} – {Time(e.End)}", cw - 3), OnCal);
            }
            if (d == today)
            {
                var ny = top + (int)((DateTime.Now - origin).TotalMinutes / 30);
                if (ny >= top && ny < top + rows)
                {
                    b.Put(1, ny, Time(DateTime.Now).PadLeft(5), Red, bold: true);
                    for (var i = 0; i < cw - 1; i++) if (b.BgAt(x + i, ny) == null) b.Put(x + i, ny, "━", Red);
                }
            }
        }
    }

    void Agenda(Buf b)
    {
        agenda = events.Where(e => e.End > sel && e.Start < sel.AddDays(60)).OrderBy(e => e.Start < sel ? sel : e.Start.Date).ThenByDescending(e => e.AllDay).ThenBy(e => e.Start).ToList();
        if (focusId != null && agenda.FindIndex(e => e.Id == focusId) is >= 0 and var found) agendaIdx = found;
        agendaIdx = Math.Clamp(agendaIdx, 0, Math.Max(0, agenda.Count - 1));
        // only what concerns the selected event; the keys of the other views work here too
        var foot = new List<(string, string)> { ("↓↑", "move"), ("←→", "day"), Sep };
        if (agenda.Count > 0)
        {
            var on = agenda[agendaIdx];
            if (WhyLocked(on) == null && on.Mine) foot.Add(("enter", "edit"));
            foot.Add(("c", "new"));
            if (WhyLocked(on) == null) foot.Add(("x", on.Mine ? "delete" : "remove"));
            if (on.Call != "") foot.Add(("j", "join"));
            if (on.Link != "") foot.Add(("o", "browser"));
        }
        else foot.Add(("c", "new"));
        foot.AddRange([Sep, ("esc", "back"), ("q", "quit")]);
        Chrome(b, "Agenda", foot.ToArray());
        var side = b.W >= 100;
        var lw = side ? b.W * 58 / 100 : b.W;
        const int top = 3;
        var bodyH = b.H - 2 - top;

        if (agenda.Count == 0)
        {
            b.Put(2, top, accounts.Count == 0 ? "No accounts yet. Press , and open Accounts to add one." : $"Nothing from {sel:ddd d MMM} for the next 60 days.", Dim);
            return;
        }

        // lay out rows: a heading per day, then its events
        var rows = new List<(DateTime? Day, int Ev)>();
        DateTime? last = null;
        var selRow = 0;
        for (var i = 0; i < agenda.Count; i++)
        {
            var day = agenda[i].Start < sel ? sel : agenda[i].Start.Date;
            if (day != last)
            {
                if (last != null) rows.Add((null, -1));
                rows.Add((day, -1)); rows.Add((null, -1));
                last = day;
            }
            if (i == agendaIdx) selRow = rows.Count;
            rows.Add((null, i));
        }
        if (selRow >= agendaTop + bodyH) agendaTop = selRow - bodyH + 1;
        if (selRow < agendaTop + 2) agendaTop = Math.Max(0, selRow - 2);

        var today = DateTime.Today;
        for (var r = agendaTop; r < rows.Count && r - agendaTop < bodyH; r++)
        {
            var y = top + r - agendaTop;
            if (rows[r].Day is { } day)
            {
                var name = day == today ? "Today" : day == today.AddDays(1) ? "Tomorrow" : day.ToString("dddd");
                b.Put(2, y, name, day == today ? Acc : Fg, bold: true);
                b.Put(3 + name.Length, y, day.ToString("d MMM"), Dim);
            }
            else if (rows[r].Ev >= 0)
            {
                var e = agenda[rows[r].Ev];
                var past = e.End < DateTime.Now;
                var on = rows[r].Ev == agendaIdx;
                if (on) b.Fill(1, y, lw - 3, 1, Sel);
                b.Put(4, y, e.AllDay ? "all day" : Time(e.Start), past ? Faint : Dim);
                b.Put(14, y, "●", Dot(e.Cal.Color));
                b.Put(16, y, Cut(e.Title, side ? lw - 20 : lw - 36), past ? Faint : Fg, bold: on);
                if (!side) b.Put(lw - 18, y, Cut(e.Cal.Name, 14), past ? Faint : Dim); // otherwise the details name it
            }
        }
        if (!side) return;

        b.VR(lw, 2, b.H - 4);
        int x = lw + 4, pw = b.W - x - 2, py = top;
        var ev = agenda[agendaIdx];
        foreach (var line in Wrap(ev.Title, pw).Take(2)) b.Put(x, py++, line, Fg, bold: true);
        b.Put(x, py++, ev.AllDay ? ev.Start.ToString("ddd d MMM") + " · all day" : $"{ev.Start:ddd d MMM} · {Time(ev.Start)} – {Time(ev.End)}", Dim);
        var until = ev.Start - DateTime.Now;
        if (until > TimeSpan.Zero && until < TimeSpan.FromHours(24) && !ev.AllDay)
            b.Put(x, py++, until.TotalMinutes < 60 ? $"starts in {(int)until.TotalMinutes} min" : $"starts in {(int)until.TotalHours} h", Org);
        py++;
        var account = accounts.FirstOrDefault(a => a.Cals.Contains(ev.Cal));
        foreach (var (k, v) in new[] { ("Calendar", ev.Cal.Name), ("Account", account?.Email ?? ""), ("Where", ev.Where) })
        {
            if (v == "") continue;
            b.Put(x, py, k, Faint);
            b.Put(x + 11, py++, Cut(v, pw - 11));
        }
        foreach (var g in ev.Guests.Take(5))
        {
            if (g == ev.Guests[0]) b.Put(x, py, "Guests", Faint);
            var reply = g.Reply == "" ? "no reply" : g.Reply;
            b.Put(x + 11, py, Cut(g.Email, pw - 11 - 10));
            b.Put(x + pw - reply.Length, py++, reply, g.Reply switch { "yes" => Grn, "no" => Red, "maybe" => Org, _ => Faint });
        }
        if (ev.Guests.Count > 5) b.Put(x + 11, py++, $"+{ev.Guests.Count - 5} more", Dim);
        if (ev.Notes != "")
        {
            b.Put(x, ++py, "NOTES", Faint, bold: true);
            py++;
            foreach (var line in Wrap(ev.Notes, pw).Take(Math.Max(0, b.H - 8 - py))) b.Put(x, ++py, line, Dim);
            py++;
        }
        var link = ev.Call != "" ? ev.Call : ev.Link;
        if (link != "" && py + 3 < b.H - 2)
        {
            b.Put(x, ++py, ev.Call != "" ? "VIDEO CALL" : "LINK", Faint, bold: true);
            b.Put(x, py + 2, Cut(Regex.Replace(link, "^https?://", ""), pw), Acc);
        }
    }

    void Accounts(Buf b)
    {
        var rows = Rows();
        // the footer lists only what works on the selected row
        var foot = new List<(string, string)>();
        if (rows.Count > 0) foot.Add(("↓↑", "move"));
        if (rowIdx < rows.Count && rows[rowIdx].C is { } cal) foot.Add(("enter", cal.Shown ? "hide calendar" : "show calendar"));
        foot.Add(Sep);
        if (!demo) foot.Add(("a", "add account"));
        if (!demo && rowIdx < rows.Count && rows[rowIdx].C == null) foot.Add(("x", "remove account"));
        if (rowIdx < rows.Count && rows[rowIdx].C == null && NeedsSignIn(rows[rowIdx].A)) foot.Add(("s", "sign in again"));
        foot.AddRange([("r", "sync now"), Sep, ("esc", "back"), ("q", "quit")]);
        Chrome(b, "Accounts", foot.ToArray());
        b.Put(2, 3, "ACCOUNTS", Faint, bold: true);
        var y = 4;
        if (rows.Count == 0) b.Put(3, 5, "No accounts yet. Press a to add Google or Outlook.", Dim);
        for (var i = 0; i < rows.Count && y < b.H - 5; i++)
        {
            var (a, c) = rows[i];
            if (c == null) y++;
            if (i == rowIdx) b.Fill(1, y, Math.Min(b.W - 2, 76), 1, Sel);
            b.Put(1, y, "▌", ProviderColor(a));
            if (c == null)
            {
                b.Put(3, y, Cut(a.Email, 32), Fg, bold: true);
                b.Put(38, y, a.Provider, ProviderColor(a));
                b.Put(50, y, Cut(a.Error ?? (a.CanEdit ? "synced" : "view only"), b.W - 52), a.Error == null && a.CanEdit ? Grn : Org);
            }
            else
            {
                b.Put(5, y, c.Shown ? "●" : "○", c.Shown ? Dot(c.Color) : Faint);
                b.Put(7, y, Cut(c.Name, 29), c.Shown ? Fg : Faint);
                b.Put(38, y, c.Shown ? "shown" : "hidden", c.Shown ? Dim : Faint);
            }
            y++;
        }
        var note = demo ? "Demo data. Run calterm without --demo to connect real calendars."
            : rowIdx < rows.Count && rows[rowIdx].C == null && rows[rowIdx].A is { Error: null, CanEdit: false } ? "Press s to sign in again and allow calterm to add and edit events."
            : OperatingSystem.IsMacOS() ? "Sign-ins are kept in the macOS Keychain." : "Sign-ins are kept in " + Paths.Dir + ".";
        b.Put(2, b.H - 4, note, Faint);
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

    // ---------------------------------------------------------------- self-check

    int Selftest()
    {
        void Check(bool ok, string what) { if (!ok) throw new Exception("selftest failed: " + what); }
        var d = new DateTime(2026, 12, 23); // a Wednesday
        Check(StartOfWeek(d, DayOfWeek.Monday) == new DateTime(2026, 12, 21), "week start monday");
        Check(StartOfWeek(d, DayOfWeek.Sunday) == new DateTime(2026, 12, 20), "week start sunday");
        Check(StartOfWeek(d, DayOfWeek.Saturday) == new DateTime(2026, 12, 19), "week start saturday");
        Check(Period(d, 1) == (new DateTime(2026, 12, 1), new DateTime(2027, 1, 1)), "calendar month");
        Check(Period(d, 25) == (new DateTime(2026, 11, 25), new DateTime(2026, 12, 25)), "custom month, before start day");
        Check(Period(d, 23) == (new DateTime(2026, 12, 23), new DateTime(2027, 1, 23)), "custom month, on start day");

        var path = Path.Combine(Path.GetTempPath(), $"calterm-selftest-{Environment.ProcessId}.toml");
        File.WriteAllText(path, "# comment\n[general]\nweek_start = \"sunday\"\nmonth_start_day = 15\nweekends = false\n");
        var c = Config.Load(path);
        Check(c["general.week_start"] == "sunday" && c.Int("general.month_start_day", 1) == 15 && !c.Bool("general.weekends"), "config load");
        Check(c["general.time_format"] == "24h", "config default");
        c.Save(path);
        Check(Config.Load(path)["general.week_start"] == "sunday", "config round trip");
        File.Delete(path);

        // every view draws at several sizes without throwing
        demo = true; accounts = Demo.Accounts(); cfg = new Config(); sel = d;
        events = Demo.Generate(accounts, d.AddMonths(-1), d.AddMonths(2)).OrderBy(e => e.Start).ToList();
        foreach (var (w, h) in new[] { (60, 16), (80, 24), (120, 37), (200, 60) })
        {
            var b = new Buf(w, h);
            Month(b); b = new Buf(w, h); Week(b, WeekDays(sel)); b = new Buf(w, h); Week(b, new() { sel });
            b = new Buf(w, h); Agenda(b); b = new Buf(w, h); Accounts(b); b = new Buf(w, h); SettingsView(b);
        }
        Apply("system", osLight: true); var sysLight = Fg;
        Apply("light", osLight: false); Check(Fg.Equals(sysLight) && Paper != null, "system follows a light OS");
        Apply("dark", osLight: true); Check(!Fg.Equals(sysLight) && Paper != null, "dark on a light OS paints its background");
        Apply("system", osLight: false); Check(!Fg.Equals(sysLight) && Paper == null, "system follows a dark OS");
        Check(On(new DateTime(2026, 12, 25)).Any(e => e.AllDay), "all-day event lookup");
        void Date(string text, string? want) => Check(ParseDate(text, d)?.ToString("yyyy-MM-dd") == want, $"go to '{text}'");
        Date("24", "2026-12-24"); Date("24 dec", "2026-12-24"); Date("24DEC", "2026-12-24"); Date("dec 24", "2026-12-24");
        Date("24/12", "2026-12-24"); Date("2026-12-24", "2026-12-24"); Date("24.12.2027", "2027-12-24"); Date("5 january 2027", "2027-01-05");
        Date("3 jan", "2027-01-03"); Date("nov", "2026-11-01"); Date("march 2028", "2028-03-01"); Date("29 feb 2028", "2028-02-29");
        Date("", null); Date("32", null); Date("0", null); Date("31 feb", null); Date("hello", null); Date("1 1 0001", null);
        Date("today", DateTime.Today.ToString("yyyy-MM-dd")); Date("Tomorrow", DateTime.Today.AddDays(1).ToString("yyyy-MM-dd"));
        Check(ParseDate("fri", d) is { DayOfWeek: DayOfWeek.Friday } fri && fri >= DateTime.Today && fri < DateTime.Today.AddDays(7), "go to a weekday");
        if (Environment.GetEnvironmentVariable("CALTERM_GOOGLE_CLIENT_ID") == null)
        {
            var (google, own) = (new Google(), new Config());
            Check(google.ClientId(own) == Build.GoogleClientId && google.ClientSecret(own) == Build.GoogleClientSecret, "built-in client");
            own.Put("google.client_id", "own");
            Check(google.ClientId(own) == "own" && google.ClientSecret(own) != Build.GoogleClientSecret | Build.GoogleClientSecret == "", "own client");
        }
        EventSelftest(Check, d);
        Check(Buf.Cells("🏐 Volleyball") == 13, "emoji is two cells");
        Check(Buf.Cells("👩🏻‍⚕️ Therapy") == 10, "joined emoji is two cells");
        Check(Buf.Cells(Buf.Cut("🍽️ Date Night ♥️✨", 8)) <= 8, "cut respects cell width");
        if (Environment.GetEnvironmentVariable("CALTERM_DUMP") is { } view)
        {
            var b = new Buf(120, 37);
            if (view == "week") Week(b, WeekDays(sel)); else if (view == "agenda") Agenda(b); else Month(b);
            for (var y = 0; y < b.H; y++) Console.WriteLine(b.Row(y));
        }
        Console.WriteLine("selftest ok" + (Build.GoogleClientId != "" && Build.GoogleClientSecret != "" ? ", built-in Google client" : ""));
        return 0;
    }
}
