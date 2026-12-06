using System.Text;
using System.Text.Json.Nodes;
using IndustrialFrontier.Core;
using IndustrialFrontier.SE2;
using IndustrialFrontier.SE2.Plugin;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

// R00.5 phase 6: version metadata, the load-time compatibility check, the paused-commands state and the
// ledger schema session behaviour (v2 from R00.5 phase 6, v3 from R01 phase E2). Engine-free; the retail
// banner run is deferred (see the plan).
[Collection("Isolated ledger runtime")]
public sealed class VersioningTests
{
    private static readonly Guid World = FrontierState.FixtureWorld;
    private static readonly Version Retail = new(4, 0, 0, 3169);

    private static LedgerCommandContext Context(LedgerSessionState session) =>
        new(LedgerCaller.AuthenticatedServer, session.SessionGeneration,
            session.Mode == LedgerSessionMode.Unloaded ? -1 : session.Capture().Revision);

    private const string Item = "248b2687-a9c6-4806-8c55-d0fe4ba65784";

    private static string V3(long revision = 5) =>
        Encoding.UTF8.GetString(WorldLedgerCodec.Encode(WorldLedger.Create(revision, FrontierState.Fixture())));

    // v1, v2 and v3 share one shape while no Exchange is set up, so a canonical older payload is the current
    // payload with the old version number.
    private static string Older(int version, long revision = 5) => V3(revision).Replace("\"Version\":3,", $"\"Version\":{version},");
    private static string V1(long revision = 5) => Older(1, revision);
    private static string V2(long revision = 5) => Older(2, revision);

    private static string Future(long revision = 5) =>
        V3(revision).Replace("\"Version\":3,", $"\"Version\":{WorldLedgerCodec.Version + 1},");

    private static LedgerSessionState Loaded(string payload, Func<bool>? paused = null)
    {
        var session = new LedgerSessionState(true, WorldLedgerCodec.MaxPayloadBytes, LedgerAuthorityEnvironment.SinglePlayer)
        {
            CommandsPaused = paused
        };
        session.Init(payload);
        session.MarkReady();
        return session;
    }

    // ---- compatibility check ------------------------------------------------------------------------------

    [Fact]
    public void SameBuildIsTestedAndNeverPauses()
    {
        var check = GameCompatibilityCheck.Evaluate("0.1.0+abc123", "4.0.0.3169", null, Retail);
        Assert.Equal(GameCompatibilityState.Tested, check.State);
        Assert.False(check.CommandsPaused(false));
        Assert.Null(check.Banner(false));
        Assert.Equal("0.1.0", check.ModVersion);
        Assert.Equal(["4.0.0.3169"], check.TestedOn);
    }

    [Fact]
    public void NewerUntestedBuildPausesCommandsWithThePlannedBannerUntilThePlayerOptsIn()
    {
        var check = GameCompatibilityCheck.Evaluate("0.1.0+abc123", "4.0.0.3169", null, new Version(4, 1, 0, 3300));
        Assert.Equal(GameCompatibilityState.NewerUntested, check.State);
        Assert.True(check.CommandsPaused(allowUntestedBuild: false));
        Assert.Equal("Space Engineers 2 was updated (4.1.0.3300). Industrial Frontier 0.1.0 was tested on 4.0.0.3169. " +
            "Ledger commands are paused until a compatible version is installed. Your world data is preserved.", check.Banner(false));

        Assert.False(check.CommandsPaused(allowUntestedBuild: true));
        Assert.Contains("allowed because \"Allow on untested build\" is on", check.Banner(true));
        Assert.Contains("preserved", check.Banner(true));
    }

