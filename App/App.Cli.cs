using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Calterm;

/// <summary>The commands for scripts and AI agents. They never ask anything; what they can't do is an error.</summary>
sealed partial class App
{
    const string Help = """
        calterm                      open the calendar
        calterm --demo               sample data, no account needed (also works with the commands below)

        calterm event list           [--search TEXT] [--from DATE] [--to DATE] [--calendar NAME] [--account EMAIL]
        calterm event create         --title TEXT --date DATE --time TIME
                                     [--calendar NAME] [--account EMAIL] [--repeat daily|weekly|monthly|yearly]
                                     [--guests A,B] [--video] [--where TEXT] [--notes TEXT] [--notify]
        calterm event edit ID        any of --title --date --time --guests --video --where --notes, [--all] [--notify]
        calterm event delete ID      [--all] [--notify]
        calterm event reply ID yes|maybe|no   answer an invitation and tell the organizer, [--all]
        calterm account list
        calterm account add          [google|outlook]
        calterm account remove EMAIL
        calterm update               install the newest version

        -o json    print one line of JSON. Errors are {"error":"..."} on stderr. Exit code: 0 ok, 1 failed, 2 wrong usage.

        DATE       2026-12-24, 24 dec, today, tomorrow, fri. For create and edit also "24 dec to 26 dec".
        TIME       13:00-14:30, 1pm-2pm, "all day". Only a start, such as 13:00, means 1 hour, or keeps the length on edit.
        ID         the id from "event list". Times are in this computer's time zone.
        list       shows 7 days from today; --to is included. Hidden calendars are left out unless named with --calendar.
        --search   finds events with all these words in the title, place, notes or guests, from a year ago to a year
                   from now unless --from or --to say otherwise.
        all-day    events have dates only, and their end is the last day.
        EMAIL      if Google and Outlook use the same address, put the service first: outlook:me@example.com.
        --all      for repeating events: change, delete or answer the whole series instead of this event only.
        --guests   replaces the guest list. --notes replaces the notes. Use "" to clear a field.
        --notify   email the guests. Without it nobody is emailed. Outlook always emails guests, so there it is required.

        """;

    // what each command accepts besides -o and --demo; a trailing = means that the option takes a value
    static readonly Dictionary<string, string[]> Commands = new()
    {
        ["event list"] = ["search=", "from=", "to=", "calendar=", "account="],
        ["event create"] = ["title=", "date=", "time=", "calendar=", "account=", "repeat=", "guests=", "video", "where=", "notes=", "notify"],
        ["event edit"] = ["title=", "date=", "time=", "guests=", "video", "where=", "notes=", "all", "notify"],
        ["event delete"] = ["all", "notify"], ["event reply"] = ["all"],
        ["account list"] = [], ["account add"] = [], ["account remove"] = [], ["update"] = [],
    };

    sealed class UsageException(string message) : Exception(message);

    /// <summary>Runs a command and returns its exit code, or null when the calendar should open.</summary>
    int? Cli(string[] args)
    {
        var json = false;
        try
        {
            // look for the output format first, so that every error comes out in it
            for (var i = 0; i < args.Length; i++)
                if (args[i] is "-o" or "--output" && i + 1 < args.Length && args[i + 1] == "json" || args[i] is "-o=json" or "--output=json" or "-ojson") json = true;
            var words = new List<string>();
            var opt = new Dictionary<string, string>();
            for (var i = 0; i < args.Length; i++)
            {
                var arg = args[i];
                if (arg == "-h") arg = "--help";
                if (arg.StartsWith("-o") && arg != "-o") arg = "--output=" + arg[2..].TrimStart('=');
                if (arg == "-o") arg = "--output";
                if (!arg.StartsWith("--")) { words.Add(arg); continue; }
                var eq = arg.IndexOf('=');
                var name = eq < 0 ? arg[2..] : arg[2..eq];
                var takesValue = name == "output" || Commands.Values.Any(o => o.Contains(name + "="));
                if (!takesValue) opt[name] = eq < 0 ? "" : throw new UsageException($"--{name} takes no value.");
                else opt[name] = eq >= 0 ? arg[(eq + 1)..]
                    : i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[++i] : throw new UsageException($"--{name} needs a value.");
            }
            if (opt.Remove("version")) { Console.WriteLine("calterm " + Build.Version); return 0; }
            if (opt.Remove("help")) { Console.Write(Help + $"\nSettings: {Paths.Config}\n"); return 0; }
            if (opt.Remove("selftest")) return Selftest();
            if (opt.Remove("output", out var format) && format is not ("json" or "text")) throw new UsageException($"Unknown output format: {format}. Use json or text.");
            demo = opt.Remove("demo");
            return Command(words, opt, json);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(json ? ToText(new JsonObject { ["error"] = Why(e) }) : Why(e));
            return e is UsageException ? 2 : 1;
        }
    }

