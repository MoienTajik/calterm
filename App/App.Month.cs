using System.Globalization;
using static Calterm.Theme;

namespace Calterm;

/// <summary>The month screen: sidebar, grid, and the events of the selected day below it.</summary>
sealed partial class App
{
    const int SidebarMin = 100; // columns needed before the month view has room for the sidebar

    static readonly (string, string)[] Nav =
    [
        ("←↓↑→", "move"), ("n p", "month"), ("t", "today"), ("g", "go to date"), Sep,
        ("c", "new"), ("enter", "open"), ("m w d a", "view"), ("b", "sidebar"), Sep,
        ("r", "sync"), (",", "settings"), ("q", "quit"),
    ];

    void Month(Buf b)
    {
        var startDay = cfg.Int("general.month_start_day", 1);
        var (from, to) = Period(sel, startDay);
        Chrome(b, startDay == 1 ? from.ToString("MMMM yyyy") : $"{from:d MMM} – {to.AddDays(-1):d MMM yyyy}", Nav);
        var weeks = new List<DateTime>();
        for (var d = WeekStart(from); d < to; d = d.AddDays(7)) weeks.Add(d);

        var side = b.W >= SidebarMin && cfg.Bool("general.sidebar");
        var weekNumbers = cfg.Bool("general.week_numbers");
        if (side) Sidebar(b);

        const int top = 4;
        var left = side ? 28 : weekNumbers ? 4 : 1;
        var cols = WeekDays(weeks[0]).Select(d => (d - weeks[0]).Days).ToList();
        var colW = (b.W - left) / cols.Count;
        var gridW = colW * cols.Count - 1;
        // short windows: shrink the selected-day strip before the weeks lose their event lines
        var detail = (b.H - 2 - 6 - top) / weeks.Count >= 3 ? 6 : 3;
        var weekH = Math.Max(2, (b.H - 2 - detail - top) / weeks.Count);

        for (var i = 0; i < cols.Count; i++)
        {
            var d = weeks[0].AddDays(cols[i]);
            b.Put(left + i * colW + 1, 3, d.ToString("ddd"), IsWeekend(d) ? Faint : Dim);
        }
        for (var w = 0; w < weeks.Count; w++)
        {
            var y = top + w * weekH;
            b.HR(left, y, gridW);
            if (weekNumbers) b.Put(left - 2, y + 1, $"{ISOWeek.GetWeekOfYear(weeks[w].AddDays(3)),2}", Faint);
            for (var i = 0; i < cols.Count; i++)
            {
                var d = weeks[w].AddDays(cols[i]);
                DayCell(b, left + i * colW, y + 1, colW, weekH, d, inside: d >= from && d < to);
            }
        }
        DayStrip(b, left, top + weeks.Count * weekH, gridW);
    }

    /// <summary>One day of the grid. w and h include the line on its right and top.</summary>
    void DayCell(Buf b, int x, int y, int w, int h, DateTime d, bool inside)
    {
        if (d == sel) b.Fill(x, y, w - 1, h - 1, Sel);
        if (d == DateTime.Today) b.Put(x, y, $" {d.Day} ", Ink, Acc, true);
        else b.Put(x + 1, y, d.Day.ToString(), !inside ? Line : d == sel ? Acc : IsWeekend(d) ? Faint : Fg, bold: d == sel);
        if (!inside) return;

        var evs = On(d);
        var lines = h - 2;
        var shown = evs.Count <= lines ? evs.Count : lines == 1 ? 1 : Math.Max(0, lines - 1);
        if (lines == 0) // no room for titles: one dot per event beside the date
            for (var i = 0; i < Math.Min(evs.Count, 3); i++) b.Put(x + 4 + i, y, "●", Dot(evs[i].Cal.Color));
        else if (lines == 1 && evs.Count > 1) b.Put(x + w - 4, y, $"+{evs.Count - 1}", Dim);
        for (var i = 0; i < shown; i++)
            if (evs[i].AllDay) b.Put(x, y + 1 + i, Buf.Pad(" " + Cut(evs[i].Title, w - 3), w - 1), OnCal, evs[i].Cal.Color, true);
            else
            {
                b.Put(x + 1, y + 1 + i, "●", Dot(evs[i].Cal.Color));
                b.Put(x + 3, y + 1 + i, Cut(evs[i].Title, w - 4));
            }
        if (evs.Count > shown && lines > 1) b.Put(x + 3, y + lines, $"+{evs.Count - shown} more", Dim);
    }

    /// <summary>The events of the selected day, below the grid.</summary>
    void DayStrip(Buf b, int x, int y, int w)
    {
        if (y + 1 >= b.H - 2) return; // no room
        b.HR(x, y, w);
        var evs = On(sel);
        b.Put(x + 1, y + 1, sel.ToString("ddd d MMM"), Fg, bold: true);
        b.Put(x + 13, y + 1, (sel == DateTime.Today ? "today · " : "") + (evs.Count == 1 ? "1 event" : $"{evs.Count} events"), Dim);
        // titles take what they need, up to 60%; the location gets the rest
        var titleW = Math.Min(evs.Select(e => Buf.Cells(e.Title)).DefaultIfEmpty(0).Max(), (w - 21) * 6 / 10);
        for (var i = 0; i < evs.Count && y + 3 + i < b.H - 2; i++)
        {
            var e = evs[i];
            b.Put(x + 1, y + 3 + i, e.AllDay ? "all day" : $"{Time(e.Start)} – {Time(e.End)}", Dim);
            b.Put(x + 19, y + 3 + i, "●", Dot(e.Cal.Color));
            b.Put(x + 21, y + 3 + i, Cut(e.Title, titleW));
            b.Put(x + 21 + titleW + 3, y + 3 + i, Cut(e.Where, w - 21 - titleW - 3), Dim);
        }
    }

    /// <summary>The accounts with their calendars, and the next events at the bottom.</summary>
    void Sidebar(Buf b)
    {
        var upNext = events.Where(e => e.End > DateTime.Now).Take(3).ToList();
        var listEnd = b.H - 3 - (upNext.Count > 0 ? upNext.Count + 3 : 0);
        b.Put(2, 3, "CALENDARS", Faint, bold: true);
        var y = 4;
        foreach (var a in accounts)
        {
            if (y + 2 > listEnd) break;
            b.Put(2, ++y, Cut(a.Email, 22), a.Error == null ? Dim : Org);
            b.Put(0, y, "▌", a.Provider.Color);
            foreach (var c in a.Cals)
            {
                if (++y > listEnd) break;
                b.Put(0, y, "▌", a.Provider.Color);
                b.Put(2, y, c.Shown ? "●" : "○", c.Shown ? Dot(c.Color) : Faint);
                b.Put(4, y, Cut(c.Name, 20), c.Shown ? Fg : Faint);
            }
            y++;
        }
        if (accounts.Count == 0) b.Put(2, y + 1, "Press , to add one", Dim);
        if (upNext.Count > 0)
        {
            y = b.H - 3 - upNext.Count - 1;
            b.Put(2, y - 1, "UP NEXT", Faint, bold: true);
            foreach (var e in upNext)
            {
                b.Put(2, ++y, e.Start.Date != DateTime.Today ? e.Start.ToString("ddd") : e.AllDay ? "today" : Time(e.Start), Dim);
                b.Put(8, y, "●", Dot(e.Cal.Color));
                b.Put(10, y, Cut(e.Title, 14));
            }
        }
        b.VR(25, 2, b.H - 4);
    }
}
