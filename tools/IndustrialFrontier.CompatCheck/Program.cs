using System.Text.Json;
using System.Text.Json.Serialization;
using IndustrialFrontier.CompatCheck;

// Usage: IndustrialFrontier.CompatCheck --game <folder> [--json <report.json>] [--first-party <name>]... <plugin.dll> [<plugin.dll>...]
//   --game         a retail Game2 folder or a reference-stub folder (scripts/Publish-RefStubs.ps1 layout)
//   --json         also write a machine-readable report (file names only, no local paths)
//   --first-party  another of our own assembly names (besides IndustrialFrontier.SE2.Plugin and IndustrialFrontier.Core)
//                  that must be beside each checked DLL that references it; it is resolved but not checked as the game
// Exit: 0 every reference resolves, 1 at least one break, 2 bad usage or unreadable input.
string? game = null, json = null;
var plugins = new List<string>();
var firstParty = new List<string>(CompatChecker.DefaultFirstParty);
for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--game" when i + 1 < args.Length: game = args[++i]; break;
        case "--json" when i + 1 < args.Length: json = args[++i]; break;
        case "--first-party" when i + 1 < args.Length: firstParty.Add(args[++i]); break;
        default:
            if (args[i].StartsWith("--", StringComparison.Ordinal)) return Usage("Unknown option " + args[i]);
            plugins.Add(args[i]);
            break;
    }
}
if (game is null || plugins.Count == 0) return Usage(null);
if (!Directory.Exists(game)) return Usage("Game build folder not found: " + game);
foreach (var plugin in plugins)
    if (!File.Exists(plugin)) return Usage("Plugin not found: " + plugin);

Console.WriteLine("Industrial Frontier offline compatibility check (metadata only; nothing is loaded or run)");
Console.WriteLine("Game build: " + Describe(game));
var reports = new List<CompatReport>();
using (var checker = new CompatChecker(game, firstParty))
{
    foreach (var plugin in plugins)
    {
        CompatReport report;
        try { report = checker.Check(plugin); }
        catch (BadImageFormatException ex) { return Usage(ex.Message); }
        reports.Add(report);
        Print(report);
    }
}
var failed = reports.Count(r => !r.Passed);
Console.WriteLine(failed == 0
    ? $"RESULT: PASS ({reports.Count} plugin DLL(s), every game reference resolves)"
    : $"RESULT: FAIL ({failed} of {reports.Count} plugin DLL(s) have breaks)");
if (json is not null)
{
    var options = new JsonSerializerOptions { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    File.WriteAllText(json, JsonSerializer.Serialize(new
    {
        schemaVersion = 1,
        kind = "industrial-frontier-compat-check",
        game = Describe(game),
        passed = failed == 0,
        plugins = reports.Select(r => new
        {
            plugin = r.Plugin, version = r.PluginVersion, passed = r.Passed,
            assemblies = r.Assemblies, firstParty = r.FirstParty, problems = r.Problems, warnings = r.Warnings
        })
    }, options));
}
return failed == 0 ? 0 : 1;

static void Print(CompatReport report)
{
    Console.WriteLine();
    Console.WriteLine($"Plugin {report.Plugin} {report.PluginVersion}: {(report.Passed ? "PASS" : "FAIL")}");
    var byAssembly = report.Problems.GroupBy(p => p.Assembly).ToDictionary(g => g.Key, g => g.ToList());
    foreach (var a in report.Assemblies)
    {
        var count = byAssembly.TryGetValue(a.Name, out var list) ? list.Count : 0;
        var version = a.FoundVersion is null ? "missing" : a.FoundVersion == a.ReferencedVersion ? a.FoundVersion : $"{a.ReferencedVersion} -> {a.FoundVersion}";
        Console.WriteLine($"  {a.Name} ({version}): {a.TypesChecked} types, {a.MembersChecked} members, {(count == 0 ? "ok" : count + " break(s)")}");
    }
    foreach (var name in report.FirstParty)
        Console.WriteLine($"  {name} (first-party, beside the DLL): resolved, not checked as the game");
    foreach (var group in report.Problems.GroupBy(p => p.Assembly))
    {
        Console.WriteLine($"  -- {group.Key}");
        foreach (var p in group)
        {
            Console.WriteLine($"     {p.Kind,-21} {p.Target}");
            Console.WriteLine($"     {"",-21} {p.Detail}");
            if (p.UsedBy.Count > 0) Console.WriteLine($"     {"",-21} used by {string.Join(", ", p.UsedBy.Take(5))}{(p.UsedBy.Count > 5 ? $" (+{p.UsedBy.Count - 5} more)" : "")}");
        }
    }
    foreach (var w in report.Warnings)
        Console.WriteLine($"  warning: {w.Assembly} {w.Target}: {w.Detail}");
}

// Path-free description of the folder: stub manifest identity, or the game version from VRage.Core.dll.
static string Describe(string dir)
{
    var manifest = Path.Combine(dir, "ref-stubs.json");
    if (File.Exists(manifest))
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(manifest));
            var root = doc.RootElement;
            string Get(string name) => root.TryGetProperty(name, out var v) ? v.ToString() : "?";
            return $"reference stubs, Steam build {Get("steamBuildId")}, game {Get("gameVersion")}";
        }
        catch (JsonException) { return "reference stubs (unreadable ref-stubs.json)"; }
    }
    var core = Path.Combine(dir, "VRage.Core.dll");
    if (File.Exists(core))
    {
        try { return "game assemblies, game " + System.Reflection.AssemblyName.GetAssemblyName(core).Version; }
        catch (BadImageFormatException) { }
    }
    return "assembly folder";
}

static int Usage(string? error)
{
    if (error is not null) Console.Error.WriteLine(error);
    Console.Error.WriteLine("Usage: IndustrialFrontier.CompatCheck --game <folder> [--json <report.json>] [--first-party <name>]... <plugin.dll> [<plugin.dll>...]");
    return 2;
}
