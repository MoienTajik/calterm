using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Calterm;

abstract class Provider
{
    public abstract string Id { get; }
    public abstract string Label { get; }
    public abstract string AuthUrl { get; }
    public abstract string TokenUrl { get; }
    public abstract string Scope { get; }
    public abstract string WriteScope { get; }
    public abstract string RedirectHost { get; }
    public abstract string ClientId(Config c);
    public virtual string ClientSecret(Config c) => "";
    public abstract Task<string> Email(string token);
    public abstract Task<List<Cal>> Calendars(string token);
    public abstract Task<List<Ev>> Events(string token, Cal cal, DateTime from, DateTime to);

    public abstract Task<Ev> Event(string token, Cal cal, string id);
    /// <summary>Returns the id of the new event.</summary>
    public abstract Task<string> Create(string token, Draft d, bool notify);
    public abstract Task Update(string token, Ev old, Draft d, bool all, bool notify);
    public abstract Task Delete(string token, Ev ev, bool all, bool notify);

    public static readonly Provider[] All = { new Google(), new Outlook() };
    public static Provider Get(string id) => All.First(p => p.Id == id);

    protected static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    protected static Task<JsonElement> GetJson(string url, string token, string? prefer = null) => Send(HttpMethod.Get, url, token, null, prefer);

    protected static async Task<JsonElement> Send(HttpMethod method, string url, string token, JsonObject? json = null, string? prefer = null)
    {
        using var req = new HttpRequestMessage(method, url);
        if (json != null) req.Content = new StringContent(json.ToJsonString(), Encoding.UTF8, "application/json");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (prefer != null) req.Headers.TryAddWithoutValidation("Prefer", prefer);
        using var res = await Http.SendAsync(req);
        var body = await res.Content.ReadAsStringAsync();
        if (!res.IsSuccessStatusCode) throw new HttpRequestException($"{(int)res.StatusCode} from {new Uri(url).Host}: {Reason(body)}", null, res.StatusCode);
        return body == "" ? default : JsonDocument.Parse(body).RootElement;
    }

    static string Reason(string body)
    {
        try { return Str(JsonDocument.Parse(body).RootElement, "error", "message") is { Length: > 0 } m ? Short(m) : Short(body); }
        catch (JsonException) { return Short(body); }
    }

    /// <summary>Deletes, and treats an event that is already gone as deleted.</summary>
    protected static async Task SendDelete(string url, string token)
    {
        try { await Send(HttpMethod.Delete, url, token); }
        catch (HttpRequestException e) when (e.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone) { }
    }

    // ---- shared by the event writers ----

    protected static string Zone => TimeZoneInfo.Local.HasIanaId ? TimeZoneInfo.Local.Id
        : TimeZoneInfo.TryConvertWindowsIdToIanaId(TimeZoneInfo.Local.Id, out var id) ? id : "UTC";

    protected static bool Moved(Ev? old, Draft d) => old == null || d.Start != old.Start || d.End != old.End || d.AllDay != old.AllDay;

    public static bool GuestsChanged(Ev old, Draft d) => !old.Guests.Select(g => g.Email).ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(d.Guests);

