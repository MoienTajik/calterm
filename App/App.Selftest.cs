using System.Globalization;
using System.Text.Json;
using static Calterm.Theme;

namespace Calterm;

/// <summary>The checks behind --selftest. They touch no account.</summary>
sealed partial class App
{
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
        demo = true; accounts = DemoCalendars.Accounts(); cfg = new Config(); sel = d;
        events = DemoCalendars.Generate(accounts, d.AddMonths(-1), d.AddMonths(2)).OrderBy(e => e.Start).ToList();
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
        void Date(string text, string? want) => Check(Parse.Date(text, d)?.ToString("yyyy-MM-dd") == want, $"go to '{text}'");
        Date("24", "2026-12-24"); Date("24 dec", "2026-12-24"); Date("24DEC", "2026-12-24"); Date("dec 24", "2026-12-24");
        Date("24/12", "2026-12-24"); Date("2026-12-24", "2026-12-24"); Date("24.12.2027", "2027-12-24"); Date("5 january 2027", "2027-01-05");
        Date("3 jan", "2027-01-03"); Date("nov", "2026-11-01"); Date("march 2028", "2028-03-01"); Date("29 feb 2028", "2028-02-29");
        Date("", null); Date("32", null); Date("0", null); Date("31 feb", null); Date("hello", null); Date("1 1 0001", null);
        Date("today", DateTime.Today.ToString("yyyy-MM-dd")); Date("Tomorrow", DateTime.Today.AddDays(1).ToString("yyyy-MM-dd"));
        Check(Parse.Date("fri", d) is { DayOfWeek: DayOfWeek.Friday } fri && fri >= DateTime.Today && fri < DateTime.Today.AddDays(7), "go to a weekday");
        if (Environment.GetEnvironmentVariable("CALTERM_GOOGLE_CLIENT_ID") == null)
        {
            var (google, own) = (new Google(), new Config());
            Check(google.ClientId(own) == Build.GoogleClientId && google.ClientSecret(own) == Build.GoogleClientSecret, "built-in client");
            own.Put("google.client_id", "own");
            Check(google.ClientId(own) == "own" && google.ClientSecret(own) != Build.GoogleClientSecret | Build.GoogleClientSecret == "", "own client");
        }
        if (Environment.GetEnvironmentVariable("CALTERM_OUTLOOK_CLIENT_ID") == null)
        {
            var (outlook, own) = (new Outlook(), new Config());
            Check(outlook.ClientId(own) == Build.OutlookClientId, "built-in Outlook client");
            own.Put("outlook.client_id", "own");
            Check(outlook.ClientId(own) == "own", "own Outlook client");
        }
        Check(TimeZoneInfo.FindSystemTimeZoneById(EventChanges.Zone).GetUtcOffset(d) == TimeZoneInfo.Local.GetUtcOffset(d), "time zone name");
        if (File.Exists("/etc/localtime") && Environment.GetEnvironmentVariable("TZ") is null or "" && File.ResolveLinkTarget("/etc/localtime", false) is { } link)
            Check(link.FullName.EndsWith("/" + EventChanges.Zone), "time zone name as in the system settings");
        if (!OperatingSystem.IsMacOS()) // there it would write to the real Keychain
        {
            Secrets.Set("selftest", "a"); Secrets.Set("selftest", "tökén");
            Check(Secrets.Get("selftest") == "tökén", "stored sign-in");
            Secrets.Delete("selftest"); Check(Secrets.Get("selftest") == null, "deleted sign-in");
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
        Console.WriteLine("selftest ok" + (Build.GoogleClientId != "" && Build.GoogleClientSecret != "" ? ", built-in Google client" : "")
            + (Build.OutlookClientId != "" ? ", built-in Outlook client" : ""));
        return 0;
    }

