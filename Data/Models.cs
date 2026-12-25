using Spectre.Console;

namespace Calterm;

/// <summary>End is exclusive: a one-day all-day event ends at midnight of the next day.</summary>
record Ev(string Title, DateTime Start, DateTime End, bool AllDay, Cal Cal, string Where, string Link, string Notes)
{
    public string Id = "", SeriesId = ""; // SeriesId is empty for events that don't repeat
    public string Call = "";              // meeting link; Link is the event's own page
    public bool Mine = true;              // false when someone else is the organizer
    public string Organizer = "";         // who it is from; empty for the user's own events
    public string? Reply;                 // the user's own answer to an invitation: yes, no, maybe or "" for none yet; null when not invited
    public bool Declined => Reply == "no";
    public List<Guest> Guests = new();    // everyone invited except the user
}

record Guest(string Email, string Reply);

/// <summary>What the event form saves. Id is made by calterm, so that a retry can't create the event twice.</summary>
record Draft(
    string Id, string Title, DateTime Start, DateTime End, bool AllDay, Cal Cal,
    string Where, string Notes, List<string> Guests, bool Video, string Repeat);

class Cal
{
    public string Id = "", Name = "", Hex = "";
    public bool Shown = true, Writable;
    public Color Color => Theme.Hex(Hex, Theme.Acc);
}

class Account
{
    public string ProviderId = "", Email = "";
    public List<Cal> Cals = new();
    public string? Error;
    public Provider Provider => Provider.Get(ProviderId);
    public bool CanEdit => Cals.Any(c => c.Writable);
    public string Key => $"{ProviderId}:{Email}";
}
