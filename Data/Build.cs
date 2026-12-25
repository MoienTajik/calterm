using System.Reflection;

namespace Calterm;

/// <summary>Values fixed when the binary was built.</summary>
static class Build
{
    static readonly Assembly Asm = typeof(Build).Assembly;
    public static string Version => Asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];
    public static readonly string GoogleClientId = Meta("GoogleClientId"), GoogleClientSecret = Meta("GoogleClientSecret");
    public static readonly string OutlookClientId = Meta("OutlookClientId");
    /// <summary>False for builds from source. Those aren't replaced by a release.</summary>
    public static bool IsRelease => GoogleClientId != "" && OutlookClientId != "";
    static string Meta(string key) => Asm.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == key)?.Value ?? "";
}
