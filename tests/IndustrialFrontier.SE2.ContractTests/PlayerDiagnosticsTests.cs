using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using IndustrialFrontier.Core;
using IndustrialFrontier.SE2.Plugin;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

// R00.5 phase 5. Every path and name below is synthetic; nothing reads or writes the real disk.
public sealed class DiagnosticsSanitizerTests
{
    private static readonly SanitizerContext Windows = new(
        UserProfile: @"C:\Users\Avery Quill",
        AppData: @"C:\Users\Avery Quill\AppData\Roaming",
        LocalAppData: @"C:\Users\Avery Quill\AppData\Local",
        SteamLibraries: [@"D:\Games\SteamLib"],
        MachineName: "QUILL-RIG-07",
        UserName: "Avery Quill");

    [Theory]
    [InlineData(@"log at C:\Users\Avery Quill\Documents\a.txt", @"log at %USERPROFILE%\Documents\a.txt")]
    [InlineData(@"c:/users/avery quill/Documents/a.txt", @"%USERPROFILE%/Documents/a.txt")]
    [InlineData(@"{""p"":""C:\\Users\\Avery Quill\\x""}", @"{""p"":""%USERPROFILE%\\x""}")]
    [InlineData(@"C:\Users\Avery Quill\AppData\Roaming\SpaceEngineers2\Temp", @"%APPDATA%\SpaceEngineers2\Temp")]
    [InlineData(@"C:\Users\Avery Quill\AppData\Local\Temp\x", @"%LOCALAPPDATA%\Temp\x")]
    [InlineData(@"D:\Games\SteamLib\steamapps\common\SpaceEngineers2", @"%STEAMLIBRARY%\steamapps\common\SpaceEngineers2")]
    [InlineData(@"D:\Games\SteamLib", @"%STEAMLIBRARY%")]
    public void KnownPathsBecomePlaceholdersInEveryForm(string input, string expected) =>
        Assert.Equal(expected, new DiagnosticsSanitizer(Windows).Sanitize(input));

    [Fact]
    public void APathPrefixDoesNotEatALongerSiblingName()
    {
        var sanitizer = new DiagnosticsSanitizer(Windows);
        Assert.Equal(@"D:\Games\SteamLibOld\x", sanitizer.Sanitize(@"D:\Games\SteamLibOld\x"));
    }

    [Fact]
    public void MachineAndUserNamesAreReplacedAsWholeWordsOnly()
    {
        var sanitizer = new DiagnosticsSanitizer(Windows with { UserName = "quill" });
        Assert.Equal("host %COMPUTERNAME% user %USERNAME% (QUILLS and quillpen stay)",
            sanitizer.Sanitize("host quill-rig-07 user Quill (QUILLS and quillpen stay)"));
    }

    [Fact]
    public void ShortNamesAreNotReplacedAsWordsButAreStillRemovedFromPaths()
    {
        var sanitizer = new DiagnosticsSanitizer(new(UserProfile: @"C:\Users\al", UserName: "al", MachineName: "PC"));
        Assert.Equal(@"PC al %USERPROFILE%\x", sanitizer.Sanitize(@"PC al C:\Users\al\x"));
    }

    [Theory]
    [InlineData("player 76561198012345678 joined", "player [steamid removed] joined")]
    [InlineData("id=76561197960287930;", "id=[steamid removed];")]
    [InlineData("a76561198012345678b", "a[steamid removed]b")]
    [InlineData("776561198012345678", "776561198012345678")] // 18 digits: not a SteamID64
    [InlineData("765611980123456", "765611980123456")]       // 15 digits
    [InlineData("76561298012345678", "76561298012345678")]   // wrong prefix
    public void SteamId64TokensAreDropped(string input, string expected) =>
        Assert.Equal(expected, new DiagnosticsSanitizer(new()).Sanitize(input));

    [Fact]
    public void AnyOtherProfileRootIsCaughtButSharedFoldersAreNot()
    {
        var sanitizer = new DiagnosticsSanitizer(new());
        Assert.Equal(@"%USERPROFILE%\Desktop and %USERPROFILE%/x and C:\Users\Public\y",
            sanitizer.Sanitize(@"E:\Users\someone_else\Desktop and c:/users/other/x and C:\Users\Public\y"));
    }

    [Theory]
    [InlineData(@"Z:\home\deckuser\.steam\steam\x", @"%USERPROFILE%\.steam\steam\x")]
    [InlineData(@"{""p"":""Z:\\home\\deckuser\\Games""}", @"{""p"":""%USERPROFILE%\\Games""}")]
    [InlineData("loaded /home/deckuser/.local/share/Steam/x", "loaded %USERPROFILE%/.local/share/Steam/x")]
    [InlineData("mac /Users/someone/Library/x", "mac %USERPROFILE%/Library/x")]
    [InlineData("/home/deckuser", "%USERPROFILE%")]
    [InlineData("https://example.org/home/page stays", "https://example.org/home/page stays")]
    public void LinuxAndProtonHomesAreCaught(string input, string expected) =>
        Assert.Equal(expected, new DiagnosticsSanitizer(new()).Sanitize(input));

