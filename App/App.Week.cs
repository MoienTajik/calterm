using static Calterm.Theme;

namespace Calterm;

/// <summary>The week and day screens.</summary>
sealed partial class App
{
    int hourTop; // the hour in the first row

    void Week(Buf b, List<DateTime> days)
    {
        var side = SidebarOn(b.W, days.Count > 1 ? WeekSidebarMin : SidebarMin);
        var left = side ? SidebarW : 0;
        var fit = Math.Max(1, (b.W - left - 8) / 10);
        if (days.Count > fit) days = days.Skip(Math.Clamp(days.IndexOf(sel) - fit / 2, 0, days.Count - fit)).Take(fit).ToList(); // narrow: days around the selection
        var single = days.Count == 1;
        Chrome(b, single ? sel.ToString("ddd d MMMM yyyy") : $"{days[0]:d MMM} – {days[^1]:d MMM yyyy}",
            ("←→", "day"), ("↓↑", "scroll"), ("n p", "week"), ("t", "today"), ("g", "go to date"), ("/", "search"), Sep,
            ("c", "new"), ("enter", "open"), ("m w d a", "view"), ("b", "sidebar"), Sep, ("r", "sync"), (",", "settings"), ("q", "quit"));
        if (side) Sidebar(b);
        const int top = 7;
        var X = left + 8;
        var cw = (b.W - X) / days.Count;
        var rows = b.H - 2 - top;
        hourTop = Math.Clamp(hourTop, 0, Math.Max(0, 24 - rows / 2));
        var today = DateTime.Today;

        b.Put(left + 1, 5, "all", Faint);
        b.HR(X, 6, cw * days.Count - 1);
        for (var i = 0; i * 2 < rows && hourTop + i < 24; i++)
            b.Put(left + 1, top + i * 2, Time(today.AddHours(hourTop + i)).PadLeft(5), Faint);

        for (var di = 0; di < days.Count; di++)
        {
            var d = days[di];
            var x = X + di * cw;
            var label = d.ToString("ddd d");
            if (d == today) b.Put(x, 3, $" {label} ", Ink, Acc, true);
            else b.Put(x + 1, 3, label, d == sel ? Acc : IsWeekend(d) ? Faint : Dim, bold: d == sel);
            if (d == sel && !single) b.Put(x + 1, 4, new string('─', label.Length), Acc);

            var evs = On(d);
            var allDay = evs.Where(e => e.AllDay || e.Start < d && e.End >= d.AddDays(1)).OrderBy(e => e.Declined).ToList();
            if (allDay.Count > 0)
            {
                var plain = allDay[0].Declined;
                var title = allDay.Count > 1 ? $"{allDay[0].Title} +{allDay.Count - 1}" : allDay[0].Title;
                b.Put(x, 5, Buf.Pad(" " + Cut(title, cw - 3), cw - 1), plain ? Dim : OnCal, plain ? Sel : allDay[0].Cal.Color, !plain);
            }

            var origin = d.AddHours(hourTop);
            var blocks = evs.Except(allDay).Select(e =>
            {
                var y0 = top + (int)Math.Floor((e.Start - origin).TotalMinutes / 30);
                return new Block(e, y0, Math.Max(y0 + 1, top + (int)Math.Ceiling((e.End - origin).TotalMinutes / 30)));
            });
            foreach (var group in Overlaps(blocks)) Group(b, x, cw, top, top + rows, group);
            if (d == today)
            {
                var ny = top + (int)((DateTime.Now - origin).TotalMinutes / 30);
                if (ny >= top && ny < top + rows)
                {
                    b.Put(left + 1, ny, Time(DateTime.Now).PadLeft(5), Red, bold: true);
                    for (var i = 0; i < cw - 1; i++) if (b.BgAt(x + i, ny) == null) b.Put(x + i, ny, "━", Red);
                }
            }
        }
    }

    /// <summary>An event in the hour grid, from row Y0 up to Y1. Lane is its place beside the events it shares rows with.</summary>
    record Block(Ev Ev, int Y0, int Y1) { public int Lane; }

    /// <summary>Splits a day into groups of events that share rows, and gives each event in a group a lane of its own.</summary>
    static List<List<Block>> Overlaps(IEnumerable<Block> blocks)
    {
        var groups = new List<List<Block>>();
        var ends = new List<int>(); // the row where each lane of the last group is free again
        foreach (var block in blocks.OrderBy(k => k.Y0).ThenBy(k => k.Ev.Declined).ThenByDescending(k => k.Y1))
        {
            if (groups.Count == 0 || ends.Max() <= block.Y0) { groups.Add([]); ends.Clear(); }
            block.Lane = ends.FindIndex(end => end <= block.Y0);
            if (block.Lane < 0) { block.Lane = ends.Count; ends.Add(0); }
            ends[block.Lane] = block.Y1;
            groups[^1].Add(block);
        }
        return groups;
    }

    /// <summary>Draws events side by side in a column of width w. What doesn't fit is counted, such as +2.</summary>
    void Group(Buf b, int x, int w, int top, int bottom, List<Block> group)
    {
        int lanes = group.Max(k => k.Lane) + 1, most = Math.Max(2, w / 8);
        if (lanes > most) { lanes = most - 1; w -= 3; }
        foreach (var k in group.Where(k => k.Lane < lanes && k.Y1 > top && k.Y0 < bottom))
        {
            var left = x + k.Lane * w / lanes;
            var width = x + (k.Lane + 1) * w / lanes - left - 1;
            var (ink, block) = k.Ev.Declined ? (Dim, Sel) : (OnCal, k.Ev.Cal.Color);
            var color = b.BgAt(left, k.Y0 - 1) is { } above && above.Equals(block) ? Darker(block) : block;
            b.Fill(left, Math.Max(k.Y0, top), width, Math.Min(k.Y1, bottom) - Math.Max(k.Y0, top), color);
            if (k.Y0 >= top) b.Put(left, k.Y0, " " + Cut(k.Ev.Title, width - 2), ink, bold: !k.Ev.Declined);
            if (k.Y1 - k.Y0 > 1 && k.Y0 + 1 >= top && k.Y0 + 1 < bottom)
                b.Put(left, k.Y0 + 1, " " + Cut($"{Time(k.Ev.Start)} – {Time(k.Ev.End)}", width - 2), ink);
        }
        var hidden = group.Where(k => k.Lane >= lanes && k.Y1 > top && k.Y0 < bottom).ToList();
        if (hidden.Count > 0) b.Put(x + w, Math.Max(hidden[0].Y0, top), $"+{hidden.Count}", Fg, Sel, true); // a background, so that the line for now leaves it alone
    }
}