    int? Command(List<string> words, Dictionary<string, string> opt, bool json)
    {
        if (words.Count == 0)
        {
            if (json) throw new UsageException("Add a command, such as: calterm event list -o json");
            if (opt.Count > 0) throw new UsageException($"Unknown option: --{opt.Keys.First()}");
            Open();
            return null;
        }
        var command = string.Join(" ", words.Take(words[0] == "update" ? 1 : 2));
        if (!Commands.TryGetValue(command, out var allowed)) throw new UsageException($"Unknown command: {command}. See calterm --help");
        if (opt.Keys.FirstOrDefault(k => !allowed.Contains(k) && !allowed.Contains(k + "=")) is { } bad)
            throw new UsageException($"calterm {command} has no option --{bad}. See calterm --help");
        var wants = command is "event edit" or "event delete" or "account remove" ? 3 : command == "update" ? 1 : 2;
        if (command == "event reply" && (wants = 4) > words.Count) throw new UsageException("calterm event reply needs an event id and yes, maybe or no.");
        if (words.Count < wants) throw new UsageException($"calterm {command} needs {(command == "account remove" ? "an email address" : "an event id")}.");
        if (words.Count > wants + (command == "account add" ? 1 : 0)) throw new UsageException($"Unexpected: {words[^1]}. Put text with spaces in quotes.");

        if (command == "update") return Update(json).GetAwaiter().GetResult();
        Open();
        var target = words.ElementAtOrDefault(2);
        return command switch
        {
            "event list" => ListEvents(opt, json).GetAwaiter().GetResult(),
            "event create" => SaveEvent(null, opt, json).GetAwaiter().GetResult(),
            "event edit" => SaveEvent(target, opt, json).GetAwaiter().GetResult(),
            "event delete" => DeleteById(target!, opt, json).GetAwaiter().GetResult(),
            "event reply" => ReplyById(target!, words[3], opt, json).GetAwaiter().GetResult(),
            "account add" => AddAccountCommand(target, json),
            "account remove" => RemoveAccountCommand(target!, json),
            _ => ListAccounts(json),
        };
    }

    static async Task<int> Update(bool json)
    {
        if (json) throw new UsageException("calterm update has no JSON output.");
        string? version = null;
        // the install scripts read this too: install what is there, whatever its version
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CALTERM_DOWNLOAD")))
        {
            if (!Build.IsRelease) throw new InvalidOperationException("This calterm was built from source. Build it again to update it.");
            version = await Updates.Newer(now: true);
            if (version == null) { Console.WriteLine($"calterm {Build.Version} is the newest version."); return 0; }
        }
        return await Updates.Install(version);
    }

    static string Why(Exception e) => e is TaskCanceledException ? "No answer in time." : e.Message;

    /// <summary>One line of JSON with readable letters and emoji.</summary>
    static string ToText(JsonNode node)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping })) node.WriteTo(w);
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    static JsonArray Items(IEnumerable<JsonObject> items) => new(items.ToArray<JsonNode?>());

    // ---------------------------------------------------------------- accounts

    int AddAccountCommand(string? providerId, bool json)
    {
        if (json || demo || Console.IsInputRedirected) throw new UsageException("Adding an account needs a person at the terminal: run calterm account add.");
        AddAccount(providerId);
        return 0;
    }

    int RemoveAccountCommand(string email, bool json)
    {
        if (demo) throw new InvalidOperationException("Demo accounts can't be removed.");
        var found = Named(email);
        if (found.Count > 1) throw new UsageException(Several(email, found));
        Remove(found[0]);
        Console.WriteLine(json ? ToText(new JsonObject { ["removed"] = found[0].Email, ["provider"] = found[0].ProviderId }) : $"Removed {found[0].Key}");
        return 0;
    }

    /// <summary>The accounts meant by an email address, or by one with its service in front, such as outlook:me@example.com.</summary>
    List<Account> Named(string name)
    {
        var found = accounts.Where(a => name.Equals(a.Email, StringComparison.OrdinalIgnoreCase) || name.Equals(a.Key, StringComparison.OrdinalIgnoreCase)).ToList();
        return found.Count > 0 ? found : throw new InvalidOperationException($"No account {name}. Connected: {string.Join(", ", accounts.Select(a => a.Key))}.");
    }

    static string Several(string name, List<Account> found) => $"Several accounts use {name}. Name one: {string.Join(" or ", found.Select(a => a.Key))}.";

    int ListAccounts(bool json)
    {
        if (!json)
            foreach (var a in accounts) Console.WriteLine($"{a.ProviderId,-8} {a.Email}  ({a.Cals.Count(c => c.Shown)} of {a.Cals.Count} calendars shown)");
        else
            Console.WriteLine(ToText(new JsonObject
            {
                ["accounts"] = Items(accounts.Select(a => new JsonObject
                {
                    ["provider"] = a.ProviderId, ["email"] = a.Email,
                    ["calendars"] = Items(a.Cals.Select(c => new JsonObject { ["name"] = c.Name, ["id"] = c.Id, ["shown"] = c.Shown, ["canEdit"] = c.Writable })),
                })),
            }));
        return 0;
    }
}
