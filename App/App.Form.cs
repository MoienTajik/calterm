using System.Globalization;
using System.Text.RegularExpressions;

namespace Calterm;

/// <summary>The event form: its fields, opening it, and its keys. The command line fills in the same form.</summary>
sealed partial class App
{
    enum F { Title, Date, Time, Length, Calendar, Repeat, Guests, Video, Where, Notes }
    static readonly string[] FieldNames = ["Title", "Date", "Time", "Length", "Calendar", "Repeat", "Guests", "Video call", "Where", "Notes"];
    static readonly string[] Repeats = ["never", "daily", "weekly", "monthly", "yearly"];

    sealed class Form
    {
        public Ev? Old;                                   // null for a new event
        public bool All;                                  // editing the whole series
        public string Id = Guid.NewGuid().ToString("N");  // the id of a new event; this format is one that Google accepts
        public string[] Text = Enumerable.Repeat("", FieldNames.Length).ToArray();
        public string[] Initial = [];
        public string?[] Locks = new string?[FieldNames.Length]; // why a field can't be changed; may be ""
        public List<(Account A, Cal C)> Cals = new();
        public int CalIdx, Repeat, Cursor;
        public bool Video, HadVideo, Leaving, Saving;
        public bool Picked;                               // the whole date or time is selected: typing replaces it
        public F Field;
        public string Error = "";

        public string this[F f] { get => Text[(int)f]; set => Text[(int)f] = value; }
        public Account Account => Cals[CalIdx].A;
        public Cal Cal => Cals[CalIdx].C;
        public bool Changed => !Text.SequenceEqual(Initial) || Repeat != 0 || Video != HadVideo;
        public bool Same(F f) => Text[(int)f] == Initial[(int)f];
        public void Lock(F f, string why = "") => Locks[(int)f] = why;
        public string? WhyLocked(F f) => Locks[(int)f];
        public bool IsLocked(F f) => WhyLocked(f) != null;
    }

    Form? form;
    Cal? lastCal; // offered first for the next new event

    (DateTime Start, DateTime End, bool AllDay)? When(Form f)
    {
        // untouched: keep the exact times, which the short text may have rounded
        if (f.Old is { } old && f.Same(F.Date) && f.Same(F.Time)) return (old.Start, old.End, old.AllDay);
        if (Parse.Dates(f[F.Date], sel) is not { } d || Parse.Time(f[F.Time]) is not { } t) return null;
        if (t.AllDay) return (d.From, d.To.AddDays(1), true);
        var start = d.From + t.Start;
        if (t.End is not { } e)
            return d.From != d.To ? null : (start, start + (f.Old is { AllDay: false } o ? o.End - o.Start : TimeSpan.FromHours(1)), false);
        var end = d.To + e;
        if (end <= start) end = end.AddDays(1);
        return (start, end, false);
    }

    // ---------------------------------------------------------------- opening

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

    void EditEvent(Ev ev)
    {
        if ((WhyLocked(ev) ?? (ev.Mine ? null : "Only the organizer can edit this event.")) is { } why) { notice = why; return; }
        if (ev.SeriesId == "") EditForm(ev, false);
        else ask = new Ask($"Edit “{ev.Title}”", "edit", ("this event", () => EditForm(ev, false)), ("all events", () => EditForm(ev, true)));
    }