    /// <summary>
    /// New start and end for a whole series after one of its events got a new time: the series keeps its own
    /// first day and time zone. masterStart is the first event of the series.
    /// </summary>
    public static (DateTime Start, DateTime End) SeriesTime(DateTimeOffset masterStart, string zoneId, Ev old, Draft d)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId);
        DateTime In(DateTimeOffset t) => TimeZoneInfo.ConvertTime(t, zone).DateTime;
        var time = In(new DateTimeOffset(d.Start));
        if (In(new DateTimeOffset(old.Start)).Date != time.Date) throw new InvalidOperationException($"This time falls on another day in the series' time zone ({zoneId}). Change it in the browser.");
        var start = In(masterStart).Date + time.TimeOfDay;
        return (start, start + (d.End - d.Start));
    }

    /// <summary>Drops the guests the user removed and adds the new ones. Everyone else stays as is, with their reply.</summary>
    public static JsonArray MergeGuests(JsonElement current, Ev old, Draft d, Func<JsonElement, string> email, Func<string, JsonObject> make)
    {
        var merged = new JsonArray();
        var there = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (current.ValueKind == JsonValueKind.Array)
            foreach (var g in current.EnumerateArray())
            {
                var removed = old.Guests.Any(o => o.Email.Equals(email(g), StringComparison.OrdinalIgnoreCase)) && !d.Guests.Contains(email(g), StringComparer.OrdinalIgnoreCase);
                if (removed) continue;
                there.Add(email(g));
                merged.Add(JsonNode.Parse(g.GetRawText()));
            }
        foreach (var g in d.Guests.Where(there.Add)) merged.Add((JsonNode)make(g));
        return merged;
    }

    public static string Short(string s) => s.Length > 200 ? s[..200] : s;
    protected static string Str(JsonElement e, params string[] path)
    {
        foreach (var p in path)
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(p, out e)) return "";
        return e.ValueKind == JsonValueKind.String ? e.GetString() ?? "" : "";
    }

    protected static bool True(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    // ---- token handling shared by both providers ----

    static readonly Dictionary<string, (string Token, DateTime Expires)> Cache = new();

    public async Task<string> AccessToken(Account a, Config cfg)
    {
        lock (Cache)
            if (Cache.TryGetValue(a.Key, out var c) && c.Expires > DateTime.UtcNow.AddMinutes(1)) return c.Token;
        var refresh = Secrets.Get(a.Key) ?? throw new InvalidOperationException("sign in again");
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token", ["refresh_token"] = refresh, ["client_id"] = ClientId(cfg),
        };
        if (ClientSecret(cfg) != "") form["client_secret"] = ClientSecret(cfg);
        var json = await PostForm(TokenUrl, form);
        if (Str(json, "access_token") == "") throw new InvalidOperationException("sign in again");
        if (Str(json, "refresh_token") is { Length: > 0 } rotated) Secrets.Set(a.Key, rotated);
        Remember(a.Key, json);
        return Str(json, "access_token");
    }

    public static void Remember(string key, JsonElement token)
    {
        var secs = token.TryGetProperty("expires_in", out var e) && e.TryGetInt32(out var n) ? n : 3000;
        lock (Cache) Cache[key] = (Str(token, "access_token"), DateTime.UtcNow.AddSeconds(secs));
    }

    static async Task<JsonElement> PostForm(string url, Dictionary<string, string> form)
    {
        using var res = await Http.PostAsync(url, new FormUrlEncodedContent(form));
        return JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement;
    }

    /// <summary>OAuth 2 authorization-code flow with PKCE and a loopback redirect. Returns the token response.</summary>
    public async Task<JsonElement> SignIn(Config cfg, Action<string> showUrl, CancellationToken ct)
    {
        var v4 = new TcpListener(IPAddress.Loopback, 0);
        v4.Start();
        var port = ((IPEndPoint)v4.LocalEndpoint).Port;
        TcpListener? v6 = null;
        try { v6 = new TcpListener(IPAddress.IPv6Loopback, port); v6.Start(); } catch { v6 = null; }
        try
        {
            var redirect = $"http://{RedirectHost}:{port}/";
            var verifier = B64(RandomNumberGenerator.GetBytes(48));
            var state = B64(RandomNumberGenerator.GetBytes(16));
            var url = AuthUrl + "?response_type=code&access_type=offline&prompt=consent"
                + "&client_id=" + Uri.EscapeDataString(ClientId(cfg))
                + "&redirect_uri=" + Uri.EscapeDataString(redirect)
                + "&scope=" + Uri.EscapeDataString(Scope)
                + "&state=" + state
                + "&code_challenge_method=S256&code_challenge=" + B64(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
            showUrl(url);
            OpenBrowser(url);

            while (true)
            {
                var pending = new List<Task<TcpClient>> { v4.AcceptTcpClientAsync(ct).AsTask() };
                if (v6 != null) pending.Add(v6.AcceptTcpClientAsync(ct).AsTask());
                using var client = await await Task.WhenAny(pending);
                using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, false, 4096, leaveOpen: true);
                var line = await reader.ReadLineAsync(ct) ?? "";
                var parts = line.Split(' ');
                var q = parts.Length > 1 && parts[1].Contains('?') ? ParseQuery(parts[1][(parts[1].IndexOf('?') + 1)..]) : new();
                var done = q.ContainsKey("code") || q.ContainsKey("error");
                var msg = !done ? "" : q.ContainsKey("code") ? "calterm is connected. You can close this tab." : "Sign-in was cancelled. You can close this tab.";
                var html = $"<!doctype html><meta charset=utf-8><title>calterm</title><body style=\"font:16px system-ui;margin:20vh auto;max-width:30em;text-align:center\">{msg}";
                var bytes = Encoding.UTF8.GetBytes($"HTTP/1.1 {(done ? "200 OK" : "404 Not Found")}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {Encoding.UTF8.GetByteCount(html)}\r\nConnection: close\r\n\r\n{html}");
                await stream.WriteAsync(bytes, ct);
                if (!done) continue; // favicon and other stray requests
                if (q.GetValueOrDefault("state") != state) throw new InvalidOperationException("Sign-in response did not match this request.");
                if (!q.TryGetValue("code", out var code)) throw new InvalidOperationException("Sign-in was cancelled: " + q.GetValueOrDefault("error"));

                var form = new Dictionary<string, string>
                {
                    ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = redirect,
                    ["client_id"] = ClientId(cfg), ["code_verifier"] = verifier,
                };
                if (ClientSecret(cfg) != "") form["client_secret"] = ClientSecret(cfg);
                var token = await PostForm(TokenUrl, form);
                if (Str(token, "access_token") == "" || Str(token, "refresh_token") == "")
                    throw new InvalidOperationException("Token exchange failed: " + Short(token.GetRawText()));
                return token;
            }
        }
        finally { v4.Stop(); v6?.Stop(); }
    }

    static string B64(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    static Dictionary<string, string> ParseQuery(string q) => q.Split('&', StringSplitOptions.RemoveEmptyEntries)
        .Select(p => p.Split('=', 2)).Where(p => p.Length == 2)
        .GroupBy(p => p[0]).ToDictionary(g => g.Key, g => Uri.UnescapeDataString(g.First()[1].Replace('+', ' ')));

    public static void OpenBrowser(string url)
    {
        if (!url.StartsWith("https://") && !url.StartsWith("http://")) return;
        try
        {
            var psi = OperatingSystem.IsMacOS() ? new ProcessStartInfo("open")
                : OperatingSystem.IsWindows() ? new ProcessStartInfo("explorer")
                : new ProcessStartInfo("xdg-open");
            psi.ArgumentList.Add(url);
            psi.RedirectStandardError = psi.RedirectStandardOutput = true;
            Process.Start(psi);
        }
        catch { /* the URL is also shown on screen */ }
    }
}

