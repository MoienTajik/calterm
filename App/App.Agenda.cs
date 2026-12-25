using System.Text.RegularExpressions;
using Spectre.Console;
using static Calterm.Theme;

namespace Calterm;

/// <summary>The agenda screen: a list of events, with the details of the selected one beside it.</summary>
sealed partial class App
{
    const int AgendaDays = 60;

    List<Ev> agenda = new();
    int agendaIdx, agendaTop;
    Ev? Selected => agenda.ElementAtOrDefault(agendaIdx);

    void Agenda(Buf b)
    {
        agenda = found ?? events.Where(e => e.End > sel && e.Start < sel.AddDays(AgendaDays))
            .OrderBy(AgendaDay).ThenByDescending(e => e.AllDay).ThenBy(e => e.Start).ToList();
        if (focus is { } on && agenda.FindIndex(e => e.Id == on.Id && e.Cal == on.Cal) is >= 0 and var at) agendaIdx = at;
        agendaIdx = Math.Clamp(agendaIdx, 0, Math.Max(0, agenda.Count - 1));
        Chrome(b, !Searching ? "Agenda" : found == null ? "Search" : $"Search: {Cut(search!, 24)} ({found.Count})", AgendaFoot());
        const int top = 3;
        var left = SidebarOn(b.W, AgendaSidebarMin) ? SidebarW : 0;
        if (left > 0) Sidebar(b);
        if (Searching && agenda.Count == 0)
        {
            b.Put(left + 2, top, found == null ? "Searching…" : $"Nothing found for “{Cut(search!, 30)}” from a year ago to a year from now.", Dim);
            return;
        }
        if (agenda.Count == 0)
        {
            b.Put(left + 2, top, accounts.Count == 0 ? "No accounts yet. Press , and open Accounts to add one." : $"Nothing from {sel:ddd d MMM} for the next {AgendaDays} days.", Dim);
            return;
        }
        var w = b.W - left;
        var side = w >= AgendaSidebarMin - SidebarW;
        var listW = side ? w * 58 / 100 : w;
        AgendaList(b, left, top, listW, side);
        if (!side) return;
        b.VR(left + listW, 2, b.H - 4);
        Details(b, left + listW + 4, top, w - listW - 6, agenda[agendaIdx]);
    }

    /// <summary>The day an event is listed under: one that began earlier comes first.</summary>
    DateTime AgendaDay(Ev e) => e.Start < sel && !Searching ? sel : e.Start.Date;

    /// <summary>Only what concerns the selected event; the keys of the other views work here too.</summary>
    (string, string)[] AgendaFoot()
    {
        var foot = new List<(string, string)> { ("↓↑", "move") };
        if (!Searching) foot.Add(("←→", "day"));
        foot.AddRange([("/", "search"), Sep]);
        var on = Selected;
        var editable = on != null && WhyLocked(on) == null;
        if (editable && on!.Mine) foot.Add(("enter", "edit"));
        foot.Add(("c", "new"));
        if (editable) foot.Add(("x", on!.Mine ? "delete" : "remove"));
        if (editable && on!.Reply != null) foot.Add(("y", "reply"));
        if (on is { Call: not "" }) foot.Add(("j", "join"));
        if (on is { Link: not "" }) foot.Add(("o", "browser"));
        return [.. foot, Sep, ("esc", "back"), ("q", "quit")];
    }

