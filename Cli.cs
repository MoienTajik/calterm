using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Calterm;

/// <summary>The commands for scripts and AI agents. They never ask anything; what they can't do is an error.</summary>
sealed partial class App
{
    const string Help = """
        calterm                      open the calendar
        calterm --demo               sample data, no account needed (also works with the commands below)

        calterm event list           [--from DATE] [--to DATE] [--calendar NAME] [--account EMAIL]
        calterm event create         --title TEXT --date DATE --time TIME
                                     [--calendar NAME] [--account EMAIL] [--repeat daily|weekly|monthly|yearly]
                                     [--guests A,B] [--video] [--where TEXT] [--notes TEXT] [--notify]
        calterm event edit ID        any of --title --date --time --guests --video --where --notes, [--all] [--notify]
        calterm event delete ID      [--all] [--notify]
        calterm account list
        calterm account add          [google|outlook]
        calterm account remove EMAIL

        -o json    print one line of JSON. Errors are {"error":"..."} on stderr. Exit code: 0 ok, 1 failed, 2 wrong usage.

        DATE       2026-12-24, 24 dec, today, tomorrow, fri. For create and edit also "24 dec to 26 dec".
        TIME       13:00-14:30, 1pm-2pm, "all day". Only a start, such as 13:00, means 1 hour, or keeps the length on edit.
        ID         the id from "event list". Times are in this computer's time zone.
        list       shows 7 days from today; --to is included. Hidden calendars are left out unless named with --calendar.
        all-day    events have dates only, and their end is the last day.
        --all      for repeating events: change or delete the whole series instead of this event only.
        --guests   replaces the guest list. --notes replaces the notes. Use "" to clear a field.
        --notify   email the guests. Without it nobody is emailed. Outlook always emails guests, so there it is required.

        """;

    // what each command accepts besides -o and --demo; a trailing = means that the option takes a value
    static readonly Dictionary<string, string[]> Commands = new()
    {
        ["event list"] = ["from=", "to=", "calendar=", "account="],
        ["event create"] = ["title=", "date=", "time=", "calendar=", "account=", "repeat=", "guests=", "video", "where=", "notes=", "notify"],
        ["event edit"] = ["title=", "date=", "time=", "guests=", "video", "where=", "notes=", "all", "notify"],
        ["event delete"] = ["all", "notify"],
        ["account list"] = [], ["account add"] = [], ["account remove"] = [],
    };

    sealed class UsageException(string message) : Exception(message);