    void EventSelftest(Action<bool, string> check, DateTime d)
    {
        void T(string text, string? want) => check((Parse.Time(text) is not { } t ? null : t.AllDay ? "all" : $"{t.Start:hh\\:mm}" + (t.End is { } e ? $"-{e:hh\\:mm}" : "")) == want, $"time '{text}'");
        T("13", "13:00"); T("1330", "13:30"); T("9.15", "09:15"); T("1pm", "13:00"); T("12am", "00:00"); T("12pm", "12:00"); T("13-14:30", "13:00-14:30");
        T("1-2:30pm", "13:00-14:30"); T("11-1pm", "11:00-13:00"); T("2:00pm-3:00pm", "14:00-15:00"); T("9 to 17", "09:00-17:00"); T("22-24", "22:00-00:00"); T("All day", "all");
        T("", null); T("25", null); T("13:75", null); T("13pm", null); T("0am", null); T("24:30", null); T("lunch", null); T("9-", null); T("9-25", null);
        check(Parse.Dates("24 to 26 dec", d) == (new DateTime(2026, 12, 24), new DateTime(2026, 12, 26)), "date range");
        check(Parse.Dates("26 dec to 24 dec", d) == null && Parse.Dates("24 dec to", d) == null, "bad date range");
        check(Parse.Guests("a@b.co, C@d.org a@b.co") is { Bad: null, Emails.Count: 2 } && Parse.Guests("a@b.co bob").Bad == "bob" && Parse.Guests("").Emails.Count == 0, "guest list");

        // the form reads back the event it was opened with, whatever its shape and the clock setting
        var cal = accounts[0].Cals[0];
        Ev E(DateTime s, DateTime e, bool all = false) => new("Old", s, e, all, cal, "Here", "", "Note") { Id = "x", Guests = { new("a@b.co", "yes"), new("b@b.co", "") } };
        foreach (var clock in new[] { "24h", "12h" })
        {
            cfg = new Config(); cfg.Put("general.time_format", clock);
            Ev[] shapes =
            [
                E(d.AddHours(9), d.AddHours(10.5)), E(d.AddHours(22), d.AddHours(25)), E(d.AddHours(9), d.AddHours(33)),
                E(d.AddHours(9), d.AddDays(2).AddHours(17)), E(d.AddHours(9), d.AddHours(9)), E(d.AddHours(20), d.AddHours(24)),
                E(d, d.AddDays(1), true), E(d, d.AddDays(3), true),
            ];
            foreach (var e in shapes)
            {
                EditForm(e, false);
                form!.Initial = form.Initial.Select(_ => "?").ToArray(); // as if every field had been retyped
                check(When(form) == (e.Start, e.End, e.AllDay), $"form round trip {clock} {e.Start:s} {e.End:s}: {form[F.Date]} | {form[F.Time]} -> {When(form)}");
            }
        }

        var old = E(d.AddHours(9), d.AddHours(10));
        var same = new Draft("id1", "Old", old.Start, old.End, false, cal, "Here", "Note", ["a@b.co", "b@b.co"], false, "never");
        check(Google.Body(same, old, false).Count == 0 && Outlook.Body(same, old, false).Count == 0 && !EventChanges.GuestsChanged(old, same), "nothing changed, nothing sent");
        check(Google.Body(same with { Title = "New" }, old, false).ToJsonString() == """{"summary":"New"}""", "google sends only the change");
        check(Outlook.Body(same with { Where = "" }, old, false).ToJsonString() == """{"location":{"displayName":""}}""", "outlook sends only the change");
        check(Google.Body(same with { Start = d, End = d.AddDays(1), AllDay = true }, old, false).ToJsonString()
            == """{"start":{"date":"2026-12-23","dateTime":null},"end":{"date":"2026-12-24","dateTime":null}}""", "google timed to all day");
        var g = Google.Body(same with { Repeat = "weekly", Video = true }, null, false).ToJsonString();
        check(g.Contains("\"dateTime\":\"2026-12-23T09:00:00\"") && g.Contains("RRULE:FREQ=WEEKLY") && g.Contains("hangoutsMeet") && g.Contains("""[{"email":"a@b.co"},{"email":"b@b.co"}]"""), "google new event " + g);
        var o = Outlook.Body(same with { Repeat = "yearly", Video = true }, null, false).ToJsonString();
        check(o.Contains("\"absoluteYearly\"") && o.Contains("\"month\":12") && o.Contains("\"isOnlineMeeting\":true") && o.Contains("""{"emailAddress":{"address":"a@b.co"},"type":"required"}"""), "outlook new event " + o);
        var now = JsonDocument.Parse("""[{"email":"me@b.co","self":true},{"email":"a@b.co","responseStatus":"accepted"},{"email":"b@b.co"}]""").RootElement;
        check(EventChanges.MergeGuests(now.EnumerateArray(), old, same with { Guests = ["a@b.co", "c@b.co"] }, x => x.GetProperty("email").GetString()!, x => new() { ["email"] = x }).ToJsonString()
            == """[{"email":"me@b.co","self":true},{"email":"a@b.co","responseStatus":"accepted"},{"email":"c@b.co"}]""", "guest changes keep the other replies");
        // the series began in summer: it must move to 11:00 on its own clock, not by a fixed UTC offset
        var zone = TimeZoneInfo.Local.HasIanaId ? TimeZoneInfo.Local.Id : "UTC";
        var first = new DateTime(2026, 7, 1, 9, 0, 0);
        check(EventChanges.SeriesTime(new DateTimeOffset(first), zone, old, same with { Start = d.AddHours(11), End = d.AddHours(12) }) == (first.AddHours(2), first.AddHours(3)), "series time");

        var before = accounts;
        accounts = [new Account { ProviderId = "google", Email = "me@b.co" }, new Account { ProviderId = "outlook", Email = "me@b.co" }];
        check(Named("ME@b.co").Count == 2 && Named("outlook:me@b.co") is [{ ProviderId: "outlook" }], "accounts with the same address");
        accounts = before;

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