    [Theory]
    [InlineData(@"C:\Users\John Smith\Documents\a.txt", @"%USERPROFILE%\Documents\a.txt")]
    [InlineData(@"profile C:\Users\John Smith", "profile %USERPROFILE%")]
    [InlineData("profile C:\\Users\\John Smith\r\nnext line", "profile %USERPROFILE%\r\nnext line")]
    [InlineData(@"{""p"":""C:\\Users\\John Smith""}", @"{""p"":""%USERPROFILE%""}")]
    [InlineData(@"{""p"":""C:\\Users\\John Smith\\x""}", @"{""p"":""%USERPROFILE%\\x""}")]
    [InlineData(@"(C:\Users\Mary Ann Lee)", "(%USERPROFILE%)")]
    [InlineData("/home/john smith/x", "%USERPROFILE%/x")]
    public void OtherAccountNamesWithSpacesAreRemovedWhole(string input, string expected)
    {
        var result = new DiagnosticsSanitizer(new()).Sanitize(input);
        Assert.Equal(expected, result);
        Assert.DoesNotContain("Smith", result);
    }

    [Theory]
    [InlineData(@"{""p"":""C:\\Users\\J\u00F6rg\\x""}", @"{""p"":""%USERPROFILE%\\x""}")]
    [InlineData(@"{""p"":""C:\\Users\\\u5F20\u4F1F\\x""}", @"{""p"":""%USERPROFILE%\\x""}")]
    [InlineData(@"{""p"":""/home/J\u00f6rg/x""}", @"{""p"":""%USERPROFILE%/x""}")]
    public void JsonEscapedNonAsciiNamesInOtherProfileRootsAreRemoved(string input, string expected) =>
        Assert.Equal(expected, new DiagnosticsSanitizer(new()).Sanitize(input));

    [Fact]
    public void KnownNonAsciiPathsAndNamesMatchTheirJsonEscapedForm()
    {
        var sanitizer = new DiagnosticsSanitizer(new(UserProfile: @"D:\Profiles\Jörg Ström", UserName: "Jörg Ström", MachineName: "Jörg-PC"));
        var json = System.Text.Json.JsonSerializer.Serialize(new { p = @"D:\Profiles\Jörg Ström\x", u = "Jörg Ström", m = "Jörg-PC" });
        Assert.Contains(@"\u00F6", json);
        var result = sanitizer.Sanitize(json);
        Assert.Equal(@"{""p"":""%USERPROFILE%\\x"",""u"":""%USERNAME%"",""m"":""%COMPUTERNAME%""}", result);
        Assert.Equal(@"{""p"":""%USERPROFILE%\\x""}", sanitizer.Sanitize(@"{""p"":""D:\\Profiles\\J\u00f6rg Str\u00f6m\\x""}"));
    }

    [Theory]
    [InlineData(@"saved to \\nas01\games\IF\x.zip", @"saved to %UNCPATH%\IF\x.zip")]
    [InlineData(@"{""p"":""\\\\nas01\\games\\IF""}", @"{""p"":""%UNCPATH%\\IF""}")]
    [InlineData(@"\\nas01.lan\Users$", "%UNCPATH%")]
    [InlineData(@"{""p"":""%APPDATA%\\SpaceEngineers2\\Temp""}", @"{""p"":""%APPDATA%\\SpaceEngineers2\\Temp""}")]
    [InlineData(@"{""p"":""D:\\Games\\x""}", @"{""p"":""D:\\Games\\x""}")]
    public void UncRootsAreReplacedButEscapedLocalSeparatorsAreNot(string input, string expected) =>
        Assert.Equal(expected, new DiagnosticsSanitizer(new()).Sanitize(input));

    [Theory]
    [InlineData("player [U:1:12345678] joined", "player [steamid removed] joined")]
    [InlineData("owner=[U:1:1]", "owner=[steamid removed]")]
    [InlineData("legacy STEAM_0:1:6172839 id", "legacy [steamid removed] id")]
    [InlineData("array [1:2:3] and [U:x:1] stay", "array [1:2:3] and [U:x:1] stay")]
    public void SteamId3AndSteamId2TokensAreDropped(string input, string expected) =>
        Assert.Equal(expected, new DiagnosticsSanitizer(new()).Sanitize(input));

