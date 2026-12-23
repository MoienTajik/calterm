using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Calterm;

record Token(string Access, string Refresh, string Scope, DateTime Expires);

/// <summary>Signing in and keeping access tokens fresh. What differs per service comes from its Provider.</summary>
static class OAuth
{
    static readonly Dictionary<string, Token> Cache = new(); // by account key

    /// <summary>Keeps the tokens of an account: the refresh token for good, the access token while calterm runs.</summary>
    public static void Remember(Account a, Token token)
    {
        if (token.Refresh != "") Secrets.Set(a.Key, token.Refresh);
        lock (Cache) Cache[a.Key] = token;
    }

    public static async Task<string> AccessToken(Account a, Config cfg)
    {
        lock (Cache)
            if (Cache.TryGetValue(a.Key, out var c) && c.Expires > DateTime.UtcNow.AddMinutes(1)) return c.Access;
        var refresh = Secrets.Get(a.Key) ?? throw new InvalidOperationException("sign in again");
        var json = await Request(a.Provider, cfg, new() { ["grant_type"] = "refresh_token", ["refresh_token"] = refresh });
        var token = Read(json);
        if (token.Access == "") throw new InvalidOperationException("sign in again");
        Remember(a, token);
        return token.Access;
    }

    /// <summary>OAuth 2 authorization-code flow with PKCE and a loopback redirect.</summary>
    public static async Task<Token> SignIn(Provider p, Config cfg, Action<string> showUrl, CancellationToken ct)
    {
        using var loopback = new Loopback();
        var redirect = $"http://{p.RedirectHost}:{loopback.Port}/";
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(48));
        var state = Base64Url(RandomNumberGenerator.GetBytes(16));
        var url = p.AuthUrl + "?response_type=code&prompt=consent" + p.AuthExtras
            + "&client_id=" + Uri.EscapeDataString(p.ClientId(cfg))
            + "&redirect_uri=" + Uri.EscapeDataString(redirect)
            + "&scope=" + Uri.EscapeDataString(p.Scope)
            + "&state=" + state
            + "&code_challenge_method=S256&code_challenge=" + Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        showUrl(url);
        Browser.Open(url);

        var answer = await loopback.Answer(ct);
        if (answer.GetValueOrDefault("state") != state) throw new InvalidOperationException("Sign-in response did not match this request.");
        if (!answer.TryGetValue("code", out var code)) throw new InvalidOperationException("Sign-in was cancelled: " + answer.GetValueOrDefault("error"));

        var json = await Request(p, cfg, new()
        {
            ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = redirect, ["code_verifier"] = verifier,
        });
        var token = Read(json);
        if (token.Access == "" || token.Refresh == "") throw new InvalidOperationException("Token exchange failed: " + Rest.Short(json.GetRawText()));
        return token;
    }

    static Task<JsonElement> Request(Provider p, Config cfg, Dictionary<string, string> form)
    {
        form["client_id"] = p.ClientId(cfg);
        if (p.ClientSecret(cfg) is { Length: > 0 } secret) form["client_secret"] = secret;
        return Rest.PostForm(p.TokenUrl, form);
    }

    static Token Read(JsonElement json)
    {
        var seconds = json.TryGetProperty("expires_in", out var e) && e.TryGetInt32(out var n) ? n : 3000;
        return new Token(Rest.Str(json, "access_token"), Rest.Str(json, "refresh_token"), Rest.Str(json, "scope"), DateTime.UtcNow.AddSeconds(seconds));
    }

    static string Base64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
