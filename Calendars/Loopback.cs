using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Calterm;

/// <summary>A tiny web server on this computer that the sign-in page sends the browser back to.</summary>
sealed class Loopback : IDisposable
{
    readonly List<TcpListener> _listeners = new();
    public int Port { get; }

    public Loopback()
    {
        var v4 = new TcpListener(IPAddress.Loopback, 0);
        v4.Start();
        _listeners.Add(v4);
        Port = ((IPEndPoint)v4.LocalEndpoint).Port;
        try
        {
            var v6 = new TcpListener(IPAddress.IPv6Loopback, Port); // "localhost" may mean either
            v6.Start();
            _listeners.Add(v6);
        }
        catch { /* no IPv6 here */ }
    }

    public void Dispose() => _listeners.ForEach(l => l.Stop());

    /// <summary>Waits for the sign-in result, tells the user to go back to calterm, and returns the query of the request.</summary>
    public async Task<Dictionary<string, string>> Answer(CancellationToken ct)
    {
        while (true)
        {
            using var client = await await Task.WhenAny(_listeners.Select(l => l.AcceptTcpClientAsync(ct).AsTask()).ToList());
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, false, 4096, leaveOpen: true);
            var query = Query(await reader.ReadLineAsync(ct) ?? "");
            if (query.ContainsKey("code")) await Reply(stream, "200 OK", Page("You're signed in", "You can close this tab and go back to calterm.", "#f2a65a", "M22 17.6l1.2 1.2 2-2.4"), ct);
            else if (query.ContainsKey("error")) await Reply(stream, "200 OK", Page("Sign-in was cancelled", "You can close this tab. To try again, go back to calterm.", "#f47067", "M22.3 16.3l2.4 2.4m0-2.4l-2.4 2.4"), ct);
            else { await Reply(stream, "404 Not Found", "", ct); continue; } // favicon and other stray requests
            return query;
        }
    }

    /// <summary>A page in the style of the website (docs/index.html): the calterm icon with one day in the given color and a mark drawn on it.</summary>
    static string Page(string title, string text, string color, string mark) => $$"""
        <!doctype html>
        <html lang="en">
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width,initial-scale=1">
        <title>{{title}} - calterm</title>
        <link rel="icon" href="data:image/svg+xml,<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 32 32'><rect width='32' height='32' rx='7' fill='%230f1117'/><rect x='6' y='7' width='20' height='5' fill='%236cb6ff'/><path d='M6 15h5v5H6zM13.5 15h5v5h-5zM6 22h5v4H6z' fill='%23d5dbe3'/><path d='M21 15h5v5h-5z' fill='%23f2a65a'/></svg>">
        <style>
        :root{color-scheme:dark}
        body{margin:0;min-height:100vh;box-sizing:border-box;padding:24px;display:grid;place-content:center;justify-items:center;text-align:center;background:#0f1117;color:#9aa4b2;font:18px/1.6 system-ui,-apple-system,"Segoe UI",sans-serif}
        svg{width:144px;height:144px}
        h1{margin:32px 0 8px;color:#fff;font-size:clamp(30px,5vw,40px);line-height:1.15;letter-spacing:-.02em;text-wrap:balance}
        p{margin:0;max-width:40ch;text-wrap:balance}
        .day{transform-origin:23.5px 17.5px;animation:pop .45s .15s cubic-bezier(.2,.8,.3,1) backwards}
        @keyframes pop{from{transform:scale(0)} }
        @media(prefers-reduced-motion:reduce){.day{animation:none} }
        </style>
        <body>
        <svg viewBox="0 0 32 32" aria-hidden="true"><rect width="32" height="32" rx="7" fill="#1a2130"/><path d="M6 7h20v5H6z" fill="#6cb6ff"/><path d="M6 15h5v5H6zM13.5 15h5v5h-5zM6 22h5v4H6z" fill="#d5dbe3"/><g class="day"><path d="M21 15h5v5h-5z" fill="{{color}}"/><path d="{{mark}}" fill="none" stroke="#0f1117" stroke-width=".9"/></g></svg>
        <h1>{{title}}</h1>
        <p>{{text}}</p>
        """;

    static async Task Reply(NetworkStream stream, string status, string html, CancellationToken ct)
    {
        var head = $"HTTP/1.1 {status}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {Encoding.UTF8.GetByteCount(html)}\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.UTF8.GetBytes(head + html), ct);
    }

    /// <summary>The query of a request line such as GET /?code=abc HTTP/1.1.</summary>
    static Dictionary<string, string> Query(string requestLine)
    {
        var path = requestLine.Split(' ').ElementAtOrDefault(1) ?? "";
        return path[(path.IndexOf('?') + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2)).Where(p => p.Length == 2)
            .GroupBy(p => p[0]).ToDictionary(g => g.Key, g => Uri.UnescapeDataString(g.First()[1].Replace('+', ' ')));
    }
}