sealed class Google : Provider
{
    public override string Id => "google";
    public override string Label => "Google Calendar";
    public override string AuthUrl => "https://accounts.google.com/o/oauth2/v2/auth";
    public override string TokenUrl => "https://oauth2.googleapis.com/token";
    public override string Scope => "openid email https://www.googleapis.com/auth/calendar.calendarlist.readonly " + WriteScope;
    public override string WriteScope => "https://www.googleapis.com/auth/calendar.events";
    public override string RedirectHost => "127.0.0.1";
    // The user's own client wins over the built-in one. The built-in secret is only used with the built-in ID.
    static string OwnId(Config c) => Environment.GetEnvironmentVariable("CALTERM_GOOGLE_CLIENT_ID") ?? c["google.client_id"];
    public override string ClientId(Config c) => OwnId(c) is { Length: > 0 } id ? id : Build.GoogleClientId;
    public override string ClientSecret(Config c) => OwnId(c) == "" ? Build.GoogleClientSecret
        : Environment.GetEnvironmentVariable("CALTERM_GOOGLE_CLIENT_SECRET") ?? c["google.client_secret"];

    const string Api = "https://www.googleapis.com/calendar/v3";

    public override async Task<string> Email(string token) => Str(await GetJson("https://openidconnect.googleapis.com/v1/userinfo", token), "email");