    /// <summary>Runs a command and returns its exit code, or null when the calendar should open.</summary>
    int? Cli(string[] args)
    {
        var json = false;
        try
        {
            // look for the output format first, so that every error comes out in it
            for (var i = 0; i < args.Length; i++)
                if (args[i] is "-o" or "--output" && i + 1 < args.Length && args[i + 1] == "json" || args[i] is "-o=json" or "--output=json" or "-ojson") json = true;
            var words = new List<string>();
            var opt = new Dictionary<string, string>();
            for (var i = 0; i < args.Length; i++)
            {
                var arg = args[i];
                if (arg == "-h") arg = "--help";
                if (arg.StartsWith("-o") && arg != "-o") arg = "--output=" + arg[2..].TrimStart('=');
                if (arg == "-o") arg = "--output";
                if (!arg.StartsWith("--")) { words.Add(arg); continue; }
                var eq = arg.IndexOf('=');
                var name = eq < 0 ? arg[2..] : arg[2..eq];
                var takesValue = name == "output" || Commands.Values.Any(o => o.Contains(name + "="));
                if (!takesValue) opt[name] = eq < 0 ? "" : throw new UsageException($"--{name} takes no value.");
                else opt[name] = eq >= 0 ? arg[(eq + 1)..] : i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[++i] : throw new UsageException($"--{name} needs a value.");
            }
            if (opt.Remove("version")) { Console.WriteLine("calterm " + Build.Version); return 0; }
            if (opt.Remove("help")) { Console.Write(Help + $"\nSettings: {Paths.Config}\n"); return 0; }
            if (opt.Remove("selftest")) return Selftest();
            if (opt.Remove("output", out var format) && format is not ("json" or "text")) throw new UsageException($"Unknown output format: {format}. Use json or text.");

            demo = opt.Remove("demo");
            var command = string.Join(" ", words.Take(2));
            if (words.Count == 0)
            {
                if (json) throw new UsageException("Add a command, such as: calterm event list -o json");
                if (opt.Count > 0) throw new UsageException($"Unknown option: --{opt.Keys.First()}");
                cfg = Config.Load();
                accounts = demo ? Demo.Accounts() : Store.Load();
                return null;
            }
            if (!Commands.TryGetValue(command, out var allowed)) throw new UsageException($"Unknown command: {command}. See calterm --help");
            if (opt.Keys.FirstOrDefault(k => !allowed.Contains(k) && !allowed.Contains(k + "=")) is { } bad) throw new UsageException($"calterm {command} has no option --{bad}. See calterm --help");
            var wants = command is "event edit" or "event delete" or "account remove" ? 3 : 2;
            if (words.Count < wants) throw new UsageException($"calterm {command} needs {(command == "account remove" ? "an email address" : "an event id")}.");
            if (words.Count > wants + (command == "account add" ? 1 : 0)) throw new UsageException($"Unexpected: {words[^1]}. Put text with spaces in quotes.");
            cfg = Config.Load();
            accounts = demo ? Demo.Accounts() : Store.Load();
            var target = words.ElementAtOrDefault(2) ?? "";
            if (demo) Demo.Events(accounts, DateTime.Today, DateTime.Today); // makes the sample events, which the commands change
            return command switch
            {
                "event list" => ListEvents(opt, json).GetAwaiter().GetResult(),
                "event create" => SaveEvent(null, opt, json).GetAwaiter().GetResult(),
                "event edit" => SaveEvent(target, opt, json).GetAwaiter().GetResult(),
                "event delete" => DeleteById(target, opt, json).GetAwaiter().GetResult(),
                _ => AccountCommand(words[1], target, json),
            };
        }
        catch (Exception e)
        {
            var why = e is TaskCanceledException ? "No answer in time." : e.Message;
            Console.Error.WriteLine(json ? ToText(new JsonObject { ["error"] = why }) : why);
            return e is UsageException ? 2 : 1;
        }
    }