    [Fact]
    public void SanitizingIsIdempotentAndHandlesEmptyInput()
    {
        var sanitizer = new DiagnosticsSanitizer(Windows);
        const string text = @"QUILL-RIG-07 C:\Users\Avery Quill\AppData\Roaming\x 76561198012345678 D:/Games/SteamLib/y";
        var once = sanitizer.Sanitize(text);
        Assert.Equal(once, sanitizer.Sanitize(once));
        Assert.DoesNotContain("Avery", once);
        Assert.DoesNotContain("QUILL", once);
        Assert.DoesNotContain("7656119", once);
        Assert.Equal(string.Empty, sanitizer.Sanitize(null));
    }
}

public sealed class BugReportComposerTests
{
    private static readonly DateTimeOffset Created = new(2026, 12, 4, 21, 58, 7, TimeSpan.Zero);
    private readonly string machine = Path.Combine(Path.GetTempPath(), "if-fake-" + Guid.NewGuid().ToString("N"));
    private string Profile => Path.Combine(machine, "Users", "Avery Quill");
    private string AppData => Path.Combine(Profile, "AppData", "Roaming");
    private DiagnosticsPaths Paths => DiagnosticsPaths.UnderAppData(AppData);
    private string GameLog => Path.Combine(AppData, "SpaceEngineers2", "Temp", "Logs", "SpaceEngineers2_20261204.log");
    private string Save => Path.Combine(AppData, "SpaceEngineers2", "Saves", "76561198012345678", "World", "Sandbox.sbc");
    private string OtherPlugin => Path.Combine(AppData, "SpaceEngineers2", "OtherPlugin", "other.log");

    private DiagnosticsSanitizer Sanitizer => new(new(Profile, AppData, MachineName: "QUILL-RIG-07", UserName: "Avery Quill"));

    private FakeDiagnosticsFileSystem Machine()
    {
        var files = new FakeDiagnosticsFileSystem();
        files.Seed(Save, "<world>secret</world>");
        files.Seed(OtherPlugin, "other plugin data");
        files.Seed(Path.Combine(Paths.Root, "lifecycle-1234.log"), $"started from {Profile} on QUILL-RIG-07\n");
        files.Seed(Path.Combine(Paths.Logs, DiagnosticsLog.FileNameFor(Created, 1234)), "session log\n");
        files.Seed(Path.Combine(Paths.Logs, "notes.txt"), "not a log");
        files.Seed(Paths.Settings, "{}");
        var log = new StringBuilder();
        for (var i = 0; i < 1200; i++)
            log.Append(i % 2 == 0 ? $"line {i} Plugin loaded from {Profile}\\mods by 76561198012345678\n" : $"line {i} unrelated render stats\n");
        log.Append("NullReferenceException in IndustrialFrontier\n");
        files.Seed(GameLog, log.ToString());
        return files;
    }

    private static BugReportSnapshot Snapshot(LedgerSnapshot? ledger, string? note = null) => new(
        Created, "0.1.0", "player", new string('a', 40), "4.0.0.3169", "4.0.0.3169", "not checked",
        "9.0.0", "Win32NT 10.0", "SinglePlayer", BugReportLedger.From(ledger), new DiagnosticsSettings(true, false), note);

    private static LedgerSnapshot Active(int trades = 3)
    {
        var state = FrontierState.Fixture();
        for (var i = 0; i < trades; i++)
            state = FrontierMarket.Trade(state, state.WorldId, new FrontierTrade(Guid.NewGuid(), "quarry", TradeSide.Buy, 1)).State;
        var session = new LedgerSessionState(isServer: true);
        Assert.Equal(WorldLedgerDecodeStatus.Valid, session.Init(WorldLedgerCodec.Encode(WorldLedger.Create(7, state))));
        return session.Capture();
    }

    private static Dictionary<string, byte[]> Unzip(byte[] zip)
    {
        using var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
        return archive.Entries.ToDictionary(e => e.FullName, e =>
        {
            using var stream = e.Open();
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            return copy.ToArray();
        });
    }