    public override async Task<List<Cal>> Calendars(string token)
    {
        var json = await GetJson(Api + "/users/me/calendarList?maxResults=250", token);
        return json.GetProperty("items").EnumerateArray().Select(i => new Cal
        {
            Id = Str(i, "id"),
            Name = Str(i, "summaryOverride") is { Length: > 0 } o ? o : Str(i, "summary"),
            Hex = Str(i, "backgroundColor"),
            Shown = !i.TryGetProperty("selected", out var s) || s.ValueKind != JsonValueKind.False,
            Writable = Str(i, "accessRole") is "owner" or "writer",
        }).ToList();
    }

    public override async Task<List<Ev>> Events(string token, Cal cal, DateTime from, DateTime to)
    {
        var list = new List<Ev>();
        var page = "";
        do
        {
            var url = $"{Api}/calendars/{Uri.EscapeDataString(cal.Id)}/events?singleEvents=true&orderBy=startTime&maxResults=2500"
                + $"&timeMin={Uri.EscapeDataString(from.ToUniversalTime().ToString("o"))}&timeMax={Uri.EscapeDataString(to.ToUniversalTime().ToString("o"))}"
                + (page == "" ? "" : "&pageToken=" + Uri.EscapeDataString(page));
            var json = await GetJson(url, token);
            if (json.TryGetProperty("items", out var items))
                list.AddRange(items.EnumerateArray().Where(i => Str(i, "status") != "cancelled").Select(i => Parse(i, cal)));
            page = Str(json, "nextPageToken");
        } while (page != "");
        return list;
    }

    static Ev Parse(JsonElement i, Cal cal)
    {
        var allDay = Str(i, "start", "date") != "";
        DateTime At(string k) => allDay
            ? DateTime.ParseExact(Str(i, k, "date"), "yyyy-MM-dd", CultureInfo.InvariantCulture)
            : DateTimeOffset.Parse(Str(i, k, "dateTime"), CultureInfo.InvariantCulture).LocalDateTime;
        var title = Str(i, "summary");
        return new Ev(title == "" ? "(no title)" : title, At("start"), At("end"), allDay, cal, Str(i, "location"), Str(i, "htmlLink"), Str(i, "description"))
        {
            Id = Str(i, "id"), SeriesId = i.TryGetProperty("recurrence", out _) ? Str(i, "id") : Str(i, "recurringEventId"), Call = Str(i, "hangoutLink"),
            Mine = !i.TryGetProperty("organizer", out var org) || True(org, "self") || True(i, "guestsCanModify"),
            Guests = !i.TryGetProperty("attendees", out var att) ? new() : att.EnumerateArray().Where(g => !True(g, "self") && !True(g, "resource"))
                .Select(g => new Guest(Str(g, "email"), Str(g, "responseStatus") switch { "accepted" => "yes", "declined" => "no", "tentative" => "maybe", _ => "" })).ToList(),
        };
    }

    public override async Task<Ev> Event(string token, Cal cal, string id)
    {
        var json = await GetJson(Url(cal, id, false), token);
        // Google keeps deleted events around, marked as cancelled
        return Str(json, "status") == "cancelled" ? throw new HttpRequestException("deleted", null, HttpStatusCode.NotFound) : Parse(json, cal);
    }

    static string Url(Cal cal, string id, bool notify) => $"{Api}/calendars/{Uri.EscapeDataString(cal.Id)}/events{(id == "" ? "" : "/" + Uri.EscapeDataString(id))}?conferenceDataVersion=1&sendUpdates={(notify ? "all" : "none")}";

