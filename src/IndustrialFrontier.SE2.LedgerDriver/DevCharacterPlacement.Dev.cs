using Keen.Game2.Client.GameSystems.PlayerControl;
using Keen.Game2.Client.GameSystems.Respawn;
using Keen.Game2.Game.SessionComponents;
using Keen.Game2.Simulation.GameSystems.Respawn;
using Keen.Game2.Simulation.RuntimeSystems.CoreScenes;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;

namespace IndustrialFrontier.SE2.LedgerDriver;

// DEV/TEST ONLY (R01 W1b-T, docs/integration/R01-SPIKES.md "W1b plan"). Lives in the Dev-only ledger driver, which is
// never part of the Player package, and its type name is listed in scripts/SE2.PlayerPackage.ps1's forbidden types, so
// a Player build that ever contained it would fail the package policy. The callers are LedgerW1bProbe in W1bSurvey
// mode, LedgerW2Probe in W2Survey and LedgerW3Probe in W3Survey (fresh, disposable SurvivalNOFTUE worlds). No Harmony,
// no patching, no reflection.

/// <summary>
/// Test placement: moves a character to a world transform through the engine's own entity teleport
/// (EntityTransformFunctions.Teleport, the call the game's admin teleport story makes on the server). It changes no
/// presence or separation rule: the probe logs the real distances before and after the move, so a test that relies on
/// the placement still reports what the product would measure. R01 W3 adds the character's own death request (the
/// game's respawn-menu suicide, CharacterLifeComponent.RequestDeath) and the client's own respawn request
/// (ClientRespawnSessionComponent.RequestCharacterSpawnAsync), so presence can be measured across death and respawn.
/// </summary>
internal static class DevCharacterPlacement
{
    public static void Teleport(Entity character, Vector3D position, Quaternion orientation) =>
        character.Data.Teleport(new WorldTransform(position, orientation));

    /// <summary>Server scene: asks the character to die (its own RequestDeath signal). False when it has no life component.</summary>
    public static bool RequestDeath(Entity character)
    {
        var life = character.TryGet<CharacterLifeComponent>();
        if (life is null) return false;
        life.RequestDeath();
        return true;
    }

    /// <summary>
    /// Any thread: on the client scene, asks the client respawn component to spawn the local player's character (the call
    /// the respawn screen makes), without a notification. Reports what happened once, from the client scene thread.
    /// </summary>
    public static void RequestRespawn(Action<string> report)
    {
        var scene = VRageCore.HasValue ? Singleton<VRageCore>.Instance.Engine?.Scene?.UserObject as GameCoreScene : null;
        var client = scene?.GameClient?.TryGet<WorldSessionComponent>()?.OwnedSession;
        if (client is null || client.IsUnloading) { report("NoClientSession"); return; }
        client.Scene.MoveToDCS().OnCompleted(() =>
        {
            try
            {
                var respawn = client.SessionComponents.TryGet<ClientRespawnSessionComponent>();
                var players = client.SessionComponents.TryGet<ClientPlayersSessionComponent>();
                var controller = players?.LocalPlayerController;
                if (respawn is null || controller is null) { report(respawn is null ? "NoRespawnComponent" : "NoLocalController"); return; }
                _ = respawn.RequestCharacterSpawnAsync(controller, RespawnRequestType.Default, showNotification: false);
                report("Requested");
            }
            catch (Exception ex) { report("Exception:" + ex.GetType().Name); }
        });
    }
}
