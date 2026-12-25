using static Calterm.Theme;

namespace Calterm;

/// <summary>Searching events. The agenda screen shows what was found.</summary>
sealed partial class App
{
    string? search;      // what the agenda shows the results of; null = the normal agenda
    List<Ev>? found;     // null while still searching
    Screen searchFrom;   // where esc returns to
    int searches;        // only the newest search may show its results

    bool Searching => search != null;

    void EndSearch()
    {
        if (Searching) agendaIdx = agendaTop = 0;
        search = null;
        found = null;
        searches++;
    }

    void SearchKey(ConsoleKeyInfo k, string typed)
    {
        if (k.Key == ConsoleKey.Escape) searchText = null;
        else if (k.Key == ConsoleKey.Backspace) searchText = typed[..Before(typed, typed.Length)];
        else if (k.Key == ConsoleKey.Enter)
        {
            if (typed.Trim() == "") return;
            searchText = null;
            Search(typed.Trim());
        }
        else if (typed.Length < 60 && !char.IsControl(k.KeyChar)) searchText = typed + k.KeyChar;
    }

    /// <summary>Looks from a year ago to a year from now. again: the same search after a change, which keeps the old results until then.</summary>
    void Search(string text, bool again = false)
    {
        if (!again)
        {
            var from = Searching ? searchFrom : calScreen;
            Show(Screen.Agenda);
            (search, searchFrom) = (text, from);
        }
        var turn = ++searches;
        var snapshot = accounts.Select(a => (A: a, Cals: a.Cals.Where(c => c.Shown).ToList())).ToList();
        Task.Run(async () =>
        {
            var hits = new List<Ev>();
            var failed = "";
            foreach (var (a, cals) in snapshot)
                try { await foreach (var e in calendars.Events(a, cals, SearchStart, SearchEnd)) if (Matches(e, text)) hits.Add(e); }
                catch (Exception e) { failed = $"Could not search all of {a.Email}: {Why(e)}"; }
            ready.Enqueue(() =>
            {
                if (turn != searches) return;
                found = hits.Where(e => AccountOf(e.Cal) != null).OrderBy(e => e.Start).ToList();
                if (failed != "") notice = failed;
                if (again) return;
                var next = found.FindIndex(e => e.End > DateTime.Now); // start at what comes next, with the past above it
                agendaIdx = next < 0 ? Math.Max(0, found.Count - 1) : next;
            });
            dirty = true;
        });
    }

    static DateTime SearchStart => DateTime.Today.AddYears(-1);
    static DateTime SearchEnd => DateTime.Today.AddYears(1);

    /// <summary>True when every word is somewhere in the title, place, notes, organizer or guests.</summary>
    static bool Matches(Ev e, string text)
    {
        var all = string.Join("\n", e.Guests.Select(g => g.Email).Prepend(e.Organizer).Prepend(e.Notes).Prepend(e.Where).Prepend(e.Title));
        return text.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(w => all.Contains(w, StringComparison.OrdinalIgnoreCase));
    }

    static void SearchPrompt(Buf b, string typed)
    {
        b.Put(2, b.H - 1, "Search", Acc, bold: true);
        // the end of a long text is what is being typed
        var from = 0;
        while (Buf.Cells(typed[from..]) > b.W - 14) from = After(typed, from);
        b.Put(10, b.H - 1, typed[from..] + "▏", Fg, bold: true);
        if (typed == "") b.Put(13, b.H - 1, "title, place, notes or guest", Faint);
    }
}