    /// <summary>The fields to send: all of them for a new event, only the changed ones otherwise.</summary>
    public static JsonObject Body(Draft d, Ev? old, bool all)
    {
        var b = new JsonObject();
        if (d.Title != (old?.Title ?? "")) b["summary"] = d.Title;
        if (d.Where != (old?.Where ?? "")) b["location"] = d.Where;
        if (d.Notes != (old?.Notes ?? "")) b["description"] = d.Notes;
        if (!all && Moved(old, d))
            // the null clears the other kind when an event switches between timed and all day
            foreach (var (key, t) in new[] { ("start", d.Start), ("end", d.End) })
                b[key] = d.AllDay ? new JsonObject { ["date"] = t.ToString("yyyy-MM-dd"), ["dateTime"] = null }
                    : new JsonObject { ["dateTime"] = t.ToString("yyyy-MM-ddTHH:mm:ss"), ["timeZone"] = Zone, ["date"] = null };
        if (d.Video && (old?.Call ?? "") == "")
            b["conferenceData"] = new JsonObject { ["createRequest"] = new JsonObject { ["requestId"] = d.Id, ["conferenceSolutionKey"] = new JsonObject { ["type"] = "hangoutsMeet" } } };
        if (old != null) return b;
        if (d.Guests.Count > 0) b["attendees"] = MergeGuests(default, new Ev("", d.Start, d.End, d.AllDay, d.Cal, "", "", ""), d, _ => "", Attendee);
        if (d.Repeat != "never") b["recurrence"] = new JsonArray((JsonNode)$"RRULE:FREQ={d.Repeat.ToUpperInvariant()}");
        return b;
    }

    static JsonObject Attendee(string email) => new() { ["email"] = email };

    public override async Task<string> Create(string token, Draft d, bool notify)
    {
        var body = Body(d, null, false);
        body["id"] = d.Id;
        try { await Send(HttpMethod.Post, Url(d.Cal, "", notify), token, body); }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.Conflict)
        {
            // an earlier try got through after all: bring that event up to date
            body.Remove("id");
            await Send(HttpMethod.Patch, Url(d.Cal, d.Id, notify), token, body);
        }
        return d.Id;
    }

    public override async Task Update(string token, Ev old, Draft d, bool all, bool notify)
    {
        var body = Body(d, old, all);
        var url = Url(old.Cal, all ? old.SeriesId : old.Id, notify);
        if (all && Moved(old, d) || GuestsChanged(old, d))
        {
            var now = await GetJson(url, token);
            if (all && Moved(old, d))
            {
                var zone = Str(now, "start", "timeZone") is { Length: > 0 } z ? z : Zone;
                var (start, end) = SeriesTime(DateTimeOffset.Parse(Str(now, "start", "dateTime"), CultureInfo.InvariantCulture), zone, old, d);
                foreach (var (key, t) in new[] { ("start", start), ("end", end) })
                    body[key] = new JsonObject { ["dateTime"] = t.ToString("yyyy-MM-ddTHH:mm:ss"), ["timeZone"] = zone };
            }
            if (GuestsChanged(old, d)) body["attendees"] = MergeGuests(now.TryGetProperty("attendees", out var att) ? att : default, old, d, g => Str(g, "email"), Attendee);
        }
        if (body.Count > 0) await Send(HttpMethod.Patch, url, token, body);
    }

    public override Task Delete(string token, Ev ev, bool all, bool notify) => SendDelete(Url(ev.Cal, all ? ev.SeriesId : ev.Id, notify), token);
}

sealed class Outlook : Provider
{
    public override string Id => "outlook";
    public override string Label => "Outlook Calendar";
    public override string AuthUrl => "https://login.microsoftonline.com/common/oauth2/v2.0/authorize";
    public override string TokenUrl => "https://login.microsoftonline.com/common/oauth2/v2.0/token";
    public override string Scope => "offline_access User.Read " + WriteScope;
    public override string WriteScope => "Calendars.ReadWrite";
    public override string RedirectHost => "localhost";
    public override string ClientId(Config c) => Environment.GetEnvironmentVariable("CALTERM_OUTLOOK_CLIENT_ID") ?? c["outlook.client_id"];