    [Fact]
    public void OlderAndUnknownBuildsAlsoPause()
    {
        var older = GameCompatibilityCheck.Evaluate("0.1.0", "4.0.0.3169", null, new Version(4, 0, 0, 3000));
        Assert.Equal(GameCompatibilityState.OlderUntested, older.State);
        Assert.True(older.CommandsPaused(false));
        Assert.Contains("Update Space Engineers 2 in Steam", older.Banner(false));

        foreach (var (built, running) in new (string?, Version?)[]
                 {
                     ("unknown", Retail), (null, Retail), ("", Retail), ("4.0", Retail), ("4.0.0.3169", null),
                     ("4.0.0.3169", new Version(4, 0, 0))
                 })
        {
            var unknown = GameCompatibilityCheck.Evaluate("0.1.0", built, null, running);
            Assert.Equal(GameCompatibilityState.Unknown, unknown.State);
            Assert.True(unknown.CommandsPaused(false));
            Assert.False(unknown.CommandsPaused(true));
            Assert.Contains("could not confirm", unknown.Banner(false));
        }
    }

    [Fact]
    public void ABuildListedAsTestedIsTestedEvenWhenItIsNotTheBuiltAgainstBuild()
    {
        var check = GameCompatibilityCheck.Evaluate("0.1.1", "4.0.0.3169", "4.0.0.3169, 4.0.1.3200,not-a-version", new Version(4, 0, 1, 3200));
        Assert.Equal(GameCompatibilityState.Tested, check.State);
        Assert.Equal(["4.0.0.3169", "4.0.1.3200"], check.TestedOn);
        // Newer than every tested build is NewerUntested; between tested builds is still untested.
        Assert.Equal(GameCompatibilityState.NewerUntested,
            GameCompatibilityCheck.Evaluate("0.1.1", "4.0.0.3169", "4.0.1.3200", new Version(4, 0, 2, 1)).State);
        Assert.Equal(GameCompatibilityState.OlderUntested,
            GameCompatibilityCheck.Evaluate("0.1.1", "4.0.0.3169", "4.0.1.3200", new Version(4, 0, 0, 3180)).State);
    }

    [Fact]
    public void DescribeIsOneLogLineWithVersionsOnly()
    {
        var line = GameCompatibilityCheck.Evaluate("0.1.0+deadbeef", "4.0.0.3169", null, new Version(4, 1, 0, 1)).Describe(false);
        Assert.Equal("Compatibility: NewerUntested; game 4.1.0.1; built against 4.0.0.3169; tested on 4.0.0.3169; mod 0.1.0; ledger commands paused.", line);
        Assert.DoesNotContain('\n', line);
        Assert.EndsWith("allowed (allow on untested build is on).",
            GameCompatibilityCheck.Evaluate("0.1.0", "4.0.0.3169", null, new Version(4, 1, 0, 1)).Describe(true));
    }

    [Fact]
    public void ThePluginReadsItsOwnEmbeddedMetadataAgainstTheRunningVRageCoreAssembly()
    {
        // The contract assembly declares IF.BuiltAgainstGame=1.0.0.0 (its csproj), and the doubles' VRageCore lives
        // in this assembly, so the plugin's own lookup path must come out Tested here.
        Assert.Equal("1.0.0.0", GameCompatibilityCheck.Metadata(typeof(LedgerRuntime).Assembly, GameCompatibilityCheck.BuiltAgainstKey));
        Assert.Equal(new Version(1, 0, 0, 0), typeof(Keen.VRage.Core.VRageCore).Assembly.GetName().Version);
        Assert.Equal(GameCompatibilityState.Tested, LedgerRuntime.Compatibility.State);
        Assert.False(LedgerRuntime.CommandsPaused);
        Assert.Null(LedgerRuntime.CompatibilityBanner);
    }

