using System.Globalization;
using System.Text.RegularExpressions;
using Calterm;
using static Calterm.Theme;

/// <summary>Creating, editing and deleting events: the form, and the questions asked in the footer.</summary>
sealed partial class App
{
    enum F { Title, Date, Time, Length, Calendar, Repeat, Guests, Video, Where, Notes }
    static readonly string[] FieldNames = ["Title", "Date", "Time", "Length", "Calendar", "Repeat", "Guests", "Video call", "Where", "Notes"];
    static readonly string[] Repeats = ["never", "daily", "weekly", "monthly", "yearly"];

    sealed class Form
    {
        public Ev? Old;                                   // null for a new event
        public bool All;                                  // editing the whole series
        public string Id = Guid.NewGuid().ToString("N");  // also a valid Google event id
        public string[] Text = Enumerable.Repeat("", FieldNames.Length).ToArray();
        public string[] Initial = [];
        public string?[] Locked = new string?[FieldNames.Length]; // why a field can't be changed
        public List<(Account A, Cal C)> Cals = new();
        public int CalIdx, Repeat, Cursor;
        public bool Video, HadVideo, Leaving, Saving;
        public bool Picked;                               // the whole date or time is selected: typing replaces it
        public F Field;
        public string Error = "";
        public bool Changed => !Text.SequenceEqual(Initial) || Repeat != 0 || Video != HadVideo;
        public bool Same(F f) => Text[(int)f] == Initial[(int)f];
        public string this[F f] { get => Text[(int)f]; set => Text[(int)f] = value; }
    }

    /// <summary>A question in the footer: ← → picks an option if there are several, enter confirms, esc drops it.</summary>
    record Ask(string Text, string Verb, params (string Label, Action Do)[] Options)
    {
        public int Pick;
        public readonly long Opened = Environment.TickCount64;
    }

    Form? form;
    Ask? ask;
    Cal? lastCal;          // offered first for the next new event
    string notice = "";    // one-line message in the footer until the next key
    string? focusId;       // event to select in the agenda once it has synced
    volatile bool busy;    // a change is on its way to the provider
    volatile Action? done; // what to do when it is through; runs on the UI thread

    // ---------------------------------------------------------------- reading what was typed

    /// <summary>One date, or "24 dec to 26 dec". To is the last day, included.</summary>
    public static (DateTime From, DateTime To)? ParseDates(string text, DateTime near)
    {
        var parts = Regex.Split(text.Trim(), @"\s+to\s+", RegexOptions.IgnoreCase);
        if (parts.Length > 2 || ParseDate(parts[^1], near) is not { } to) return null;
        if (parts.Length == 1) return (to, to);
        return ParseDate(parts[0], to) is { } from && from <= to ? (from, to) : null;
    }

    /// <summary>Reads 13, 13:30, 1330, 1pm, 13-14:30, 1-2:30pm and "all day". End is null when only a start was typed.</summary>
    public static (bool AllDay, TimeSpan Start, TimeSpan? End)? ParseTime(string text)
    {
        text = text.Trim().ToLowerInvariant();
        if (text is "all day" or "allday") return (true, default, null);
        const string one = @"(\d{1,2})(?:[:.]?(\d{2}))?\s*(am|pm)?";
        var m = Regex.Match(text, $@"^{one}(?:\s*(?:-|–|to)\s*{one})?$");
        if (!m.Success) return null;
        TimeSpan? At(int g, string half)
        {
            int h = int.Parse(m.Groups[g].Value, CultureInfo.InvariantCulture), min = m.Groups[g + 1].Success ? int.Parse(m.Groups[g + 1].Value, CultureInfo.InvariantCulture) : 0;
            if (min > 59 || h > 24 || (h == 24 && min > 0) || (half != "" && (h < 1 || h > 12))) return null;
            if (half != "") h = h % 12 + (half == "pm" ? 12 : 0);
            return new TimeSpan(h % 24, min, 0);
        }
        string half1 = m.Groups[3].Value, half2 = m.Groups[6].Value;
        if (!m.Groups[4].Success) return At(1, half1) is { } only ? (false, only, null) : null;
        if (At(4, half2) is not { } end) return null;
        var start = At(1, half1);
        if (half1 == "" && half2 != "") // 1-2:30pm means 1pm, but 11-1pm means 11am
        {
            start = At(1, half2);
            if (start >= end) start = At(1, half2 == "pm" ? "am" : "pm");
        }
        return start is { } s ? (false, s, end) : null;
    }

