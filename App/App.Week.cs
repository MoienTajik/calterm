using static Calterm.Theme;

namespace Calterm;

/// <summary>The week and day screens.</summary>
sealed partial class App
{
    int hourTop; // the hour in the first row

    void Week(Buf b, List<DateTime> days)
    {
        var fit = Math.Max(1, (b.W - 8) / 10);
        if (days.Count > fit) days = days.Skip(Math.Clamp(days.IndexOf(sel) - fit / 2, 0, days.Count - fit)).Take(fit).ToList(); // narrow: days around the selection
        var single = days.Count == 1;
        Chrome(b, single ? sel.ToString("ddd d MMMM yyyy") : $"{days[0]:d MMM} – {days[^1]:d MMM yyyy}",
            ("←→", "day"), ("↓↑", "scroll"), ("n p", "week"), ("t", "today"), ("g", "go to date"), Sep,
            ("c", "new"), ("enter", "open"), ("m w d a", "view"), Sep, ("r", "sync"), (",", "settings"), ("q", "quit"));
        const int X = 8, top = 7;
        var cw = (b.W - X) / days.Count;
        var rows = b.H - 2 - top;
        hourTop = Math.Clamp(hourTop, 0, Math.Max(0, 24 - rows / 2));
        var today = DateTime.Today;

        b.Put(1, 5, "all", Faint);
        b.HR(X, 6, cw * days.Count - 1);
        for (var i = 0; i * 2 < rows && hourTop + i < 24; i++)
            b.Put(1, top + i * 2, Time(today.AddHours(hourTop + i)).PadLeft(5), Faint);

        for (var di = 0; di < days.Count; di++)
        {
            var d = days[di];
            var x = X + di * cw;
            var label = d.ToString("ddd d");
            if (d == today) b.Put(x, 3, $" {label} ", Ink, Acc, true);
            else b.Put(x + 1, 3, label, d == sel ? Acc : IsWeekend(d) ? Faint : Dim, bold: d == sel);
            if (d == sel && !single) b.Put(x + 1, 4, new string('─', label.Length), Acc);

            var evs = On(d);
            var allDay = evs.Where(e => e.AllDay || e.Start < d && e.End >= d.AddDays(1)).ToList();
            if (allDay.Count > 0)
            {
                var title = allDay.Count > 1 ? $"{allDay[0].Title} +{allDay.Count - 1}" : allDay[0].Title;
                b.Put(x, 5, Buf.Pad(" " + Cut(title, cw - 3), cw - 1), OnCal, allDay[0].Cal.Color, true);
            }

            // ponytail: overlapping events paint over each other; split the column if that bites.
            var origin = d.AddHours(hourTop);
            foreach (var e in evs.Except(allDay))
            {
                var y0 = top + (int)Math.Floor((e.Start - origin).TotalMinutes / 30);
                var y1 = Math.Max(y0 + 1, top + (int)Math.Ceiling((e.End - origin).TotalMinutes / 30));
                if (y1 <= top || y0 >= top + rows) continue;
                var color = b.BgAt(x, y0 - 1) is { } above && above.Equals(e.Cal.Color) ? Darker(e.Cal.Color) : e.Cal.Color;
                b.Fill(x, Math.Max(y0, top), cw - 1, Math.Min(y1, top + rows) - Math.Max(y0, top), color);
                if (y0 >= top) b.Put(x, y0, " " + Cut(e.Title, cw - 3), OnCal, bold: true);
                if (y1 - y0 > 1 && y0 + 1 >= top && y0 + 1 < top + rows) b.Put(x, y0 + 1, " " + Cut($"{Time(e.Start)} – {Time(e.End)}", cw - 3), OnCal);
            }
            if (d == today)
            {
                var ny = top + (int)((DateTime.Now - origin).TotalMinutes / 30);
                if (ny >= top && ny < top + rows)
                {
                    b.Put(1, ny, Time(DateTime.Now).PadLeft(5), Red, bold: true);
                    for (var i = 0; i < cw - 1; i++) if (b.BgAt(x + i, ny) == null) b.Put(x + i, ny, "━", Red);
                }
            }
        }
    }
}