    const string Api = "https://graph.microsoft.com/v1.0";

    public override async Task<string> Email(string token)
    {
        var me = await GetJson(Api + "/me", token);
        return Str(me, "mail") is { Length: > 0 } m ? m : Str(me, "userPrincipalName");
    }

    public override async Task<List<Cal>> Calendars(string token)
    {
        var json = await GetJson(Api + "/me/calendars?$top=100", token);
        return json.GetProperty("value").EnumerateArray()
            .Select(i => new Cal { Id = Str(i, "id"), Name = Str(i, "name"), Hex = Str(i, "hexColor"), Writable = True(i, "canEdit") }).ToList();
    }

    public override async Task<List<Ev>> Events(string token, Cal cal, DateTime from, DateTime to)
    {
        var list = new List<Ev>();
        var url = $"{Api}/me/calendars/{Uri.EscapeDataString(cal.Id)}/calendarView?$top=250"
            + $"&startDateTime={Uri.EscapeDataString(from.ToUniversalTime().ToString("s"))}&endDateTime={Uri.EscapeDataString(to.ToUniversalTime().ToString("s"))}";
        while (url != "")
        {
            var json = await GetJson(url, token, "outlook.timezone=\"UTC\"");
            list.AddRange(json.GetProperty("value").EnumerateArray().Where(i => !True(i, "isCancelled")).Select(i => Parse(i, cal)));
            url = Str(json, "@odata.nextLink");
        }
        return list;
    }