    /// <summary>The guest list, or the first entry that isn't an email address.</summary>
    static (List<string> Emails, string? Bad) ParseGuests(string text)
    {
        var list = text.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return (list, list.Find(g => !Regex.IsMatch(g, @"^[^@\s]+@[^@\s]+\.[^@\s.]+$")));
    }

    (DateTime Start, DateTime End, bool AllDay)? When(Form f)
    {
        // untouched: keep the exact times, which the short text may have rounded
        if (f.Old is { } old && f.Same(F.Date) && f.Same(F.Time)) return (old.Start, old.End, old.AllDay);
        if (ParseDates(f[F.Date], sel) is not { } d || ParseTime(f[F.Time]) is not { } t) return null;
        if (t.AllDay) return (d.From, d.To.AddDays(1), true);
        var start = d.From + t.Start;
        if (t.End is not { } e)
            return d.From != d.To ? null : (start, start + (f.Old is { AllDay: false } o ? o.End - o.Start : TimeSpan.FromHours(1)), false);
        var end = d.To + e;
        if (end <= start) end = end.AddDays(1);
        return (start, end, false);
    }

    // ---------------------------------------------------------------- opening

    Account? AccountOf(Cal c) => accounts.Find(a => a.Cals.Contains(c));

    void NewEvent()
    {
        var cals = accounts.SelectMany(a => a.Cals.Where(c => c.Writable && c.Shown).Select(c => (a, c))).ToList();
        if (cals.Count == 0)
        {
            notice = accounts.Count == 0 ? "Add an account first: press , and open Accounts."
                : accounts.Any(a => a.CanEdit) ? "All calendars you can edit are hidden. Press , and open Accounts to show one."
                : "calterm can only view your calendars. Press , and open Accounts to sign in again.";
            return;
        }
        var from = sel == DateTime.Today ? sel.AddHours(Math.Min(23, DateTime.Now.Hour + 1)) : sel.AddHours(9);
        form = new Form { Cals = cals, CalIdx = Math.Max(0, cals.FindIndex(c => c.c == lastCal)) };
        form[F.Date] = DateText(sel, sel);
        form[F.Time] = $"{Time(from)}-{Time(from.AddHours(1))}";
        OpenForm(form);
    }

    /// <summary>Why this event can't be changed here, or null.</summary>
    string? WhyLocked(Ev ev) => ev.Cal.Writable ? null
        : AccountOf(ev.Cal)?.CanEdit == true ? $"{ev.Cal.Name} is a view-only calendar."
        : "calterm can only view this account. Press , and open Accounts to sign in again.";

    void EditEvent(Ev ev)
    {
        if ((WhyLocked(ev) ?? (ev.Mine ? null : "Only the organizer can edit this event.")) is { } why) { notice = why; return; }
        if (ev.SeriesId == "") EditForm(ev, false);
        else ask = new Ask($"Edit “{ev.Title}”", "edit", ("this event", () => EditForm(ev, false)), ("all events", () => EditForm(ev, true)));
    }

    void EditForm(Ev ev, bool all)
    {
        var outlook = AccountOf(ev.Cal)?.Provider == "outlook";
        var f = new Form { Old = ev, All = all, Cals = [(AccountOf(ev.Cal)!, ev.Cal)], Video = ev.Call != "", HadVideo = ev.Call != "" };
        // a timed event that ends the next night reads best as one date and 22:00-01:00
        var lastDay = ev.AllDay ? ev.End.AddDays(-1) : ev.End <= ev.Start.AddDays(1) && ev.End.TimeOfDay <= ev.Start.TimeOfDay ? ev.Start : ev.End;
        f[F.Title] = ev.Title == "(no title)" ? "" : ev.Title;
        f[F.Date] = DateText(ev.Start, lastDay);
        f[F.Time] = ev.AllDay ? "all day" : Time(ev.Start) + (ev.End > ev.Start ? "-" + Time(ev.End) : "");
        f[F.Guests] = string.Join(", ", ev.Guests.Select(g => g.Email));
        f[F.Where] = ev.Where;
        f[F.Notes] = ev.Notes;
        f.Locked[(int)F.Calendar] = "";
        f.Locked[(int)F.Repeat] = "";
        if (all) f.Locked[(int)F.Date] = "the day of a series can't be changed here";
        if (all && ev.AllDay) f.Locked[(int)F.Time] = f.Locked[(int)F.Length] = "";
        if (f.HadVideo) f.Locked[(int)F.Video] = "";
        // Outlook only sends a preview of the notes, and one line can't hold formatting: saving either would lose text
        if (ev.Notes != "" && (outlook || Regex.IsMatch(ev.Notes, @"[\r\n]|</?[a-zA-Z][^>]*>|&\w+;"))) f.Locked[(int)F.Notes] = "press o in the agenda to edit these in the browser";
        OpenForm(f);
    }

