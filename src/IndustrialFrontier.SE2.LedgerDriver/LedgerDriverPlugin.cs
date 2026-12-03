using IndustrialFrontier.Core;
using IndustrialFrontier.SE2.Plugin;
using IndustrialFrontier.SE2.SessionMarker;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Plugins;

namespace IndustrialFrontier.SE2.LedgerDriver;

/// <summary>
/// SEPARATE, opt-in, isolated test IPlugin loaded beside the production plugin. Without an exact
/// private-run match it does nothing, and the production ledger stays default-off. With one, it
/// enables the ledger and drives it through <see cref="LedgerScriptDriver"/>. No Harmony, no patching.
/// </summary>
public sealed class LedgerDriverPlugin : IPlugin, IDisposable
{
    public LedgerDriverPlugin(PluginHost host)
    {
        var cfg = LedgerDriverConfig.TryLoadGuarded(
            Environment.GetEnvironmentVariable("IF_R00_LEDGER_CONFIG"), Environment.GetCommandLineArgs());
        if (cfg is null) return;
        LedgerDriverRuntime.TryActivate(cfg);
    }

    public void Dispose() => LedgerDriverRuntime.Deactivate();
}

/// <summary>Process-wide opt-in state; at most one driver per process.</summary>
internal static class LedgerDriverRuntime
{
    private static readonly object Gate = new();
    private static LedgerScriptDriver? active;

    public static bool TryActivate(LedgerDriverConfig cfg)
    {
        lock (Gate)
        {
            if (active is not null) return false;
            var driver = new LedgerScriptDriver(cfg);
            var enabled = LedgerRuntime.TryEnable(driver);
            cfg.WriteEvent("pluginLoaded", enabled ? null : "LedgerAlreadyEnabled", new Dictionary<string, object?>
            {
                ["ledgerEnabled"] = enabled,
                ["steps"] = cfg.Steps,
                ["fill"] = cfg.Fill,
                ["initialize"] = cfg.Initialize,
                ["saveName"] = cfg.SaveName,
                ["plant"] = cfg.Plant,
                ["choose"] = cfg.Choose,
                ["expectedWorldId"] = cfg.ExpectedWorldId?.ToString("N")
            });
            if (!enabled) return false;
            active = driver;
            return true;
        }
    }

    public static void Deactivate()
    {
        LedgerScriptDriver? driver;
        lock (Gate)
        {
            driver = active;
            active = null;
        }
        if (driver is null) return;
        LedgerRuntime.Disable();
        driver.Dispose();
    }
}