    [Fact]
    public void BundleHoldsTheDocumentedFilesAndTheManifestMatchesItsContents()
    {
        var files = Machine();
        var result = new BugReportComposer(files, Paths, Sanitizer).Compose(Snapshot(Active()), GameLog);

        Assert.Equal(Path.Combine(Paths.BugReports, "IF-bugreport-20261204-215807.zip"), result.ZipPath);
        var zip = Unzip(files.Content(result.ZipPath));
        var expected = new[]
        {
            "report.json", "ledger.json", "logs/" + DiagnosticsLog.FileNameFor(Created, 1234), "logs/lifecycle-1234.log",
            "game-log-excerpt.txt", "MANIFEST.txt"
        };
        Assert.Equal(expected, zip.Keys.ToArray());

        var manifest = Encoding.UTF8.GetString(zip["MANIFEST.txt"]);
        var listed = manifest.Split('\n').Where(l => l.StartsWith("  ", StringComparison.Ordinal) && l.Contains('\t'))
            .Select(l => l.Trim().Split('\t')).ToArray();
        Assert.Equal(zip.Keys.ToArray(), listed.Select(l => l[0]).ToArray());
        foreach (var line in listed.Where(l => l[0] != "MANIFEST.txt"))
        {
            Assert.Equal(zip[line[0]].Length.ToString(System.Globalization.CultureInfo.InvariantCulture), line[1]);
            Assert.Equal(Convert.ToHexString(SHA256.HashData(zip[line[0]])), line[2]);
        }
        foreach (var never in BugReportComposer.NeverIncluded) Assert.Contains(never, manifest);
        Assert.Equal(result.Entries.Select(e => e.Name), zip.Keys);
    }

    [Fact]
    public void ComposerOpensNothingOutsideTheModFolderExceptTheGameLogAndWritesOnlyBugReports()
    {
        var files = Machine();
        // A broken or hostile listing that leaks outside paths into the mod's folders must not be followed.
        files.InjectedListings[Paths.Logs] = [Path.Combine(Paths.Logs, "..", "..", "Saves", "session-20261204-000000-1.log")];
        files.InjectedListings[Paths.Root] = [OtherPlugin];

        new BugReportComposer(files, Paths, Sanitizer).Compose(Snapshot(Active()), GameLog);

        Assert.NotEmpty(files.Reads);
        foreach (var read in files.Reads)
            Assert.True(DiagnosticsPaths.IsInside(Paths.Root, read) || read == Path.GetFullPath(GameLog), $"Read outside the mod folder: {read}");
        Assert.DoesNotContain(Path.GetFullPath(Save), files.Reads);
        Assert.DoesNotContain(Path.GetFullPath(OtherPlugin), files.Reads);
        Assert.DoesNotContain(files.Reads, r => DiagnosticsPaths.IsInside(Paths.BugReports, r));
        Assert.Single(files.Writes);
        Assert.True(DiagnosticsPaths.IsInside(Paths.BugReports, files.Writes[0]));
        Assert.Empty(files.Deletes);
        Assert.Equal("<world>secret</world>", files.Text(Save));
    }

    [Fact]
    public void WithoutAGameLogNothingOutsideTheModFolderIsRead()
    {
        var files = Machine();
        var result = new BugReportComposer(files, Paths, Sanitizer).Compose(Snapshot(null), gameLogPath: null);
        Assert.All(files.Reads, read => Assert.True(DiagnosticsPaths.IsInside(Paths.Root, read)));
        var zip = Unzip(files.Content(result.ZipPath));
        Assert.DoesNotContain("game-log-excerpt.txt", zip.Keys);
        Assert.Contains("not included", Encoding.UTF8.GetString(zip["MANIFEST.txt"]));
    }

    [Fact]
    public void GameLogExcerptKeepsAtMost500MatchingLinesAndIsSanitized()
    {
        var files = Machine();
        var entries = new BugReportComposer(files, Paths, Sanitizer).BuildEntries(Snapshot(null), GameLog);
        var excerpt = Encoding.UTF8.GetString(entries.Single(e => e.Name == "game-log-excerpt.txt").Content);
        var lines = excerpt.TrimEnd('\n').Split('\n');

        Assert.StartsWith("# Lines matching", lines[0]);
        Assert.Contains("601 matched, the last 500 kept", lines[0], StringComparison.Ordinal);
        Assert.Equal(BugReportComposer.MaxExcerptLines, lines.Length - 1);
        Assert.All(lines.Skip(1), l => Assert.Matches(BugReportComposer.ExcerptFilter, l));
        Assert.Equal("NullReferenceException in IndustrialFrontier", lines[^1]);
        Assert.DoesNotContain("unrelated", excerpt);
        Assert.DoesNotContain("Avery", excerpt);
        Assert.DoesNotContain("76561198012345678", excerpt);
        Assert.Contains(@"%USERPROFILE%\mods", excerpt.Replace('/', '\\'));
    }

