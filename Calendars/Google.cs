using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Spectre.Console;
using static Calterm.EventChanges;

namespace Calterm;

/// <summary>Google Calendar API v3.</summary>
sealed class Google : Provider
{
    const string Api = "https://www.googleapis.com/calendar/v3";

    public override string Id => "google";
    public override string Name => "Google";
    public override Color Color => Theme.Red;
    public override string VideoCalls => "Google Meet";

    public override string AuthUrl => "https://accounts.google.com/o/oauth2/v2/auth";
    public override string TokenUrl => "https://oauth2.googleapis.com/token";
    public override string Scope => "openid email https://www.googleapis.com/auth/calendar.calendarlist.readonly " + WriteScope;
    public override string WriteScope => "https://www.googleapis.com/auth/calendar.events";
    public override string RedirectHost => "127.0.0.1";
    public override string AuthExtras => "&prompt=consent&access_type=offline"; // without these there is no refresh token
    protected override bool HasClientSecret => true;

    // The user's own client wins over the built-in one. The built-in secret is only used with the built-in ID.
    public override string ClientId(Config cfg) => base.ClientId(cfg) is { Length: > 0 } own ? own : Build.GoogleClientId;
    public override string ClientSecret(Config cfg) => base.ClientId(cfg) == "" ? Build.GoogleClientSecret : base.ClientSecret(cfg);

    static string EventsUrl(Cal cal) => $"{Api}/calendars/{Uri.EscapeDataString(cal.Id)}/events";
    static string EventUrl(Cal cal, string id) => $"{EventsUrl(cal)}/{Uri.EscapeDataString(id)}";
    static string WriteOptions(bool notify) => $"?conferenceDataVersion=1&sendUpdates={(notify ? "all" : "none")}";

    // ---- reading ----

    public override async Task<string> Email(string token)
        => Rest.Str(await Rest.Get("https://openidconnect.googleapis.com/v1/userinfo", token), "email");

    public override async Task<List<Cal>> Calendars(string token)
    {
        var json = await Rest.Get(Api + "/users/me/calendarList?maxResults=250", token);
        return json.GetProperty("items").EnumerateArray().OrderByDescending(i => Rest.True(i, "primary")).Select(i => new Cal
        {
            Id = Rest.Str(i, "id"),
            Name = Rest.Str(i, "summaryOverride") is { Length: > 0 } own ? own : Rest.Str(i, "summary"),
            Hex = Rest.Str(i, "backgroundColor"),
            Shown = !i.TryGetProperty("selected", out var s) || s.ValueKind != JsonValueKind.False,
            Writable = Rest.Str(i, "accessRole") is "owner" or "writer",
        }).ToList();
    }

    public override async Task<List<Ev>> Events(string token, Cal cal, DateTime from, DateTime to)
    {
        static string Utc(DateTime t) => Uri.EscapeDataString(t.ToUniversalTime().ToString("o"));
        var url = $"{EventsUrl(cal)}?singleEvents=true&orderBy=startTime&maxResults=2500&timeMin={Utc(from)}&timeMax={Utc(to)}";
        var list = new List<Ev>();
        var page = "";
        do
        {
            var json = await Rest.Get(page == "" ? url : $"{url}&pageToken={Uri.EscapeDataString(page)}", token);
            list.AddRange(Rest.Items(json, "items").Where(i => !IsCancelled(i)).Select(i => Read(i, cal)));
            page = Rest.Str(json, "nextPageToken");
        } while (page != "");
        return list;
    }

    public override async Task<Ev?> Event(string token, Cal cal, string id)
        => await Rest.Find(EventUrl(cal, id), token) is { } json && !IsCancelled(json) ? Read(json, cal) : null;

    /// <summary>Google keeps deleted events around, marked as cancelled.</summary>
    static bool IsCancelled(JsonElement i) => Rest.Str(i, "status") == "cancelled";

