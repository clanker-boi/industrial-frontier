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
/// names, then any remaining profile root ("X:\Users\name", a Proton "Z:\home\name", "/home/name" or
/// "/Users/name", including names with spaces or JSON \uXXXX escapes), then UNC "\\host\share" roots, and
/// drops every SteamID64, SteamID2 (STEAM_X:Y:Z) and SteamID3 ([U:1:n]) token. Known paths and names also match
/// their JSON \uXXXX-escaped form. It has no clock, I/O or environment access: the caller supplies the context.
/// Persona names cannot be recognised in free text and are not removed.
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
    public const string UncPathPlaceholder = "%UNCPATH%";

    /// <summary>Names shorter than this are not replaced as bare words (they would erase ordinary text).
    /// They are still removed from every known path.</summary>
    public const int MinimumNameLength = 3;

    // SteamID64 values for individual accounts start with 7656119 and have 17 digits. Bounded by non-digits
    // so a longer number is not partly rewritten.
    // SteamID2 (STEAM_X:Y:Z) and SteamID3 ([U:1:n], any account type letter) name the same accounts.
    private static readonly Regex SteamId64 = new(@"(?<!\d)7656119\d{10}(?!\d)", RegexOptions.CultureInvariant);
    private static readonly Regex SteamIdText = new(@"(?i)\bSTEAM_[0-5]:[01]:\d+\b|\[[IUMGAPCgTLca]:[0-5]:\d+(:\d+)?\]",
        RegexOptions.CultureInvariant);

    // One character of a folder name: a JSON \uXXXX escape (a non-ASCII name as System.Text.Json writes it) or
    // any character that cannot be a separator. "Spaced" also allows spaces, for names such as "John Smith".
    private const string NameChar = @"(?:\\u[0-9A-Fa-f]{4}|[^\\/\s""'<>|:*?])";
    private const string SpacedNameChar = @"(?:\\u[0-9A-Fa-f]{4}|[^\\/\r\n""'<>|:*?])";
    // A single backslash before "uXXXX" starts a JSON escape inside a name, not a separator.
    private const string Separator = @"(?:\\\\|\\(?!u[0-9A-Fa-f]{4})|/)";

    // A profile folder name. With spaces it must run up to the next separator, closing quote, bracket or line
    // end; otherwise it stops at whitespace. Over-redacting a following word is acceptable, leaking a surname
    // ("C:\Users\John Smith" becoming "%USERPROFILE% Smith") is not.
    private const string ProfileName =
        "(?:" + SpacedNameChar + "+?(?=" + Separator + ")|" + SpacedNameChar + "+?(?=[\"'<>|)\\]}\r]|$)|" + NameChar + "+)";

    // Safety net for any profile root the context did not name: another account's folder on Windows, the
    // Proton/Wine view of a Linux home (Z:\home\name) and native Linux or macOS homes. Public and Default are
    // shared folders, not people.
    private static readonly Regex ProfileRoot = new(
        @"(?i)(?:(?<![A-Za-z])[A-Za-z]:" + Separator + "(?:Users|home)" + Separator + @"|(?<![\w.~/\\%])/(?:home|Users)/)" +
        @"(?!(?:Public|Default|All Users)(?![^\\/\s]))" + ProfileName,
        RegexOptions.CultureInvariant | RegexOptions.Multiline);

    // A UNC root \\host\share (or its JSON-escaped form). The lookbehind keeps "C:\\x", "a\\b" and
    // "%APPDATA%\\b" (an escaped separator inside a path or after a placeholder) out.
    private static readonly Regex UncRoot = new(
        @"(?<![\w\\:%])(?:\\\\\\\\|\\\\)[A-Za-z0-9._$-]+(?:\\\\|\\)" + NameChar + "+",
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
        result = UncRoot.Replace(result, UncPathPlaceholder);
        result = SteamIdText.Replace(result, SteamIdPlaceholder);
        return SteamId64.Replace(result, SteamIdPlaceholder);
    }

    // A path matches with either separator, a doubled (JSON-escaped) backslash, and any letter case. It must
    // end at a separator, quote or other non-name character, so "C:\Users\Al" does not eat "C:\Users\Alice".
    private static Regex PathPattern(string path)
    {
        var builder = new StringBuilder("(?i)");
        foreach (var c in path)
            builder.Append(c is '\\' or '/' ? @"(\\\\|\\|/)" : CharPattern(c));
        builder.Append(@"(?![^\\/\s""'<>|:;,)\]}])");
        return new Regex(builder.ToString(), RegexOptions.CultureInvariant);
    }

    private static void AddName(List<(Regex, string)> list, string? name, string placeholder)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length < MinimumNameLength) return;
        var builder = new StringBuilder();
        foreach (var c in trimmed) builder.Append(CharPattern(c));
        list.Add((new Regex(@"(?i)(?<![\p{L}\p{N}_])" + builder + @"(?![\p{L}\p{N}_])", RegexOptions.CultureInvariant),
            placeholder));
    }

    // A non-ASCII character also matches its JSON \uXXXX escape (System.Text.Json's default encoder writes
    // "J\u00F6rg" for "Jörg"), in either hex case.
    private static string CharPattern(char c) =>
        c < 0x80
            ? Regex.Escape(c.ToString())
            : "(?:" + Regex.Escape(c.ToString()) + "|" + @"\\u" + ((int)c).ToString("X4", System.Globalization.CultureInfo.InvariantCulture) + ")";
}