    [Fact]
    public void LegacyLifecycleLogsAreTheNewestFiveByLastWriteTimeNotByName()
    {
        var files = new FakeDiagnosticsFileSystem();
        // Written oldest first (the fake advances its clock on every write). By name, 9 and 80 would sort
        // newest; by last write, 30 and 4 are.
        int[] pids = [9, 80, 700, 6000, 50000, 4, 30];
        foreach (var pid in pids) files.Seed(Path.Combine(Paths.Root, $"lifecycle-{pid}.log"), $"pid {pid}\n");

        var entries = new BugReportComposer(files, Paths, Sanitizer).BuildEntries(Snapshot(null), gameLogPath: null);

        var legacy = entries.Select(e => e.Name).Where(n => n.StartsWith("logs/lifecycle-", StringComparison.Ordinal)).ToArray();
        Assert.Equal(["logs/lifecycle-30.log", "logs/lifecycle-4.log", "logs/lifecycle-50000.log", "logs/lifecycle-6000.log", "logs/lifecycle-700.log"], legacy);
    }

    [Fact]
    public void TheManifestDoesNotClaimPersonaNamesAreRemoved()
    {
        Assert.DoesNotContain(BugReportComposer.NeverIncluded, item => item.Contains("persona", StringComparison.OrdinalIgnoreCase));
        var entries = new BugReportComposer(Machine(), Paths, Sanitizer).BuildEntries(Snapshot(null), GameLog);
        var manifest = Encoding.UTF8.GetString(entries.Single(e => e.Name == BugReportComposer.ManifestName).Content);
        Assert.Contains(BugReportComposer.PersonaNotice, manifest);
        Assert.Contains("are NOT detected or removed", manifest);
    }

    [Fact]
    public void EveryTextEntryIsSanitizedIncludingThePlayerNote()
    {
        var files = Machine();
        var note = $"Crashed after trading. My save is in {Save}. Steam 76561198012345678, PC QUILL-RIG-07.";
        var entries = new BugReportComposer(files, Paths, Sanitizer).BuildEntries(Snapshot(Active(), note), GameLog);
        foreach (var entry in entries)
        {
            var text = Encoding.UTF8.GetString(entry.Content);
            Assert.DoesNotContain("Avery", text);
            Assert.DoesNotContain("QUILL-RIG-07", text);
            Assert.DoesNotContain("76561198012345678", text);
            Assert.DoesNotContain(machine, text);
        }
        var report = JsonNode.Parse(entries[0].Content)!;
        Assert.Equal("industrial-frontier-bug-report", (string?)report["kind"]);
        Assert.Contains("%APPDATA%", (string?)report["playerNote"]);
        Assert.True((bool)report["diagnostics"]!["verboseLogging"]!);
        Assert.Equal("Active", (string?)report["ledger"]!["mode"]);
        Assert.Equal(7, (long)report["ledger"]!["revision"]!);
    }

    [Fact]
    public void ActiveLedgerIsDecodedAndUnreadableLedgersCarryOnlyTheFirst4KiBAndTheHash()
    {
        var files = Machine();
        var composer = new BugReportComposer(files, Paths, Sanitizer);
        var active = Active();
        var decoded = JsonNode.Parse(composer.BuildEntries(Snapshot(active), null)[1].Content)!;
        Assert.Equal(WorldLedgerCodec.Kind, (string?)decoded["ledger"]!["Kind"]);
        Assert.Equal(3, decoded["ledger"]!["State"]!["Receipts"]!.AsArray().Count);
        Assert.Null(decoded["rawPayloadPrefix"]);

        var raw = "{" + new string('x', 10_000) + "}";
        var rejected = new LedgerSessionState(isServer: true);
        rejected.Init(raw);
        var ledger = JsonNode.Parse(composer.BuildEntries(Snapshot(rejected.Capture()), null)[1].Content)!;
        Assert.Equal("Rejected", (string?)ledger["mode"]);
        Assert.Equal("Corrupt", (string?)ledger["initStatus"]);
        Assert.Equal(10_002, (int)ledger["payloadBytes"]!);
        Assert.Equal(4_096, (int)ledger["rawPayloadPrefixBytes"]!);
        Assert.Equal(raw[..4096], (string?)ledger["rawPayloadPrefix"]);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw))), (string?)ledger["payloadSha256"]);
        Assert.Null(ledger["ledger"]);

        var oversize = new LedgerSessionState(isServer: true, maxPayloadBytes: WorldLedgerCodec.MaxPayloadBytes);
        oversize.Init(new string('y', WorldLedgerCodec.MaxPayloadBytes + 1));
        var held = JsonNode.Parse(composer.BuildEntries(Snapshot(oversize.Capture()), null)[1].Content)!;
        Assert.Equal("Quarantined", (string?)held["mode"]);
        Assert.Equal("Oversize", (string?)held["initStatus"]);
        Assert.Equal(4_096, (int)held["rawPayloadPrefixBytes"]!);
    }

    [Fact]
    public void ComposingWritesNothingToTheLedgerOrTheSave()
    {
        var files = Machine();
        var session = new LedgerSessionState(isServer: true);
        session.Init(WorldLedgerCodec.Encode(WorldLedger.Create(2, FrontierState.Fixture())));
        session.MarkReady();
        var before = session.Capture();
        var text = before.Text;

        new BugReportComposer(files, Paths, Sanitizer).Compose(Snapshot(before), GameLog);
        _ = LedgerDiagnosticsView.Format(before);

        Assert.Same(before, session.Capture());
        Assert.Equal(text, session.Capture().Text);
        Assert.Equal(2, session.Capture().Revision);
        Assert.True(session.IsReady);
        Assert.DoesNotContain(files.Writes, w => !DiagnosticsPaths.IsInside(Paths.Root, w));
        Assert.Equal("<world>secret</world>", files.Text(Save));
    }

    [Fact]
    public void ASecondReportInTheSameSecondGetsItsOwnName()
    {
        var files = Machine();
        var composer = new BugReportComposer(files, Paths, Sanitizer);
        var first = composer.Compose(Snapshot(null), null);
        var second = composer.Compose(Snapshot(null), null);
        Assert.EndsWith("IF-bugreport-20261204-215807.zip", first.ZipPath);
        Assert.EndsWith("IF-bugreport-20261204-215807-2.zip", second.ZipPath);
    }
}

