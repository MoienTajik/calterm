using Spectre.Console;

namespace Calterm;

/// <summary>
/// One calendar service. Everything that is special about Google or Outlook is behind this class; the rest of
/// calterm asks it and never checks which one it has. To add a service, derive from this and list it in All.
/// </summary>
abstract class Provider
{
    public static readonly Provider[] All = [new Google(), new Outlook()];
    public static Provider Get(string id) => All.First(p => p.Id == id);

    /// <summary>Used in accounts.json, config.toml and on the command line.</summary>
    public abstract string Id { get; }
    public abstract string Name { get; }
    public string Label => $"{Name} Calendar";
    public abstract Color Color { get; }

    // ---- what the app has to know about how it behaves ----

    /// <summary>What its video calls are called.</summary>
    public abstract string VideoCalls { get; }
    /// <summary>It emails guests on every change, whether asked to or not, so the app must say so first.</summary>
    public virtual bool AlwaysEmailsGuests => false;
    /// <summary>It only sends the beginning of the notes, so saving them back would lose text.</summary>
    public virtual bool ShortensNotes => false;

    // ---- signing in, see OAuth ----

    public abstract string AuthUrl { get; }
    public abstract string TokenUrl { get; }
    public abstract string Scope { get; }
    /// <summary>The part of Scope that allows changing events.</summary>
    public abstract string WriteScope { get; }
    public abstract string RedirectHost { get; }
    /// <summary>Added to the sign-in address, starting with an ampersand.</summary>
    public virtual string AuthExtras => "";
    protected virtual bool HasClientSecret => false;

    public string[] ConfigKeys => HasClientSecret ? [$"{Id}.client_id", $"{Id}.client_secret"] : [$"{Id}.client_id"];
    public virtual string ClientId(Config cfg) => Setting(cfg, "client_id");
    public virtual string ClientSecret(Config cfg) => HasClientSecret ? Setting(cfg, "client_secret") : "";

    string Setting(Config cfg, string name)
        => Environment.GetEnvironmentVariable($"CALTERM_{Id}_{name}".ToUpperInvariant()) ?? cfg[$"{Id}.{name}"];

    // ---- calendars and events ----

    public abstract Task<string> Email(string token);
    /// <summary>The main calendar comes first: new events go there unless the user picks another.</summary>
    public abstract Task<List<Cal>> Calendars(string token);
    public abstract Task<List<Ev>> Events(string token, Cal cal, DateTime from, DateTime to);
    /// <summary>One event, or the first event of a series. Null when it doesn't exist (any more).</summary>
    public abstract Task<Ev?> Event(string token, Cal cal, string id);
    /// <summary>Returns the id of the new event.</summary>
    public abstract Task<string> Create(string token, Draft d, bool notify);
    public abstract Task Update(string token, Ev old, Draft d, bool all, bool notify);
    public abstract Task Delete(string token, Ev ev, bool all, bool notify);
    /// <summary>Answers an invitation with yes, no or maybe, and lets the organizer know.</summary>
    public abstract Task Reply(string token, Ev ev, string reply, bool all);
}