    void AgendaList(Buf b, int x, int top, int w, bool side)
    {
        // lay out rows: a heading per day, then its events
        var rows = new List<(DateTime? Day, int Ev)>();
        DateTime? last = null;
        var selRow = 0;
        for (var i = 0; i < agenda.Count; i++)
        {
            var day = AgendaDay(agenda[i]);
            if (day != last)
            {
                if (last != null) rows.Add((null, -1));
                rows.Add((day, -1)); rows.Add((null, -1));
                last = day;
            }
            if (i == agendaIdx) selRow = rows.Count;
            rows.Add((null, i));
        }
        var bodyH = b.H - 2 - top;
        if (selRow >= agendaTop + bodyH) agendaTop = selRow - bodyH + 1;
        if (selRow < agendaTop + 2) agendaTop = Math.Max(0, selRow - 2);

        var today = DateTime.Today;
        for (var r = agendaTop; r < rows.Count && r - agendaTop < bodyH; r++)
        {
            var y = top + r - agendaTop;
            if (rows[r].Day is { } day)
            {
                var name = day == today ? "Today" : day == today.AddDays(1) ? "Tomorrow" : day.ToString("dddd");
                b.Put(x + 2, y, name, day == today ? Acc : Fg, bold: true);
                b.Put(x + 3 + name.Length, y, day.ToString(day.Year == today.Year ? "d MMM" : "d MMM yyyy"), Dim);
            }
            else if (rows[r].Ev >= 0)
            {
                var e = agenda[rows[r].Ev];
                var past = e.End < DateTime.Now;
                var on = rows[r].Ev == agendaIdx;
                if (on) b.Fill(x + 1, y, w - 3, 1, Sel);
                b.Put(x + 4, y, e.AllDay ? "all day" : Time(e.Start), past ? Faint : Dim);
                Bullet(b, x + 14, y, e);
                b.Put(x + 16, y, Cut(e.Title, side ? w - 20 : w - 36), past || e.Declined ? Faint : Fg, bold: on);
                if (!side) b.Put(x + w - 18, y, Cut(e.Cal.Name, 14), past ? Faint : Dim); // otherwise the details name it
            }
        }
    }

    void Details(Buf b, int x, int y, int w, Ev ev)
    {
        foreach (var line in Wrap(ev.Title, w).Take(2)) b.Put(x, y++, line, Fg, bold: true);
        b.Put(x, y++, ev.AllDay ? ev.Start.ToString("ddd d MMM") + " · all day" : $"{ev.Start:ddd d MMM} · {Time(ev.Start)} – {Time(ev.End)}", Dim);
        var until = ev.Start - DateTime.Now;
        if (until > TimeSpan.Zero && until < TimeSpan.FromHours(24) && !ev.AllDay)
            b.Put(x, y++, until.TotalMinutes < 60 ? $"starts in {(int)until.TotalMinutes} min" : $"starts in {(int)until.TotalHours} h", Org);
        y++;
        foreach (var (label, text) in new[] { ("Calendar", ev.Cal.Name), ("Account", AccountOf(ev.Cal)?.Email ?? ""), ("Where", ev.Where), ("From", ev.Reply != null ? ev.Organizer : "") })
        {
            if (text == "") continue;
            b.Put(x, y, label, Faint);
            b.Put(x + 11, y++, Cut(text, w - 11));
        }
        if (ev.Reply is { } mine)
        {
            b.Put(x, y, "Your reply", Faint);
            b.Put(x + 11, y++, mine != "" ? mine : ev.Cal.Writable ? "not yet, press y" : "not yet", ReplyColor(mine == "" ? "maybe" : mine));
        }
        foreach (var g in ev.Guests.Take(5))
        {
            if (g == ev.Guests[0]) b.Put(x, y, "Guests", Faint);
            var reply = g.Reply == "" ? "no reply" : g.Reply;
            b.Put(x + 11, y, Cut(g.Email, w - 11 - 10));
            b.Put(x + w - reply.Length, y++, reply, ReplyColor(g.Reply));
        }
        if (ev.Guests.Count > 5) b.Put(x + 11, y++, $"+{ev.Guests.Count - 5} more", Dim);
        if (ev.Notes != "")
        {
            b.Put(x, ++y, "NOTES", Faint, bold: true);
            y++;
            foreach (var line in Wrap(ev.Notes, w).Take(Math.Max(0, b.H - 8 - y))) b.Put(x, ++y, line, Dim);
            y++;
        }
        var link = ev.Call != "" ? ev.Call : ev.Link;
        if (link != "" && y + 3 < b.H - 2)
        {
            b.Put(x, ++y, ev.Call != "" ? "VIDEO CALL" : "LINK", Faint, bold: true);
            b.Put(x, y + 2, Cut(Regex.Replace(link, "^https?://", ""), w), Acc);
        }
    }

    static Color ReplyColor(string reply) => reply switch { "yes" => Grn, "no" => Red, "maybe" => Org, _ => Faint };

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
}
