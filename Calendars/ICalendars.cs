using System.Net;

namespace Calterm;

/// <summary>The events of all accounts, as the screens and commands use them: real ones, or samples for --demo.</summary>
interface ICalendars
{
    /// <summary>The calendars the account has now, which may differ from the ones calterm knows.</summary>
    Task<List<Cal>> Calendars(Account a);
    /// <summary>Yields the events calendar by calendar, so that a failure keeps what came before it.</summary>
    IAsyncEnumerable<Ev> Events(Account a, IEnumerable<Cal> cals, DateTime from, DateTime to);
    /// <summary>Null when the event doesn't exist (any more).</summary>
    Task<Ev?> Event(Account a, Cal cal, string id);
    /// <summary>Returns the id of the new event.</summary>
    Task<string> Create(Account a, Draft d, bool notify);
    Task Update(Account a, Ev old, Draft d, bool all, bool notify);
    Task Delete(Account a, Ev ev, bool all, bool notify);
    /// <summary>Answers an invitation with yes, no or maybe, and lets the organizer know.</summary>
    Task Reply(Account a, Ev ev, string reply, bool all);
}

/// <summary>Signs in to the provider of an account and passes the call on.</summary>
sealed class LiveCalendars(Config cfg) : ICalendars
{
    public async Task<List<Cal>> Calendars(Account a) => await a.Provider.Calendars(await OAuth.AccessToken(a, cfg));

    public async IAsyncEnumerable<Ev> Events(Account a, IEnumerable<Cal> cals, DateTime from, DateTime to)
    {
        var token = await OAuth.AccessToken(a, cfg); // also without calendars, to notice a sign-in that has ended
        await foreach (var ev in OneByOne(cals, cal => a.Provider.Events(token, cal, from, to))) yield return ev;
    }

    /// <summary>A calendar that the service refuses doesn't stop the ones after it; the error comes at the end.</summary>
    public static async IAsyncEnumerable<Ev> OneByOne(IEnumerable<Cal> cals, Func<Cal, Task<List<Ev>>> load)
    {
        string? refused = null;
        foreach (var cal in cals)
        {
            List<Ev> found = [];
            try { found = await load(cal); }
            catch (HttpRequestException e) when (e.StatusCode is not (null or HttpStatusCode.Unauthorized)) { refused ??= $"{cal.Name}: {e.Message}"; }
            foreach (var ev in found) yield return ev;
        }
        if (refused != null) throw new InvalidOperationException(refused);
    }

    public async Task<Ev?> Event(Account a, Cal cal, string id)
        => await a.Provider.Event(await OAuth.AccessToken(a, cfg), cal, id);

    public async Task<string> Create(Account a, Draft d, bool notify)
        => await a.Provider.Create(await OAuth.AccessToken(a, cfg), d, notify);

    public async Task Update(Account a, Ev old, Draft d, bool all, bool notify)
        => await a.Provider.Update(await OAuth.AccessToken(a, cfg), old, d, all, notify);

    public async Task Delete(Account a, Ev ev, bool all, bool notify)
        => await a.Provider.Delete(await OAuth.AccessToken(a, cfg), ev, all, notify);

    public async Task Reply(Account a, Ev ev, string reply, bool all)
        => await a.Provider.Reply(await OAuth.AccessToken(a, cfg), ev, reply, all);
}
