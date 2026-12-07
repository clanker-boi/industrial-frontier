using System.Reflection;
using System.Text.Json.Nodes;

namespace IndustrialFrontier.SE2;

/// <summary>
/// How the running game build relates to the builds this plugin was compiled and tested against (R00.5 phase 6).
/// Tested: the running build is the built-against build or listed as tested. Anything else is untested, and
/// Unknown means a version could not be read; all three untested states pause ledger commands by default.
/// </summary>
public enum GameCompatibilityState { Tested, NewerUntested, OlderUntested, Unknown }

/// <summary>
/// The load-time compatibility verdict. Reading the ledger is never affected: only ledger COMMANDS pause on an
/// untested build, and only until the player opts in with "Allow on untested build" (owner decision Q3).
/// Pausing never alters, drops or rewrites saved data; the session keeps capturing the loaded bytes unchanged.
/// </summary>
public sealed record GameCompatibility(GameCompatibilityState State, string ModVersion, string? BuiltAgainst,
    IReadOnlyList<string> TestedOn, string? Running)
{
    public const string AllowSettingName = "Allow on untested build";

    public bool IsTested => State == GameCompatibilityState.Tested;

    public bool CommandsPaused(bool allowUntestedBuild) => !IsTested && !allowUntestedBuild;

    /// <summary>
    /// R01 D2 ("unknown means refuse"): Frontier Exchange trading (Set up, Bind, trades, Acknowledge and every port read)
    /// stops on any build that is not Tested, Unknown included. "Allow on untested build" does NOT lift it: that override
    /// is for the other ledger commands only, because a trade moves real items through native reads and writes that were
    /// verified on the tested build alone. Pausing the Exchange itself stays allowed (it only stops trades).
    /// </summary>
    public bool ExchangePaused => !IsTested;

    /// <summary>The panel banner (and HUD text once phase 4 adds notifications); null on a tested build.</summary>
    public string? Banner(bool allowUntestedBuild)
    {
        if (IsTested) return null;
        var tested = TestedOn.Count == 0 ? "an unknown build" : string.Join(", ", TestedOn);
        var situation = State switch
        {
            GameCompatibilityState.NewerUntested =>
                $"Space Engineers 2 was updated ({Running}). Industrial Frontier {ModVersion} was tested on {tested}.",
            GameCompatibilityState.OlderUntested =>
                $"This Space Engineers 2 build ({Running}) is older than the one Industrial Frontier {ModVersion} was tested on ({tested}). Update Space Engineers 2 in Steam.",
            _ => $"Industrial Frontier {ModVersion} could not confirm which Space Engineers 2 build is running (tested on {tested})."
        };
        return allowUntestedBuild
            ? $"{situation} Ledger commands are allowed because \"{AllowSettingName}\" is on in Settings; Frontier Exchange trading stays off on an untested build. Your world data is preserved."
            : $"{situation} Ledger commands are paused until a compatible version is installed. Your world data is preserved.";
    }

    /// <summary>One plugin-log line: no paths, only versions and the verdict.</summary>
    public string Describe(bool allowUntestedBuild) =>
        $"Compatibility: {State}; game {Running ?? "unknown"}; built against {BuiltAgainst ?? "unknown"}; " +
        $"tested on {(TestedOn.Count == 0 ? "none" : string.Join(",", TestedOn))}; mod {ModVersion}; " +
        $"ledger commands {(CommandsPaused(allowUntestedBuild) ? "paused" : "allowed")}" +
        (!IsTested && allowUntestedBuild ? " (allow on untested build is on)." : ".");
}

/// <summary>Reads the plugin's embedded version metadata and compares it with the running game build.</summary>
public static class GameCompatibilityCheck
{
    // Assembly metadata keys, written by src/IndustrialFrontier.SE2.Plugin/PluginVersion.props.
    public const string BuiltAgainstKey = "IF.BuiltAgainstGame";
    public const string TestedOnKey = "IF.TestedOnGame";
    public const string SteamBuildKey = "IF.SteamBuild";
    public const string FlavorKey = "IF.Flavor";
    public const string LedgerSchemaKey = "IF.LedgerSchema";

    /// <summary>
    /// builtAgainst and each comma-separated testedOn entry are four-part game versions such as 4.0.0.3169.
    /// running is the VRage.Core assembly version (the toolkit's GameVersion approach). A missing or unparsable
    /// value on either side gives Unknown: never assume a build is tested.
    /// </summary>
    public static GameCompatibility Evaluate(string? modVersion, string? builtAgainst, string? testedOn, Version? running)
    {
        var mod = DisplayVersion(modVersion);
        var built = Parse(builtAgainst);
        var tested = (testedOn ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(Parse).Where(v => v is not null).Select(v => v!).ToList();
        if (built is not null && !tested.Contains(built)) tested.Insert(0, built);
        var testedText = tested.Select(v => v.ToString()).ToArray();
        var runningText = running?.ToString();
        if (built is null || running is null || running.Revision < 0)
            return new(GameCompatibilityState.Unknown, mod, built?.ToString(), testedText, runningText);
        if (tested.Contains(running)) return new(GameCompatibilityState.Tested, mod, built.ToString(), testedText, runningText);
        var state = running > tested.Max()! ? GameCompatibilityState.NewerUntested : GameCompatibilityState.OlderUntested;
        return new(state, mod, built.ToString(), testedText, runningText);
    }

    public static GameCompatibility FromAssembly(Assembly plugin, Version? running)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        return Evaluate(plugin.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
            Metadata(plugin, BuiltAgainstKey), Metadata(plugin, TestedOnKey), running);
    }

    public static string? Metadata(Assembly assembly, string key) =>
        assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == key)?.Value;

    // "0.1.0+<sha>" displays as "0.1.0"; the commit stays in the assembly and build-info.json.
    internal static string DisplayVersion(string? informational)
    {
        if (string.IsNullOrWhiteSpace(informational)) return "(unknown version)";
        var plus = informational.IndexOf('+');
        return plus > 0 ? informational[..plus] : informational;
    }

    // Exactly four numeric parts, so 4.0.0.3169 never compares equal to a shortened 4.0.
    private static Version? Parse(string? text) =>
        Version.TryParse(text?.Trim(), out var version) && version.Revision >= 0 ? version : null;
}

/// <summary>
/// The "compatibility" section of %APPDATA%\SpaceEngineers2\IndustrialFrontier\settings.json. Off by default.
/// Pure: the settings file itself is read and written by the shared settings loader (R00.5 phase 4/5); this
/// type only maps its own section, so other sections stay untouched.
/// </summary>
public sealed record CompatibilitySettings(bool AllowUntestedBuild = false)
{
    public const string SectionName = "compatibility";

    public static CompatibilitySettings Default { get; } = new();

    /// <summary>Anything but a literal JSON true leaves the opt-in off.</summary>
    public static CompatibilitySettings FromSection(JsonObject? section) =>
        section?["allowUntestedBuild"] is JsonValue value && value.TryGetValue<bool>(out var allow) && allow
            ? new(true) : Default;

    public JsonObject ToSection() => new() { ["allowUntestedBuild"] = AllowUntestedBuild };
}
