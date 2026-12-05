using System.Text;
using System.Text.RegularExpressions;

namespace IndustrialFrontier.SE2;

/// <summary>
/// The machine-specific values the sanitizer replaces. Every value is optional; an empty or missing value is
/// skipped. Paths are matched case-insensitively with either separator, and in their JSON-escaped form.
/// </summary>
public sealed record SanitizerContext(
    string? UserProfile = null,
    string? AppData = null,
    string? LocalAppData = null,
    IReadOnlyList<string>? SteamLibraries = null,
    string? MachineName = null,
    string? UserName = null);

/// <summary>
/// R00.5 player diagnostics: a pure text sanitizer, run on every text file in a bug report. It replaces the
/// AppData, LocalAppData, Steam library and user-profile paths with placeholders, then the machine and user
/// names, then any remaining "X:\Users\name" profile root, and drops every SteamID64-shaped token. It has no
/// clock, I/O or environment access: the caller supplies the context.
/// </summary>
public sealed class DiagnosticsSanitizer
{
    public const string UserProfilePlaceholder = "%USERPROFILE%";
    public const string AppDataPlaceholder = "%APPDATA%";
    public const string LocalAppDataPlaceholder = "%LOCALAPPDATA%";
    public const string SteamLibraryPlaceholder = "%STEAMLIBRARY%";
    public const string MachineNamePlaceholder = "%COMPUTERNAME%";
    public const string UserNamePlaceholder = "%USERNAME%";
    public const string SteamIdPlaceholder = "[steamid removed]";

    /// <summary>Names shorter than this are not replaced as bare words (they would erase ordinary text).
    /// They are still removed from every known path.</summary>
    public const int MinimumNameLength = 3;

    // SteamID64 values for individual accounts start with 7656119 and have 17 digits. Bounded by non-digits
    // so a longer number is not partly rewritten.
    private static readonly Regex SteamId64 = new(@"(?<!\d)7656119\d{10}(?!\d)", RegexOptions.CultureInvariant);

    // Safety net for any profile root the context did not name, such as another account's folder. The name
    // ends at a separator or whitespace; Public and Default are shared folders, not people.
    private static readonly Regex ProfileRoot = new(@"(?i)(?<![A-Za-z])[A-Za-z]:(\\\\|\\|/)Users(\\\\|\\|/)(?!(?:Public|Default|All Users)(?![^\\/\s]))[^\\/\s""'<>|:*?]+",
        RegexOptions.CultureInvariant);

    private readonly (Regex Pattern, string Placeholder)[] rules;

    public DiagnosticsSanitizer(SanitizerContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var paths = new List<(string Path, string Placeholder)>();
        void AddPath(string? path, string placeholder)
        {
            var trimmed = path?.Trim().TrimEnd('\\', '/');
            if (string.IsNullOrEmpty(trimmed) || trimmed.Length < 3) return;
            paths.Add((trimmed, placeholder));
        }
        AddPath(context.AppData, AppDataPlaceholder);
        AddPath(context.LocalAppData, LocalAppDataPlaceholder);
        foreach (var library in context.SteamLibraries ?? []) AddPath(library, SteamLibraryPlaceholder);
        AddPath(context.UserProfile, UserProfilePlaceholder);

        var list = new List<(Regex, string)>();
        // Longest first, so AppData (inside the profile) wins over the profile itself.
        foreach (var (path, placeholder) in paths.OrderByDescending(p => p.Path.Length))
            list.Add((PathPattern(path), placeholder));
        AddName(list, context.MachineName, MachineNamePlaceholder);
        AddName(list, context.UserName, UserNamePlaceholder);
        rules = [.. list];
    }

    public string Sanitize(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var result = text;
        foreach (var (pattern, placeholder) in rules)
            result = pattern.Replace(result, placeholder);
        result = ProfileRoot.Replace(result, UserProfilePlaceholder);
        return SteamId64.Replace(result, SteamIdPlaceholder);
    }

    // A path matches with either separator, a doubled (JSON-escaped) backslash, and any letter case. It must
    // end at a separator, quote or other non-name character, so "C:\Users\Al" does not eat "C:\Users\Alice".
    private static Regex PathPattern(string path)
    {
        var builder = new StringBuilder("(?i)");
        foreach (var c in path)
            builder.Append(c is '\\' or '/' ? @"(\\\\|\\|/)" : Regex.Escape(c.ToString()));
        builder.Append(@"(?![^\\/\s""'<>|:;,)\]}])");
        return new Regex(builder.ToString(), RegexOptions.CultureInvariant);
    }

    private static void AddName(List<(Regex, string)> list, string? name, string placeholder)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length < MinimumNameLength) return;
        list.Add((new Regex(@"(?i)(?<![\p{L}\p{N}_])" + Regex.Escape(trimmed) + @"(?![\p{L}\p{N}_])", RegexOptions.CultureInvariant),
            placeholder));
    }
}