    static string DateText(DateTime from, DateTime to) => from.ToString("d MMM yyyy") + (to.Date > from.Date ? " to " + to.ToString("d MMM yyyy") : "");

    /// <summary>← → on a date moves it by a day; on a time by half an hour, keeping the length. Other text stays as it is.</summary>
    void Step(Form f, int dir)
    {
        if (f.Field == F.Date && ParseDates(f[F.Date], sel) is { } d) f[F.Date] = DateText(d.From.AddDays(dir), d.To.AddDays(dir));
        else if (f.Field == F.Time && ParseTime(f[F.Time]) is { AllDay: false } t)
        {
            string Shift(TimeSpan at) => Time(DateTime.Today.AddDays(1) + at + TimeSpan.FromMinutes(30 * dir));
            f[F.Time] = Shift(t.Start) + (t.End is { } end ? "-" + Shift(end) : "");
        }
        else return;
        Go(f, f.Field);
    }

    /// <summary>← → on Length moves the end to the next half hour of length, or by a day for an all-day event.</summary>
    void StepLength(Form f, int dir)
    {
        if (When(f) is not { } w || ParseDates(f[F.Date], sel) is not { } d) return;
        if (w.AllDay) { if (d.To.AddDays(dir) >= d.From) f[F.Date] = DateText(d.From, d.To.AddDays(dir)); return; }
        var half = (w.End - w.Start).TotalMinutes / 30;
        var minutes = 30 * (dir > 0 ? Math.Floor(half) + 1 : Math.Ceiling(half) - 1);
        // a day or more is set with a date range, such as 24 to 26 dec
        if (d.From == d.To && minutes is > 0 and < 24 * 60) f[F.Time] = $"{Time(w.Start)}-{Time(w.Start.AddMinutes(minutes))}";
    }

    void OpenForm(Form f)
    {
        f.Initial = f.Text.ToArray();
        f.Cursor = f[F.Title].Length;
        form = f;
        screen = Screen.Form;
    }

    void CloseForm() { form = null; screen = calScreen; }

    // ---------------------------------------------------------------- keys

    void AskKey(ConsoleKeyInfo k, Ask a)
    {
        var step = k.Key switch { ConsoleKey.LeftArrow => -1, ConsoleKey.RightArrow => 1, _ => 0 };
        a.Pick = (a.Pick + step + a.Options.Length) % a.Options.Length;
        if (k.Key == ConsoleKey.Escape) ask = null;
        // a double press or a pasted line break must not confirm a question nobody has seen yet
        else if (k.Key == ConsoleKey.Enter && Environment.TickCount64 - a.Opened > 250) { ask = null; a.Options[a.Pick].Do(); } // Do may ask the next question
    }

