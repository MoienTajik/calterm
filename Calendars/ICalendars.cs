namespace Calterm;

/// <summary>The events of all accounts, as the screens and commands use them: real ones, or samples for --demo.</summary>
interface ICalendars
{
    /// <summary>Yields the events calendar by calendar, so that a failure keeps what came before it.</summary>
    IAsyncEnumerable<Ev> Events(Account a, IEnumerable<Cal> cals, DateTime from, DateTime to);
    /// <summary>Null when the event doesn't exist (any more).</summary>
    Task<Ev?> Event(Account a, Cal cal, string id);
    /// <summary>Returns the id of the new event.</summary>
    Task<string> Create(Account a, Draft d, bool notify);
    Task Update(Account a, Ev old, Draft d, bool all, bool notify);
    Task Delete(Account a, Ev ev, bool all, bool notify);
}

/// <summary>Signs in to the provider of an account and passes the call on.</summary>
sealed class LiveCalendars(Config cfg) : ICalendars
{
    public async IAsyncEnumerable<Ev> Events(Account a, IEnumerable<Cal> cals, DateTime from, DateTime to)
    {
        var token = await OAuth.AccessToken(a, cfg); // also without calendars, to notice a sign-in that has ended
        foreach (var cal in cals)
            foreach (var ev in await a.Provider.Events(token, cal, from, to)) yield return ev;
    }

    public async Task<Ev?> Event(Account a, Cal cal, string id)
        => await a.Provider.Event(await OAuth.AccessToken(a, cfg), cal, id);

    public async Task<string> Create(Account a, Draft d, bool notify)
        => await a.Provider.Create(await OAuth.AccessToken(a, cfg), d, notify);

    public async Task Update(Account a, Ev old, Draft d, bool all, bool notify)
        => await a.Provider.Update(await OAuth.AccessToken(a, cfg), old, d, all, notify);

    public async Task Delete(Account a, Ev ev, bool all, bool notify)
        => await a.Provider.Delete(await OAuth.AccessToken(a, cfg), ev, all, notify);
}