    public static Ev Read(JsonElement i, Cal cal)
    {
        var allDay = Rest.Str(i, "start", "date") != "";
        DateTime At(string key) => allDay
            ? DateTime.ParseExact(Rest.Str(i, key, "date"), "yyyy-MM-dd", CultureInfo.InvariantCulture)
            : DateTimeOffset.Parse(Rest.Str(i, key, "dateTime"), CultureInfo.InvariantCulture).LocalDateTime;
        var title = Rest.Str(i, "summary") is { Length: > 0 } t ? t : "(no title)";
        return new Ev(title, At("start"), At("end"), allDay, cal, Rest.Str(i, "location"), Rest.Str(i, "htmlLink"), Rest.Str(i, "description"))
        {
            Id = Rest.Str(i, "id"),
            SeriesId = i.TryGetProperty("recurrence", out _) ? Rest.Str(i, "id") : Rest.Str(i, "recurringEventId"),
            Call = CallLink(i),
            Mine = !i.TryGetProperty("organizer", out var org) || Rest.True(org, "self") || Rest.True(i, "guestsCanModify"),
            Organizer = From(i),
            Reply = i.TryGetProperty("organizer", out var host) && Rest.True(host, "self") ? null
                : Rest.Items(i, "attendees").Where(g => Rest.True(g, "self")).Select(g => Answer(Rest.Str(g, "responseStatus"))).FirstOrDefault(),
            Guests = Rest.Items(i, "attendees").Where(g => !Rest.True(g, "self") && !Rest.True(g, "resource"))
                .Select(g => new Guest(Address(g), Answer(Rest.Str(g, "responseStatus")))).ToList(),
        };
    }

    /// <summary>The organizer's address, or the calendar's name when it was sent from an extra calendar, whose address says nothing.</summary>
    static string From(JsonElement i)
    {
        if (!i.TryGetProperty("organizer", out var o) || Rest.True(o, "self")) return "";
        var (email, name) = (Rest.Str(o, "email"), Rest.Str(o, "displayName"));
        return name != "" && (email == "" || email.EndsWith("@group.calendar.google.com")) ? name : email;
    }

    /// <summary>The link of a Meet call, or of one that an add-on such as Zoom made.</summary>
    static string CallLink(JsonElement i)
    {
        if (Rest.Str(i, "hangoutLink") is { Length: > 0 } meet) return meet;
        if (!i.TryGetProperty("conferenceData", out var call)) return "";
        return Rest.Items(call, "entryPoints").Where(p => Rest.Str(p, "entryPointType") == "video").Select(p => Rest.Str(p, "uri")).FirstOrDefault("");
    }

    static string Address(JsonElement guest) => Rest.Str(guest, "email");
    static string Answer(string status) => status switch { "accepted" => "yes", "declined" => "no", "tentative" => "maybe", _ => "" };

    // ---- writing ----

    /// <summary>The fields to send: all of them for a new event, only the changed ones otherwise.</summary>
    public static JsonObject Body(Draft d, Ev? old, bool all)
    {
        var b = new JsonObject();
        if (d.Title != (old?.Title ?? "")) b["summary"] = d.Title;
        if (d.Where != (old?.Where ?? "")) b["location"] = d.Where;
        if (d.Notes != (old?.Notes ?? "")) b["description"] = d.Notes;
        if (!all && Moved(old, d)) (b["start"], b["end"]) = (At(d.Start, d.AllDay), At(d.End, d.AllDay));
        if (d.Video && (old?.Call ?? "") == "") b["conferenceData"] = NewMeet(d.Id);
        if (old != null) return b;
        if (d.Guests.Count > 0) b["attendees"] = NewGuests(d, Attendee);
        if (d.Repeat != "never") b["recurrence"] = new JsonArray((JsonNode)$"RRULE:FREQ={d.Repeat.ToUpperInvariant()}");
        return b;
    }

