using IndustrialFrontier.SE2;
using Keen.VRage.Core.Worlds;
using Keen.VRage.DCS.Components;
using Keen.Game2.Simulation.RuntimeSystems.Saves;
using Keen.Game2.Simulation.RuntimeSystems.Serialization;
using KeenTask = Keen.VRage.Library.Threading.Task;

namespace IndustrialFrontier.SE2.MarkerPlaytest;

/// <summary>
/// Installed-game read/write experiment, strictly limited to a private 4 KiB fixture
/// file in the CURRENT native save container. No game inventory, funds or permissions API.
/// Must be attached to the core server builder by MarkerProofPlugin BEFORE creation.
/// </summary>
public sealed class MarkerProofListener : Component, IWorldSessionSaveGameListener
{
    // The adapter appends ".vrb". Never use a relative path or user-provided filename.
    public const string SaveFile = "if-marker";

    // Interface entrypoint is deliberately NOT async. When invoked by Keen's listener scan,
    // capture the immutable payload before returning a task. The async continuation is a
    // STATIC helper retaining only the private fixture and the serializer, never "this".
    // This avoids depending on unproven Component lifetime-adapter metadata across awaits.
    public KeenTask OnGameSaving(EntityContainerSerializer<WorldSessionSaveGameMetaData> serializer)
    {
        var cfg = MarkerProofPlugin.Current;
        if (cfg is null) return default;
        byte[] captured;
        try
        {
            // Synchronous prefix, BEFORE any async suspension. Test-owned values ONLY.
            // Native inventory writer exclusion remains unverified and is NOT used here.
            captured = cfg.Capture();
            cfg.WriteEvent("capturedBeforeAwait", null);
        }
        catch (Exception ex)
        {
            cfg.WriteEvent("captureFailed", ex.GetType().Name);
            throw; // private save must not silently omit its fixture
        }
        return WriteFixtureAsync(serializer, cfg, captured);
    }

    private static async KeenTask WriteFixtureAsync(
        EntityContainerSerializer<WorldSessionSaveGameMetaData> serializer,
        MarkerProofConfig cfg, byte[] captured)
    {
        try
        {
            using var stream = await serializer.Container.OpenWriteStream(SaveFile);
            stream.Write(captured, 0, captured.Length);
            cfg.WriteEvent("fileWriteReturnedNotCommitted", null);
        }
        catch (Exception ex)
        {
            cfg.WriteEvent("fileWriteFailed", ex.GetType().Name);
            throw; // private fixture save must fail; commit acceptance is checked separately
        }
    }

    public KeenTask OnGameLoading(EntityContainerDeserializer<WorldSessionSaveGameMetaData> deserializer)
    {
        var cfg = MarkerProofPlugin.Current;
        if (cfg is null) return default;
        // A previous world's Matched/Rejected observation must never be mistaken for
        // a completion from this world. The controller may inspect only AFTER ready.
        var ticket = MarkerProofPlugin.BeginRead();
        return ticket < 0 ? default : ReadFixtureAsync(deserializer, cfg, ticket);
    }

    private static async KeenTask ReadFixtureAsync(
        EntityContainerDeserializer<WorldSessionSaveGameMetaData> deserializer,
        MarkerProofConfig cfg, long ticket)
    {
        try
        {
            // Loading may overlap entity/session restoration. No gameplay state is
            // applied in this callback; the result is a diagnostic fixture only.
            using var stream = await deserializer.Container.TryOpenReadStream(SaveFile);
            if (stream is null)
            {
                if (MarkerProofPlugin.PublishReadStatus(ticket, nameof(MarkerFixtureReadStatus.Missing)))
                    cfg.WriteEvent("loadMissing", null);
                return;
            }
            var bytes = MarkerFixtureCodec.ReadBounded(stream);
            var status = MarkerFixtureCodec.Read(bytes, cfg.FixtureId, cfg.Nonce);
            if (MarkerProofPlugin.PublishReadStatus(ticket, status.Status.ToString()))
                cfg.WriteEvent("load" + status.Status, null);
        }
        catch (Exception ex)
        {
            // Never throw from a plugin's load listener: malformed project data must
            // not brick the native world.
            if (MarkerProofPlugin.PublishReadStatus(ticket, "Rejected"))
                cfg.WriteEvent("loadRejected", ex.GetType().Name);
        }
    }
}
