using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Calterm;

/// <summary>JSON over HTTP for the providers and the sign-in, and reading fields that may be missing.</summary>
static class Rest
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    public static async Task<JsonElement> Send(HttpMethod method, string url, string token, JsonObject? json = null, string? prefer = null)
    {
        using var req = new HttpRequestMessage(method, url);
        if (json != null) req.Content = new StringContent(json.ToJsonString(), Encoding.UTF8, "application/json");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (prefer != null) req.Headers.TryAddWithoutValidation("Prefer", prefer);
        using var res = await Http.SendAsync(req);
        var body = await res.Content.ReadAsStringAsync();
        if (!res.IsSuccessStatusCode)
            throw new HttpRequestException($"{(int)res.StatusCode} from {new Uri(url).Host}{(body == "" ? "" : ": " + Reason(body))}", null, res.StatusCode);
        return body == "" ? default : JsonDocument.Parse(body).RootElement;
    }

    public static Task<JsonElement> Get(string url, string token, string? prefer = null) => Send(HttpMethod.Get, url, token, null, prefer);

    /// <summary>Null when there is nothing at this address (any more).</summary>
    public static async Task<JsonElement?> Find(string url, string token, string? prefer = null)
    {
        try { return await Get(url, token, prefer); }
        catch (HttpRequestException e) when (IsGone(e)) { return null; }
    }

    /// <summary>Deletes, and treats an event that is already gone as deleted.</summary>
    public static async Task Delete(string url, string token)
    {
        try { await Send(HttpMethod.Delete, url, token); }
        catch (HttpRequestException e) when (IsGone(e)) { }
    }

    /// <summary>Posts a form and returns the answer, also when it is an error.</summary>
    public static async Task<JsonElement> PostForm(string url, Dictionary<string, string> form)
    {
        using var res = await Http.PostAsync(url, new FormUrlEncodedContent(form));
        return JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement;
    }

    public static Task<string> Text(string url) => Http.GetStringAsync(url);

    /// <summary>The address that a page sends the browser on to.</summary>
    public static async Task<string> LandsOn(string url)
    {
        using var res = await Http.SendAsync(new HttpRequestMessage(HttpMethod.Head, url));
        return res.EnsureSuccessStatusCode().RequestMessage!.RequestUri!.AbsolutePath;
    }

    static bool IsGone(HttpRequestException e) => e.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone;

    static string Reason(string body)
    {
        try { return Str(JsonDocument.Parse(body).RootElement, "error", "message") is { Length: > 0 } m ? Short(m) : Short(body); }
        catch (JsonException) { return Short(body); }
    }

    public static string Short(string s) => s.Length > 200 ? s[..200] : s;

    /// <summary>The text at a path of property names, or "" when it isn't there.</summary>
    public static string Str(JsonElement e, params string[] path)
    {
        foreach (var p in path)
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(p, out e)) return "";
        return e.ValueKind == JsonValueKind.String ? e.GetString() ?? "" : "";
    }

    public static bool True(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    /// <summary>The items of an array property; none when it isn't there.</summary>
    public static IEnumerable<JsonElement> Items(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : [];
}
