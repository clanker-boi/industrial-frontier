using Keen.Game2.Simulation.GameSystems.Economy;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.Utils;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Pilotable;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core.Game.Definitions;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics.Data;

namespace IndustrialFrontier.SE2.LedgerDriver;

// DEV/TEST ONLY (R01 W1 spike window, docs/integration/R01-SPIKES.md). The ledger driver project builds only with
// -c Dev and is never part of the Player package. This file is the ONLY spike file that names a native world write
// (the one exception is the W1b-T and W2 character move in DevCharacterPlacement.Dev.cs); the contract test
// OnlyTheTestDriverAdapterNamesNativeInventoryMutation pins its exact inventory call set. Every caller runs on the
// server scene thread of a disposable SurvivalNOFTUE run (LedgerDriverConfig.IsValidSpike: Survey only; R01 W2's
// SpawnBlocks adds multi-block fixture grids with set build and health ratios, also Survey only; R01 W3 adds the
// on/off toggle and the connector lock, W3Survey only; the B1 FlightSeed adds block orientation, the grid owner and the
// dampener state to SpawnBlocks, FlightSeed only; the generic scenario builder, LedgerScenarioProbe, reuses SpawnBlocks,
// Deposit and Connect and adds Seat, Scenario only; the Visible/Snapshot probe's connect-ship and disconnect-ship requests
// use Dock and Undock, on a copy of a fixture save that is never saved). No Harmony, no patching, no reflection.
internal static class LedgerSpikeNative
{
    /// <summary>S2: all-or-nothing deposit, the same engine path ADR-008 uses. Returns the engine's reported amount.</summary>
    public static decimal Deposit(InventoryComponent inventory, ItemDefinition item, decimal amount) =>
        (decimal)inventory.AddItemByDef(item, null, (FixedPoint)amount, allowPartial: false);

    /// <summary>S2: exact-amount withdrawal. Returns the amount of the stack the engine reports as removed.</summary>
    public static decimal Withdraw(InventoryComponent inventory, ItemDefinition item, decimal amount) =>
        (decimal)inventory.RemoveItemByDef(item, (FixedPoint)amount).Amount;

    /// <summary>S7: the public per-identity balance change of the engine's PlayerCreditsData.</summary>
    public static void Credit(PlayerCreditsData credits, int amount) => credits.ModifyCredits(amount);

    /// <summary>
    /// S8: one static grid with one cargo container block, built through the engine's public GridBuilder and the
    /// session's IEntitySpawner (the path the game's own debug pillars use). Returns the spawned grid entity.
    /// </summary>
    public static Entity SpawnStaticPort(Session server, PrefabDefinition gridPrefab, PrefabDefinition cargoBlock, Vector3D position)
    {
        var builder = new GridBuilder(server, gridPrefab.Get());
        builder.SetDebugName("IF-W1-Port");
        builder.SetPosition(position);
        builder.SetMotionType(BodyArgs.Motion.Static);
        builder.AddBlock(Vector3I.Zero, IntegerOrientation.Identity, cargoBlock);
        return builder.BuildOne();
    }

    /// <summary>
    /// S8 follow-up: the same one-block static port, named and rotated so its up axis matches the local up (the
    /// character's), placed by the caller at or into the terrain. No placement override, no world setting changed.
    /// </summary>
    public static Entity SpawnOrientedPort(Session server, PrefabDefinition gridPrefab, PrefabDefinition cargoBlock, Vector3D position,
        Vector3 forward, Vector3 up, string debugName)
    {
        var builder = new GridBuilder(server, gridPrefab.Get());
        builder.SetDebugName(debugName);
        builder.SetPosition(position);
        builder.SetRotation(forward, up);
        builder.SetMotionType(BodyArgs.Motion.Static);
        builder.AddBlock(Vector3I.Zero, IntegerOrientation.Identity, cargoBlock);
        return builder.BuildOne();
    }

    /// <summary>S8 B: attaches one block to an existing live grid at a cell (0.25 m units, like GridBuilder.AddBlock).
    /// GridBuilder.AddBlockToGrid does no overlap or support check, so the caller picks a free cell touching the grid.
    /// Dev probes only, in a disposable fixture world.</summary>
    public static void AttachPort(Entity grid, Vector3I cell, PrefabDefinition cargoBlock, string debugName)
    {
        var block = cargoBlock.Get();
        block.DebugName = debugName;
        GridBuilder.AddBlockToGrid(grid, cell, IntegerOrientation.Identity, block);
    }

    /// <summary>R01 W1b-K: one static, rotated grid of several cargo blocks built in ONE GridBuilder pass (so no attach
    /// is needed for them). Each entry is a placement cell (0.25 m units) and the debug name for that block. The caller
    /// spaces the cells by at least the block's measured extent, so no two blocks share a cell. Dev probes only, in a
    /// disposable fixture world.</summary>
    public static Entity SpawnOrientedGrid(Session server, PrefabDefinition gridPrefab, PrefabDefinition cargoBlock, Vector3D position,
        Vector3 forward, Vector3 up, string debugName, IReadOnlyList<(Vector3I Cell, string BlockName)> blocks) =>
        SpawnBlocks(server, gridPrefab, position, forward, up, debugName, BodyArgs.Motion.Static,
            blocks.Select(b => new SpawnBlock(b.Cell, cargoBlock, b.BlockName)).ToArray());

