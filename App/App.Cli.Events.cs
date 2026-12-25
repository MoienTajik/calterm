using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Calterm;

/// <summary>The event commands.</summary>
sealed partial class App
{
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
            ["calendar"] = e.Cal.Name, ["account"] = a.Email, ["provider"] = a.ProviderId,
            ["where"] = e.Where, ["notes"] = e.Notes, ["url"] = e.Link, ["callUrl"] = e.Call,
            ["repeating"] = e.SeriesId != "", ["canEdit"] = e.Mine && e.Cal.Writable,
            ["organizer"] = e.Organizer == "" ? null : e.Organizer, ["invited"] = e.Reply != null, ["myReply"] = e.Reply is null or "" ? null : e.Reply,
            ["guests"] = Items(e.Guests.Select(g => new JsonObject { ["email"] = g.Email, ["reply"] = g.Reply == "" ? null : g.Reply })),
        };
    }

    static DateTime LastDay(Ev e) => e.AllDay && e.End > e.Start ? e.End.AddDays(-1) : e.End;

    string Describe(Ev e)
    {
        var time = !e.AllDay ? $"{Time(e.Start)}-{Time(e.End)}" : LastDay(e) > e.Start ? $"to {LastDay(e):d MMM}" : "all day";
        var reply = e.Reply switch { null or "yes" => "", "" => "  [no reply yet]", "no" => "  [declined]", _ => "  [maybe]" };
        return $"{e.Start:ddd d MMM yyyy}  {time,-15}  {e.Title}  ({e.Cal.Name}){reply}  {FullId(e)}";
    }

    /// <summary>The calendars meant by --calendar (name or id) and --account; all shown ones without --calendar.</summary>
    List<(Account A, Cal C)> Pick(Dictionary<string, string> opt)
    {
        if (accounts.Count == 0) throw new InvalidOperationException("No accounts yet. Run calterm account add.");
        var from = opt.TryGetValue("account", out var email) ? Named(email) : accounts;
        var cals = from.SelectMany(a => a.Cals.Select(c => (A: a, C: c))).ToList();
        if (!opt.TryGetValue("calendar", out var name)) return cals.Where(c => c.C.Shown).ToList();
        var found = cals.Where(c => c.C.Id == name || c.C.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
        return found.Count > 0 ? found : throw new InvalidOperationException($"No calendar {name}. There are: {string.Join(", ", cals.Select(c => c.C.Name))}.");
    }

    /// <summary>Learns about calendars that were added or removed. If that fails, the known ones do; the command itself reports the problem.</summary>
    async Task LoadCalendars()
    {
        async Task<(Account A, List<Cal>? Cals)> Load(Account a)
        {
            try { return (a, await calendars.Calendars(a)); } catch (Exception) { return (a, null); }
        }
        foreach (var (a, cals) in await Task.WhenAll(accounts.Select(Load)))
            if (cals != null) UpdateCalendars(a, cals);
    }

    static DateTime Day(Dictionary<string, string> opt, string name, DateTime fallback)
        => !opt.TryGetValue(name, out var text) ? fallback
            : Parse.Date(text, DateTime.Today) ?? throw new UsageException($"--{name}: not a date: {text}. Try 2026-12-24.");

    async Task<int> ListEvents(Dictionary<string, string> opt, bool json)
    {
        var search = opt.GetValueOrDefault("search");
        if (search?.Trim() == "") throw new UsageException("--search needs a text.");
        var from = Day(opt, "from", search == null ? DateTime.Today : SearchStart);
        var to = Day(opt, "to", search == null || from >= SearchEnd ? from.AddDays(6) : SearchEnd).AddDays(1);
        if (to <= from) throw new UsageException("--to is before --from.");
        await LoadCalendars();
        var cals = Pick(opt);
        var found = new List<Ev>();
        var errors = new List<JsonObject>(); // the other accounts are still worth showing
        foreach (var group in cals.GroupBy(c => c.A))
            try { await foreach (var e in calendars.Events(group.Key, group.Select(c => c.C), from, to)) found.Add(e); }
            catch (Exception e) { errors.Add(new JsonObject { ["account"] = group.Key.Email, ["provider"] = group.Key.ProviderId, ["error"] = Why(e) }); }
        if (search != null) found.RemoveAll(e => !Matches(e, search));
        found = found.OrderBy(e => e.Start).ThenByDescending(e => e.AllDay).ToList();
        if (json)
            Console.WriteLine(ToText(new JsonObject
            {
                ["from"] = from.ToString("yyyy-MM-dd"), ["to"] = to.AddDays(-1).ToString("yyyy-MM-dd"),
                ["events"] = Items(found.Select(Json)), ["errors"] = Items(errors),
            }));
        else
        {
            foreach (var e in found) Console.WriteLine(Describe(e));
            foreach (var e in errors) Console.Error.WriteLine($"{e["provider"]}:{e["account"]}: {e["error"]}");
        }
        return errors.Count > 0 ? 1 : 0;
    }

    /// <summary>Finds an event by the id that event list printed.</summary>
    async Task<(Account A, Ev Ev)> Find(string id)
    {
        var parts = id.Split(':', 2);
        var (a, c) = accounts.SelectMany(a => a.Cals.Select(c => (A: a, C: c))).FirstOrDefault(x => parts.Length == 2 && CalKey(x.A, x.C) == parts[0]);
        if (a == null) throw new InvalidOperationException($"No event with the id {id}. Use an id from calterm event list.");
        return (a, await calendars.Event(a, c, parts[1]) ?? throw new InvalidOperationException($"No event with the id {id}. It may have been deleted."));
    }

    static void CheckWritable(Account a, Cal c)
    {
        if (!c.Writable) throw new InvalidOperationException(a.CanEdit ? $"{c.Name} is a view-only calendar."
            : $"calterm can only view {a.Email}. Open calterm, press , then open Accounts and sign in again.");
    }

    static void CheckScope(Ev ev, bool all)
    {
        if (all && ev.SeriesId == "") throw new UsageException("--all is for repeating events, and this one doesn't repeat.");
        if (!all && ev.SeriesId == ev.Id && ev.Id != "")
            throw new UsageException("This id is a whole series. Add --all, or use the id of one event from calterm event list.");
    }

    static void CheckNotify(Provider p, int guests, bool notify)
    {
        if (p.AlwaysEmailsGuests && guests > 0 && !notify) throw new UsageException($"{p.Name} emails the guests on every change. Add --notify to go ahead.");
    }

    /// <summary>Creates an event, or edits the one with this id.</summary>
    async Task<int> SaveEvent(string? id, Dictionary<string, string> opt, bool json)
    {
        bool all = opt.ContainsKey("all"), notify = opt.ContainsKey("notify");
        if (id == null) await LoadCalendars();
        var f = id == null ? NewForm(opt) : await FormFor(id, opt, all);
        FillIn(f, opt);
        if (Problem(f) is { } p) throw new UsageException(p.Why);
        var a = f.Account;
        var d = MakeDraft(f);
        var guests = GuestCount(f.Old, d);
        CheckNotify(a.Provider, guests, notify);

        string saved;
        if (f.Old == null) saved = await calendars.Create(a, d, notify);
        else
        {
            await calendars.Update(a, f.Old, d, all, notify);
            saved = all ? f.Old.SeriesId : f.Old.Id;
        }

        // it is saved now: failing to read it back must not look like a failed save
        Ev? now = null;
        try { now = await calendars.Event(a, d.Cal, saved); } catch (Exception) { }
        var full = CalKey(a, d.Cal) + ":" + saved;
        if (json)
            Console.WriteLine(ToText(new JsonObject
            {
                ["event"] = now == null ? new JsonObject { ["id"] = full } : Json(now),
                ["guestsEmailed"] = notify && guests > 0,
            }));
        else Console.WriteLine((f.Old == null ? "Created  " : "Saved  ") + (now == null ? full : Describe(now)));
        return 0;
    }

    Form NewForm(Dictionary<string, string> opt)
    {
        foreach (var need in new[] { "title", "date", "time" })
            if (!opt.ContainsKey(need))
                throw new UsageException($"calterm event create needs --{need}." + (need == "time" ? " Use \"all day\" for an all-day event." : ""));
        var cals = Pick(opt);
        if (opt.TryGetValue("calendar", out var name) && cals.Count > 1)
            throw new UsageException($"Several calendars are named {name}. Add --account, or use the id from calterm account list -o json.");
        // without this, the event would quietly go to whichever account was added first
        if (opt.TryGetValue("account", out var email) && !opt.ContainsKey("calendar") && Named(email) is { Count: > 1 } same)
            throw new UsageException(Several(email, same));
        var cal = cals.Find(c => c.C.Writable);
        if (cal.C == null)
        {
            if (cals.Count > 0) CheckWritable(cals[0].A, cals[0].C);
            throw new InvalidOperationException("No calendar to add events to. Name one with --calendar.");
        }
        var f = new Form { Cals = [cal] };
        if (opt.TryGetValue("repeat", out var repeat))
            f.Repeat = Array.IndexOf(Repeats, repeat) is >= 0 and var r ? r : throw new UsageException($"--repeat: use {string.Join(", ", Repeats)}.");
        f.Initial = f.Text.ToArray();
        return f;
    }

    async Task<Form> FormFor(string id, Dictionary<string, string> opt, bool all)
    {
        if (opt.Keys.All(k => k is "all" or "notify")) throw new UsageException("Nothing to change. Add an option such as --title or --time.");
        var (a, ev) = await Find(id);
        CheckScope(ev, all);
        CheckWritable(a, ev.Cal);
        if (!ev.Mine) throw new InvalidOperationException("Only the organizer can edit this event.");
        EditForm(ev, all);
        return form!;
    }

    static void FillIn(Form f, Dictionary<string, string> opt)
    {
        foreach (var field in new[] { F.Title, F.Date, F.Time, F.Guests, F.Where, F.Notes })
        {
            var name = field.ToString().ToLowerInvariant();
            if (!opt.TryGetValue(name, out var text)) continue;
            // locked notes are fine here: the caller replaces them knowingly, instead of editing a shortened copy
            if (field != F.Notes && f.WhyLocked(field) is { } why)
                throw new UsageException($"--{name} can't be used here: {(why == "" ? "it can't be changed for a whole series" : why)}.");
            f[field] = text;
        }
        if (opt.ContainsKey("video")) f.Video = true;
    }

    async Task<int> DeleteById(string id, Dictionary<string, string> opt, bool json)
    {
        bool all = opt.ContainsKey("all"), notify = opt.ContainsKey("notify");
        var (a, ev) = await Find(id);
        CheckScope(ev, all);
        CheckWritable(a, ev.Cal);
        var guests = ev.Mine ? ev.Guests.Count : 0;
        CheckNotify(a.Provider, guests, notify);
        await calendars.Delete(a, ev, all, notify && ev.Mine);
        if (json) Console.WriteLine(ToText(new JsonObject { ["deleted"] = id, ["title"] = ev.Title, ["all"] = all, ["guestsEmailed"] = notify && guests > 0 }));
        else Console.WriteLine($"Deleted  {ev.Title}" + (all ? " (all events)" : ""));
        return 0;
    }

    async Task<int> ReplyById(string id, string reply, Dictionary<string, string> opt, bool json)
    {
        if (!Replies.Contains(reply)) throw new UsageException($"Unknown reply: {reply}. Use yes, maybe or no.");
        var all = opt.ContainsKey("all");
        var (a, ev) = await Find(id);
        CheckScope(ev, all);
        CheckWritable(a, ev.Cal);
        if (ev.Reply == null) throw new InvalidOperationException("This event is not an invitation to you.");
        await calendars.Reply(a, ev, reply, all);
        if (json) Console.WriteLine(ToText(new JsonObject { ["replied"] = id, ["title"] = ev.Title, ["reply"] = reply, ["all"] = all }));
        else Console.WriteLine($"Replied {reply}  {ev.Title}" + (all ? " (all events)" : ""));
        return 0;
    }
}