    [Fact]
    public void AllowOnUntestedBuildIsOffUnlessTheSectionSaysLiteralTrue()
    {
        Assert.False(CompatibilitySettings.FromSection(null).AllowUntestedBuild);
        Assert.False(CompatibilitySettings.FromSection(new JsonObject()).AllowUntestedBuild);
        foreach (var value in new JsonNode?[] { "true", 1, null, new JsonArray(), false })
            Assert.False(CompatibilitySettings.FromSection(new JsonObject { ["allowUntestedBuild"] = value }).AllowUntestedBuild);
        Assert.True(CompatibilitySettings.FromSection(new JsonObject { ["allowUntestedBuild"] = true }).AllowUntestedBuild);
        var section = new CompatibilitySettings(true).ToSection();
        Assert.Equal("""{"allowUntestedBuild":true}""", section.ToJsonString());
        Assert.True(CompatibilitySettings.FromSection(section).AllowUntestedBuild);
        Assert.Equal("compatibility", CompatibilitySettings.SectionName);
    }

    // ---- paused commands ------------------------------------------------------------------------------------

    [Fact]
    public void PausedCommandsAreRefusedAndTheLoadedBytesAreCapturedUnchanged()
    {
        var payload = V1(7);
        var session = Loaded(payload, () => true);
        Assert.Equal(LedgerSessionMode.Active, session.Mode); // reading stays on
        Assert.Equal(7, session.Capture().Revision);

        Assert.Equal(LedgerCommandRefusal.UntestedGameBuild, session.Advance(Context(session), 1).Refusal);
        Assert.Equal(LedgerCommandRefusal.UntestedGameBuild, session.Travel(Context(session), "foundry").Refusal);
        Assert.Equal(LedgerCommandRefusal.UntestedGameBuild,
            session.Trade(Context(session), new(Guid.NewGuid(), "quarry", TradeSide.Buy, 1)).Refusal);
        Assert.Same(payload, session.Capture().Text); // never altered, never re-encoded as v2
        Assert.Equal(7, session.Capture().Revision);

        var empty = Loaded(string.Empty, () => true);
        Assert.Equal(LedgerCommandRefusal.UntestedGameBuild, empty.InitializeForWorld(Context(empty), World).Refusal);
        Assert.Equal(LedgerSessionMode.Uninitialized, empty.Mode);
        Assert.Equal(string.Empty, empty.Capture().Text);
    }

    [Fact]
    public void TheOptInTakesEffectLiveWithoutReloading()
    {
        var paused = true;
        var session = Loaded(V2(3), () => paused);
        Assert.Equal(LedgerCommandRefusal.UntestedGameBuild, session.Advance(Context(session), 1).Refusal);
        paused = false;
        var applied = session.Advance(Context(session), 1);
        Assert.True(applied.Accepted, applied.Error);
        Assert.Equal(4, session.Capture().Revision);
    }

    [Fact]
    public void AuthorityRefusalsStillComeFirstOnAPausedBuild()
    {
        var session = new LedgerSessionState(true, WorldLedgerCodec.MaxPayloadBytes, LedgerAuthorityEnvironment.Multiplayer)
        {
            CommandsPaused = () => true
        };
        session.Init(V2());
        session.MarkReady();
        Assert.Equal(LedgerCommandRefusal.MultiplayerUnsupported, session.Advance(Context(session), 1).Refusal);
    }

    // ---- ledger schema versions in the session -------------------------------------------------------------

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void AnOlderWorldLoadsActiveAndIsRewrittenAsTheCurrentVersionOnlyByAnAcceptedCommand(int version)
    {
        var old = Older(version, 5);
        var session = Loaded(old);
        Assert.Equal(WorldLedgerDecodeStatus.Valid, session.Capture().InitStatus);
        Assert.Equal(LedgerSessionMode.Active, session.Mode);
        Assert.Equal(3, session.Capture().Ledger!.Version);
        Assert.Same(old, session.Capture().Text); // loading and saving alone keep the stored bytes

        var refused = session.Travel(Context(session), "nowhere");
        Assert.False(refused.Accepted);
        Assert.Same(old, session.Capture().Text); // a refusal publishes nothing

        var applied = session.Advance(Context(session), 1);
        Assert.True(applied.Accepted, applied.Error);
        Assert.StartsWith("{\"Kind\":\"industrial-frontier-world\",\"Version\":3,", session.Capture().Text);
        Assert.DoesNotContain("\"Exchange\"", session.Capture().Text); // the migration adds no section
        Assert.Equal(6, session.Capture().Revision);
    }