public sealed class DiagnosticsPathsTests
{
    [Fact]
    public void InsideMeansTheFolderOrBelowItAfterNormalization()
    {
        var root = Path.Combine(Path.GetTempPath(), "if-fake", "IndustrialFrontier");
        Assert.True(DiagnosticsPaths.IsInside(root, root));
        Assert.True(DiagnosticsPaths.IsInside(root, Path.Combine(root, "logs", "a.log")));
        Assert.False(DiagnosticsPaths.IsInside(root, root + "Old"));
        Assert.False(DiagnosticsPaths.IsInside(root, Path.Combine(root, "..", "Saves", "x")));
        Assert.Equal(Path.Combine("A", "SpaceEngineers2", "IndustrialFrontier"), DiagnosticsPaths.UnderAppData("A").Root);
    }
}

public sealed class DiagnosticsLogTests
{
    private readonly DiagnosticsPaths paths = new(Path.Combine(Path.GetTempPath(), "if-fake-" + Guid.NewGuid().ToString("N"), "IndustrialFrontier"));

    [Fact]
    public void StartingASessionKeepsTheNewestFiveSessionsAndNothingElseIsDeleted()
    {
        var files = new FakeDiagnosticsFileSystem();
        files.Seed(Path.Combine(paths.Logs, "notes.log"), "keep");
        files.Seed(Path.Combine(paths.Logs, "session-garbage.log"), "keep");
        var now = new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
        for (var i = 0; i < 7; i++)
        {
            var at = now.AddHours(i);
            var log = DiagnosticsLog.StartSession(files, paths, () => at, 100 + i, verbose: false);
            log.Write("hello");
        }

        var kept = DiagnosticsLog.SessionFiles(files, paths).Select(Path.GetFileName).ToArray();
        Assert.Equal(Enumerable.Range(2, 5).Reverse().Select(i => DiagnosticsLog.FileNameFor(now.AddHours(i), 100 + i)), kept);
        Assert.True(files.FileExists(Path.Combine(paths.Logs, "notes.log")));
        Assert.True(files.FileExists(Path.Combine(paths.Logs, "session-garbage.log")));
        Assert.All(files.Deletes, d => Assert.True(DiagnosticsPaths.IsInside(paths.Logs, d)));
        Assert.Equal(2, files.Deletes.Count);
    }

    [Fact]
    public void ASessionStopsAtItsSizeCapWithOneTruncationLine()
    {
        var files = new FakeDiagnosticsFileSystem();
        var log = DiagnosticsLog.StartSession(files, paths, () => DateTimeOffset.UnixEpoch, 1, verbose: false, maxBytes: 1024);
        for (var i = 0; i < 100; i++) log.Write(new string('z', 40));
        var text = files.Text(log.Path);
        Assert.True(files.GetLength(log.Path) <= 1024 + 256);
        Assert.EndsWith(DiagnosticsLog.TruncatedLine + Environment.NewLine, text);
        Assert.Single(text.Split(DiagnosticsLog.TruncatedLine)[1..]);
        Assert.Equal(5L * 1024 * 1024, DiagnosticsLog.MaxSessionBytes);
    }

