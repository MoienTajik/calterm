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
            if (query.ContainsKey("code")) await Reply(stream, "200 OK", "Signed in. You can close this tab and go back to calterm.", ct);
            else if (query.ContainsKey("error")) await Reply(stream, "200 OK", "Sign-in was cancelled. You can close this tab.", ct);
            else { await Reply(stream, "404 Not Found", "", ct); continue; } // favicon and other stray requests
            return query;
        }
    }

    static async Task Reply(NetworkStream stream, string status, string message, CancellationToken ct)
    {
        const string style = "font:16px system-ui;margin:20vh auto;max-width:30em;text-align:center";
        var html = $"<!doctype html><meta charset=utf-8><title>calterm</title><body style=\"{style}\">{message}";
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
