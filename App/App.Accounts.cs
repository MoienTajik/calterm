using Spectre.Console;
using static Calterm.Theme;

namespace Calterm;

/// <summary>The accounts screen, and adding or removing an account.</summary>
sealed partial class App
{
    static readonly string[] Palette = ["#6cb6ff", "#7fd99a", "#f2a65a", "#c3a6ff", "#ff7b84"]; // for calendars without a colour

    int rowIdx;
    bool cancelled; // the user pressed Ctrl+C while signing in

    /// <summary>What the screen lists: each account, followed by its calendars.</summary>
    List<(Account A, Cal? C)> Rows() => accounts.SelectMany(a => a.Cals.Select(c => (a, (Cal?)c)).Prepend((a, null))).ToList();

    void AccountsKey(ConsoleKeyInfo k)
    {
        var rows = Rows();
        var row = rowIdx < rows.Count ? rows[rowIdx] : default;
        switch (k.Key)
        {
            case ConsoleKey.Escape: screen = Screen.Settings; break;
            case ConsoleKey.UpArrow: rowIdx = Math.Max(0, rowIdx - 1); break;
            case ConsoleKey.DownArrow: rowIdx = Math.Min(Math.Max(0, rows.Count - 1), rowIdx + 1); break;
            case ConsoleKey.Enter when row.C != null: ToggleCalendar(row.C); break;
            case ConsoleKey.A when !demo: SignIn(null); break;
            case ConsoleKey.S when row.A != null && row.C == null && NeedsSignIn(row.A): SignIn(row.A); break;
            case ConsoleKey.R: Sync(); break;
            case ConsoleKey.X when row.A != null && row.C == null && !demo:
                ask = new Ask($"Remove {row.A.Email} from calterm?", "remove", ("", () => { Remove(row.A); rowIdx = 0; }));
                break;
        }
    }

    void ToggleCalendar(Cal c)
    {
        c.Shown = !c.Shown;
        if (!demo && AccountOf(c) is { } a) Store.Update(a);
        events = events.Where(e => e.Cal.Shown).ToList();
        found = found?.Where(e => e.Cal.Shown).ToList();
        if (c.Shown) Reload();
    }

    /// <summary>The calendars an account has now. Known ones stay the same object, because events and the form point to them.</summary>
    static List<Cal> Merge(List<Cal> known, List<Cal> fresh) => fresh.Select(f => known.Find(k => k.Id == f.Id) ?? f).ToList();

    /// <summary>Takes over calendars that were added, renamed or removed at the provider.</summary>
    void UpdateCalendars(Account a, List<Cal> fresh)
    {
        static string State(List<Cal> cals) => string.Join("\n", cals.Select(c => $"{c.Id}\t{c.Name}\t{c.Hex}\t{c.Writable}"));
        var before = State(a.Cals);
        var canEdit = a.CanEdit; // without permission to edit, the provider still says which calendars are the user's own
        AddColours(fresh, accounts.IndexOf(a));
        var merged = Merge(a.Cals, fresh);
        foreach (var (c, f) in merged.Zip(fresh)) (c.Name, c.Hex, c.Writable) = (f.Name, f.Hex, f.Writable && canEdit);
        if (a.Cals.Except(merged).Any()) ask = null; // the question may be about an event that is gone now
        a.Cals = merged;
        if (demo || State(merged) == before) return;
        try { Store.UpdateCalendars(a); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { notice = "Could not save the calendar list: " + e.Message; }
    }

    static void AddColours(List<Cal> cals, int offset)
    {
        for (var i = 0; i < cals.Count; i++)
            if (cals[i].Hex == "") cals[i].Hex = Palette[(Math.Max(0, offset) + i) % Palette.Length];
    }

    bool NeedsSignIn(Account a) => !demo && (a.Error != null || !a.CanEdit);

    void Remove(Account a)
    {
        Secrets.Delete(a.Key);
        accounts.Remove(a);
        Store.Remove(a);
        events = events.Where(e => !a.Cals.Contains(e.Cal)).ToList();
    }

    // ---------------------------------------------------------------- signing in

    void SignIn(Account? again)
    {
        AddAccount(again?.ProviderId, again);
        Console.CursorVisible = false;
        Console.Out.Write("\x1b[2J");
    }

    /// <summary>Adds an account, or signs in to one again. Takes over the whole window.</summary>
    void AddAccount(string? providerId, Account? again = null)
    {
        cancelled = false;
        Console.CursorVisible = true;
        AnsiConsole.Clear();
        AnsiConsole.MarkupLine("[bold #6cb6ff]calterm[/]  " + (again == null ? "Add account" : "Sign in again") + "\n");
        try
        {
            if ((Provider.All.FirstOrDefault(p => p.Id == providerId) ?? ChooseProvider()) is not { } provider) return;
            if (provider.ClientId(cfg) == "")
            {
                AnsiConsole.MarkupLineInterpolated($"[#f2a65a]No {provider.Label} client ID is set.[/]");
                AnsiConsole.MarkupLineInterpolated($"Add [bold]client_id[/] under [bold][[{provider.Id}]][/] in {Paths.Config}");
                PressAnyKey();
                return;
            }
            Connect(provider, again);
        }
        catch (OperationCanceledException) when (cancelled) { }
        catch (Exception e)
        {
            AnsiConsole.MarkupLineInterpolated($"\n[#ff7b84]Could not add the account:[/] {(e is OperationCanceledException ? "sign-in timed out." : e.Message)}");
            PressAnyKey();
        }
    }

    static Provider? ChooseProvider()
    {
        var pick = AnsiConsole.Prompt(new SelectionPrompt<string>().Title("Choose a provider").AddChoices(Provider.All.Select(p => p.Label).Append("Cancel")));
        return Provider.All.FirstOrDefault(p => p.Label == pick);
    }

    static void PressAnyKey()
    {
        AnsiConsole.MarkupLine("\n[grey]Press any key.[/]");
        Console.ReadKey(true);
    }

    void Connect(Provider provider, Account? again)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        void ShowUrl(string url) => AnsiConsole.MarkupLineInterpolated($"A sign-in page opened in your browser. If not, open this link:\n[#6cb6ff]{url}[/]\n");
        var token = AnsiConsole.Status().Spinner(Spinner.Known.Dots).Start("Waiting for sign-in in your browser. Ctrl+C to cancel.",
            _ => WaitOrCancel(OAuth.SignIn(provider, cfg, ShowUrl, cts.Token), cts));
        var (email, cals) = AnsiConsole.Status().Start("Loading calendars",
            _ => (provider.Email(token.Access).GetAwaiter().GetResult(), provider.Calendars(token.Access).GetAwaiter().GetResult()));

        AddColours(cals, accounts.Count);
        // people can untick calendar access on some sign-in pages
        if (!token.Scope.Contains(provider.WriteScope, StringComparison.OrdinalIgnoreCase))
            foreach (var c in cals) c.Writable = false;

        var account = new Account { ProviderId = provider.Id, Email = email, Cals = cals };
        var known = accounts.Find(a => a.Key == account.Key);
        if (known != null) foreach (var c in cals) c.Shown = known.Cals.Find(k => k.Id == c.Id)?.Shown ?? c.Shown;
        if (cals.Count > 1 && (again == null || known == null)) ChooseCalendars(account);

        OAuth.Remember(account, token);
        if (known != null) accounts[accounts.IndexOf(known)] = account; else accounts.Add(account);
        Store.Put(account);
        Sync(force: true);
        AnsiConsole.MarkupLineInterpolated($"\n[#7fd99a]Connected {email}.[/]");
    }