    [Fact]
    public void VerboseLinesAreWrittenOnlyWhileVerboseIsOn()
    {
        var files = new FakeDiagnosticsFileSystem();
        var log = DiagnosticsLog.StartSession(files, paths, () => DateTimeOffset.UnixEpoch, 1, verbose: false);
        log.Write("basic");
        log.Write("hidden", DiagnosticsLogLevel.Verbose);
        log.Verbose = true;
        log.Write("shown", DiagnosticsLogLevel.Verbose);
        var text = files.Text(log.Path);
        Assert.Contains(" basic", text);
        Assert.DoesNotContain("hidden", text);
        Assert.Contains("[verbose] shown", text);
        Assert.All(files.Writes, w => Assert.True(DiagnosticsPaths.IsInside(paths.Logs, w)));
    }
}

public sealed class DiagnosticsSettingsTests
{
    private readonly DiagnosticsPaths paths = new(Path.Combine(Path.GetTempPath(), "if-fake-" + Guid.NewGuid().ToString("N"), "IndustrialFrontier"));

    [Fact]
    public void MissingFileGivesDefaultsAndWritesNothing()
    {
        var files = new FakeDiagnosticsFileSystem();
        var launch = DiagnosticsSettings.LoadForLaunch(files, paths);
        Assert.Equal(DiagnosticsSettings.Default, launch.Settings);
        Assert.False(launch.Settings.VerboseLogging);
        Assert.Empty(files.Writes);
    }

    [Fact]
    public void VerboseTurnsOffAtTheNextLaunchUnlessKeepOnAndOtherSectionsSurvive()
    {
        var files = new FakeDiagnosticsFileSystem();
        files.Seed(paths.Settings, """{"hotkey":{"chord":"Ctrl+Shift+I"},"diagnostics":{"verboseLogging":true,"keepVerboseOn":false}}""");
        var launch = DiagnosticsSettings.LoadForLaunch(files, paths);
        Assert.False(launch.Settings.VerboseLogging);
        Assert.True(launch.ResetVerbose);
        var stored = JsonNode.Parse(files.Text(paths.Settings))!;
        Assert.Equal("Ctrl+Shift+I", (string?)stored["hotkey"]!["chord"]);
        Assert.False((bool)stored["diagnostics"]!["verboseLogging"]!);
        // Phase 4: written atomically, as one temp file in the mod folder moved over settings.json.
        var temp = Assert.Single(files.Writes);
        Assert.StartsWith(Path.GetFullPath(paths.Settings) + SettingsFile.TempMarker, temp);
        Assert.Equal((temp, Path.GetFullPath(paths.Settings)), Assert.Single(files.Moves));
        Assert.DoesNotContain(files.AllFiles, f => f.Contains(SettingsFile.TempMarker, StringComparison.Ordinal));

        var kept = new FakeDiagnosticsFileSystem();
        kept.Seed(paths.Settings, """{"diagnostics":{"verboseLogging":true,"keepVerboseOn":true}}""");
        var keptLaunch = DiagnosticsSettings.LoadForLaunch(kept, paths);
        Assert.Equal(new DiagnosticsSettings(true, true), keptLaunch.Settings);
        Assert.False(keptLaunch.ResetVerbose);
        Assert.Empty(kept.Writes);
    }

    [Fact]
    public void UnreadableFileGivesDefaultsAndIsNeverOverwritten()
    {
        var files = new FakeDiagnosticsFileSystem();
        files.Seed(paths.Settings, "{ not json");
        Assert.Equal(DiagnosticsSettings.Default, DiagnosticsSettings.LoadForLaunch(files, paths).Settings);
        Assert.False(new DiagnosticsSettings(true).Save(files, paths));
        Assert.Equal("{ not json", files.Text(paths.Settings));
        Assert.Empty(files.Writes);
    }

    [Fact]
    public void SaveCreatesTheFileInsideTheModFolder()
    {
        var files = new FakeDiagnosticsFileSystem();
        Assert.True(new DiagnosticsSettings(true, true).Save(files, paths));
        Assert.Equal(new DiagnosticsSettings(true, true), DiagnosticsSettings.LoadForLaunch(files, paths).Settings);
        Assert.All(files.Writes, w => Assert.True(DiagnosticsPaths.IsInside(paths.Root, w)));
    }
}

