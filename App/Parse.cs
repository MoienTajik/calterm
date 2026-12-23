using System.Globalization;
using System.Text.RegularExpressions;

namespace Calterm;

/// <summary>Reads dates, times and guest lists the way people type them.</summary>
static class Parse
{
    /// <summary>Reads today, tomorrow, a weekday (the next one), 24, 24 dec, dec 24, dec, dec 2027, 24/12 (day first) or 2026-12-24. Without a year, takes the closest one to near.</summary>
    public static DateTime? Date(string text, DateTime near)
    {
        text = Regex.Replace(text.Trim().ToLowerInvariant(), @"[\s\-/.,]+|(?<=\d)(?=[a-z])|(?<=[a-z])(?=\d)", " ").Trim();
        if (text is "today" or "tomorrow") return DateTime.Today.AddDays(text == "today" ? 0 : 1);
        if (text.Length >= 3)
            for (var i = 0; i < 7; i++)
                if (DateTime.Today.AddDays(i) is var next && (text == next.ToString("ddd").ToLowerInvariant() || text == next.ToString("dddd").ToLowerInvariant())) return next;
        if (text.Length <= 2 && int.TryParse(text, out var day))
            return day >= 1 && day <= DateTime.DaysInMonth(near.Year, near.Month) ? new DateTime(near.Year, near.Month, day) : null;
        string[] formats = ["yyyy M d", "d M yyyy", "d MMM yyyy", "d MMMM yyyy", "MMM d yyyy", "MMMM d yyyy", "MMM yyyy", "MMMM yyyy"];
        DateTime? Try(string s) => DateTime.TryParseExact(s, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) && d.Year is >= 1900 and <= 2100 ? d : null;
        return Try(text) ?? Enumerable.Range(near.Year - 1, 3).Select(y => Try($"{text} {y}")).Where(d => d != null).MinBy(d => (d!.Value - near).Duration());
    }

    /// <summary>One date, or "24 dec to 26 dec". To is the last day, included.</summary>
    public static (DateTime From, DateTime To)? Dates(string text, DateTime near)
    {
        var parts = Regex.Split(text.Trim(), @"\s+to\s+", RegexOptions.IgnoreCase);
        if (parts.Length > 2 || Date(parts[^1], near) is not { } to) return null;
        if (parts.Length == 1) return (to, to);
        return Date(parts[0], to) is { } from && from <= to ? (from, to) : null;
    }

    /// <summary>Reads 13, 13:30, 1330, 1pm, 13-14:30, 1-2:30pm and "all day". End is null when only a start was typed.</summary>
    public static (bool AllDay, TimeSpan Start, TimeSpan? End)? Time(string text)
    {
        text = text.Trim().ToLowerInvariant();
        if (text is "all day" or "allday") return (true, default, null);
        const string one = @"(\d{1,2})(?:[:.]?(\d{2}))?\s*(am|pm)?";
        var m = Regex.Match(text, $@"^{one}(?:\s*(?:-|–|to)\s*{one})?$");
        if (!m.Success) return null;
        TimeSpan? At(int g, string half)
        {
            var h = int.Parse(m.Groups[g].Value, CultureInfo.InvariantCulture);
            var min = m.Groups[g + 1].Success ? int.Parse(m.Groups[g + 1].Value, CultureInfo.InvariantCulture) : 0;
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
    public static (List<string> Emails, string? Bad) Guests(string text)
    {
        var list = text.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return (list, list.Find(g => !Regex.IsMatch(g, @"^[^@\s]+@[^@\s]+\.[^@\s.]+$")));
    }
}
