using IndustrialFrontier.SE2;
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

    public async KeenTask OnGameSaving(EntityContainerSerializer<WorldSessionSaveGameMetaData> serializer)
    {
        var cfg = MarkerProofPlugin.Current;
        if (cfg is null) return;
        byte[] captured;
        try
        {
            // Synchronous prefix, BEFORE first await. Captures TEST-OWNED fields only.
            // Native inventory/marker concurrency and save barrier remain UNKNOWN.
            captured = cfg.Capture();
            cfg.WriteEvent("capturedBeforeAwait", null);
        }
        catch (Exception ex)
        {
            cfg.WriteEvent("captureFailed", ex.GetType().Name);
            throw; // private save must not be silently accepted without its fixture
        }
        try
        {
            using var stream = await serializer.Container.OpenWriteStream(SaveFile);
            stream.Write(captured, 0, captured.Length);
            cfg.WriteEvent("fileWriteReturnedNotCommitted", null);
        }
        catch (Exception ex)
        {
            cfg.WriteEvent("fileWriteFailed", ex.GetType().Name);
            throw; // native save must fail; test still verifies committed bytes separately
        }
    }

    public async KeenTask OnGameLoading(EntityContainerDeserializer<WorldSessionSaveGameMetaData> deserializer)
    {
        var cfg = MarkerProofPlugin.Current;
        if (cfg is null) return;
        try
        {
            // Loading is allowed to overlap native entity/session restoration.
            // This is ONLY a staged proof, never an application of gameplay state.
            using var stream = await deserializer.Container.TryOpenReadStream(SaveFile);
            if (stream is null)
            {
                MarkerProofPlugin.PublishReadStatus(nameof(MarkerFixtureReadStatus.Missing));
                cfg.WriteEvent("loadMissing", null);
                return;
            }
            var bytes = MarkerFixtureCodec.ReadBounded(stream);
            var status = MarkerFixtureCodec.Read(bytes, cfg.FixtureId, cfg.Nonce);
            MarkerProofPlugin.PublishReadStatus(status.Status.ToString());
            cfg.WriteEvent("load" + status.Status, null);
        }
        catch (Exception ex)
        {
            // Never throw while loading; an invalid plugin file must not brick a world.
            MarkerProofPlugin.PublishReadStatus("Rejected");
            cfg.WriteEvent("loadRejected", ex.GetType().Name);
        }
    }
}