    /// <summary>R01 W2: one block of a <see cref="SpawnBlocks"/> grid. BuildProgress and HealthIntegrity (both 0..1, the
    /// block object builder's own fields) are left at the prefab's values when null. Orientation (the B1 FlightSeed ship's
    /// thrusters) is Identity when null.</summary>
    public readonly record struct SpawnBlock(Vector3I Cell, PrefabDefinition Prefab, string BlockName, float? BuildProgress = null,
        float? HealthIntegrity = null, IntegerOrientation? Orientation = null);

    /// <summary>R01 W2: one rotated grid of several blocks (any prefab, for example a cargo container or a conveyor sorter)
    /// built in ONE GridBuilder pass, static or dynamic, with an optional build progress or health per block so the probe
    /// can place an unbuilt or damaged block. The caller spaces the cells by at least each block's extent. The B1
    /// FlightSeed ship also passes an owner (the local identity, GridBuilder.SetOwner) and its dampener state
    /// (GridBuilder.SetDampeners); both are left at the grid prefab's values when null. Dev probes only, in a disposable
    /// fixture world.</summary>
    public static Entity SpawnBlocks(Session server, PrefabDefinition gridPrefab, Vector3D position, Vector3 forward, Vector3 up,
        string debugName, BodyArgs.Motion motion, IReadOnlyList<SpawnBlock> blocks, IdentityId? owner = null, bool? dampeners = null)
    {
        var builder = new GridBuilder(server, gridPrefab.Get());
        builder.SetDebugName(debugName);
        builder.SetPosition(position);
        builder.SetRotation(forward, up);
        builder.SetMotionType(motion);
        if (owner is { } identity) builder.SetOwner(identity);
        if (dampeners is { } dampening) builder.SetDampeners(dampening);
        foreach (var (cell, prefab, blockName, buildProgress, healthIntegrity, orientation) in blocks)
        {
            var block = prefab.Get();
            block.DebugName = blockName;
            ref var state = ref block.OB<CubeBlockComponent, CubeBlockObjectBuilder>();
            if (buildProgress is { } progress) state.BuildProgress = progress;
            if (healthIntegrity is { } health) state.HealthIntegrity = health;
            builder.AddBlock(cell, orientation ?? IntegerOrientation.Identity, block);
        }
        return builder.BuildOne();
    }

    /// <summary>R01 W1b-K: removes one block from a live grid through CubeGridComponent.RemoveBlock, the call the game's
    /// own server delete path makes. The caller never removes a grid's last block (the game removes the whole grid
    /// instead in that case). A removal that disconnects the grid lets the engine's splitter move the smaller part to a
    /// new grid. Dev probes only, in a disposable fixture world.</summary>
    public static void RemoveBlock(CubeGridComponent grid, CubeBlockComponent block) => grid.RemoveBlock(block);

    /// <summary>R01 W3: switches a functional block (for example a conveyor sorter) on or off through its public Enabled
    /// property, the toggle the block's terminal sets. Dev probes only, in a disposable fixture world.</summary>
    public static void SetEnabled(PowerableBlockComponent block, bool enabled) => block.Enabled = enabled;

    /// <summary>R01 W3: locks two aligned connectors through MechanicalBlockComponent.TryConnect, the call the connector's
    /// own RequestConnect makes once it has found its counterpart. Returns the engine's answer (false when not aligned or
    /// not ready). Dev probes only, in a disposable fixture world.</summary>
    public static bool Connect(MechanicalBlockComponent own, MechanicalBlockComponent other) => own.TryConnect(other);

    /// <summary>connect-ship: ConnectorComponent.RequestConnect, the server-side call behind the terminal's Connect button. The
    /// game picks the partner in lock range and may do nothing, so the caller reads both connectors afterwards. Dev probes
    /// only, in a disposable fixture world.</summary>
    public static void Dock(ConnectorComponent connector) => connector.RequestConnect();

    /// <summary>disconnect-ship: ConnectorComponent.RequestDisconnect, the server-side call behind the terminal's Disconnect
    /// button. The caller reads both connectors afterwards. Dev probes only, in a disposable fixture world.</summary>
    public static void Undock(ConnectorComponent connector) => connector.RequestDisconnect();

    /// <summary>Scenario builder: seats the character in a cockpit through ISeat.TrySetPilotAsync, the call the cockpit's own
    /// use action makes. The answer is not awaited: the caller reads ISeat.Pilot on a later tick. Dev probes only, in a
    /// disposable fixture world.</summary>
    public static void Seat(ISeat seat, Entity pilot) => _ = seat.TrySetPilotAsync(pilot);
}