    /// <summary>Waits for the sign-in. Ctrl+C is read as a key, so that it ends the sign-in and not calterm.</summary>
    Token WaitOrCancel(Task<Token> signIn, CancellationTokenSource cts)
    {
        var asInput = Console.TreatControlCAsInput;
        Console.TreatControlCAsInput = true;
        try
        {
            while (!signIn.IsCompleted)
            {
                if (!Console.KeyAvailable) Thread.Sleep(40);
                else if (Console.ReadKey(true) is { Key: ConsoleKey.C, Modifiers: ConsoleModifiers.Control }) { cancelled = true; cts.Cancel(); }
            }
            return signIn.GetAwaiter().GetResult();
        }
        finally { Console.TreatControlCAsInput = asInput; }
    }

    static void ChooseCalendars(Account a)
    {
        var prompt = new MultiSelectionPrompt<string>().Title($"Calendars to show for [bold]{Markup.Escape(a.Email)}[/]").NotRequired()
            .AddChoices(a.Cals.Select(c => c.Name).Distinct());
        foreach (var c in a.Cals.Where(c => c.Shown)) prompt.Select(c.Name);
        var chosen = AnsiConsole.Prompt(prompt);
        foreach (var c in a.Cals) c.Shown = chosen.Contains(c.Name);
    }

    // ---------------------------------------------------------------- drawing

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
        if (rows.Count == 0) b.Put(3, 5, $"No accounts yet. Press a to add {string.Join(" or ", Provider.All.Select(p => p.Name))}.", Dim);
        for (var i = 0; i < rows.Count && y < b.H - 5; i++)
        {
            var (a, c) = rows[i];
            if (c == null) y++;
            if (i == rowIdx) b.Fill(1, y, Math.Min(b.W - 2, 76), 1, Sel);
            b.Put(1, y, "▌", a.Provider.Color);
            if (c == null)
            {
                b.Put(3, y, Cut(a.Email, 32), Fg, bold: true);
                b.Put(38, y, a.ProviderId, a.Provider.Color);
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
        var viewOnly = rowIdx < rows.Count && rows[rowIdx] is { C: null, A: { Error: null, CanEdit: false } };
        var note = demo ? "Demo data. Run calterm without --demo to connect real calendars."
            : viewOnly ? "Press s to sign in again and allow calterm to add and edit events."
            : OperatingSystem.IsMacOS() ? "Sign-ins are kept in the macOS Keychain." : "Sign-ins are kept in " + Paths.Dir + ".";
        b.Put(2, b.H - 4, note, Faint);
    }
}