    void EditForm(Ev ev, bool all)
    {
        var f = new Form { Old = ev, All = all, Cals = [(AccountOf(ev.Cal)!, ev.Cal)], Video = ev.Call != "", HadVideo = ev.Call != "" };
        // a timed event that ends the next night reads best as one date and 22:00-01:00
        var endsNextNight = ev.End <= ev.Start.AddDays(1) && ev.End.TimeOfDay <= ev.Start.TimeOfDay;
        var lastDay = ev.AllDay ? ev.End.AddDays(-1) : endsNextNight ? ev.Start : ev.End;
        f[F.Title] = ev.Title == "(no title)" ? "" : ev.Title;
        f[F.Date] = DateText(ev.Start, lastDay);
        f[F.Time] = ev.AllDay ? "all day" : Time(ev.Start) + (ev.End > ev.Start ? "-" + Time(ev.End) : "");
        f[F.Guests] = string.Join(", ", ev.Guests.Select(g => g.Email));
        f[F.Where] = ev.Where;
        f[F.Notes] = ev.Notes;

        f.Lock(F.Calendar);
        f.Lock(F.Repeat);
        if (all) f.Lock(F.Date, "the day of a series can't be changed here");
        if (all && ev.AllDay) { f.Lock(F.Time); f.Lock(F.Length); }
        if (f.HadVideo) f.Lock(F.Video);
        // saving a shortened copy, or formatted notes from this one line, would lose text
        var formatted = Regex.IsMatch(ev.Notes, @"[\r\n]|</?[a-zA-Z][^>]*>|&\w+;");
        if (ev.Notes != "" && (f.Account.Provider.ShortensNotes || formatted)) f.Lock(F.Notes, "press o in the agenda to edit these in the browser");
        OpenForm(f);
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
                do i += k.Key == ConsoleKey.UpArrow ? -1 : 1; while (i >= 0 && i < FieldNames.Length && f.IsLocked((F)i));
                if (i < 0 || i >= FieldNames.Length) return;
                Go(f, (F)i);
                return;
        }
        if (IsChoice(f.Field)) { if (Arrow(k) is not 0 and var dir) StepChoice(f, dir); return; }
        if (f.Field is F.Date or F.Time)
        {
            if (Arrow(k) is not 0 and var dir) { Step(f, dir); return; }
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

    static void Go(Form f, F field) { f.Field = field; f.Cursor = f[field].Length; f.Picked = field is F.Date or F.Time; }

    /// <summary>Fields that are chosen with ← → instead of typed.</summary>
    static bool IsChoice(F field) => field is F.Length or F.Calendar or F.Repeat or F.Video;

    void StepChoice(Form f, int dir)
    {
        switch (f.Field)
        {
            case F.Length: StepLength(f, dir); break;
            case F.Calendar: f.CalIdx = (f.CalIdx + dir + f.Cals.Count) % f.Cals.Count; break;
            case F.Repeat: f.Repeat = (f.Repeat + dir + Repeats.Length) % Repeats.Length; break;
            case F.Video: f.Video = !f.Video; break;
        }
    }

    static string DateText(DateTime from, DateTime to)
        => from.ToString("d MMM yyyy") + (to.Date > from.Date ? " to " + to.ToString("d MMM yyyy") : "");

    /// <summary>← → on a date moves it by a day; on a time by half an hour, keeping the length. Other text stays as it is.</summary>
    void Step(Form f, int dir)
    {
        if (f.Field == F.Date && Parse.Dates(f[F.Date], sel) is { } d) f[F.Date] = DateText(d.From.AddDays(dir), d.To.AddDays(dir));
        else if (f.Field == F.Time && Parse.Time(f[F.Time]) is { AllDay: false } t)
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
        if (When(f) is not { } w || Parse.Dates(f[F.Date], sel) is not { } d) return;
        if (w.AllDay) { if (d.To.AddDays(dir) >= d.From) f[F.Date] = DateText(d.From, d.To.AddDays(dir)); return; }
        var half = (w.End - w.Start).TotalMinutes / 30;
        var minutes = 30 * (dir > 0 ? Math.Floor(half) + 1 : Math.Ceiling(half) - 1);
        // a day or more is set with a date range, such as 24 to 26 dec
        if (d.From == d.To && minutes is > 0 and < 24 * 60) f[F.Time] = $"{Time(w.Start)}-{Time(w.Start.AddMinutes(minutes))}";
    }

    // the cursor moves over whole visible characters, so an emoji is one step
    static int Before(string s, int i) => StringInfo.ParseCombiningCharacters(s).LastOrDefault(p => p < i);
    static int After(string s, int i) => StringInfo.ParseCombiningCharacters(s).Append(s.Length).First(p => p > i || p == s.Length);
}
