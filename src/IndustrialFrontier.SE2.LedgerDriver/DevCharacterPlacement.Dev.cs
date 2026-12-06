using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;

namespace IndustrialFrontier.SE2.LedgerDriver;

// DEV/TEST ONLY (R01 W1b-T, docs/integration/R01-SPIKES.md "W1b plan"). Lives in the Dev-only ledger driver, which is
// never part of the Player package, and its type name is listed in scripts/SE2.PlayerPackage.ps1's forbidden types, so
// a Player build that ever contained it would fail the package policy. The only caller is LedgerW1bProbe in W1bSurvey
// mode (a fresh, disposable SurvivalNOFTUE world), on the server scene thread. No Harmony, no patching, no reflection.

/// <summary>
/// Test placement: moves a character to a world transform through the engine's own entity teleport
/// (EntityTransformFunctions.Teleport, the call the game's admin teleport story makes on the server). It changes no
/// presence or separation rule: the probe logs the real distances before and after the move, so a test that relies on
/// the placement still reports what the product would measure.
/// </summary>
internal static class DevCharacterPlacement
{
    public static void Teleport(Entity character, Vector3D position, Quaternion orientation) =>
        character.Data.Teleport(new WorldTransform(position, orientation));
}