/// <summary>
/// Observations (ledger-observations.jsonl): planted (fixture runs only), ledgerInit, userMessage,
/// ledgerReady, initialized, commandApplied / commandRefused, captureCalled, ledgerFailed, then the
/// linked save trigger's saveRequested and saveCompleted / saveFailed. ledgerInit, planted and
/// captureCalled carry the SHA-256 and byte length of the exact payload. Messages go to this file
/// only, never the engine log.
/// </summary>
internal sealed class LedgerScriptDriver(LedgerDriverConfig cfg) : ILedgerSessionObserver, ILedgerFixturePlanter,
    ILedgerBackupObserver, IDisposable
{
    private readonly object gate = new();
    private SessionMarkerSaveTrigger? saveTrigger;
    private int ready;
    private int planted;

    /// <summary>Only reached for a Missing payload; plants at most once per process.</summary>
    public string? PlantForMissingLedger()
    {
        if (cfg.Plant is null || Interlocked.Exchange(ref planted, 1) != 0) return null;
        var text = LedgerDriverPlants.Build(cfg.Plant, cfg.RunId);
        var (sha, bytes) = LedgerDriverPlants.Digest(null, text);
        cfg.WriteEvent("planted", null, new Dictionary<string, object?>
        {
            ["plant"] = cfg.Plant,
            ["sha256"] = sha,
            ["bytes"] = bytes,
            ["chars"] = text.Length
        });
        return text;
    }

    public void LedgerInitialized(LedgerSessionState state, WorldLedgerDecodeStatus status)
    {
        var snapshot = state.Capture();
        var (sha, bytes) = LedgerDriverPlants.Digest(snapshot.Payload, snapshot.Text);
        cfg.WriteEvent("ledgerInit", null, new Dictionary<string, object?>
        {
            ["status"] = status.ToString(),
            ["mode"] = snapshot.Mode.ToString(),
            ["revision"] = snapshot.Revision,
            ["bytes"] = bytes,
            ["chars"] = snapshot.Text?.Length,
            ["sha256"] = sha,
            ["worldId"] = snapshot.Ledger?.WorldBindingId.ToString("N")
        });
        if (snapshot.Mode != LedgerSessionMode.Uninitialized && LedgerMessages.For(snapshot.Mode) is { } message)
            cfg.WriteEvent("userMessage", null, new Dictionary<string, object?>
            {
                ["mode"] = snapshot.Mode.ToString(),
                ["message"] = message
            });
    }

    public void LedgerReady(LedgerSessionState state, Session? server)
    {
        // The driver makes one explicit choice after the initial container lookup finishes.
        if (Interlocked.Exchange(ref ready, 1) != 0) return;
        var snapshot = state.Capture();
        if (snapshot.RestoreOffer is not null || snapshot.Mode == LedgerSessionMode.Uninitialized)
            cfg.WriteEvent("userMessage", null, new Dictionary<string, object?>
            {
                ["mode"] = snapshot.Mode.ToString(),
                ["message"] = snapshot.RestoreCommandLabel is { } command
                    ? $"{command}. {LedgerSessionState.BackupRestoreWarning}" : LedgerMessages.Uninitialized
            });
        cfg.WriteEvent("ledgerReady", null, new Dictionary<string, object?>
        {
            ["mode"] = snapshot.Mode.ToString(),
            ["revision"] = snapshot.Revision
        });
        var observedWorld = snapshot.RestoreOffer?.WorldBindingId ?? snapshot.Ledger?.WorldBindingId;
        if (cfg.ExpectedWorldId is { } expected)
            cfg.WriteEvent("worldIdAssertion", null, new Dictionary<string, object?>
            {
                ["expectedWorldId"] = expected.ToString("N"),
                ["worldId"] = observedWorld?.ToString("N"),
                ["matches"] = observedWorld == expected
            });
        if (cfg.Choose == "Restore")
        {
            var result = state.Restore();
            cfg.WriteEvent("restored", result.Accepted ? null : result.Refusal.ToString(), new Dictionary<string, object?>
            {
                ["accepted"] = result.Accepted,
                ["backupRevision"] = snapshot.RestoreOffer?.Revision,
                ["revision"] = state.Capture().Revision,
                ["worldId"] = state.Capture().Ledger?.WorldBindingId.ToString("N")
            });
        }
        else if (cfg.Choose == "Initialize" || (state.Mode == LedgerSessionMode.Uninitialized && cfg.Initialize))
        {
            var worldId = Guid.NewGuid();
            var result = state.InitializeForWorld(worldId, LedgerDriverScript.Seed(worldId, cfg.Fill));
            cfg.WriteEvent("initialized", result.Accepted ? null : result.Refusal.ToString(), new Dictionary<string, object?>
            {
                ["accepted"] = result.Accepted,
                ["worldId"] = worldId.ToString("N"),
                ["fill"] = cfg.Fill,
                ["revision"] = state.Capture().Revision,
                ["bytes"] = state.Capture().Payload?.Length
            });
        }
        for (var step = 0; step < cfg.Steps; step++)
        {
            var (command, result) = LedgerDriverScript.Run(state, step);
            var detail = new Dictionary<string, object?>
            {
                ["step"] = step,
                ["command"] = command,
                ["revision"] = state.Capture().Revision
            };
            if (result.Accepted) cfg.WriteEvent("commandApplied", null, detail);
            else
            {
                detail["error"] = result.Error;
                cfg.WriteEvent("commandRefused", result.Refusal.ToString(), detail);
            }
        }
        if (cfg.SaveName is null) return;
        if (server is null)
        {
            cfg.WriteEvent("saveFailed", "NoServerSession");
            return;
        }
        lock (gate) saveTrigger ??= SessionMarkerSaveTrigger.Start(cfg.WriteEvent, cfg.SaveName, server);
    }

    public void LedgerCaptured(LedgerSnapshot snapshot)
    {
        var (sha, bytes) = LedgerDriverPlants.Digest(snapshot.Payload, snapshot.Text);
        cfg.WriteEvent("captureCalled", null, new Dictionary<string, object?>
        {
            ["revision"] = snapshot.Revision,
            ["mode"] = snapshot.Mode.ToString(),
            ["bytes"] = bytes ?? -1,
            ["chars"] = snapshot.Text?.Length ?? -1,
            ["sha256"] = sha,
            ["worldId"] = snapshot.Ledger?.WorldBindingId.ToString("N")
        });
    }

    public void LedgerFailed(string phase, Exception error) =>
        cfg.WriteEvent("ledgerFailed", error.GetType().Name, new Dictionary<string, object?> { ["failedPhase"] = phase });

    public void LedgerBackupObserved(LedgerBackupObservation observation) =>
        cfg.WriteEvent(observation.Phase, null, new Dictionary<string, object?>
        {
            ["containerKind"] = observation.ContainerKind,
            ["revision"] = observation.Revision,
            ["sha256"] = observation.Sha256,
            ["worldId"] = observation.WorldId?.ToString("N"),
            ["writtenUtc"] = observation.WrittenUtc,
            ["result"] = observation.Result
        });

    public void Dispose()
    {
        SessionMarkerSaveTrigger? trigger;
        lock (gate)
        {
            trigger = saveTrigger;
            saveTrigger = null;
        }
        trigger?.Dispose();
    }
}
