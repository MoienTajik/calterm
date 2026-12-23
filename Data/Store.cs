using System.Text.Json;
using System.Text.Json.Nodes;

namespace Calterm;

/// <summary>The connected accounts and their calendars, in accounts.json.</summary>
static class Store
{
    public static List<Account> Load()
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

    public static void Save(List<Account> accounts)
    {
        var arr = new JsonArray();
        foreach (var a in accounts)
        {
            var cals = new JsonArray();
            foreach (var c in a.Cals)
                cals.Add((JsonNode)new JsonObject { ["id"] = c.Id, ["name"] = c.Name, ["color"] = c.Hex, ["shown"] = c.Shown, ["writable"] = c.Writable });
            arr.Add((JsonNode)new JsonObject { ["provider"] = a.ProviderId, ["email"] = a.Email, ["calendars"] = cals });
        }
        Directory.CreateDirectory(Paths.Dir);
        using var file = File.Create(Paths.Accounts);
        using var writer = new Utf8JsonWriter(file, new() { Indented = true });
        arr.WriteTo(writer);
    }
}
