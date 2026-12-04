using System.Reflection;
using System.Text;
using System.Text.Json;
using IndustrialFrontier.SE2.SessionMarker;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Annotations;
using Keen.VRage.Library.Serialization;
using Keen.VRage.Library.Serialization.Binary;
using Keen.VRage.Library.Serialization.Generic;
using Keen.VRage.Library.Serialization.Json;
using Keen.VRage.Library.Utils.Cloning;
using Xunit;

namespace IndustrialFrontier.SE2.ContractTests;

[CollectionDefinition("Isolated session marker", DisableParallelization = true)]
public sealed class IsolatedSessionMarkerCollection { }

/// <summary>
/// Compiles the ACTUAL opt-in SessionMarker sources against original doubles. This proves
/// project logic only, not retail metadata discovery, snapshot application or serializer ABI.
/// </summary>
[Collection("Isolated session marker")]
public sealed class SessionMarkerSourceTests : IDisposable
{
    private static readonly Guid Fixture = new("0f4f2d0e-7a8b-4c55-9d1e-3b6a2c1f9e10");
    private static readonly Guid Nonce = new("a1b2c3d4-e5f6-4a7b-8c9d-0e1f2a3b4c5d");
    private readonly string report = Path.Combine(Path.GetTempPath(), "if-session-marker-" + Guid.NewGuid().ToString("N") + ".jsonl");

    public void Dispose()
    {
        SessionMarkerRuntime.SetForContract(null);
        try { File.Delete(report); } catch (IOException) { }
    }

    private void OptIn() => SessionMarkerRuntime.SetForContract(SessionMarkerConfig.ForContract(Fixture, Nonce, report));

    private List<JsonElement> Events() => File.Exists(report)
        ? File.ReadAllLines(report).Select(l => JsonDocument.Parse(l).RootElement.Clone()).ToList()
        : [];

    private static void Invoke<TAttribute>(SessionMarkerComponent component, SessionMarkerObjectBuilder ob)
        where TAttribute : Attribute
    {
        var method = typeof(SessionMarkerComponent).GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
            .Single(m => m.GetCustomAttribute<TAttribute>(false) is not null);
        try { method.Invoke(component, [ob]); }
        catch (TargetInvocationException ex) when (ex.InnerException is not null) { throw ex.InnerException; }
    }

    [Fact]
    public void DefaultOffConfiguresNothingAndWritesNothing()
    {
        SessionMarkerRuntime.SetForContract(null);
        var server = new SessionBuilder { IsServer = true };
        new SessionMarkerIndexer().ConfigureSession(server);
        Assert.Empty(server.SessionComponents.Types);
        var component = new SessionMarkerComponent();
        var ob = new SessionMarkerObjectBuilder();
        Invoke<InitAttribute>(component, ob);
        Invoke<SerializerAttribute>(component, ob);
        Assert.Null(ob.Payload);
        Assert.False(File.Exists(report));
    }

    [Fact]
    public void OptInAddsComponentWithObjectBuilderOnlyToServerSession()
    {
        OptIn();
        var client = new SessionBuilder { IsServer = false };
        var server = new SessionBuilder { IsServer = true };
        var indexer = new SessionMarkerIndexer();
        indexer.ConfigureSession(client);
        indexer.ConfigureSession(server);
        Assert.Empty(client.SessionComponents.Types);
        Assert.Equal(typeof(SessionMarkerComponent), Assert.Single(server.SessionComponents.Types));
        // The snapshot Apply step matches by object-builder type, so it must be present.
        Assert.IsType<SessionMarkerObjectBuilder>(Assert.Single(server.SessionComponents.ObjectBuilders));
        var phases = Events().Select(e => e.GetProperty("phase").GetString()!).ToArray();
        Assert.Equal(new[] { "indexerActive", "indexerActive", "sessionConfigured" }, phases);
        Assert.False(Events()[0].GetProperty("isServer").GetBoolean());
        Assert.True(Events()[1].GetProperty("isServer").GetBoolean());
    }

    [Fact]
    public void FreshWorldStartsAtConfiguredSequenceAndSerializesRecord()
    {
        OptIn();
        var component = new SessionMarkerComponent();
        Invoke<InitAttribute>(component, new SessionMarkerObjectBuilder());
        Assert.Equal(1, component.BaseInitCalls);
        var saved = new SessionMarkerObjectBuilder();
        Invoke<SerializerAttribute>(component, saved);
        Assert.Equal(SessionMarkerDecodeStatus.Valid, SessionMarkerRecordCodec.TryDecode(saved.Payload, out var record));
        Assert.Equal(new SessionMarkerRecord(Fixture, Nonce, 1), record);
        var events = Events();
        Assert.Equal("componentInit", events[0].GetProperty("phase").GetString());
        Assert.False(events[0].GetProperty("loadedFromSave").GetBoolean());
        Assert.Equal("serializerCalled", events[1].GetProperty("phase").GetString());
        Assert.Equal(1, events[1].GetProperty("seq").GetInt32());
        Assert.Equal(Nonce.ToString("N"), events[1].GetProperty("nonce").GetString());
    }