public sealed class LedgerDiagnosticsViewTests
{
    [Fact]
    public void ActiveViewShowsTheLast50ReceiptsNewestFirstAndThePayloadAgainstTheCap()
    {
        var state = FrontierState.Fixture();
        for (var i = 0; i < 60; i++)
            state = FrontierMarket.Trade(state, state.WorldId, new FrontierTrade(Guid.NewGuid(), "quarry", TradeSide.Buy, 1)).State;
        var session = new LedgerSessionState(isServer: true);
        var bytes = WorldLedgerCodec.Encode(WorldLedger.Create(9, state));
        session.Init(bytes);

        var view = LedgerDiagnosticsView.Format(session.Capture());

        Assert.Equal("Active", view.Mode);
        Assert.Equal("9", view.Revision);
        Assert.StartsWith($"{WorldLedgerCodec.Version} (", view.Schema);
        Assert.Equal(LedgerDiagnosticsView.MaxReceipts, view.Receipts.Count);
        Assert.StartsWith($"tick {state.Receipts[^1].Tick} ", view.Receipts[0]);
        Assert.Contains("of 4,194,304 bytes", view.PayloadSize);
        Assert.StartsWith(bytes.Length.ToString("N0", System.Globalization.CultureInfo.InvariantCulture), view.PayloadSize);
        Assert.Equal(FrontierState.FixtureWorld.ToString("N")[..8], view.WorldLedgerId);
        Assert.Contains(view.Stations, s => s.StartsWith("Quarry Exchange (here)", StringComparison.Ordinal));
        Assert.Empty(view.Reason);
    }

    [Theory]
    [InlineData("{bad", "corrupt")]
    public void UnreadableLedgerExplainsWhy(string payload, string reason)
    {
        var session = new LedgerSessionState(isServer: true);
        session.Init(payload);
        var view = LedgerDiagnosticsView.Format(session.Capture());
        Assert.Equal("Rejected", view.Mode);
        Assert.Contains(reason, view.Reason);
        Assert.Empty(view.Receipts);
        Assert.Equal("—", view.WorldLedgerId);
    }

    [Fact]
    public void NoSessionIsAnExplicitEmptyView()
    {
        var view = LedgerDiagnosticsView.Format((LedgerSnapshot?)null);
        Assert.Equal("Unloaded", view.Mode);
        Assert.Equal("—", view.Revision);
        Assert.Equal("No ledger is loaded.", view.Reason);
    }
}

[Collection("Isolated ledger runtime")]
public sealed class PlayerDiagnosticsAdapterTests
{
    [Theory]
    [InlineData(@"D:\SteamLibrary\steamapps\common\SpaceEngineers2\Game2\", @"D:\SteamLibrary")]
    [InlineData(@"C:\Program Files (x86)\Steam\SteamApps\common\SpaceEngineers2\Game2", @"C:\Program Files (x86)\Steam")]
    [InlineData("/home/p/.steam/steam/steamapps/common/SE2", "/home/p/.steam/steam")]
    [InlineData(@"C:\Games\SE2", null)]
    [InlineData("", null)]
    public void SteamLibraryIsTheFolderAboveSteamapps(string game, string? library) =>
        Assert.Equal(library, PlayerDiagnostics.SteamLibraryOf(game));

    [Fact]
    public void TheNewestGameLogIsTheOnlyOneChosen()
    {
        var appData = Path.Combine(Path.GetTempPath(), "if-fake-" + Guid.NewGuid().ToString("N"));
        var logs = Path.Combine(appData, "SpaceEngineers2", "Temp", "Logs");
        var files = new FakeDiagnosticsFileSystem();
        files.Seed(Path.Combine(logs, "b-older.log"), "old");
        files.Seed(Path.Combine(logs, "a-newer.log"), "new");
        files.Seed(Path.Combine(logs, "z.txt"), "not a log");
        Assert.Equal(Path.GetFullPath(Path.Combine(logs, "a-newer.log")), PlayerDiagnostics.FindGameLog(files, appData));
        Assert.Null(PlayerDiagnostics.FindGameLog(new FakeDiagnosticsFileSystem(), appData));
        Assert.Empty(files.Reads);
    }

    [Fact]
    public void CaptureCopiesThePublishedSnapshotAndReportsTheLoadTimeCompatibility()
    {
        var session = new LedgerSessionState(isServer: true);
        session.Init(string.Empty);
        var at = new DateTimeOffset(2026, 12, 4, 0, 0, 0, TimeSpan.Zero);
        var snapshot = PlayerDiagnostics.Capture(session.Capture(), "SinglePlayer", "4.0.0.3169", DiagnosticsSettings.Default, "note", at);
        Assert.Equal(LedgerSessionMode.Uninitialized, snapshot.Ledger.Mode);
        var compatibility = LedgerRuntime.Compatibility;
        Assert.Equal(PlayerDiagnostics.DescribeCompatibility(compatibility, LedgerRuntime.AllowUntestedBuild), snapshot.Compatibility);
        Assert.StartsWith(compatibility.State.ToString() + " ", snapshot.Compatibility);
        Assert.DoesNotContain("not checked", snapshot.Compatibility);
        Assert.Equal("4.0.0.3169", snapshot.RunningGame);
        Assert.Equal(at, snapshot.CreatedUtc);
        Assert.Equal(Environment.Version.ToString(), snapshot.Runtime);
    }
}