    /// <summary>One line of JSON with readable letters and emoji.</summary>
    static string ToText(JsonNode node)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping })) node.WriteTo(w);
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    int AccountCommand(string verb, string target, bool json)
    {
        if (verb == "add")
        {
            if (json || demo || Console.IsInputRedirected) throw new UsageException("Adding an account needs a person at the terminal: run calterm account add.");
            AddAccount(target == "" ? null : target);
            return 0;
        }
        if (verb == "remove")
        {
            if (demo) throw new InvalidOperationException("Demo accounts can't be removed.");
            Remove(accounts.Find(a => a.Email.Equals(target, StringComparison.OrdinalIgnoreCase)) ?? throw new InvalidOperationException($"No account {target}."));
            Console.WriteLine(json ? ToText(new JsonObject { ["removed"] = target }) : "Removed " + target);
            return 0;
        }
        if (!json)
            foreach (var a in accounts) Console.WriteLine($"{a.Provider,-8} {a.Email}  ({a.Cals.Count(c => c.Shown)} of {a.Cals.Count} calendars shown)");
        else
            Console.WriteLine(ToText(new JsonObject
            {
                ["accounts"] = Items(accounts.Select(a => new JsonObject
                {
                    ["provider"] = a.Provider, ["email"] = a.Email,
                    ["calendars"] = Items(a.Cals.Select(c => new JsonObject { ["name"] = c.Name, ["id"] = c.Id, ["shown"] = c.Shown, ["canEdit"] = c.Writable })),
                })),
            }));
        return 0;
    }

    static JsonArray Items(IEnumerable<JsonObject> items) => new(items.ToArray<JsonNode?>());

    // ---------------------------------------------------------------- events

    /// <summary>An event id names its calendar too, so that one id is all a caller needs to keep.</summary>
    string FullId(Ev e) => CalKey(AccountOf(e.Cal)!, e.Cal) + ":" + e.Id;
    static string CalKey(Account a, Cal c) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(a.Key + "\n" + c.Id)))[..8].ToLowerInvariant();

    JsonObject Json(Ev e)
    {
        var a = AccountOf(e.Cal)!;
        string At(DateTime t) => e.AllDay ? t.ToString("yyyy-MM-dd") : t.ToString("yyyy-MM-ddTHH:mm:sszzz");
        return new JsonObject
        {
            ["id"] = FullId(e), ["title"] = e.Title, ["start"] = At(e.Start), ["end"] = At(LastDay(e)), ["allDay"] = e.AllDay,
            ["calendar"] = e.Cal.Name, ["account"] = a.Email, ["provider"] = a.Provider,
            ["where"] = e.Where, ["notes"] = e.Notes, ["url"] = e.Link, ["callUrl"] = e.Call,
            ["repeating"] = e.SeriesId != "", ["canEdit"] = e.Mine && e.Cal.Writable,
            ["guests"] = Items(e.Guests.Select(g => new JsonObject { ["email"] = g.Email, ["reply"] = g.Reply == "" ? null : g.Reply })),
        };
    }

    static DateTime LastDay(Ev e) => e.AllDay && e.End > e.Start ? e.End.AddDays(-1) : e.End;

    string Describe(Ev e) => $"{e.Start:ddd d MMM yyyy}  " + (e.AllDay ? LastDay(e) > e.Start ? $"to {LastDay(e):d MMM}" : "all day" : $"{Time(e.Start)}-{Time(e.End)}").PadRight(15) + $"  {e.Title}  ({e.Cal.Name})  {FullId(e)}";

    /// <summary>The calendars meant by --calendar (name or id) and --account; all shown ones without --calendar.</summary>
    List<(Account A, Cal C)> Pick(Dictionary<string, string> opt)
    {
        var from = accounts.AsEnumerable();
        if (opt.TryGetValue("account", out var email))
        {
            from = accounts.Where(a => a.Email.Equals(email, StringComparison.OrdinalIgnoreCase)).ToList();
            if (!from.Any()) throw new InvalidOperationException($"No account {email}. Connected: {string.Join(", ", accounts.Select(a => a.Email))}.");
        }
        if (accounts.Count == 0) throw new InvalidOperationException("No accounts yet. Run calterm account add.");
        var cals = from.SelectMany(a => a.Cals.Select(c => (A: a, C: c))).ToList();
        if (!opt.TryGetValue("calendar", out var name)) return cals.Where(c => c.C.Shown).ToList();
        var found = cals.Where(c => c.C.Id == name || c.C.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
        return found.Count > 0 ? found : throw new InvalidOperationException($"No calendar {name}. There are: {string.Join(", ", cals.Select(c => c.C.Name))}.");
    }

    static DateTime Day(Dictionary<string, string> opt, string name, DateTime fallback)
        => !opt.TryGetValue(name, out var text) ? fallback : ParseDate(text, DateTime.Today) ?? throw new UsageException($"--{name}: not a date: {text}. Try 2026-12-24.");

    async Task<int> ListEvents(Dictionary<string, string> opt, bool json)
    {
        var from = Day(opt, "from", DateTime.Today);
        var to = Day(opt, "to", from.AddDays(6)).AddDays(1);
        if (to <= from) throw new UsageException("--to is before --from.");
        var cals = Pick(opt);
        var found = new List<Ev>();
        var errors = new List<JsonObject>(); // the other accounts are still worth showing
        if (demo) found = Demo.Events(accounts, from, to).Where(e => cals.Any(c => c.C == e.Cal)).ToList();
        else
            foreach (var group in cals.GroupBy(c => c.A))
                try
                {
                    var p = Provider.Get(group.Key.Provider);
                    var token = await p.AccessToken(group.Key, cfg);
                    foreach (var (_, c) in group) found.AddRange(await p.Events(token, c, from, to));
                }
                catch (Exception e) { errors.Add(new JsonObject { ["account"] = group.Key.Email, ["error"] = e is TaskCanceledException ? "No answer in time." : e.Message }); }
        found = found.OrderBy(e => e.Start).ThenByDescending(e => e.AllDay).ToList();
        if (json)
            Console.WriteLine(ToText(new JsonObject { ["from"] = from.ToString("yyyy-MM-dd"), ["to"] = to.AddDays(-1).ToString("yyyy-MM-dd"), ["events"] = Items(found.Select(Json)), ["errors"] = Items(errors) }));
        else
        {
            foreach (var e in found) Console.WriteLine(Describe(e));
            foreach (var e in errors) Console.Error.WriteLine($"{e["account"]}: {e["error"]}");
        }
        return errors.Count > 0 ? 1 : 0;
    }

    /// <summary>Finds an event by the id that event list printed.</summary>
    async Task<(Account A, string Token, Ev Ev)> Find(string id)
    {
        var parts = id.Split(':', 2);
        var (a, c) = accounts.SelectMany(a => a.Cals.Select(c => (A: a, C: c))).FirstOrDefault(x => parts.Length == 2 && CalKey(x.A, x.C) == parts[0]);
        if (a == null) throw new InvalidOperationException($"No event with the id {id}. Use an id from calterm event list.");
        var token = demo ? "" : await Provider.Get(a.Provider).AccessToken(a, cfg);
        return (a, token, await Fetch(a, c, token, parts[1]) ?? throw new InvalidOperationException($"No event with the id {id}. It may have been deleted."));
    }

    async Task<Ev?> Fetch(Account a, Cal c, string token, string id)
    {
        if (demo) return Demo.Events(accounts, DateTime.MinValue, DateTime.MaxValue).Find(e => e.Cal == c && (e.Id == id || e.SeriesId == id));
        try { return await Provider.Get(a.Provider).Event(token, c, id); }
        catch (HttpRequestException e) when (e.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone) { return null; }
    }

    static void CheckWritable(Account a, Cal c)
    {
        if (!c.Writable) throw new InvalidOperationException(a.CanEdit ? $"{c.Name} is a view-only calendar."
            : $"calterm can only view {a.Email}. Open calterm, press , then open Accounts and sign in again.");
    }

    static void CheckScope(Ev ev, bool all)
    {
        if (all && ev.SeriesId == "") throw new UsageException("--all is for repeating events, and this one doesn't repeat.");
        if (!all && ev.SeriesId == ev.Id && ev.Id != "") throw new UsageException("This id is a whole series. Add --all, or use the id of one event from calterm event list.");
    }

    static void CheckNotify(Account a, int guests, bool notify)
    {
        if (a.Provider == "outlook" && guests > 0 && !notify) throw new UsageException("Outlook emails the guests on every change. Add --notify to go ahead.");
    }

    async Task<int> SaveEvent(string? id, Dictionary<string, string> opt, bool json)
    {
        bool all = opt.ContainsKey("all"), notify = opt.ContainsKey("notify");
        Account a; string token; Form f;
        if (id == null)
        {
            foreach (var need in new[] { "title", "date", "time" })
                if (!opt.ContainsKey(need)) throw new UsageException($"calterm event create needs --{need}." + (need == "time" ? " Use \"all day\" for an all-day event." : ""));
            var cals = Pick(opt);
            if (opt.ContainsKey("calendar") && cals.Count > 1) throw new UsageException($"Several calendars are named {opt["calendar"]}. Add --account, or use the id from calterm account list -o json.");
            var cal = cals.Find(c => c.C.Writable);
            if (cal.C == null) { if (cals.Count > 0) CheckWritable(cals[0].A, cals[0].C); throw new InvalidOperationException("No calendar to add events to. Name one with --calendar."); }
            a = cal.A;
            f = new Form { Cals = [cal] };
            if (opt.TryGetValue("repeat", out var repeat))
                f.Repeat = Array.IndexOf(Repeats, repeat) is >= 0 and var r ? r : throw new UsageException($"--repeat: use {string.Join(", ", Repeats)}.");
            f.Initial = f.Text.ToArray();
            token = demo ? "" : await Provider.Get(a.Provider).AccessToken(a, cfg);
        }
        else
        {
            if (opt.Keys.All(k => k is "all" or "notify")) throw new UsageException("Nothing to change. Add an option such as --title or --time.");
            (a, token, var ev) = await Find(id);
            CheckScope(ev, all);
            CheckWritable(a, ev.Cal);
            if (!ev.Mine) throw new InvalidOperationException("Only the organizer can edit this event.");
            EditForm(ev, all);
            f = form!;
        }
        foreach (var (field, name) in new[] { (F.Title, "title"), (F.Date, "date"), (F.Time, "time"), (F.Guests, "guests"), (F.Where, "where"), (F.Notes, "notes") })
        {
            if (!opt.TryGetValue(name, out var text)) continue;
            // locked notes are fine here: the caller replaces them knowingly, instead of editing a shortened copy
            if (field != F.Notes && f.Locked[(int)field] is { } why) throw new UsageException($"--{name} can't be used here: " + (why == "" ? "it can't be changed for a whole series" : why) + ".");
            f[field] = text;
        }
        if (opt.ContainsKey("video")) f.Video = true;
        if (Problem(f) is { } p) throw new UsageException(p.Why);
        var d = MakeDraft(f);
        var guests = d.Guests.Union(f.Old?.Guests.Select(g => g.Email) ?? [], StringComparer.OrdinalIgnoreCase).Count();
        CheckNotify(a, guests, notify);

        var saved = f.Old == null ? d.Id : all ? f.Old.SeriesId : f.Old.Id;
        if (demo) Demo.Save(f.Old, d, all);
        else if (f.Old == null) saved = await Provider.Get(a.Provider).Create(token, d, notify);
        else await Provider.Get(a.Provider).Update(token, f.Old, d, all, notify);

        // it is saved now: failing to read it back must not look like a failed save
        Ev? now = null;
        try { now = await Fetch(a, d.Cal, token, saved); } catch (Exception) { }
        var full = CalKey(a, d.Cal) + ":" + saved;
        if (json) Console.WriteLine(ToText(new JsonObject { ["event"] = now == null ? new JsonObject { ["id"] = full } : Json(now), ["guestsEmailed"] = notify && guests > 0 }));
        else Console.WriteLine((f.Old == null ? "Created  " : "Saved  ") + (now == null ? full : Describe(now)));
        return 0;
    }

    async Task<int> DeleteById(string id, Dictionary<string, string> opt, bool json)
    {
        bool all = opt.ContainsKey("all"), notify = opt.ContainsKey("notify");
        var (a, token, ev) = await Find(id);
        CheckScope(ev, all);
        CheckWritable(a, ev.Cal);
        var guests = ev.Mine ? ev.Guests.Count : 0;
        CheckNotify(a, guests, notify);
        if (demo) Demo.Delete(ev, all); else await Provider.Get(a.Provider).Delete(token, ev, all, notify && ev.Mine);
        if (json) Console.WriteLine(ToText(new JsonObject { ["deleted"] = id, ["title"] = ev.Title, ["all"] = all, ["guestsEmailed"] = notify && guests > 0 }));
        else Console.WriteLine($"Deleted  {ev.Title}" + (all ? " (all events)" : ""));
        return 0;
    }
}