    static Ev Parse(JsonElement i, Cal cal)
    {
        var allDay = True(i, "isAllDay");
        // ponytail: all-day events are taken at their UTC date; can be off by a day for
        // calendars far from UTC. Request the mailbox time zone instead if that shows up.
        DateTime At(string k)
        {
            var utc = DateTime.Parse(Str(i, k, "dateTime"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
            return allDay ? utc.Date : utc.ToLocalTime();
        }
        var title = Str(i, "subject");
        return new Ev(title == "" ? "(no title)" : title, At("start"), At("end"), allDay, cal, Str(i, "location", "displayName"), Str(i, "webLink"), Str(i, "bodyPreview"))
        {
            Id = Str(i, "id"), SeriesId = Str(i, "type") == "seriesMaster" ? Str(i, "id") : Str(i, "seriesMasterId"), Call = Str(i, "onlineMeeting", "joinUrl"), Mine = True(i, "isOrganizer"),
            Guests = !i.TryGetProperty("attendees", out var att) ? new()
                : att.EnumerateArray().Where(g => Str(g, "status", "response") != "organizer" && Str(g, "type") != "resource")
                    .Select(g => new Guest(Address(g), Str(g, "status", "response") switch { "accepted" => "yes", "declined" => "no", "tentativelyAccepted" => "maybe", _ => "" })).ToList(),
        };
    }

    public override async Task<Ev> Event(string token, Cal cal, string id)
        => Parse(await GetJson($"{Api}/me/events/{Uri.EscapeDataString(id)}", token, "outlook.timezone=\"UTC\""), cal);

    static string Address(JsonElement g) => Str(g, "emailAddress", "address");
    static JsonObject Attendee(string email) => new() { ["emailAddress"] = new JsonObject { ["address"] = email }, ["type"] = "required" };
    static JsonObject At(DateTime t) => new() { ["dateTime"] = t.ToString("yyyy-MM-ddTHH:mm:ss"), ["timeZone"] = Zone };

    /// <summary>The fields to send: all of them for a new event, only the changed ones otherwise.</summary>
    public static JsonObject Body(Draft d, Ev? old, bool all)
    {
        var b = new JsonObject();
        if (d.Title != (old?.Title ?? "")) b["subject"] = d.Title;
        if (d.Where != (old?.Where ?? "")) b["location"] = new JsonObject { ["displayName"] = d.Where };
        if (d.Notes != (old?.Notes ?? "")) b["body"] = new JsonObject { ["contentType"] = "text", ["content"] = d.Notes };
        if (!all && Moved(old, d)) { b["start"] = At(d.Start); b["end"] = At(d.End); b["isAllDay"] = d.AllDay; }
        if (d.Video && (old?.Call ?? "") == "") b["isOnlineMeeting"] = true;
        if (old != null) return b;
        if (d.Guests.Count > 0) b["attendees"] = MergeGuests(default, new Ev("", d.Start, d.End, d.AllDay, d.Cal, "", "", ""), d, _ => "", Attendee);
        if (d.Repeat != "never")
        {
            var pattern = new JsonObject { ["interval"] = 1, ["type"] = d.Repeat switch { "monthly" => "absoluteMonthly", "yearly" => "absoluteYearly", _ => d.Repeat } };
            if (d.Repeat == "weekly") pattern["daysOfWeek"] = new JsonArray((JsonNode)d.Start.DayOfWeek.ToString().ToLowerInvariant());
            if (d.Repeat is "monthly" or "yearly") pattern["dayOfMonth"] = d.Start.Day;
            if (d.Repeat == "yearly") pattern["month"] = d.Start.Month;
            b["recurrence"] = new JsonObject { ["pattern"] = pattern, ["range"] = new JsonObject { ["type"] = "noEnd", ["startDate"] = d.Start.ToString("yyyy-MM-dd") } };
        }
        return b;
    }

    // Outlook emails guests by itself on every change, so notify has no effect here; the app says so before saving.
    public override async Task<string> Create(string token, Draft d, bool notify)
    {
        var body = Body(d, null, false);
        body["transactionId"] = d.Id;
        return Str(await Send(HttpMethod.Post, $"{Api}/me/calendars/{Uri.EscapeDataString(d.Cal.Id)}/events", token, body), "id");
    }

    public override async Task Update(string token, Ev old, Draft d, bool all, bool notify)
    {
        var body = Body(d, old, all);
        var url = $"{Api}/me/events/{Uri.EscapeDataString(all ? old.SeriesId : old.Id)}";
        if (all && Moved(old, d) || GuestsChanged(old, d))
        {
            var now = await GetJson(url, token, "outlook.timezone=\"UTC\"");
            if (all && Moved(old, d))
            {
                // ponytail: moves the series to this computer's time zone. Outlook names the original zone the
                // Windows way, which can't be looked up here; map the names if that bites.
                var utc = DateTime.Parse(Str(now, "start", "dateTime"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
                var (start, end) = SeriesTime(new DateTimeOffset(utc), Zone, old, d);
                body["start"] = At(start); body["end"] = At(end);
            }
            if (GuestsChanged(old, d)) body["attendees"] = MergeGuests(now.TryGetProperty("attendees", out var att) ? att : default, old, d, Address, Attendee);
        }
        if (body.Count > 0) await Send(HttpMethod.Patch, url, token, body);
    }

    public override Task Delete(string token, Ev ev, bool all, bool notify) => SendDelete($"{Api}/me/events/{Uri.EscapeDataString(all ? ev.SeriesId : ev.Id)}", token);
}

/// <summary>Sample data for `calterm --demo`, so the UI can be tried with no account.</summary>
static class Demo
{
    public static List<Account> Accounts() => new()
    {
        new() { Provider = "google", Email = "alex@example.com", Cals = { new() { Id = "p", Name = "Personal", Hex = "#7fd99a", Writable = true }, new() { Id = "h", Name = "Holidays", Hex = "#f2a65a" } } },
        new() { Provider = "outlook", Email = "alex@work.example", Cals = { new() { Id = "w", Name = "Work", Hex = "#6cb6ff", Writable = true }, new() { Id = "s", Name = "Side project", Hex = "#c3a6ff", Writable = true } } },
    };

    static List<Ev>? _all; // sample events plus what the user changed; gone when calterm closes

    public static List<Ev> Events(List<Account> accounts, DateTime from, DateTime to)
    {
        lock (Lock) return (_all ??= Generate(accounts, First, Last)).Where(e => e.Start < to && e.End > from).ToList();
    }

    static readonly Lock Lock = new();
    static readonly DateTime First = DateTime.Today.AddYears(-1), Last = DateTime.Today.AddYears(3);

    public static void Save(Ev? old, Draft d, bool all)
    {
        lock (Lock)
        {
            Ev Make(DateTime start, string id, string series) => new(d.Title, start, start + (d.End - d.Start), d.AllDay, d.Cal, d.Where, "https://example.com/event", d.Notes)
            {
                Id = id, SeriesId = series, Call = d.Video ? "https://example.com/meet" : "",
                Guests = d.Guests.Select(g => old?.Guests.Find(o => o.Email == g) ?? new Guest(g, "")).ToList(),
            };
            if (old != null)
                _all = _all!.Select(e => all && e.SeriesId == old.SeriesId ? Make(e.Start.Date + d.Start.TimeOfDay, e.Id, e.SeriesId) : e.Id == old.Id ? Make(d.Start, e.Id, e.SeriesId) : e).ToList();
            else
                for (var i = 0; ; i++)
                {
                    var start = d.Repeat switch { "daily" => d.Start.AddDays(i), "weekly" => d.Start.AddDays(7 * i), "monthly" => d.Start.AddMonths(i), "yearly" => d.Start.AddYears(i), _ => d.Start };
                    if (i > 0 && (d.Repeat == "never" || start > Last)) break;
                    _all!.Add(Make(start, d.Id + (i == 0 ? "" : "_" + i), d.Repeat == "never" ? "" : d.Id));
                }
        }
    }

    public static void Delete(Ev ev, bool all) { lock (Lock) _all!.RemoveAll(e => all ? e.SeriesId == ev.SeriesId : e.Id == ev.Id); }

    public static List<Ev> Generate(List<Account> accounts, DateTime from, DateTime to)
    {
        var cals = accounts.SelectMany(a => a.Cals).ToDictionary(c => c.Id);
        var list = new List<Ev>();
        void Add(string cal, DateTime day, double start, double hours, string title, string where = "")
            => list.Add(new Ev(title, day.AddHours(start), day.AddHours(start + hours), false, cals[cal], where, "https://example.com/event", "Sample event from calterm --demo.")
            {
                Id = $"{cal}-{day:yyyyMMdd}-{title}", SeriesId = title == "Standup" ? "standup" : "", Call = where == "Video call" ? "https://example.com/meet" : "", Mine = title != "Planning",
                Guests = title is "Design review" or "Planning" ? new() { new("sam@example.com", "yes"), new("kim@example.com", "") } : new(),
            });
        for (var d = from.Date; d < to; d = d.AddDays(1))
        {
            var n = d.DayOfYear;
            if (d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
            {
                Add("w", d, 9.5, 0.25, "Standup", "Video call");
                if (n % 3 == 0) Add("w", d, 13, 1, "Design review", "Video call");
                if (n % 5 == 0) Add("w", d, 10, 1.5, "Planning");
                if (n % 4 == 1) Add("s", d, 14, 2, "Ship v0.1");
                if (n % 2 == 0) Add("p", d, 18, 1, "Gym");
            }
            else if (n % 2 == 0) Add("p", d, 9, 1.5, "Long run");
            if (n % 7 == 3) Add("p", d, 19, 1.5, "Dinner with Sam", "Taberna");
            if (d.Day == 1) list.Add(new Ev("Rent due", d, d.AddDays(1), true, cals["p"], "", "", "") { Id = $"rent-{d:yyyyMMdd}" });
            if (d is { Month: 12, Day: 25 } or { Month: 1, Day: 1 }) list.Add(new Ev(d.Month == 12 ? "Christmas Day" : "New Year's Day", d, d.AddDays(1), true, cals["h"], "", "", "") { Id = $"holiday-{d:yyyyMMdd}" });
        }
        return list;
    }
}
