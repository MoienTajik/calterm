using System.Text.Json;
using System.Text.Json.Nodes;

namespace Calterm;

/// <summary>What an edit changes about an event, worked out the same way for every provider.</summary>
static class EventChanges
{
    /// <summary>This computer's time zone, by its IANA name.</summary>
    public static string Zone => SystemZone() is { } name ? name : TimeZoneInfo.Local.HasIanaId ? TimeZoneInfo.Local.Id
        : TimeZoneInfo.TryConvertWindowsIdToIanaId(TimeZoneInfo.Local.Id, out var id) ? id
        : throw new InvalidOperationException($"Unknown time zone: {TimeZoneInfo.Local.Id}."); // guessing would save the wrong time

    /// <summary>
    /// The name chosen in the system settings. On a Mac .NET finds the zone by its rules and may name another one
    /// with the same rules, such as MET for Europe/Amsterdam, which Outlook refuses.
    /// </summary>
    static string? SystemZone()
    {
        const string link = "/etc/localtime", folder = "/zoneinfo/";
        if (Environment.GetEnvironmentVariable("TZ") is { Length: > 0 } || !File.Exists(link)) return null;
        var target = File.ResolveLinkTarget(link, false)?.FullName ?? "";
        var at = target.IndexOf(folder, StringComparison.Ordinal);
        return at >= 0 && TimeZoneInfo.TryFindSystemTimeZoneById(target[(at + folder.Length)..], out var zone) ? zone.Id : null;
    }

    /// <summary>A date and time as both Google and Outlook read it; the zone goes in a field of its own.</summary>
    public static string LocalTime(DateTime t) => t.ToString("yyyy-MM-ddTHH:mm:ss");

    public static bool Moved(Ev? old, Draft d) => old == null || d.Start != old.Start || d.End != old.End || d.AllDay != old.AllDay;

    public static bool GuestsChanged(Ev old, Draft d)
        => !old.Guests.Select(g => g.Email).ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(d.Guests);

    /// <summary>
    /// New start and end for a whole series after one of its events got a new time: the series keeps its own
    /// first day and time zone. masterStart is the first event of the series.
    /// </summary>
    public static (DateTime Start, DateTime End) SeriesTime(DateTimeOffset masterStart, string zoneId, Ev old, Draft d)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId);
        DateTime In(DateTimeOffset t) => TimeZoneInfo.ConvertTime(t, zone).DateTime;
        var time = In(new DateTimeOffset(d.Start));
        if (In(new DateTimeOffset(old.Start)).Date != time.Date)
            throw new InvalidOperationException($"This time falls on another day in the series' time zone ({zoneId}). Change it in the browser.");
        var start = In(masterStart).Date + time.TimeOfDay;
        return (start, start + (d.End - d.Start));
    }

    public static JsonArray NewGuests(Draft d, Func<string, JsonObject> make) => new(d.Guests.Select(make).ToArray<JsonNode?>());

    /// <summary>Drops the guests the user removed and adds the new ones. Everyone else stays as is, with their reply.</summary>
    public static JsonArray MergeGuests(IEnumerable<JsonElement> current, Ev old, Draft d, Func<JsonElement, string> email, Func<string, JsonObject> make)
    {
        var merged = new JsonArray();
        var there = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in current)
        {
            var address = email(g);
            var wasShown = old.Guests.Any(o => o.Email.Equals(address, StringComparison.OrdinalIgnoreCase));
            if (wasShown && !d.Guests.Contains(address, StringComparer.OrdinalIgnoreCase)) continue; // removed by the user
            there.Add(address);
            merged.Add(JsonNode.Parse(g.GetRawText()));
        }
        foreach (var g in d.Guests.Where(there.Add)) merged.Add((JsonNode)make(g));
        return merged;
    }
}