    [Fact]
    public void ReloadReportsRestoredRecordAndAdvancesSequence()
    {
        OptIn();
        var otherNonce = Guid.NewGuid();
        var payload = SessionMarkerRecordCodec.Encode(new SessionMarkerRecord(Fixture, otherNonce, 1));
        var component = new SessionMarkerComponent();
        Invoke<InitAttribute>(component, new SessionMarkerObjectBuilder { Payload = payload });
        var init = Events().Single();
        Assert.True(init.GetProperty("loadedFromSave").GetBoolean());
        Assert.Equal(otherNonce.ToString("N"), init.GetProperty("restoredNonce").GetString());
        Assert.Equal(1, init.GetProperty("restoredSeq").GetInt32());
        Assert.True(init.GetProperty("restoredMatchesConfigFixture").GetBoolean());
        var saved = new SessionMarkerObjectBuilder();
        Invoke<SerializerAttribute>(component, saved);
        SessionMarkerRecordCodec.TryDecode(saved.Payload, out var record);
        Assert.Equal(new SessionMarkerRecord(Fixture, otherNonce, 2), record);
    }

    [Fact]
    public void CorruptSavedPayloadNeverBreaksLoadAndFallsBackToFreshRecord()
    {
        OptIn();
        var component = new SessionMarkerComponent();
        Invoke<InitAttribute>(component, new SessionMarkerObjectBuilder { Payload = "v1|garbage" });
        var init = Events().Single();
        Assert.Equal("componentInitRejected", init.GetProperty("phase").GetString());
        Assert.Equal("CorruptSessionMarkerPayload", init.GetProperty("errorType").GetString());
        var saved = new SessionMarkerObjectBuilder();
        Invoke<SerializerAttribute>(component, saved);
        SessionMarkerRecordCodec.TryDecode(saved.Payload, out var record);
        Assert.Equal(new SessionMarkerRecord(Fixture, Nonce, 1), record);
    }

