using System.Net;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Spectre.Console;
using static Calterm.EventChanges;

namespace Calterm;

/// <summary>Outlook through Microsoft Graph. It emails guests by itself, so the notify arguments have no effect here.</summary>
sealed class Outlook : Provider
{
    const string Api = "https://graph.microsoft.com/v1.0";
    const string InUtc = "outlook.timezone=\"UTC\""; // Prefer header: send all times in UTC

    public override string Id => "outlook";
    public override string Name => "Outlook";
    public override Color Color => Theme.Acc;
    public override string VideoCalls => "Teams";
    public override bool AlwaysEmailsGuests => true;
    public override bool ShortensNotes => true; // Read takes bodyPreview

    public override string AuthUrl => "https://login.microsoftonline.com/common/oauth2/v2.0/authorize";
    public override string TokenUrl => "https://login.microsoftonline.com/common/oauth2/v2.0/token";
    public override string Scope => "offline_access User.Read " + WriteScope;
    public override string WriteScope => "Calendars.ReadWrite";
    public override string RedirectHost => "localhost";
    // Not prompt=consent: that asks again even when an administrator has already approved calterm for everyone.
    public override string AuthExtras => "&prompt=select_account";

    // The user's own client wins over the built-in one. There is no secret: Microsoft doesn't use one for desktop apps.
    public override string ClientId(Config cfg) => base.ClientId(cfg) is { Length: > 0 } own ? own : Build.OutlookClientId;

    static string CalendarUrl(Cal cal) => $"{Api}/me/calendars/{Uri.EscapeDataString(cal.Id)}";
    static string EventUrl(string id) => $"{Api}/me/events/{Uri.EscapeDataString(id)}";

    // ---- reading ----

    public override async Task<string> Email(string token)
    {
        var me = await Rest.Get(Api + "/me", token);
        return Rest.Str(me, "mail") is { Length: > 0 } m ? m : Rest.Str(me, "userPrincipalName");
    }

    public override async Task<List<Cal>> Calendars(string token)
    {
        JsonElement json;
        try { json = await Rest.Get(Api + "/me/calendars?$top=100", token); }
        catch (HttpRequestException e) when (e.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.NotFound)
        {
            // Microsoft's answer when the sign-in is fine but there is no mailbox, as with a work account without a license for one
            throw new InvalidOperationException("This account doesn't seem to have an Outlook calendar. A work or school account needs a Microsoft 365 license that includes Outlook, and a new mailbox can take a few hours to be ready.", e);
        }
        return json.GetProperty("value").EnumerateArray().OrderByDescending(i => Rest.True(i, "isDefaultCalendar")).Select(i => new Cal
        {
            Id = Rest.Str(i, "id"), Name = Rest.Str(i, "name"), Hex = Rest.Str(i, "hexColor"), Writable = Rest.True(i, "canEdit"),
        }).ToList();
    }

    public override async Task<List<Ev>> Events(string token, Cal cal, DateTime from, DateTime to)
    {
        static string Utc(DateTime t) => Uri.EscapeDataString(t.ToUniversalTime().ToString("s"));
        var list = new List<Ev>();
        var url = $"{CalendarUrl(cal)}/calendarView?$top=250&startDateTime={Utc(from)}&endDateTime={Utc(to)}";
        while (url != "")
        {
            var json = await Rest.Get(url, token, InUtc);
            list.AddRange(json.GetProperty("value").EnumerateArray().Where(i => !Rest.True(i, "isCancelled")).Select(i => Read(i, cal)));
            url = Rest.Str(json, "@odata.nextLink");
        }
        return list;
    }

    public override async Task<Ev?> Event(string token, Cal cal, string id)
        => await Rest.Find(EventUrl(id), token, InUtc) is { } json ? Read(json, cal) : null;

    public static Ev Read(JsonElement i, Cal cal)
    {
        var allDay = Rest.True(i, "isAllDay");
        // ponytail: all-day events are taken at their UTC date; can be off by a day for
        // calendars far from UTC. Request the mailbox time zone instead if that shows up.
        DateTime Local(string key) => allDay ? UtcTime(i, key).Date : UtcTime(i, key).ToLocalTime();
        var title = Rest.Str(i, "subject") is { Length: > 0 } t ? t : "(no title)";
        return new Ev(title, Local("start"), Local("end"), allDay, cal, Rest.Str(i, "location", "displayName"), Rest.Str(i, "webLink"), Rest.Str(i, "bodyPreview"))
        {
            Id = Rest.Str(i, "id"),
            SeriesId = Rest.Str(i, "type") == "seriesMaster" ? Rest.Str(i, "id") : Rest.Str(i, "seriesMasterId"),
            Call = Rest.Str(i, "onlineMeeting", "joinUrl"),
            Mine = Rest.True(i, "isOrganizer"),
            Organizer = Rest.True(i, "isOrganizer") ? "" : Rest.Str(i, "organizer", "emailAddress", "address"),
            Reply = Rest.True(i, "isOrganizer") || !Rest.Items(i, "attendees").Any() ? null : Answer(Rest.Str(i, "responseStatus", "response")),
            Guests = Rest.Items(i, "attendees").Where(g => Status(g) != "organizer" && Rest.Str(g, "type") != "resource"
                    && !Address(g).Equals(Rest.Str(i, "organizer", "emailAddress", "address"), StringComparison.OrdinalIgnoreCase)) // Google lists the organizer too
                .Select(g => new Guest(Address(g), Answer(Status(g)))).ToList(),
        };
    }

