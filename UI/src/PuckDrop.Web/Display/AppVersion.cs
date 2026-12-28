using System.Reflection;

namespace PuckDrop.Web.Display;

/// <summary>
/// The commit this build came from. The .NET SDK appends it to the assembly's informational version
/// ("1.0.0+58e49cd…") when building from a git checkout.
/// </summary>
public static class AppVersion
{
    private const string CommitUrlBase = "https://github.com/ndoherty48/PuckDrop/commit/";
    private const int ShortLength = 7;

    /// <summary>Full commit SHA, or null when the app wasn't built from a git checkout.</summary>
    public static string? CommitSha { get; } = ParseCommitSha(
        typeof(AppVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);

    public static string? ParseCommitSha(string? informationalVersion)
    {
        var separator = informationalVersion?.IndexOf('+') ?? -1;
        if (separator < 0)
        {
            return null;
        }

        var sha = informationalVersion![(separator + 1)..];
        return sha.Length >= ShortLength && sha.All(char.IsAsciiHexDigit) ? sha : null;
    }

    public static string ShortSha(string sha) => sha[..ShortLength];

    public static string CommitUrl(string sha) => CommitUrlBase + sha;
}