    /// <summary>The null clears the other kind when an event switches between timed and all day.</summary>
    static JsonObject At(DateTime t, bool allDay) => allDay
        ? new() { ["date"] = t.ToString("yyyy-MM-dd"), ["dateTime"] = null }
        : new() { ["dateTime"] = LocalTime(t), ["timeZone"] = Zone, ["date"] = null };

    static JsonObject NewMeet(string requestId) => new()
    {
        ["createRequest"] = new JsonObject
        {
            ["requestId"] = requestId,
            ["conferenceSolutionKey"] = new JsonObject { ["type"] = "hangoutsMeet" },
        },
    };

    static JsonObject Attendee(string email) => new() { ["email"] = email };

    public override async Task<string> Create(string token, Draft d, bool notify)
    {
        var body = Body(d, null, false);
        body["id"] = d.Id;
        try { await Rest.Send(HttpMethod.Post, EventsUrl(d.Cal) + WriteOptions(notify), token, body); }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.Conflict)
        {
            // an earlier try got through after all: bring that event up to date
            body.Remove("id");
            await Rest.Send(HttpMethod.Patch, EventUrl(d.Cal, d.Id) + WriteOptions(notify), token, body);
        }
        return d.Id;
    }

    public override async Task Update(string token, Ev old, Draft d, bool all, bool notify)
    {
        var url = EventUrl(old.Cal, all ? old.SeriesId : old.Id);
        var body = Body(d, old, all);
        var moveSeries = all && Moved(old, d);
        if (moveSeries || GuestsChanged(old, d))
        {
            var now = await Rest.Get(url, token);
            if (moveSeries)
            {
                var zone = Rest.Str(now, "start", "timeZone") is { Length: > 0 } z ? z : Zone;
                var first = DateTimeOffset.Parse(Rest.Str(now, "start", "dateTime"), CultureInfo.InvariantCulture);
                var (start, end) = SeriesTime(first, zone, old, d);
                body["start"] = new JsonObject { ["dateTime"] = LocalTime(start), ["timeZone"] = zone };
                body["end"] = new JsonObject { ["dateTime"] = LocalTime(end), ["timeZone"] = zone };
            }
            if (GuestsChanged(old, d)) body["attendees"] = MergeGuests(Rest.Items(now, "attendees"), old, d, Address, Attendee);
        }
        if (body.Count > 0) await Rest.Send(HttpMethod.Patch, url + WriteOptions(notify), token, body);
    }

    public override Task Delete(string token, Ev ev, bool all, bool notify)
        => Rest.Delete(EventUrl(ev.Cal, all ? ev.SeriesId : ev.Id) + WriteOptions(notify), token);

    public override async Task Reply(string token, Ev ev, string reply, bool all)
    {
        var url = EventUrl(ev.Cal, all ? ev.SeriesId : ev.Id);
        // an organizer who doesn't use Google only hears of the answer by email
        await Rest.Send(HttpMethod.Patch, url + WriteOptions(true), token, ReplyBody(await Rest.Get(url, token), reply));
    }

    /// <summary>Google takes the guest list as a whole, so everyone else goes back as they were.</summary>
    public static JsonObject ReplyBody(JsonElement now, string reply)
    {
        var guests = new JsonArray();
        var invited = false;
        foreach (var g in Rest.Items(now, "attendees"))
        {
            var guest = JsonNode.Parse(g.GetRawText())!.AsObject();
            if (Rest.True(g, "self"))
            {
                guest["responseStatus"] = reply switch { "yes" => "accepted", "no" => "declined", _ => "tentative" };
                invited = true;
            }
            guests.Add((JsonNode)guest);
        }
        if (!invited) throw new InvalidOperationException("You are not on the guest list of this event any more.");
        var body = new JsonObject { ["attendees"] = guests };
        if (Rest.True(now, "attendeesOmitted")) body["attendeesOmitted"] = true; // the list is not complete, so don't drop the others
        return body;
    }
}
