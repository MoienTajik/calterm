namespace Calterm;

/// <summary>Saving and deleting events, with the questions that come first.</summary>
sealed partial class App
{
    (string Id, Cal Cal)? focus; // event to select in the agenda once it has synced. Two accounts can have the same event, with the same id.

    /// <summary>Why this event can't be changed here, or null.</summary>
    string? WhyLocked(Ev ev) => ev.Cal.Writable ? null
        : AccountOf(ev.Cal)?.CanEdit == true ? $"{ev.Cal.Name} is a view-only calendar."
        : "calterm can only view this account. Press , and open Accounts to sign in again.";

    /// <summary>The first thing that stops this form from being saved, or null.</summary>
    (F Field, string Why)? Problem(Form f)
    {
        if (f[F.Title].Trim() == "" && (f.Old == null || !f.Same(F.Title))) return (F.Title, "Add a title.");
        if (f.Old == null || !f.Same(F.Date) || !f.Same(F.Time))
        {
            if (Parse.Dates(f[F.Date], sel) == null) return (F.Date, "Date: try 24 dec, tomorrow, or 24 dec to 26 dec.");
            if (Parse.Time(f[F.Time]) is not { } t) return (F.Time, "Time: try 13, 13-14:30, 1pm-2pm or all day.");
            if (When(f) is not { } w) return (F.Time, "Add an end time, such as 9-17.");
            if (f.All && t.AllDay) return (F.Time, "A whole series can't be changed to all day here.");
            if (f.All && w.Start.Date != f.Old!.Start.Date) return (F.Date, "The day of a series can't be changed here.");
        }
        if (!f.Same(F.Guests) && Parse.Guests(f[F.Guests]).Bad is { } bad) return (F.Guests, $"Guests: {bad} is not an email address.");
        return null;
    }

    /// <summary>What to save. Fields that weren't touched keep the exact text of the event.</summary>
    Draft MakeDraft(Form f)
    {
        var w = When(f)!.Value;
        string Text(F field, string? old) => old != null && f.Same(field) ? old : f[field].Trim();
        var guests = f.Old != null && f.Same(F.Guests) ? f.Old.Guests.Select(g => g.Email).ToList() : Parse.Guests(f[F.Guests]).Emails;
        return new Draft(f.Id, Text(F.Title, f.Old?.Title), w.Start, w.End, w.AllDay, f.Cal,
            Text(F.Where, f.Old?.Where), Text(F.Notes, f.Old?.Notes), guests, f.Video, Repeats[f.Repeat]);
    }

    /// <summary>How many people a change concerns: the guests before and after it.</summary>
    static int GuestCount(Ev? old, Draft d) => d.Guests.Union(old?.Guests.Select(g => g.Email) ?? [], StringComparer.OrdinalIgnoreCase).Count();

    void Submit(Form f)
    {
        if (busy) { f.Error = "The last change is still being saved."; return; }
        if (Problem(f) is { } p) { if (!f.IsLocked(p.Field)) Go(f, p.Field); f.Error = p.Why; return; }
        if (f.Old != null && !f.Changed) { CloseForm(); return; }
        var d = MakeDraft(f);
        var guests = GuestCount(f.Old, d);
        var verb = f.Old == null ? "create" : "save";
        var what = f.Old == null ? $"Create “{d.Title}”?" : f.All ? $"Save changes to all “{f.Old.Title}” events?" : $"Save changes to “{f.Old.Title}”?";
        ask = guests == 0 ? new Ask(what, verb, ("", () => Save(f, d, false)))
            : GuestAsk(what, verb, f.Account.Provider, guests, notify => Save(f, d, notify));
    }

    /// <summary>Asks whether to email the guests. Not emailing comes first: an email can't be taken back.</summary>
    static Ask GuestAsk(string text, string verb, Provider p, int guests, Action<bool> go)
    {
        var email = guests == 1 ? "email 1 guest" : $"email {guests} guests";
        return p.AlwaysEmailsGuests ? new Ask(text, verb, ($"{p.Name} will {email}", () => go(true)))
            : new Ask(text, verb, ("don't email guests", () => go(false)), (email, () => go(true)));
    }

    void Save(Form f, Draft d, bool notify)
    {
        f.Saving = true;
        Run(() => f.Old == null ? calendars.Create(f.Account, d, notify) : calendars.Update(f.Account, f.Old, d, f.All, notify), () =>
        {
            CloseForm();
            if (f.Old == null) { lastCal = d.Cal; EndSearch(); }
            // stay where the user was if the event is already in view
            if (calScreen != Screen.Agenda || d.Start.Date < sel || d.Start.Date >= sel.AddDays(AgendaDays)) sel = d.Start.Date;
            focus = (f.Old?.Id ?? d.Id, d.Cal);
            Reload();
        }, why => { f.Saving = false; f.Error = "Not saved: " + why; });
    }

    /// <summary>Loads everything on screen again after a change.</summary>
    void Reload()
    {
        Sync(force: true);
        if (search != null) Search(search, again: true);
    }

    void ReplyTo(Ev ev)
    {
        if (ev.Reply == null) { notice = ev.Mine ? "This is your own event, not an invitation." : "You are not on the guest list of this event."; return; }
        if (WhyLocked(ev) is { } why) { notice = why; return; }
        var a = AccountOf(ev.Cal)!;
        void Go(string reply, bool all) => Run(() => calendars.Reply(a, ev, reply, all),
            () => { focus = (ev.Id, ev.Cal); Reload(); }, e => notice = "Reply not sent: " + e);
        void Choose(bool all) => ask = new Ask($"Your reply to “{ev.Title}”", "send", Replies.Select(r => (r, (Action)(() => Go(r, all)))).ToArray());
        if (ev.SeriesId == "") Choose(false);
        else ask = new Ask($"Reply to “{ev.Title}”", "next", ("this event", () => Choose(false)), ("all events", () => Choose(true)));
    }

    static readonly string[] Replies = ["yes", "maybe", "no"];

    void DeleteEvent(Ev ev)
    {
        if (WhyLocked(ev) is { } why) { notice = why; return; }
        var a = AccountOf(ev.Cal)!;
        void Go(bool all, bool notify) => Run(() => calendars.Delete(a, ev, all, notify), () =>
        {
            bool Stays(Ev e) => e.Cal != ev.Cal || (all ? e.SeriesId != ev.SeriesId : e.Id != ev.Id);
            events = events.Where(Stays).ToList();
            found = found?.Where(Stays).ToList();
            Reload();
        }, e => notice = "Not deleted: " + e);

        // the last answer is also the confirmation, so there is always exactly one question more than there are choices
        void Confirm(bool all)
        {
            if (ev.Mine && ev.Guests.Count > 0) ask = GuestAsk($"Delete “{ev.Title}”?", "delete", a.Provider, ev.Guests.Count, notify => Go(all, notify));
            else Go(all, false);
        }
        var verb = ev.Mine ? "delete" : "remove";
        var what = ev.Mine ? $"Delete “{ev.Title}”?" : $"Remove “{ev.Title}” from your calendar?";
        if (ev.SeriesId != "") ask = new Ask(what, verb, ("this event", () => Confirm(false)), ("all events", () => Confirm(true)));
        else if (ev.Mine && ev.Guests.Count > 0) Confirm(false);
        else ask = new Ask(what, verb, ("", () => Go(false, false)));
    }
}