    void FormKey(ConsoleKeyInfo k, Form f)
    {
        if (f.Saving) return;
        if (k.Key == ConsoleKey.Escape)
        {
            if (f.Changed && !f.Leaving) { f.Leaving = true; f.Error = ""; return; }
            CloseForm();
            return;
        }
        f.Leaving = false;
        f.Error = "";
        var text = f[f.Field];
        switch (k.Key)
        {
            case ConsoleKey.Enter: Submit(f); return;
            case ConsoleKey.UpArrow or ConsoleKey.DownArrow:
                var i = (int)f.Field;
                do i += k.Key == ConsoleKey.UpArrow ? -1 : 1; while (i >= 0 && i < f.Locked.Length && f.Locked[i] != null);
                if (i < 0 || i >= f.Locked.Length) return;
                Go(f, (F)i);
                return;
        }
        if (f.Field is F.Length or F.Calendar or F.Repeat or F.Video)
        {
            var step = k.Key switch { ConsoleKey.LeftArrow => -1, ConsoleKey.RightArrow => 1, _ => 0 };
            if (step == 0) return;
            if (f.Field == F.Length) StepLength(f, step);
            else if (f.Field == F.Calendar) f.CalIdx = (f.CalIdx + step + f.Cals.Count) % f.Cals.Count;
            else if (f.Field == F.Repeat) f.Repeat = (f.Repeat + step + Repeats.Length) % Repeats.Length;
            else f.Video = !f.Video;
            return;
        }
        if (f.Field is F.Date or F.Time)
        {
            if (k.Key is ConsoleKey.LeftArrow or ConsoleKey.RightArrow) { Step(f, k.Key == ConsoleKey.LeftArrow ? -1 : 1); return; }
            if (k.Key is ConsoleKey.Home or ConsoleKey.End) return;
            if (f.Picked && (k.Key is ConsoleKey.Backspace or ConsoleKey.Delete || !char.IsControl(k.KeyChar))) { f[f.Field] = text = ""; f.Cursor = 0; }
            f.Picked = false;
        }
        switch (k.Key)
        {
            case ConsoleKey.LeftArrow: f.Cursor = Before(text, f.Cursor); break;
            case ConsoleKey.RightArrow: f.Cursor = After(text, f.Cursor); break;
            case ConsoleKey.Home: f.Cursor = 0; break;
            case ConsoleKey.End: f.Cursor = text.Length; break;
            case ConsoleKey.Backspace:
                var from = Before(text, f.Cursor);
                f[f.Field] = text.Remove(from, f.Cursor - from);
                f.Cursor = from;
                break;
            case ConsoleKey.Delete: f[f.Field] = text.Remove(f.Cursor, After(text, f.Cursor) - f.Cursor); break;
            default:
                if (char.IsControl(k.KeyChar) || (k.Modifiers & (ConsoleModifiers.Control | ConsoleModifiers.Alt)) != 0 || text.Length >= 2000) break;
                f[f.Field] = text.Insert(f.Cursor, k.KeyChar.ToString());
                f.Cursor++;
                break;
        }
    }

    // the cursor moves over whole visible characters, so an emoji is one step
    static int Before(string s, int i) => StringInfo.ParseCombiningCharacters(s).LastOrDefault(p => p < i);
    static int After(string s, int i) => StringInfo.ParseCombiningCharacters(s).Append(s.Length).First(p => p > i || p == s.Length);

    static void Go(Form f, F field) { f.Field = field; f.Cursor = f[field].Length; f.Picked = field is F.Date or F.Time; }

    // ---------------------------------------------------------------- saving and deleting

    /// <summary>The first thing that stops this form from being saved, or null.</summary>
    (F Field, string Why)? Problem(Form f)
    {
        if (f[F.Title].Trim() == "" && (f.Old == null || !f.Same(F.Title))) return (F.Title, "Add a title.");
        if (f.Old == null || !f.Same(F.Date) || !f.Same(F.Time))
        {
            if (ParseDates(f[F.Date], sel) == null) return (F.Date, "Date: try 24 dec, tomorrow, or 24 dec to 26 dec.");
            if (ParseTime(f[F.Time]) is not { } t) return (F.Time, "Time: try 13, 13-14:30, 1pm-2pm or all day.");
            if (When(f) is not { } w) return (F.Time, "Add an end time, such as 9-17.");
            if (f.All && t.AllDay) return (F.Time, "A whole series can't be changed to all day here.");
            if (f.All && w.Start.Date != f.Old!.Start.Date) return (F.Date, "The day of a series can't be changed here.");
        }
        if (!f.Same(F.Guests) && ParseGuests(f[F.Guests]).Bad is { } bad) return (F.Guests, $"Guests: {bad} is not an email address.");
        return null;
    }

    Draft MakeDraft(Form f)
    {
        var w = When(f)!.Value;
        string Keep(F field, string old) => f.Old != null && f.Same(field) ? old : f[field].Trim();
        return new Draft(f.Id, Keep(F.Title, f.Old?.Title ?? ""), w.Start, w.End, w.AllDay, f.Cals[f.CalIdx].C, Keep(F.Where, f.Old?.Where ?? ""), Keep(F.Notes, f.Old?.Notes ?? ""),
            f.Old != null && f.Same(F.Guests) ? f.Old.Guests.Select(g => g.Email).ToList() : ParseGuests(f[F.Guests]).Emails, f.Video, Repeats[f.Repeat]);
    }

