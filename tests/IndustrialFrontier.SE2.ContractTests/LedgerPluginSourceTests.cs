using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using IndustrialFrontier.Core;
using IndustrialFrontier.SE2.LedgerDriver;
using IndustrialFrontier.SE2.Plugin;
using Keen.Game2.Game.RuntimeSystems.GameSessions;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Services.GameSessions;
using Keen.VRage.DCS.Annotations;
using Keen.VRage.Library.Serialization;
using Keen.VRage.Library.Serialization.Binary;
using Keen.VRage.Library.Serialization.Generic;
using Keen.VRage.Library.Serialization.Json;
using Keen.VRage.Library.Utils.Cloning;
using Keen.VRage.Multiplayer;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

/// <summary>Every test class that writes, or asserts on, process-wide static state belongs here: the engine
/// double (<c>Singleton&lt;VRageCore&gt;.Instance</c>, <c>VRageCore.HasValue</c>) and the <c>LedgerRuntime</c> /
/// <c>LedgerEnable</c> statics (LifecyclePlugin sets the LedgerRuntime report sink in its constructor). The
/// collection runs on its own, so these classes cannot race each other even if a runner turns parallelism on.</summary>
[CollectionDefinition("Isolated ledger runtime", DisableParallelization = true)]
public sealed class IsolatedLedgerRuntimeCollection { }

/// <summary>
/// Compiles the ACTUAL production ledger component and test-only driver sources against original
/// doubles. Proves project logic only: not retail metadata discovery across the plugin and Core
/// assemblies, snapshot application, serializer ABI for a multi-megabyte string or save ordering.
/// </summary>
[Collection("Isolated ledger runtime")]
public sealed class LedgerPluginSourceTests(Xunit.Abstractions.ITestOutputHelper output) : IDisposable
{
    private readonly string report = Path.Combine(Path.GetTempPath(), "if-ledger-" + Guid.NewGuid().ToString("N") + ".jsonl");

    public void Dispose()
    {
        LedgerRuntime.Disable();
        try { File.Delete(report); } catch (IOException) { }
    }