    [Fact]
    public void AnExchangeSectionSurvivesLoadAndEveryAcceptedCommand()
    {
        // This build has no Exchange commands yet (R01 E3); it must still carry the section through a publish.
        var exchange = WorldExchange.Create(Item) with { Ports = [new("quarry", "quarry-port", 3)], Paused = true };
        var payload = Encoding.UTF8.GetString(WorldLedgerCodec.Encode(WorldLedger.Create(5, FrontierState.Fixture(), exchange: exchange)));
        var session = Loaded(payload);
        Assert.Equal(LedgerSessionMode.Active, session.Mode);
        Assert.Same(payload, session.Capture().Text);
        Assert.True(session.Advance(Context(session), 1).Accepted);
        Assert.True(session.Travel(Context(session), "foundry").Accepted);
        var after = session.Capture();
        Assert.Equal(7, after.Revision);
        Assert.Equal(exchange.Ports, after.Ledger!.Exchange!.Ports);
        Assert.True(after.Ledger.Exchange.Paused);
        Assert.Contains("\"Exchange\":{\"ItemDefinitionId\":\"" + Item + "\"", after.Text);
    }

    [Fact]
    public void ANewerModLedgerIsAnUpdateRefusalNotCorruptAndIsCapturedUnchanged()
    {
        var future = Future();
        var session = Loaded(future);
        var snapshot = session.Capture();
        Assert.Equal(WorldLedgerDecodeStatus.FutureVersion, snapshot.InitStatus);
        Assert.Equal(LedgerSessionMode.Rejected, session.Mode);
        Assert.Equal(LedgerCommandRefusal.UpdateRequired, session.Advance(Context(session), 1).Refusal);
        Assert.Equal(LedgerCommandRefusal.UpdateRequired, session.InitializeForWorld(Context(session), World).Refusal);
        Assert.Same(future, session.Capture().Text);
        Assert.Equal(LedgerMessages.UpdateRequired, LedgerMessages.For(snapshot));
        Assert.Contains("Please update the mod", LedgerMessages.UpdateRequired);
        Assert.DoesNotContain("could not read", LedgerMessages.UpdateRequired);

        // A genuinely unreadable payload keeps the "could not read" message and the Rejected refusal.
        var corrupt = Loaded("{not json");
        Assert.Equal(LedgerMessages.Rejected, LedgerMessages.For(corrupt.Capture()));
        Assert.Equal(LedgerCommandRefusal.Rejected, corrupt.Advance(Context(corrupt), 1).Refusal);
    }

    [Fact]
    public void PanelShowsTheBannerFirstAndKeepsTheLedgerReadable()
    {
        var session = Loaded(V2(4));
        const string banner = "Space Engineers 2 was updated (4.1.0.1). Ledger commands are paused until a compatible version is installed.";
        var view = LedgerPanelView.Format(session.Capture(), null, commandsAllowed: false, refusalReason: null, compatibilityBanner: banner);
        Assert.Equal("Active", view.Mode);
        Assert.Equal("4", view.Revision);
        Assert.NotEqual("—", view.Balances);
        Assert.Equal(banner, view.Warning); // no generic "unavailable" text when the banner explains it
        Assert.False(view.CommandsAllowed);

        var future = LedgerPanelView.Format(Loaded(Future()).Capture(), null, commandsAllowed: true);
        Assert.Equal(LedgerMessages.UpdateRequired, future.Warning);
        Assert.False(future.CommandsAllowed);

        var allowed = LedgerPanelView.Format(session.Capture(), null, commandsAllowed: true, compatibilityBanner: "Allowed banner.");
        Assert.Equal("Allowed banner.", allowed.Warning);
        Assert.True(allowed.CommandsAllowed);
    }
}