    void Submit(Form f)
    {
        if (busy) { f.Error = "The last change is still being saved."; return; }
        if (Problem(f) is { } p) { if (f.Locked[(int)p.Field] == null) Go(f, p.Field); f.Error = p.Why; return; }
        if (f.Old != null && !f.Changed) { CloseForm(); return; }
        var d = MakeDraft(f);
        var account = f.Cals[f.CalIdx].A;
        var guests = d.Guests.Union(f.Old?.Guests.Select(g => g.Email) ?? [], StringComparer.OrdinalIgnoreCase).Count();
        var what = f.Old == null ? $"Create “{d.Title}”" : f.All ? $"Save changes to all “{f.Old.Title}” events" : $"Save changes to “{f.Old.Title}”";
        ask = guests == 0 ? new Ask(what + "?", f.Old == null ? "create" : "save", ("", () => Save(f, d, account, false)))
            : GuestAsk(what + "?", f.Old == null ? "create" : "save", account, guests, notify => Save(f, d, account, notify));
    }

    /// <summary>Asks whether to email the guests. Not emailing comes first: an email can't be taken back.</summary>
    static Ask GuestAsk(string text, string verb, Account a, int guests, Action<bool> go)
    {
        var email = guests == 1 ? "email 1 guest" : $"email {guests} guests";
        return a.Provider == "outlook" ? new Ask(text, verb, ("Outlook will " + email, () => go(true)))
            : new Ask(text, verb, ("don't email guests", () => go(false)), (email, () => go(true)));
    }

    void Save(Form f, Draft d, Account a, bool notify)
    {
        f.Saving = true;
        Run(async () =>
        {
            if (demo) { Demo.Save(f.Old, d, f.All); return; }
            var p = Provider.Get(a.Provider);
            var token = await p.AccessToken(a, cfg);
            if (f.Old == null) await p.Create(token, d, notify);
            else await p.Update(token, f.Old, d, f.All, notify);
        }, () =>
        {
            CloseForm();
            if (f.Old == null) lastCal = d.Cal;
            // stay where the user was if the event is already in view
            if (calScreen != Screen.Agenda || d.Start.Date < sel || d.Start.Date >= sel.AddDays(60)) sel = d.Start.Date;
            focusId = f.Old?.Id ?? d.Id;
            Sync(force: true);
        }, why => { f.Saving = false; f.Error = "Not saved: " + why; });
    }