    [Fact]
    public void SerializerWithoutInitFailsClosed()
    {
        OptIn();
        Assert.Throws<InvalidOperationException>(() =>
            Invoke<SerializerAttribute>(new SessionMarkerComponent(), new SessionMarkerObjectBuilder()));
        Assert.Equal("serializerFailed", Events().Single().GetProperty("phase").GetString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("v1|0f4f2d0e7a8b4c559d1e3b6a2c1f9e10|a1b2c3d4e5f64a7b8c9d0e1f2a3b4c5d|7")]
    [InlineData("")]
    public void SerializerRoundTripsJsonBinaryAndGenericForms(string? payload)
    {
        var serializer = SessionMarkerObjectBuilderSerializer.Instance;
        SessionMarkerObjectBuilder? value = new() { Payload = payload };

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

        SessionMarkerObjectBuilder? generic = null;
        var gctx = new GenericObjectDeserializationContext(payload ?? string.Empty);
        serializer.DeserializeInto(ref gctx, ref generic);
        Assert.Equal(payload ?? string.Empty, generic!.Payload);
        Assert.Equal(typeof(string), serializer.GetSchema(new Version(1, 0)).PrimitiveType);
    }

    [Fact]
    public void SerializerHandlesNullObjectBuilder()
    {
        var serializer = SessionMarkerObjectBuilderSerializer.Instance;
        SessionMarkerObjectBuilder? value = null;
        using var json = new MemoryStream();
        using (var writer = new Utf8JsonWriter(json))
        {
            var ctx = new JsonSerializationContext(writer);
            serializer.Serialize(ref ctx, in value);
        }
        var jctx = new JsonDeserializationContext(new Utf8JsonReader(json.ToArray()));
        jctx.Reader.Read();
        Assert.Null(serializer.Deserialize(ref jctx));
        using var bin = new MemoryStream();
        using (var writer = new BinaryWriter(bin, Encoding.UTF8, leaveOpen: true))
        {
            var ctx = new BinarySerializationContext(writer);
            serializer.Serialize(ref ctx, in value);
        }
        bin.Position = 0;
        var bctx = new BinaryDeserializationContext(new BinaryReader(bin));
        Assert.Null(serializer.Deserialize(ref bctx));
    }

    [Theory]
    [InlineData("v2|0f4f2d0e7a8b4c559d1e3b6a2c1f9e10|a1b2c3d4e5f64a7b8c9d0e1f2a3b4c5d|1")]
    [InlineData("v1|0F4F2D0E7A8B4C559D1E3B6A2C1F9E10|a1b2c3d4e5f64a7b8c9d0e1f2a3b4c5d|1")]
    [InlineData("v1|0f4f2d0e7a8b4c559d1e3b6a2c1f9e10|a1b2c3d4e5f64a7b8c9d0e1f2a3b4c5d|01")]
    [InlineData("v1|0f4f2d0e7a8b4c559d1e3b6a2c1f9e10|a1b2c3d4e5f64a7b8c9d0e1f2a3b4c5d|0")]
    [InlineData("v1|0f4f2d0e7a8b4c559d1e3b6a2c1f9e10|a1b2c3d4e5f64a7b8c9d0e1f2a3b4c5d|33")]
    [InlineData("v1|0f4f2d0e7a8b4c559d1e3b6a2c1f9e10|a1b2c3d4e5f64a7b8c9d0e1f2a3b4c5d|+1")]
    [InlineData("v1|0f4f2d0e7a8b4c559d1e3b6a2c1f9e10|a1b2c3d4e5f64a7b8c9d0e1f2a3b4c5d|1|x")]
    [InlineData("v1|00000000000000000000000000000000|a1b2c3d4e5f64a7b8c9d0e1f2a3b4c5d|1")]
    [InlineData("")]
    public void CodecRejectsNonCanonicalOrOutOfRangePayloads(string payload)
    {
        Assert.Equal(SessionMarkerDecodeStatus.Corrupt, SessionMarkerRecordCodec.TryDecode(payload, out var record));
        Assert.Null(record);
    }

    [Fact]
    public void CodecBoundsAndMissing()
    {
        Assert.Equal(SessionMarkerDecodeStatus.Missing, SessionMarkerRecordCodec.TryDecode(null, out _));
        Assert.Equal(SessionMarkerDecodeStatus.Corrupt,
            SessionMarkerRecordCodec.TryDecode(new string('x', SessionMarkerRecordCodec.MaxPayloadBytes + 1), out _));
        var encoded = SessionMarkerRecordCodec.Encode(new SessionMarkerRecord(Fixture, Nonce, 32));
        Assert.InRange(Encoding.UTF8.GetByteCount(encoded), 1, SessionMarkerRecordCodec.MaxPayloadBytes);
        Assert.Throws<InvalidDataException>(() => SessionMarkerRecordCodec.Encode(new SessionMarkerRecord(Fixture, Nonce, 33)));
    }

    [Fact]
    public void ClonerCopiesPayloadIntoNewInstance()
    {
        var context = new CloningContext();
        var original = new SessionMarkerObjectBuilder { Payload = "p" };
        var clone = SessionMarkerObjectBuilderCloner.Instance.Clone(original, ref context);
        Assert.NotSame(original, clone);
        Assert.Equal("p", clone.Payload);
        Assert.True(typeof(ISerializable).IsAssignableFrom(typeof(SessionMarkerObjectBuilder)));
    }

    [Fact]
    public void GuardRejectsUnapprovedPathsAndLaunchesWithoutThrowing()
    {
        Assert.Null(SessionMarkerConfig.TryLoadGuarded(null, []));
        Assert.Null(SessionMarkerConfig.TryLoadGuarded("relative/marker-probe.json", []));
        Assert.Null(SessionMarkerConfig.TryLoadGuarded(Path.Combine(Path.GetTempPath(), "marker-probe.json"), []));
        var appData = Path.Combine(Path.GetTempPath(), "appdata");
        string[] good = ["-allowMultiple", "-hiddenWindow", "-forceDisableCrashReporting",
            "-startContent:EmptyWorld", "-appData:" + appData];
        Assert.True(SessionMarkerConfig.IsGuardedLaunch(good, appData));
        Assert.False(SessionMarkerConfig.IsGuardedLaunch(good.Append("-startLast").ToArray(), appData));
        Assert.False(SessionMarkerConfig.IsGuardedLaunch(good.Where(a => a != "-hiddenWindow").ToArray(), appData));
        Assert.False(SessionMarkerConfig.IsGuardedLaunch(good, Path.Combine(Path.GetTempPath(), "other")));
        string[] reload = ["-allowMultiple", "-hiddenWindow", "-forceDisableCrashReporting",
            "-start:IF-R00-" + Guid.NewGuid().ToString("N"), "-appData:" + appData];
        Assert.True(SessionMarkerConfig.IsGuardedLaunch(reload, appData));
    }
}