    static DateTime UtcTime(JsonElement i, string key) => DateTime.Parse(
        Rest.Str(i, key, "dateTime"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);

    static string Address(JsonElement guest) => Rest.Str(guest, "emailAddress", "address");
    static string Status(JsonElement guest) => Rest.Str(guest, "status", "response");
    static string Answer(string status) => status switch { "accepted" => "yes", "declined" => "no", "tentativelyAccepted" => "maybe", _ => "" };

    // ---- writing ----

    /// <summary>The fields to send: all of them for a new event, only the changed ones otherwise.</summary>
    public static JsonObject Body(Draft d, Ev? old, bool all)
    {
        var b = new JsonObject();
        if (d.Title != (old?.Title ?? "")) b["subject"] = d.Title;
        if (d.Where != (old?.Where ?? "")) b["location"] = new JsonObject { ["displayName"] = d.Where };
        if (d.Notes != (old?.Notes ?? "")) b["body"] = new JsonObject { ["contentType"] = "text", ["content"] = d.Notes };
        if (!all && Moved(old, d)) (b["start"], b["end"], b["isAllDay"]) = (At(d.Start), At(d.End), d.AllDay);
        if (d.Video && (old?.Call ?? "") == "") b["isOnlineMeeting"] = true;
        if (old != null) return b;
        if (d.Guests.Count > 0) b["attendees"] = NewGuests(d, Attendee);
        if (d.Repeat != "never") b["recurrence"] = Recurrence(d.Repeat, d.Start);
        return b;
    }

    static JsonObject At(DateTime t) => new() { ["dateTime"] = LocalTime(t), ["timeZone"] = Zone };

    static JsonObject Attendee(string email) => new() { ["emailAddress"] = new JsonObject { ["address"] = email }, ["type"] = "required" };

    static JsonObject Recurrence(string repeat, DateTime start)
    {
        var type = repeat switch { "monthly" => "absoluteMonthly", "yearly" => "absoluteYearly", _ => repeat };
        var pattern = new JsonObject { ["interval"] = 1, ["type"] = type };
        if (repeat == "weekly") pattern["daysOfWeek"] = new JsonArray((JsonNode)start.DayOfWeek.ToString().ToLowerInvariant());
        if (repeat is "monthly" or "yearly") pattern["dayOfMonth"] = start.Day;
        if (repeat == "yearly") pattern["month"] = start.Month;
        var range = new JsonObject { ["type"] = "noEnd", ["startDate"] = start.ToString("yyyy-MM-dd") };
        return new JsonObject { ["pattern"] = pattern, ["range"] = range };
    }

    /// <summary>Personal accounts have no Teams calls, and Outlook would save the event without one and not say so.</summary>
    static async Task CheckTeams(string token, Cal cal)
    {
        var json = await Rest.Get(CalendarUrl(cal) + "?$select=allowedOnlineMeetingProviders", token);
        if (!Rest.Items(json, "allowedOnlineMeetingProviders").Any(p => p.GetString() == "teamsForBusiness"))
            throw new InvalidOperationException("This Outlook calendar can't add Teams calls. Save the event without a video call.");
    }

    public override async Task<string> Create(string token, Draft d, bool notify)
    {
        if (d.Video) await CheckTeams(token, d.Cal);
        var body = Body(d, null, false);
        body["transactionId"] = d.Id; // a retry with the same id doesn't create a second event
        return Rest.Str(await Rest.Send(HttpMethod.Post, CalendarUrl(d.Cal) + "/events", token, body), "id");
    }

    public override async Task Update(string token, Ev old, Draft d, bool all, bool notify)
    {
        var url = EventUrl(all ? old.SeriesId : old.Id);
        if (d.Video && old.Call == "") await CheckTeams(token, d.Cal);
        var body = Body(d, old, all);
        var moveSeries = all && Moved(old, d);
        if (moveSeries || GuestsChanged(old, d))
        {
            var now = await Rest.Get(url, token, InUtc);
            if (moveSeries)
            {
                // ponytail: moves the series to this computer's time zone. Outlook names the original zone the
                // Windows way, which can't be looked up here; map the names if that bites.
                var (start, end) = SeriesTime(new DateTimeOffset(UtcTime(now, "start")), Zone, old, d);
                (body["start"], body["end"]) = (At(start), At(end));
            }
            if (GuestsChanged(old, d)) body["attendees"] = MergeGuests(Rest.Items(now, "attendees"), old, d, Address, Attendee);
        }
        if (body.Count > 0) await Rest.Send(HttpMethod.Patch, url, token, body);
    }

    public override Task Delete(string token, Ev ev, bool all, bool notify) => Rest.Delete(EventUrl(all ? ev.SeriesId : ev.Id), token);

    /// <summary>Outlook takes a declined event off the calendar.</summary>
    public override async Task Reply(string token, Ev ev, string reply, bool all)
    {
        var url = EventUrl(all ? ev.SeriesId : ev.Id);
        var now = await Rest.Get(url + "?$select=responseRequested", token);
        var action = reply switch { "yes" => "accept", "no" => "decline", _ => "tentativelyAccept" };
        // Outlook refuses to send an answer that the organizer didn't ask for
        await Rest.Send(HttpMethod.Post, $"{url}/{action}", token, new() { ["sendResponse"] = Rest.True(now, "responseRequested") });
    }
}