    void DeleteEvent(Ev ev)
    {
        if (WhyLocked(ev) is { } why) { notice = why; return; }
        var a = AccountOf(ev.Cal)!;
        void Go(bool all, bool notify) => Run(async () =>
        {
            if (demo) { Demo.Delete(ev, all); return; }
            var p = Provider.Get(a.Provider);
            await p.Delete(await p.AccessToken(a, cfg), ev, all, notify);
        }, () =>
        {
            events = events.Where(e => e.Cal != ev.Cal || (all ? e.SeriesId != ev.SeriesId : e.Id != ev.Id)).ToList();
            Sync(force: true);
        }, e => notice = "Not deleted: " + e);

        // the last answer is also the confirmation, so there is always exactly one question more than there are choices
        void Confirm(bool all)
        {
            if (ev.Mine && ev.Guests.Count > 0) ask = GuestAsk($"Delete “{ev.Title}”?", "delete", a, ev.Guests.Count, notify => Go(all, notify));
            else Go(all, false);
        }
        var what = ev.Mine ? $"Delete “{ev.Title}”" : $"Remove “{ev.Title}” from your calendar";
        if (ev.SeriesId != "") ask = new Ask(what + "?", ev.Mine ? "delete" : "remove", ("this event", () => Confirm(false)), ("all events", () => Confirm(true)));
        else if (ev.Mine && ev.Guests.Count > 0) Confirm(false);
        else ask = new Ask(what + "?", ev.Mine ? "delete" : "remove", ("", () => Go(false, false)));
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

    // ---------------------------------------------------------------- drawing

    static string Length(TimeSpan t) => string.Join(" ", new[] { t.Days > 0 ? $"{t.Days} d" : "", t.Hours > 0 ? $"{t.Hours} h" : "", t.Minutes > 0 ? $"{t.Minutes} min" : "" }.Where(s => s != ""));

    /// <summary>What calterm understood from a field, and whether it can be saved.</summary>
    (string Text, bool Ok) Hint(Form f, F field)
    {
        if (f.Locked[(int)field] is { Length: > 0 } why) return (why, true);
        switch (field)
        {
            case F.Date:
                if (ParseDates(f[F.Date], sel) is not { } d) return ("not a date", false);
                return (d.From == d.To ? d.From.ToString("ddd d MMM yyyy") : $"{d.From:ddd d MMM} – {d.To:ddd d MMM yyyy}", true);
            case F.Time:
                if (ParseTime(f[F.Time]) is not { } t) return ("not a time", false);
                if (t.AllDay) return ("no set time", true);
                if (When(f) is not { } w) return ParseDates(f[F.Date], sel) == null ? ("", true) : ("add an end time", false);
                return ($"{Time(w.Start)} – {Time(w.End)}" + (w.End.Date == w.Start.Date.AddDays(1) ? ", ends next day" : ""), true);
            case F.Calendar: return (f.Cals[f.CalIdx].A.Email, true);
            case F.Guests when f[F.Guests].Trim() != "":
                var (emails, bad) = ParseGuests(f[F.Guests]);
                return bad != null ? ("not an email yet", false) : (emails.Count == 1 ? "1 guest" : $"{emails.Count} guests", true);
            case F.Video when f.Video && f.Locked[(int)F.Video] == null: return (f.Cals[f.CalIdx].A.Provider == "google" ? "adds a Google Meet link" : "adds a Teams link", true);
        }
        return ("", true);
    }

    void FormView(Buf b)
    {
        var f = form!;
        var choice = f.Field is F.Date or F.Time or F.Length or F.Calendar or F.Repeat or F.Video;
        Chrome(b, f.Old == null ? "New event" : f.All ? "Edit all events" : "Edit event",
            ("↓↑", "field"), ("←→", choice ? "change" : "cursor"), Sep, ("enter", "save"), Sep, ("esc", "cancel"));
        var gap = b.H >= 26 ? 2 : 1;
        const int X = 17;
        for (var i = 0; i < FieldNames.Length; i++)
        {
            var field = (F)i;
            var y = 3 + (gap - 1) + i * gap;
            var on = field == f.Field;
            var locked = f.Locked[i] != null;
            if (on) b.Fill(1, y, b.W - 2, 1, Sel);
            b.Put(3, y, FieldNames[i], on ? Fg : Dim, bold: on);

            var (hint, ok) = Hint(f, field);
            var room = b.W - X - 3;
            var hintW = hint == "" ? 0 : Math.Min(Buf.Cells(hint), room / 2);
            var textW = room - (hintW == 0 ? 0 : hintW + 3);
            int used;
            if (field is F.Length or F.Calendar or F.Repeat or F.Video)
            {
                var value = field == F.Calendar ? Cut(f.Cals[f.CalIdx].C.Name, textW - 4)
                    : field == F.Length ? (When(f) is { } w ? (w.End > w.Start ? Length(w.End - w.Start) : "0 min") : "–")
                    : field == F.Video ? (f.Video ? "on" : "off")
                    : f.Old == null ? Repeats[f.Repeat] : f.Old.SeriesId == "" ? "never" : f.All ? "repeating" : "repeating, this event only";
                var x = X;
                if (field == F.Calendar) { b.Put(x, y, "●", Dot(f.Cals[f.CalIdx].C.Color)); x += 2; }
                b.Put(x, y, value, locked ? Faint : Acc, bold: on);
                used = x - X + Buf.Cells(value);
                if (on) { b.Put(X - 2, y, "‹", Dim); b.Put(X + used + 1, y, "›", Dim); }
            }
            else if (!on)
            {
                var text = Cut(locked ? string.Join(" ", Wrap(f.Text[i], 200).Take(1)) : f.Text[i], textW);
                b.Put(X, y, text, locked ? Faint : Fg);
                used = Buf.Cells(text);
            }
            else
            {
                // scroll so that the cursor stays in view
                var glyphs = StringInfo.ParseCombiningCharacters(f.Text[i]);
                var from = 0;
                while (Buf.Cells(f.Text[i][from..f.Cursor]) > textW - 2) from = After(f.Text[i], from);
                used = 0;
                foreach (var g in glyphs.Where(g => g >= from))
                {
                    var ch = f.Text[i][g..After(f.Text[i], g)];
                    if (used + Buf.Cells(ch) >= textW) break;
                    if (g == f.Cursor) b.Put(X + used, y, ch, Ink, Acc, true);
                    else b.Put(X + used, y, ch, Fg);
                    used += Buf.Cells(ch);
                }
                if (field is F.Date or F.Time) { b.Put(X - 2, y, "‹", Dim); b.Put(X + used + 1, y, "›", Dim); }
                if (f.Picked && used > 0) b.Put(X, y, Cut(f.Text[i], textW), Ink, Acc, true);
                else if (f.Cursor == f.Text[i].Length) b.Put(X + used, y, " ", Ink, Acc);
            }
            var hx = Math.Min(X + Math.Max(used, 24) + 3, b.W - 2 - hintW);
            b.Put(hx, y, Cut(hint, hintW), !ok ? Org : field is F.Date or F.Time && !locked ? Grn : Faint);
        }
        var (note, color) = f.Saving ? ("Saving…", Acc) : f.Leaving ? ("Press esc again to discard your changes.", Org) : f.Error != "" ? (f.Error, Org)
            : f.Field == F.Date ? ("Type fri, 24 dec or 24 to 26 dec. ←→ moves it a day.", Dim)
            : f.Field == F.Time ? ("Type 13-14:30, 1pm or all day. ←→ moves it 30 min.", Dim)
            : f.Field == F.Length ? ("←→ makes it longer or shorter.", Dim) : ("", Dim);
        b.Put(3, b.H - 3, Cut(note, b.W - 5), color);
    }

    // ---------------------------------------------------------------- self-check

    void EventSelftest(Action<bool, string> check, DateTime d)
    {
        void T(string text, string? want) => check((ParseTime(text) is not { } t ? null : t.AllDay ? "all" : $"{t.Start:hh\\:mm}" + (t.End is { } e ? $"-{e:hh\\:mm}" : "")) == want, $"time '{text}'");
        T("13", "13:00"); T("1330", "13:30"); T("9.15", "09:15"); T("1pm", "13:00"); T("12am", "00:00"); T("12pm", "12:00"); T("13-14:30", "13:00-14:30");
        T("1-2:30pm", "13:00-14:30"); T("11-1pm", "11:00-13:00"); T("2:00pm-3:00pm", "14:00-15:00"); T("9 to 17", "09:00-17:00"); T("22-24", "22:00-00:00"); T("All day", "all");
        T("", null); T("25", null); T("13:75", null); T("13pm", null); T("0am", null); T("24:30", null); T("lunch", null); T("9-", null); T("9-25", null);
        check(ParseDates("24 to 26 dec", d) == (new DateTime(2026, 12, 24), new DateTime(2026, 12, 26)), "date range");
        check(ParseDates("26 dec to 24 dec", d) == null && ParseDates("24 dec to", d) == null, "bad date range");
        check(ParseGuests("a@b.co, C@d.org a@b.co") is { Bad: null, Emails.Count: 2 } && ParseGuests("a@b.co bob").Bad == "bob" && ParseGuests("").Emails.Count == 0, "guest list");

        // the form reads back the event it was opened with, whatever its shape and the clock setting
        var cal = accounts[0].Cals[0];
        Ev E(DateTime s, DateTime e, bool all = false) => new("Old", s, e, all, cal, "Here", "", "Note") { Id = "x", Guests = { new("a@b.co", "yes"), new("b@b.co", "") } };
        foreach (var clock in new[] { "24h", "12h" })
        {
            cfg = new Config(); cfg.Put("general.time_format", clock);
            foreach (var e in new[] { E(d.AddHours(9), d.AddHours(10.5)), E(d.AddHours(22), d.AddHours(25)), E(d.AddHours(9), d.AddHours(33)), E(d.AddHours(9), d.AddDays(2).AddHours(17)), E(d.AddHours(9), d.AddHours(9)), E(d.AddHours(20), d.AddHours(24)), E(d, d.AddDays(1), true), E(d, d.AddDays(3), true) })
            {
                EditForm(e, false);
                form!.Initial = form.Initial.Select(_ => "?").ToArray(); // as if every field had been retyped
                check(When(form) == (e.Start, e.End, e.AllDay), $"form round trip {clock} {e.Start:s} {e.End:s}: {form[F.Date]} | {form[F.Time]} -> {When(form)}");
            }
        }

        var old = E(d.AddHours(9), d.AddHours(10));
        var same = new Draft("id1", "Old", old.Start, old.End, false, cal, "Here", "Note", ["a@b.co", "b@b.co"], false, "never");
        check(Google.Body(same, old, false).Count == 0 && Outlook.Body(same, old, false).Count == 0 && !Provider.GuestsChanged(old, same), "nothing changed, nothing sent");
        check(Google.Body(same with { Title = "New" }, old, false).ToJsonString() == """{"summary":"New"}""", "google sends only the change");
        check(Outlook.Body(same with { Where = "" }, old, false).ToJsonString() == """{"location":{"displayName":""}}""", "outlook sends only the change");
        check(Google.Body(same with { Start = d, End = d.AddDays(1), AllDay = true }, old, false).ToJsonString()
            == """{"start":{"date":"2026-12-23","dateTime":null},"end":{"date":"2026-12-24","dateTime":null}}""", "google timed to all day");
        var g = Google.Body(same with { Repeat = "weekly", Video = true }, null, false).ToJsonString();
        check(g.Contains("\"dateTime\":\"2026-12-23T09:00:00\"") && g.Contains("RRULE:FREQ=WEEKLY") && g.Contains("hangoutsMeet") && g.Contains("""[{"email":"a@b.co"},{"email":"b@b.co"}]"""), "google new event " + g);
        var o = Outlook.Body(same with { Repeat = "yearly", Video = true }, null, false).ToJsonString();
        check(o.Contains("\"absoluteYearly\"") && o.Contains("\"month\":12") && o.Contains("\"isOnlineMeeting\":true") && o.Contains("""{"emailAddress":{"address":"a@b.co"},"type":"required"}"""), "outlook new event " + o);
        var now = System.Text.Json.JsonDocument.Parse("""[{"email":"me@b.co","self":true},{"email":"a@b.co","responseStatus":"accepted"},{"email":"b@b.co"}]""").RootElement;
        check(Provider.MergeGuests(now, old, same with { Guests = ["a@b.co", "c@b.co"] }, x => x.GetProperty("email").GetString()!, x => new() { ["email"] = x }).ToJsonString()
            == """[{"email":"me@b.co","self":true},{"email":"a@b.co","responseStatus":"accepted"},{"email":"c@b.co"}]""", "guest changes keep the other replies");
        // the series began in summer: it must move to 11:00 on its own clock, not by a fixed UTC offset
        var zone = TimeZoneInfo.Local.HasIanaId ? TimeZoneInfo.Local.Id : "UTC";
        var first = new DateTime(2026, 7, 1, 9, 0, 0);
        check(Provider.SeriesTime(new DateTimeOffset(first), zone, old, same with { Start = d.AddHours(11), End = d.AddHours(12) }) == (first.AddHours(2), first.AddHours(3)), "series time");

        cfg = new Config();
        foreach (var (w, h) in new[] { (60, 16), (80, 24), (120, 37), (200, 60) })
            foreach (var field in Enum.GetValues<F>())
            {
                EditForm(old, false); Go(form!, field); FormView(new Buf(w, h));
            }
        form![F.Title] = "a👩🏻‍⚕️b"; Go(form, F.Title);
        check(Before(form[F.Title], form.Cursor) == form[F.Title].Length - 1 && Before(form[F.Title], form[F.Title].Length - 1) == 1 && After(form[F.Title], 1) == form[F.Title].Length - 1, "cursor steps over a whole emoji");
        EditForm(E(d.AddDays(8).AddHours(23), d.AddDays(8).AddHours(24)), false);
        Go(form!, F.Date); Step(form, 1); Go(form, F.Time); Step(form, 1);
        check(form[F.Date] == "1 Jan 2027" && form[F.Time] == "23:30-00:30", $"arrows change date and time: {form[F.Date]} {form[F.Time]}");
        Step(form, 1); Step(form, -1); check(form[F.Time] == "23:30-00:30", "arrows wrap at midnight");
        void L(DateTime from, DateTime to, bool all, int dir, string date, string time)
        {
            EditForm(E(from, to, all), false); StepLength(form!, dir);
            check(form![F.Date] == date && form[F.Time] == time, $"length: {form[F.Date]} {form[F.Time]}");
        }
        L(d.AddHours(13), d.AddHours(14), false, 1, "23 Dec 2026", "13:00-14:30");
        L(d.AddHours(13), d.AddHours(13.75), false, 1, "23 Dec 2026", "13:00-14:00");
        L(d.AddHours(13), d.AddHours(13.75), false, -1, "23 Dec 2026", "13:00-13:30");
        L(d.AddHours(13), d.AddHours(13.5), false, -1, "23 Dec 2026", "13:00-13:30");
        L(d.AddHours(23), d.AddHours(24), false, 1, "23 Dec 2026", "23:00-00:30");
        L(d, d.AddDays(1), true, 1, "23 Dec 2026 to 24 Dec 2026", "all day");
        L(d, d.AddDays(1), true, -1, "23 Dec 2026", "all day");
        form = null; ask = null; screen = Screen.Month;
    }
}
