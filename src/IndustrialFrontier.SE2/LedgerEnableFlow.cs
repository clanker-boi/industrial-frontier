namespace IndustrialFrontier.SE2;

public enum LedgerEnableStage
{
    /// <summary>Nothing in progress.</summary>
    Idle,
    /// <summary>Saving the world as it is, without the ledger, so the reload loses nothing.</summary>
    Saving,
    /// <summary>The one-shot declare is armed and the same world is reloading.</summary>
    Reloading,
    /// <summary>The reloaded world has the ledger; it is being initialized and saved with it.</summary>
    Finishing,
    /// <summary>Done: the world's save now holds its ledger.</summary>
    Completed,
    /// <summary>Stopped. <see cref="LedgerEnableFlow.Message"/> says why and what was left unchanged.</summary>
    Failed
}

/// <summary>
/// R02: after the Enable reload the panel opens once, on the Exchange tab. Armed when the flow completes; taken at
/// the first probe where the reloaded world's UI is ready. Given up after <see cref="MaxProbes"/> probes (the HUD
/// toast is then the only signal), so it can never pop up later in play. Engine queue only.
/// </summary>
public sealed class PanelAutoOpen
{
    public const int MaxProbes = 30;
    private int left;

    public bool Pending => left > 0;
    public void Arm() => left = MaxProbes;
    public void Cancel() => left = 0;

    /// <summary>True exactly once after <see cref="Arm"/>, on the first ready probe.</summary>
    public bool TryTake(bool ready)
    {
        if (left <= 0) return false;
        if (!ready) { left--; return false; }
        left = 0;
        return true;
    }
}

/// <summary>
/// "Enable Industrial Frontier for this world" (R00.5 phase 4, owner decision Q2: per-world opt-in). Engine-free
/// state only; the plugin performs each step and reports back:
///   1. Saving: save the current world in place. Nothing is declared yet, so this save is vanilla.
///   2. Reloading: the plugin arms a one-shot "declare at the next server configure" and reloads the save it
///      just wrote. The arm is the only way a world without a saved ledger ever gets the component.
///   3. Finishing: the reloaded world is the target and has the ledger. The plugin initializes it (unless
///      commands are paused on an untested build) and saves again, so the save holds a ledger entry.
///   4. From then on, declare-on-saved-entry keeps the ledger on every load.
/// A reload that lands on another world, or a world without the ledger, fails the flow with a message.
/// Not thread-safe: the plugin calls it on the engine queue only.
/// </summary>
public sealed class LedgerEnableFlow
{
    public const string ConfirmTitle = "Turn on Industrial Frontier in this world?";
    public const string ConfirmText =
        "Saves and reloads the world. From then on this world will need Industrial Frontier to load; loading it " +
        "without the mod will fail. Consider trying this on a copy of the world first. Experimental Exchange trading " +
        "(real items, simulated credits) is on for newly enabled worlds unless you turned it off in Settings.";

    public LedgerEnableStage Stage { get; private set; } = LedgerEnableStage.Idle;
    /// <summary>The save the flow reloads, as the plugin names it (its container id text).</summary>
    public string? Target { get; private set; }
    public string? Message { get; private set; }

    public bool InProgress => Stage is LedgerEnableStage.Saving or LedgerEnableStage.Reloading or LedgerEnableStage.Finishing;

    /// <summary>Starts the flow. Refused while one is running.</summary>
    public bool TryStart()
    {
        if (InProgress) return false;
        Stage = LedgerEnableStage.Saving;
        Target = null;
        Message = "Saving the world before enabling Industrial Frontier...";
        return true;
    }

    /// <summary>The first save finished. A failed save, or one with no save id to reload, stops here and leaves
    /// the world untouched.</summary>
    public void SaveCompleted(bool succeeded, string? target, string? failure = null)
    {
        if (Stage != LedgerEnableStage.Saving) return;
        if (!succeeded || string.IsNullOrWhiteSpace(target))
        {
            Fail("The world could not be saved" + Detail(failure) + ". Nothing was changed; the world still loads without the mod.");
            return;
        }
        Stage = LedgerEnableStage.Reloading;
        Target = target;
        Message = "Reloading the world with Industrial Frontier...";
    }

    /// <summary>The reload request failed or was cancelled before any world loaded. The plugin disarms first.</summary>
    public void ReloadFailed(string? failure)
    {
        if (Stage != LedgerEnableStage.Reloading) return;
        Fail("The world could not be reloaded" + Detail(failure) + ". It was saved without Industrial Frontier and is unchanged.");
    }

    /// <summary>
    /// A server world attached after the reload. <paramref name="loaded"/> is its save id text;
    /// <paramref name="hasLedger"/> whether the session has the ledger component.
    /// </summary>
    public void WorldAttached(string? loaded, bool hasLedger)
    {
        if (Stage != LedgerEnableStage.Reloading) return;
        if (!string.Equals(loaded, Target, StringComparison.Ordinal))
        {
            Fail(hasLedger
                ? "A different world loaded than the one being enabled, and it now has Industrial Frontier. Do not save it unless you want the mod in that world."
                : "A different world loaded than the one being enabled. Nothing was enabled.");
            return;
        }
        if (!hasLedger)
        {
            Fail("The world reloaded without Industrial Frontier. Nothing was enabled; it still loads without the mod.");
            return;
        }
        Stage = LedgerEnableStage.Finishing;
        Message = "Saving the world with Industrial Frontier...";
    }

    /// <summary>The finishing save completed (or failed). <paramref name="initialized"/> is false when commands
    /// were paused and the ledger was left to initialize later.</summary>
    public void Finished(bool saved, bool initialized, string? failure = null)
    {
        if (Stage != LedgerEnableStage.Finishing) return;
        if (!saved)
        {
            Fail("The world has Industrial Frontier now, but saving it failed" + Detail(failure) +
                ". Save the game yourself to keep it enabled; quitting without saving leaves the world as it was.");
            return;
        }
        Stage = LedgerEnableStage.Completed;
        Message = initialized
            ? "Industrial Frontier is enabled for this world and saved."
            : "Industrial Frontier is enabled for this world and saved. Initialize the ledger when commands are available.";
    }

    /// <summary>The session went away while the flow was not expecting it (for example the player quit).</summary>
    public void Abandoned()
    {
        if (Stage is LedgerEnableStage.Saving or LedgerEnableStage.Finishing)
            Fail("The world was closed before enabling finished.");
    }

    private void Fail(string message)
    {
        Stage = LedgerEnableStage.Failed;
        Message = message;
    }

    private static string Detail(string? failure) => string.IsNullOrWhiteSpace(failure) ? string.Empty : $" ({failure})";
}
