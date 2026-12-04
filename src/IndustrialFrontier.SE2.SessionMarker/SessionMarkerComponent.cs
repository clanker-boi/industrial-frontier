using Keen.VRage.Core.Game.Components;
using Keen.VRage.DCS.Annotations;

namespace IndustrialFrontier.SE2.SessionMarker;

/// <summary>
/// Server session component persisted by the native session snapshot. Holds only the private
/// test record; touches no inventory, funds, permissions or other game state.
/// Template: the native WorldSeedProviderSessionComponent ([Init] load / [Serializer] save).
/// </summary>
public sealed class SessionMarkerComponent : SessionComponent
{
    private readonly object gate = new();
    private SessionMarkerRecord? current;
    private int serializerCalls;

    [Init]
    private void Init(SessionMarkerObjectBuilder ob)
    {
        Init(); // base SessionComponent [Init], mirroring the native template
        var cfg = SessionMarkerRuntime.Current;
        if (cfg is null) return;
        try
        {
            var status = SessionMarkerRecordCodec.TryDecode(ob?.Payload, out var restored);
            var detail = new Dictionary<string, object?> { ["loadedFromSave"] = status == SessionMarkerDecodeStatus.Valid };
            SessionMarkerRecord next;
            if (status == SessionMarkerDecodeStatus.Valid)
            {
                detail["restoredFixtureId"] = restored!.FixtureId.ToString("N");
                detail["restoredNonce"] = restored.Nonce.ToString("N");
                detail["restoredSeq"] = restored.SaveSequence;
                detail["restoredMatchesConfigFixture"] = restored.FixtureId == cfg.FixtureId;
                // A reload keeps the restored identity; its own saves advance the sequence.
                next = restored.SaveSequence < SessionMarkerRecordCodec.MaxSaveSequence
                    ? restored with { SaveSequence = restored.SaveSequence + 1 }
                    : restored;
            }
            else
            {
                next = cfg.FreshRecord();
            }
            lock (gate) current = next;
            detail["nextSeq"] = next.SaveSequence;
            if (status == SessionMarkerDecodeStatus.Corrupt)
            {
                // Never brick a native world load over a malformed private payload.
                cfg.WriteEvent("componentInitRejected", "CorruptSessionMarkerPayload", detail);
                return;
            }
            cfg.WriteEvent("componentInit", null, detail);
        }
        catch (Exception ex)
        {
            cfg.WriteEvent("componentInitFailed", ex.GetType().Name);
        }
    }

    /// <summary>
    /// Saving launch only: once the server session is ready for simulation, request the one
    /// disposable save (see <see cref="SessionMarkerSaveTrigger"/>). A loading launch, a
    /// component that failed to initialize, or a launch without opt-in does nothing here.
    /// </summary>
    protected override void OnSessionLoaded()
    {
        base.OnSessionLoaded();
        var cfg = SessionMarkerRuntime.Current;
        if (cfg?.SaveName is null) return;
        bool ready;
        lock (gate) ready = current is not null;
        try
        {
            var server = Session;
            if (!ready || server is null)
            {
                cfg.WriteEvent("saveFailed", "SessionMarkerNotInitialized");
                return;
            }
            SessionMarkerRuntime.TryStartSave(cfg, server);
        }
        catch (Exception ex)
        {
            cfg.WriteEvent("saveFailed", ex.GetType().Name);
        }
    }

    [Serializer]
    private void Serialize(SessionMarkerObjectBuilder ob)
    {
        var cfg = SessionMarkerRuntime.Current;
        if (cfg is null || ob is null) return;
        SessionMarkerRecord? record;
        int calls;
        lock (gate)
        {
            record = current;
            calls = ++serializerCalls;
        }
        try
        {
            if (record is null) throw new InvalidOperationException("Session marker not initialized.");
            ob.Payload = SessionMarkerRecordCodec.Encode(record);
            cfg.WriteEvent("serializerCalled", null, new Dictionary<string, object?>
            {
                ["seq"] = record.SaveSequence,
                ["nonce"] = record.Nonce.ToString("N"),
                ["writtenFixtureId"] = record.FixtureId.ToString("N"),
                ["serializerCalls"] = calls,
                ["payloadBytes"] = ob.Payload.Length
            });
        }
        catch (Exception ex)
        {
            cfg.WriteEvent("serializerFailed", ex.GetType().Name);
            throw; // a private fixture save must not silently omit its record
        }
    }
}