    private static string Repo()
    {
        var directory = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(directory, "src", "IndustrialFrontier.SE2.Plugin")))
            directory = Path.GetDirectoryName(directory) ?? throw new DirectoryNotFoundException();
        return directory;
    }

    private List<JsonElement> Events() => File.Exists(report)
        ? File.ReadAllLines(report).Select(l => JsonDocument.Parse(l).RootElement.Clone()).ToList()
        : [];

    private string[] Phases() => Events().Select(e => e.GetProperty("phase").GetString()!).ToArray();

    private static void Invoke<TAttribute>(LedgerSessionComponent component, IndustrialFrontierLedgerObjectBuilder? ob)
        where TAttribute : Attribute
    {
        var method = typeof(LedgerSessionComponent).GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
            .Single(m => m.GetCustomAttribute<TAttribute>(false) is not null);
        try { method.Invoke(component, [ob]); }
        catch (TargetInvocationException ex) when (ex.InnerException is not null) { throw ex.InnerException; }
    }

    private LedgerScriptDriver Enable(int steps, bool fill = false, bool initialize = true)
    {
        var driver = new LedgerScriptDriver(LedgerDriverConfig.ForContract(report, steps, fill, initialize));
        Assert.True(LedgerRuntime.TryEnable(driver));
        return driver;
    }

    // Init from a saved payload, OnSessionLoaded, then one save. Returns the saved payload.
    private static (LedgerSessionComponent Component, string? Saved) LoadAndSave(string? payload)
    {
        var session = new Session();
        session.SetService<IHostedGameSessionProvider>(new GameSessionHostComponent());
        session.SetService<IInProcessClientProvider>(new FixtureClientProvider());
        var component = new LedgerSessionComponent { AssignedSession = session };
        Invoke<InitAttribute>(component, new IndustrialFrontierLedgerObjectBuilder { Payload = payload });
        component.MarkReadyForSimulation();
        var saved = new IndustrialFrontierLedgerObjectBuilder();
        Invoke<SerializerAttribute>(component, saved);
        return (component, saved.Payload);
    }

    private sealed class FixtureClientProvider : IInProcessClientProvider
    {
        public ClientId LocalClientId => new(1);
    }

    [Fact]
    public void ObjectBuilderIdentityIsFrozen()
    {
        Assert.Equal("IndustrialFrontier.SE2.Plugin.IndustrialFrontierLedgerObjectBuilder",
            typeof(IndustrialFrontierLedgerObjectBuilder).FullName);
        Assert.Equal("IndustrialFrontier", LedgerBundle.Name);
        Assert.Equal("1.0.0.0", LedgerBundle.Version);
        // This test assembly compiles the source, so pin the PRODUCTION assembly name from its project:
        // file name IndustrialFrontier.SE2.Plugin.csproj, with no AssemblyName/RootNamespace override.
        var project = Path.Combine(Repo(), "src", "IndustrialFrontier.SE2.Plugin", "IndustrialFrontier.SE2.Plugin.csproj");
        var text = File.ReadAllText(project);
        Assert.DoesNotContain("<AssemblyName", text);
        // R00.5: neither configuration may rename it; the explicit source list sets no name either.
        Assert.DoesNotContain("AssemblyName", File.ReadAllText(Path.Combine(Repo(), "src", "IndustrialFrontier.SE2.Plugin", "PluginSources.props")));
        Assert.DoesNotContain("AssemblyName", File.ReadAllText(Path.Combine(Repo(), "Directory.Build.props")));
        var source = File.ReadAllText(Path.Combine(Repo(), "src", "IndustrialFrontier.SE2.Plugin", "IndustrialFrontierLedgerObjectBuilder.cs"));
        Assert.Matches(new Regex(@"^namespace IndustrialFrontier\.SE2\.Plugin;\r?$", RegexOptions.Multiline), source);
        Assert.Contains("public sealed class IndustrialFrontierLedgerObjectBuilder : ISerializable", source);
        Assert.True(typeof(ISerializable).IsAssignableFrom(typeof(IndustrialFrontierLedgerObjectBuilder)));
        var metadata = File.ReadAllText(Path.Combine(Repo(), "src", "IndustrialFrontier.SE2.Plugin", "AssemblyMetadata.cs"));
        foreach (var required in new[] { "[assembly: IndexMetadata]", "\"SpaceEngineers2\"", "[assembly: Bundle(LedgerBundle.Name, LedgerBundle.Version)]",
                     "ModuleMetadataIndexers(new[] { typeof(LedgerSessionIndexer) })", "typeof(IndexedComponentAttribute)",
                     "typeof(HasSerializableMetadataAttribute)", "typeof(WithLifetimeAdapterAttribute)",
                     "typeof(IndustrialFrontierLedgerObjectBuilderSerializer)", "typeof(IndustrialFrontierLedgerObjectBuilderCloner)" })
            Assert.Contains(required, metadata);
        Assert.Equal(34, Regex.Matches(metadata[metadata.IndexOf("MetadataDependencies", StringComparison.Ordinal)..metadata.IndexOf("})]", StringComparison.Ordinal)], "\"[^\"]+\"").Count);
    }

    [Fact]
    public void DefaultOffConfiguresNothing()
    {
        LedgerRuntime.Disable();
        var server = new SessionBuilder { IsServer = true };
        new LedgerSessionIndexer().ConfigureSession(server);
        Assert.Empty(server.SessionComponents.Types);
        Assert.False(File.Exists(report));
    }

    [Fact]
    public void OptInAddsComponentWithObjectBuilderOnlyToServerSession()
    {
        Enable(0);
        var client = new SessionBuilder { IsServer = false };
        var server = new SessionBuilder { IsServer = true };
        new LedgerSessionIndexer().ConfigureSession(client);
        new LedgerSessionIndexer().ConfigureSession(server);
        Assert.Empty(client.SessionComponents.Types);
        Assert.Equal(typeof(LedgerSessionComponent), Assert.Single(server.SessionComponents.Types));
        Assert.IsType<IndustrialFrontierLedgerObjectBuilder>(Assert.Single(server.SessionComponents.ObjectBuilders));
        Assert.False(LedgerRuntime.TryEnable(null));
    }

    [Fact]
    public void MissingSaveWithoutInitializeStaysMissingAcrossSave()
    {
        Enable(3, initialize: false);
        var (component, saved) = LoadAndSave(null);
        Assert.Equal(1, component.BaseInitCalls);
        Assert.Equal(string.Empty, saved);
        Assert.Equal(new[] { "ledgerInit", "userMessage", "ledgerReady", "commandRefused", "commandRefused", "commandRefused", "captureCalled" }, Phases());
        Assert.Equal(LedgerMessages.Uninitialized, Events()[1].GetProperty("message").GetString());
        Assert.Equal("Uninitialized", Events()[3].GetProperty("errorType").GetString());
        Assert.Equal(WorldLedgerDecodeStatus.Missing, WorldLedgerCodec.Decode(Encoding.UTF8.GetBytes(saved!)).Status);
    }

    [Fact]
    public void DriverInitializesRunsStepsAndSavesTheAdvancedRevision()
    {
        Enable(8);
        var (_, saved) = LoadAndSave(null);
        var phases = Phases();
        Assert.Equal(new[] { "ledgerInit", "userMessage", "ledgerReady", "initialized" }, phases[..4]);
        Assert.Equal(8, phases.Count(p => p == "commandApplied"));
        Assert.Equal("captureCalled", phases[^1]);
        var capture = Events()[^1];
        Assert.Equal(8, capture.GetProperty("revision").GetInt64());
        Assert.Equal(Encoding.UTF8.GetByteCount(saved!), capture.GetProperty("bytes").GetInt32());

        // Reload in a new session: Valid at revision 8, the driver continues from there.
        LedgerRuntime.Disable();
        File.Delete(report);
        Enable(4);
        var (_, again) = LoadAndSave(saved);
        var init = Events()[0];
        Assert.Equal("Valid", init.GetProperty("status").GetString());
        Assert.Equal(8, init.GetProperty("revision").GetInt64());
        Assert.DoesNotContain("initialized", Phases());
        Assert.Equal(12, WorldLedgerCodec.Decode(Encoding.UTF8.GetBytes(again!)).Ledger!.Revision);
    }

    [Fact]
    public void RejectedPayloadIsSavedBackUnchangedWithItsMessage()
    {
        Enable(2);
        var future = Encoding.UTF8.GetString(WorldLedgerCodec.Encode(WorldLedger.Create(3, FrontierState.Fixture())))
            .Replace($"\"Version\":{WorldLedgerCodec.Version},", $"\"Version\":{WorldLedgerCodec.Version + 1},");
        var (_, saved) = LoadAndSave(future);
        Assert.Same(future, saved);
        Assert.Equal("FutureVersion", Events()[0].GetProperty("status").GetString());
        Assert.Equal(LedgerMessages.UpdateRequired, Events()[1].GetProperty("message").GetString());
        Assert.Equal(2, Phases().Count(p => p == "commandRefused"));
    }

    private LedgerScriptDriver EnablePlant(string plant, Guid run, int steps = 0)
    {
        var driver = new LedgerScriptDriver(LedgerDriverConfig.ForContract(report, steps, initialize: false, plant: plant, runId: run));
        Assert.True(LedgerRuntime.TryEnable(driver));
        return driver;
    }

    private static string Sha(string text) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    [Fact]
    public void PlantedFutureVersionIsRejectedSavedBackUnchangedAndReloadsIdentically()
    {
        var run = Guid.NewGuid();
        EnablePlant(LedgerDriverPlants.FutureVersion, run, steps: 2);
        var (_, saved) = LoadAndSave(null);
        var expected = LedgerDriverPlants.Build(LedgerDriverPlants.FutureVersion, run);
        Assert.Equal(expected, LedgerDriverPlants.Build(LedgerDriverPlants.FutureVersion, run)); // deterministic per run
        Assert.Equal(expected, saved);
        Assert.Equal(WorldLedgerDecodeStatus.FutureVersion, WorldLedgerCodec.Decode(Encoding.UTF8.GetBytes(saved!)).Status);
        Assert.Equal(new[] { "planted", "ledgerInit", "userMessage", "ledgerReady", "commandRefused", "commandRefused", "captureCalled" }, Phases());
        var events = Events();
        Assert.Equal(Sha(expected), events[0].GetProperty("sha256").GetString());
        Assert.Equal("FutureVersion", events[1].GetProperty("status").GetString());
        Assert.Equal("Rejected", events[1].GetProperty("mode").GetString());
        Assert.Equal(Sha(expected), events[1].GetProperty("sha256").GetString());
        Assert.Equal(LedgerMessages.UpdateRequired, events[2].GetProperty("message").GetString());
        Assert.Equal(Sha(expected), events[^1].GetProperty("sha256").GetString());

        // A later load of that save (no plant configured) sees the same bytes and saves them again.
        LedgerRuntime.Disable();
        File.Delete(report);
        Enable(0, initialize: false);
        var (_, again) = LoadAndSave(saved);
        Assert.Equal(saved, again);
        Assert.DoesNotContain("planted", Phases());
        Assert.Equal(Sha(expected), Events()[0].GetProperty("sha256").GetString());
    }

    [Fact]
    public void PlantedOversizeIsQuarantinedAndSavedBackUnchanged()
    {
        var run = Guid.NewGuid();
        EnablePlant(LedgerDriverPlants.Oversize, run);
        var (_, saved) = LoadAndSave(null);
        var expected = LedgerDriverPlants.Build(LedgerDriverPlants.Oversize, Guid.NewGuid()); // run-independent
        Assert.Equal(LedgerDriverPlants.OversizeChars, expected.Length);
        Assert.True(Encoding.UTF8.GetByteCount(expected) > WorldLedgerCodec.MaxPayloadBytes);
        Assert.Equal(expected, saved);
        var events = Events();
        Assert.Equal("Oversize", events[1].GetProperty("status").GetString());
        Assert.Equal("Quarantined", events[1].GetProperty("mode").GetString());
        Assert.Equal(LedgerDriverPlants.OversizeChars, events[1].GetProperty("bytes").GetInt32());
        Assert.Equal(LedgerMessages.Quarantined, events[2].GetProperty("message").GetString());
        Assert.Equal(Sha(expected), events[0].GetProperty("sha256").GetString());
        Assert.Equal(Sha(expected), events[^1].GetProperty("sha256").GetString());
        Assert.Equal(WorldLedgerDecodeStatus.Oversize, WorldLedgerCodec.Decode(Encoding.UTF8.GetBytes(saved!)).Status);
    }

    [Fact]
    public void PlanterIsNeverConsultedForASavedPayloadOrWithoutAPlant()
    {
        EnablePlant(LedgerDriverPlants.FutureVersion, Guid.NewGuid());
        var valid = Encoding.UTF8.GetString(WorldLedgerCodec.Encode(WorldLedger.Create(4, FrontierState.Fixture())));
        var (_, saved) = LoadAndSave(valid);
        Assert.Equal(valid, saved);
        Assert.DoesNotContain("planted", Phases());
        Assert.Equal("Valid", Events()[0].GetProperty("status").GetString());

        LedgerRuntime.Disable();
        File.Delete(report);
        Enable(0, initialize: false);
        var (_, empty) = LoadAndSave(null);
        Assert.Equal(string.Empty, empty);
        Assert.DoesNotContain("planted", Phases());
    }

    [Fact]
    public void PlantGuardAllowsOnlyKnownFixturesOnAFreshEmptyWorld()
    {
        var own = "IF-R00-" + Guid.NewGuid().ToString("N");
        string[] Args(string start) => ["-allowMultiple", "-hiddenWindow", "-forceDisableCrashReporting", start, "-appData:x"];
        Assert.True(LedgerDriverConfig.IsValidPlant(Args("-start:" + own), null, true, true));
        Assert.True(LedgerDriverConfig.IsValidPlant(Args("-startContent:EmptyWorld"), "FutureVersion", false, false));
        Assert.True(LedgerDriverConfig.IsValidPlant(Args("-startContent:EmptyWorld"), "Oversize", false, false));
        Assert.False(LedgerDriverConfig.IsValidPlant(Args("-start:" + own), "FutureVersion", false, false));
        Assert.False(LedgerDriverConfig.IsValidPlant(Args("-startContent:EmptyWorld"), "Corrupt", false, false));
        Assert.False(LedgerDriverConfig.IsValidPlant(Args("-startContent:EmptyWorld"), "futureversion", false, false));
        Assert.False(LedgerDriverConfig.IsValidPlant(Args("-startContent:EmptyWorld"), "Oversize", true, false));
        Assert.False(LedgerDriverConfig.IsValidPlant(Args("-startContent:EmptyWorld"), "Oversize", false, true));

        // Plant is optional, so a PR #33 probe still parses; unknown members are still refused.
        var run = Guid.NewGuid().ToString("D");
        var old = LedgerDriverConfig.ParseForContract($"{{\"RunId\":\"{run}\",\"Steps\":1,\"Fill\":false,\"Initialize\":true}}", report);
        Assert.Null(old!.Plant);
        var withPlant = LedgerDriverConfig.ParseForContract(
            $"{{\"RunId\":\"{run}\",\"Steps\":0,\"Fill\":false,\"Initialize\":false,\"SaveName\":null,\"Plant\":\"Oversize\"}}", report);
        Assert.Equal("Oversize", withPlant!.Plant);
        Assert.ThrowsAny<JsonException>(() => LedgerDriverConfig.ParseForContract(
            $"{{\"RunId\":\"{run}\",\"Steps\":0,\"Fill\":false,\"Initialize\":false,\"Payload\":\"x\"}}", report));
    }

    [Fact]
    public void FillSeedsANearMaximumLedgerAndCommandsStillFit()
    {
        Enable(LedgerDriverConfig.MaxSteps, fill: true);
        var (_, saved) = LoadAndSave(null);
        var bytes = Encoding.UTF8.GetByteCount(saved!);
        Assert.Equal(LedgerDriverConfig.MaxSteps, Phases().Count(p => p == "commandApplied"));
        var ledger = WorldLedgerCodec.Decode(Encoding.UTF8.GetBytes(saved!)).Ledger!;
        Assert.Equal(LedgerDriverScript.FillReceipts + LedgerDriverConfig.MaxSteps / 2, ledger.State.Receipts.Length);
        // Measured 925,242 bytes after MaxSteps commands; the state-only maximum is about 1.03 MB.
        output.WriteLine($"Filled ledger payload after {LedgerDriverConfig.MaxSteps} commands: {bytes} bytes.");
        Assert.InRange(bytes, 900_000, WorldLedgerCodec.MaxPayloadBytes);
    }

    [Fact]
    public void SerializerWithoutInitFailsLoudly()
    {
        Enable(0);
        Assert.Throws<InvalidOperationException>(() =>
            Invoke<SerializerAttribute>(new LedgerSessionComponent(), new IndustrialFrontierLedgerObjectBuilder()));
    }

    [Fact]
    public void ObserverFailuresAreContainedAndReported()
    {
        Assert.True(LedgerRuntime.TryEnable(new ThrowingObserver()));
        var (_, saved) = LoadAndSave(null);
        Assert.Equal(string.Empty, saved);
    }

    private sealed class ThrowingObserver : ILedgerSessionObserver
    {
        public void LedgerInitialized(LedgerSessionState state, WorldLedgerDecodeStatus status) => throw new IOException();
        public void LedgerReady(LedgerSessionState state, Session? server) => throw new IOException();
        public void LedgerCaptured(LedgerSnapshot snapshot, LedgerCaptureThread thread) => throw new IOException();
        public void LedgerFailed(string phase, Exception error) => throw new IOException();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(1_500_000)]
    public void SerializerRoundTripsJsonBinaryAndGenericForms(object? content)
    {
        var payload = content is int length ? new string('x', length) : (string?)content;
        var serializer = IndustrialFrontierLedgerObjectBuilderSerializer.Instance;
        IndustrialFrontierLedgerObjectBuilder? value = new() { Payload = payload };

        using var json = new MemoryStream();
        using (var writer = new Utf8JsonWriter(json))
        {
            var ctx = new JsonSerializationContext(writer);
            serializer.Serialize(ref ctx, in value);
        }
        var jctx = new JsonDeserializationContext(new Utf8JsonReader(json.ToArray()));
        jctx.Reader.Read();
        Assert.Equal(payload ?? string.Empty, serializer.Deserialize(ref jctx)!.Payload);

        using var bin = new MemoryStream();
        using (var writer = new BinaryWriter(bin, Encoding.UTF8, leaveOpen: true))
        {
            var ctx = new BinarySerializationContext(writer);
            serializer.Serialize(ref ctx, in value);
        }
        bin.Position = 0;
        var bctx = new BinaryDeserializationContext(new BinaryReader(bin));
        Assert.Equal(payload ?? string.Empty, serializer.Deserialize(ref bctx)!.Payload);

        IndustrialFrontierLedgerObjectBuilder? generic = null;
        var gctx = new GenericObjectDeserializationContext(payload ?? string.Empty);
        serializer.DeserializeInto(ref gctx, ref generic);
        Assert.Equal(payload ?? string.Empty, generic!.Payload);
        Assert.Equal(typeof(string), serializer.GetSchema(new Version(1, 0)).PrimitiveType);

        var context = new CloningContext();
        var clone = IndustrialFrontierLedgerObjectBuilderCloner.Instance.Clone(value!, ref context);
        Assert.NotSame(value, clone);
        Assert.Equal(value!.Payload, clone.Payload);
    }

    // R00.5 phase 3 opt-in spike (docs/integration/OPTIN-SPIKE-RESULT.md): Dev-only Declare modes of the driver.
    internal static IndustrialFrontierLedgerObjectBuilder? ReadSavedEntry(string payload)
    {
        var serializer = IndustrialFrontierLedgerObjectBuilderSerializer.Instance;
        IndustrialFrontierLedgerObjectBuilder? value = new() { Payload = payload };
        using var bin = new MemoryStream();
        using (var writer = new BinaryWriter(bin, Encoding.UTF8, leaveOpen: true))
        {
            var ctx = new BinarySerializationContext(writer);
            serializer.Serialize(ref ctx, in value);
        }
        bin.Position = 0;
        var bctx = new BinaryDeserializationContext(new BinaryReader(bin));
        return serializer.Deserialize(ref bctx);
    }

    [Fact]
    public void WithholdLoadsWithoutEnablingTheLedgerOrDeclaringTheComponent()
    {
        LedgerDriverRuntime.Deactivate();
        var cfg = LedgerDriverConfig.ForContract(report, 0, initialize: false, declare: LedgerDriverConfig.DeclareWithhold);
        Assert.True(LedgerDriverRuntime.TryActivate(cfg));
        try
        {
            Assert.False(LedgerRuntime.Enabled);
            var server = new SessionBuilder { IsServer = true };
            new LedgerSessionIndexer().ConfigureSession(server);
            Assert.NotNull(ReadSavedEntry("saved"));
            Assert.Empty(server.SessionComponents.Types);
            var loaded = Assert.Single(Events());
            Assert.Equal("pluginLoaded", loaded.GetProperty("phase").GetString());
            Assert.False(loaded.GetProperty("ledgerEnabled").GetBoolean());
            Assert.False(loaded.GetProperty("armed").GetBoolean());
        }
        finally { LedgerDriverRuntime.Deactivate(); }
    }

    [Fact]
    public void OnSavedEntryDeclaresTheComponentOnlyWhenASavedEntryIsRead()
    {
        LedgerDriverRuntime.Deactivate();
        var cfg = LedgerDriverConfig.ForContract(report, 0, initialize: false, declare: LedgerDriverConfig.DeclareOnSavedEntry);
        Assert.True(LedgerDriverRuntime.TryActivate(cfg));
        try
        {
            Assert.False(LedgerRuntime.Enabled);
            // A read before any server session is configured has no builder to declare on.
            Assert.NotNull(ReadSavedEntry("early"));
            var client = new SessionBuilder { IsServer = false };
            var fresh = new SessionBuilder { IsServer = true };
            new LedgerSessionIndexer().ConfigureSession(client);
            new LedgerSessionIndexer().ConfigureSession(fresh);
            Assert.Empty(client.SessionComponents.Types);
            Assert.Empty(fresh.SessionComponents.Types); // a world with no saved entry gets nothing

            var saved = new SessionBuilder { IsServer = true };
            new LedgerSessionIndexer().ConfigureSession(saved);
            Assert.Equal("payload", ReadSavedEntry("payload")!.Payload);
            Assert.NotNull(ReadSavedEntry("payload"));
            Assert.Empty(fresh.SessionComponents.Types);
            Assert.Equal(typeof(LedgerSessionComponent), Assert.Single(saved.SessionComponents.Types));
            Assert.IsType<IndustrialFrontierLedgerObjectBuilder>(Assert.Single(saved.SessionComponents.ObjectBuilders));
            var outcomes = Events().Where(e => e.GetProperty("phase").GetString() == "savedEntryRead")
                .Select(e => e.GetProperty("outcome").GetString()).ToArray();
            Assert.Equal(new string?[] { "NoBuilder", "Declared", "AlreadyDeclared" }, outcomes);
        }
        finally { LedgerDriverRuntime.Deactivate(); }

        // Phase 4: without any driver, configure still adds nothing, and the product declares on a saved entry.
        var after = new SessionBuilder { IsServer = true };
        new LedgerSessionIndexer().ConfigureSession(after);
        Assert.Empty(after.SessionComponents.Types);
        Assert.NotNull(ReadSavedEntry("payload"));
        Assert.Equal(typeof(LedgerSessionComponent), Assert.Single(after.SessionComponents.Types));
    }

    [Fact]
    public void DeclareGuardAdmitsOnlyTheSpikeShapes()
    {
        string[] args = ["-allowMultiple", "-hiddenWindow", "-forceDisableCrashReporting", "-start:IF-R00-x"];
        Assert.True(LedgerDriverConfig.IsValidDeclare(args, null, 3, true, true, "s", "Oversize", "Absent", "Probe", true, true));
        Assert.True(LedgerDriverConfig.IsValidDeclare(args, "Withhold", 0, false, false, null, null, null, null, false, false));
        Assert.False(LedgerDriverConfig.IsValidDeclare(args, "Withhold", 1, false, false, null, null, null, null, false, false));
        Assert.True(LedgerDriverConfig.IsValidDeclare(args, "Withhold", 0, false, false, "s", null, null, null, false, false));
        Assert.True(LedgerDriverConfig.IsValidDeclare(args, "OnSavedEntry", 2, false, false, "s", null, null, null, false, false));
        Assert.False(LedgerDriverConfig.IsValidDeclare(args, "OnSavedEntry", 0, false, true, null, null, null, null, false, false));
        Assert.False(LedgerDriverConfig.IsValidDeclare(args, "OnSavedEntry", 0, true, false, null, null, null, null, false, false));
        Assert.False(LedgerDriverConfig.IsValidDeclare(args, "OnSavedEntry", 0, false, false, null, "FutureVersion", null, null, false, false));
        Assert.True(LedgerDriverConfig.IsValidDeclare(args, "EnableFlow", 0, false, false, "s", null, null, null, false, false));
        Assert.False(LedgerDriverConfig.IsValidDeclare(args, "EnableFlow", 0, false, false, null, null, null, null, false, false));
        Assert.False(LedgerDriverConfig.IsValidDeclare(args, "EnableFlow", 1, false, false, "s", null, null, null, false, false));
        Assert.False(LedgerDriverConfig.IsValidDeclare(args, "OnSavedEntry", 0, false, false, null, null, "Absent", null, false, false));
        Assert.False(LedgerDriverConfig.IsValidDeclare(args, "OnSavedEntry", 0, false, false, null, null, null, "Probe", false, false));
        Assert.False(LedgerDriverConfig.IsValidDeclare(args, "OnSavedEntry", 0, false, false, null, null, null, null, true, false));
        Assert.False(LedgerDriverConfig.IsValidDeclare(args, "OnSavedEntry", 0, false, false, null, null, null, null, false, true));
        Assert.False(LedgerDriverConfig.IsValidDeclare([.. args, "-enableMultiplayer"], "OnSavedEntry", 0, false, false, null, null, null, null, false, false));
        Assert.False(LedgerDriverConfig.IsValidDeclare(args, "Always", 0, false, false, null, null, null, null, false, false));
        var parsed = LedgerDriverConfig.ParseForContract(
            "{\"RunId\":\"" + Guid.NewGuid() + "\",\"Steps\":0,\"Fill\":false,\"Initialize\":false,\"Declare\":\"Withhold\"}", report)!;
        Assert.Equal(LedgerDriverConfig.DeclareWithhold, parsed.Declare);
    }

    [Fact]
    public void DriverGuardRejectsUnapprovedPathsLaunchesAndSaveNames()
    {
        Assert.Null(LedgerDriverConfig.TryLoadGuarded(null, []));
        Assert.Null(LedgerDriverConfig.TryLoadGuarded("relative/ledger-probe.json", []));
        Assert.Null(LedgerDriverConfig.TryLoadGuarded(Path.Combine(Path.GetTempPath(), "ledger-probe.json"), []));
        var appData = Path.Combine(Path.GetTempPath(), "appdata");
        var run = Guid.NewGuid();
        var own = "IF-R00-" + run.ToString("N");
        string[] Args(string start) => ["-allowMultiple", "-hiddenWindow", "-forceDisableCrashReporting", start, "-appData:" + appData];
        Assert.True(LedgerDriverConfig.IsGuardedLaunch(Args("-startContent:EmptyWorld"), appData));
        Assert.True(LedgerDriverConfig.IsGuardedLaunch(Args("-start:" + own), appData));
        Assert.False(LedgerDriverConfig.IsGuardedLaunch(Args("-startLast"), appData));
        Assert.False(LedgerDriverConfig.IsGuardedLaunch(Args("-startContent:EmptyWorld"), Path.Combine(Path.GetTempPath(), "other")));
        Assert.True(LedgerDriverConfig.IsRunBoundStart(Args("-startContent:EmptyWorld"), run, own));
        Assert.True(LedgerDriverConfig.IsRunBoundStart(Args("-start:" + own), run, own)); // a cycle re-saves its own save
        Assert.True(LedgerDriverConfig.IsRunBoundStart(Args("-start:" + own), run, null));
        Assert.False(LedgerDriverConfig.IsRunBoundStart(Args("-start:IF-R00-" + Guid.NewGuid().ToString("N")), run, null));
        Assert.False(LedgerDriverConfig.IsRunBoundStart(Args("-startContent:EmptyWorld"), run, "IF-R00-" + Guid.NewGuid().ToString("N")));
    }

    [Fact]
    public void ProductionPluginSourcesHaveNoHarmonyOrPackages()
    {
        foreach (var dir in new[] { "IndustrialFrontier.SE2.Plugin", "IndustrialFrontier.SE2.LedgerDriver" })
            foreach (var file in Directory.EnumerateFiles(Path.Combine(Repo(), "src", dir), "*.*", SearchOption.AllDirectories)
                         .Where(f => f.EndsWith(".cs") || f.EndsWith(".csproj"))
                         .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") &&
                                     !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")))
                Assert.DoesNotMatch(new Regex("HarmonyLib|Lib\\.Harmony|0Harmony|MonoMod|PackageReference"), File.ReadAllText(file));
    }
}
