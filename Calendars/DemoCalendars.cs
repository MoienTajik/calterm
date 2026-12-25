namespace Calterm;

/// <summary>Sample data for `calterm --demo`, so the UI can be tried with no account. Changes are gone when calterm closes.</summary>
sealed class DemoCalendars(List<Account> accounts) : ICalendars
{
    static readonly DateTime First = DateTime.Today.AddYears(-1), Last = DateTime.Today.AddYears(3);

    readonly Lock _lock = new();
    List<Ev> _all = Generate(accounts, First, Last);

    public static List<Account> Accounts() =>
    [
        new()
        {
            ProviderId = "google", Email = "alex@example.com",
            Cals =
            {
                new() { Id = "p", Name = "Personal", Hex = "#7fd99a", Writable = true },
                new() { Id = "h", Name = "Holidays", Hex = "#f2a65a" },
            },
        },
        new()
        {
            ProviderId = "outlook", Email = "alex@work.example",
            Cals =
            {
                new() { Id = "w", Name = "Work", Hex = "#6cb6ff", Writable = true },
                new() { Id = "s", Name = "Side project", Hex = "#c3a6ff", Writable = true },
            },
        },
    ];

    public Task<List<Cal>> Calendars(Account a) => Task.FromResult(a.Cals);

    public IAsyncEnumerable<Ev> Events(Account a, IEnumerable<Cal> cals, DateTime from, DateTime to)
    {
        var wanted = cals.ToHashSet();
        lock (_lock) return _all.Where(e => wanted.Contains(e.Cal) && e.Start < to && e.End > from).ToList().ToAsyncEnumerable();
    }

    public Task<Ev?> Event(Account a, Cal cal, string id)
    {
        lock (_lock) return Task.FromResult(_all.Find(e => e.Cal == cal && (e.Id == id || e.SeriesId == id)));
    }

    public Task<string> Create(Account a, Draft d, bool notify)
    {
        var repeats = d.Repeat != "never";
        lock (_lock)
            for (var i = 0; ; i++)
            {
                var start = d.Repeat switch
                {
                    "daily" => d.Start.AddDays(i), "weekly" => d.Start.AddDays(7 * i),
                    "monthly" => d.Start.AddMonths(i), "yearly" => d.Start.AddYears(i), _ => d.Start,
                };
                if (i > 0 && (!repeats || start > Last)) return Task.FromResult(d.Id);
                _all.Add(Make(d, start, i == 0 ? d.Id : $"{d.Id}_{i}", repeats ? d.Id : ""));
            }
    }

    public Task Update(Account a, Ev old, Draft d, bool all, bool notify)
    {
        Ev Change(Ev e) => all && e.SeriesId == old.SeriesId ? Make(d, e.Start.Date + d.Start.TimeOfDay, e.Id, e.SeriesId, old)
            : e.Id == old.Id ? Make(d, d.Start, e.Id, e.SeriesId, old) : e;
        lock (_lock) _all = _all.Select(Change).ToList();
        return Task.CompletedTask;
    }

    public Task Delete(Account a, Ev ev, bool all, bool notify)
    {
        lock (_lock) _all.RemoveAll(e => all ? e.SeriesId == ev.SeriesId : e.Id == ev.Id);
        return Task.CompletedTask;
    }

    public Task Reply(Account a, Ev ev, string reply, bool all)
    {
        lock (_lock) _all = _all.Select(e => e.Id == ev.Id || all && e.SeriesId == ev.SeriesId ? e with { Reply = reply } : e).ToList();
        return Task.CompletedTask;
    }

    static Ev Make(Draft d, DateTime start, string id, string seriesId, Ev? old = null)
        => new(d.Title, start, start + (d.End - d.Start), d.AllDay, d.Cal, d.Where, "https://example.com/event", d.Notes)
        {
            Id = id, SeriesId = seriesId, Call = d.Video ? "https://example.com/meet" : "",
            Guests = d.Guests.Select(g => old?.Guests.Find(o => o.Email == g) ?? new Guest(g, "")).ToList(),
        };

    public static List<Ev> Generate(List<Account> accounts, DateTime from, DateTime to)
    {
        var cals = accounts.SelectMany(a => a.Cals).ToDictionary(c => c.Id);
        var list = new List<Ev>();
        void Add(string cal, DateTime day, double start, double hours, string title, string where = "")
            => list.Add(new Ev(title, day.AddHours(start), day.AddHours(start + hours), false, cals[cal], where, "https://example.com/event", "Sample event from calterm --demo.")
            {
                Id = $"{cal}-{day:yyyyMMdd}-{title}", SeriesId = title == "Standup" ? "standup" : "",
                Call = where == "Video call" ? "https://example.com/meet" : "", Mine = title != "Planning", Organizer = title == "Planning" ? "sam@example.com" : "",
                Reply = title != "Planning" ? null : (day.DayOfYear / 5 % 3) switch { 0 => "yes", 1 => "", _ => "no" },
                Guests = title is "Design review" or "Planning" ? new() { new("sam@example.com", "yes"), new("kim@example.com", "") } : new(),
            });
        void AddAllDay(string cal, DateTime day, string title, string id)
            => list.Add(new Ev(title, day, day.AddDays(1), true, cals[cal], "", "", "") { Id = $"{id}-{day:yyyyMMdd}" });

        for (var d = from.Date; d < to; d = d.AddDays(1))
        {
            var n = d.DayOfYear;
            if (d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
            {
                Add("w", d, 9.5, 0.25, "Standup", "Video call");
                if (n % 3 == 0) Add("w", d, 13, 1, "Design review", "Video call");
                if (n % 5 == 0) Add("w", d, 10, 1.5, "Planning");
                if (n % 4 == 1) Add("s", d, 14, 2, "Ship v0.1");
                if (n % 2 == 0) Add("p", d, 18, 1, "Gym");
            }
            else if (n % 2 == 0) Add("p", d, 9, 1.5, "Long run");
            if (n % 7 == 3) Add("p", d, 19, 1.5, "Dinner with Sam", "Taberna");
            if (d.Day == 1) AddAllDay("p", d, "Rent due", "rent");
            if (d is { Month: 12, Day: 25 }) AddAllDay("h", d, "Christmas Day", "holiday");
            if (d is { Month: 1, Day: 1 }) AddAllDay("h", d, "New Year's Day", "holiday");
        }
        return list;
    }
}
