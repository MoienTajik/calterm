using System.Text.Json;
using System.Text.Json.Nodes;

namespace Calterm;

/// <summary>
/// The connected accounts and their calendars, in accounts.json. Several calterms can be open at once, so each
/// change is made to what the file holds now, not to what this one read when it started.
/// </summary>
static class Store
{
    /// <summary>Adds an account, or replaces the one with the same key.</summary>
    public static void Put(Account a) => Change(list => { if (!Replace(list, a)) list.Add(a); });
    /// <summary>Saves changes to an account, unless another calterm has removed it.</summary>
    public static void Update(Account a) => Change(list => Replace(list, a));
    /// <summary>Saves which calendars an account has. What is hidden stays as the file says, because another calterm may have changed that.</summary>
    public static void UpdateCalendars(Account a) => Change(list =>
    {
        if (list.Find(x => x.Key == a.Key) is not { } saved) return;
        saved.Cals = a.Cals.Select(c => new Cal
        {
            Id = c.Id, Name = c.Name, Hex = c.Hex, Writable = c.Writable, Shown = saved.Cals.Find(s => s.Id == c.Id)?.Shown ?? c.Shown,
        }).ToList();
    });
    public static void Remove(Account a) => Change(list => list.RemoveAll(x => x.Key == a.Key));

    static bool Replace(List<Account> list, Account a)
    {
        var i = list.FindIndex(x => x.Key == a.Key);
        if (i >= 0) list[i] = a;
        return i >= 0;
    }

    static void Change(Action<List<Account>> change)
    {
        Directory.CreateDirectory(Paths.Dir);
        using var _ = Lock();
        var list = Read();
        change(list);
        Save(list);
    }

    static FileStream Lock()
    {
        for (var tries = 0; ; tries++)
            try { return new FileStream(Paths.Accounts + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (tries < 100) { Thread.Sleep(20); } // another calterm is saving
    }

    public static List<Account> Load()
    {
        if (!File.Exists(Paths.Accounts)) return new();
        using var _ = Lock(); // Windows can't replace the file while it is being read
        return Read();
    }

    static List<Account> Read()
    {
        var list = new List<Account>();
        if (!File.Exists(Paths.Accounts)) return list;
        foreach (var a in JsonNode.Parse(File.ReadAllText(Paths.Accounts))!.AsArray())
        {
            var acc = new Account { ProviderId = (string)a!["provider"]!, Email = (string)a["email"]! };
            foreach (var c in a["calendars"]!.AsArray())
                acc.Cals.Add(new Cal
                {
                    Id = (string)c!["id"]!, Name = (string)c["name"]!, Hex = (string)c["color"]!,
                    Shown = (bool)c["shown"]!, Writable = (bool?)c["writable"] ?? false,
                });
            list.Add(acc);
        }
        return list;
    }

    static void Save(List<Account> accounts)
    {
        var arr = new JsonArray();
        foreach (var a in accounts)
        {
            var cals = new JsonArray();
            foreach (var c in a.Cals)
                cals.Add((JsonNode)new JsonObject { ["id"] = c.Id, ["name"] = c.Name, ["color"] = c.Hex, ["shown"] = c.Shown, ["writable"] = c.Writable });
            arr.Add((JsonNode)new JsonObject { ["provider"] = a.ProviderId, ["email"] = a.Email, ["calendars"] = cals });
        }
        // written next to it and then moved, so that nobody reads half a file
        using (var file = File.Create(Paths.Accounts + ".new"))
        using (var writer = new Utf8JsonWriter(file, new() { Indented = true })) arr.WriteTo(writer);
        File.Move(Paths.Accounts + ".new", Paths.Accounts, overwrite: true);
    }
}
