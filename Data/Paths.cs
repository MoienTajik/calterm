namespace Calterm;

static class Paths
{
    public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "calterm");
    public static string Config => Path.Combine(Dir, "config.toml");
    public static string Accounts => Path.Combine(Dir, "accounts.json");
    public static string Latest => Path.Combine(Dir, "latest-version"); // when it was written is when GitHub was asked
}
