# R00 debug interaction

Static observations for retail 4.0.0.3169, Steam build 26536832. The
installed API documentation and assembly metadata establish the entry
points below. The behavior still needs a private in-game check.

| Candidate | Public API and extension point | Single player / dedicated server | Caller identity | Shutdown concerns |
| --- | --- | --- | --- | --- |
| Chat or console | No plugin command registry was found in the inspected Game2 and VRage API surfaces. A messaging API alone would need a separate, verified command registration point. | No verified plugin command ingress in either mode. | No supported sender context found for plugin commands. | No test. Avoid routing arbitrary command errors to engine warnings. |
| Debug Menu | `Keen.VRage.Core.DebugMenu.DebugMenuManager.RegisterDebugObject(string, string, IAccessible, Action<object>?)`, `RefreshObjectValues(IAccessible)`, and `UnregisterObject(IAccessible)`. `AccessibleTypeInfo` and `ButtonAttribute` describe the object's fields and actions. The engine also discovers `[DebugScreen]` components through its metadata index, but direct registration needs no new DCS component. | Client graphical Debug Menu in single player. Dedicated server offers no local graphical menu and no remote command path is added. | Menu callbacks carry no player ID. In-process host provenance and the server's `IInProcessClientProvider.LocalClientId` to `IdentitiesSessionComponent.LocalIdentity` map can constrain this local-only route. | Duplicate category/name causes a native Warning. Register once and unregister the same object. Opening the stock menu can set the world's native used-debug-menu flag. |
| HUD notifications | `Keen.Game2.Client.UI.InGame.InGameUI.ShowNotification(HudNotification)` and `HudNotification.CreateTextNotification(ResourceHandle<GUIAsset>, LocKey, NotificationPriority, NotificationType, bool)`. | Local client output in single player. Dedicated server would need separate client delivery. | Output only. It supplies no command sender or action registration. | Normal notification rendering is distinct from a log entry. Dispatch or plugin errors should stay out of warning/error severity. |
| Terminal custom data or LCD | No supported custom terminal tab or custom-data command registration was verified. `Keen.Game2.Simulation.WorldObjects.CubeBlocks.Lcd.LcdMultiPanelComponent.GetSurfaceState(int)` and `SetSurfaceText(int, string)` are public for existing panels. | LCD state is server-owned and client-rendered. A dedicated server can host block state, but the text property does not provide a plugin command callback. | A text state contains no author. Reading it cannot establish who issued a command. | Entity lifetime and synchronization must be respected. Native warning behavior for a plugin-triggered screen update was not tested. |
| Input binding | `Keen.VRage.Input.InputContext(InputContextDefinition)`, `SetHandler<T>(InputActionDefinition, Action<T, ControlActivation>, ControlActivationFlags)`, and `IInputProcessor.ActivateContext(InputContext)` / `DeactivateContext(InputContext)`. These bind a local input context. A plugin-defined persistent keyboard-settings registration was not verified. | Single-player client input. No local physical keyboard route for a headless server. | Callback carries a local control activation and no server-authenticated sender. | Context activation and teardown and collisions with game controls would need runtime checks. |

Use the public Debug Menu registry. It gives the host a state view and
explicit actions through one engine-owned surface. The first version is
opt-in and uses the already enabled server ledger. It displays the mode,
revision, simulated player balance, cargo, and the current station's stock
and balance. Initialize and Advance one tick run on the current server
scene and report success or refusal in the menu. Trade, Travel and Prepare
for mod removal are future actions. This slice leaves native inventory,
payments and remote commands outside the UI.

Set `IF_R00_LEDGER_DEBUG=1` for an isolated launch with the guarded ledger
driver and the normal single-player client UI. Keep multiplayer disabled.
The existing driver config must explicitly set `RunId`, `Initialize: false`,
`Steps: 0` and `Fill: false`. Omit `Plant` and `SaveName` for a manual
interaction check. The driver enables the ledger but issues no commands.
The Debug Menu entry is `Industrial Frontier → World ledger`.

On a fresh disposable world, expect Uninitialized, an empty revision and
an instruction to select Initialize for a new ledger. Advance before Initialize should
refuse. Initialize should show Active at revision 0 with the current
station and simulated balances. Advance should show tick and revision 1.
The plugin diagnostic log records registration and the action results.
Leaving the world should remove the entry. Repeat without the debug
variable and confirm the entry is absent. Check the owned process for a
clean exit as the native menu records its used-debug-menu flag.

## Retail findings, EDGE-016 and EDGE-017

- **Host lookup.** Retail adds the game-session host component only under its
  provider tags, so an untagged lookup returns nothing. The entry looks the host
  up under `IHostedGameSessionProvider`. With that fix it registers once for the
  local host in a hidden-window run, and the Initialize and Advance buttons work
  through the registered object.
- **The stock menu is not open to ordinary players.** `IDebugMenu.ToggleView`
  opens the menu only after developer mode is on. Developer mode needs a hashed
  developer key chord and an in-game confirmation dialog. Without them the menu
  view is created but stays closed, and `SelectTab` still succeeds. So the
  "normal single-player client UI" route above actually needs a developer to
  unlock the menu by hand. Tests must not bypass that gate, whether by reflection
  on the menu's enabled flag or by opening the screen directly.
- **Opt-in UI probe.** The EDGE-017 driver option `"Ui": "Probe"` is test-only
  and runs only with `IF_R00_LEDGER_DEBUG=1`. It captures the game's own render
  output, dumps the menu screen's control tree, and presses buttons through
  Avalonia automation peers, but only while the engine reports the menu open.
  With the gate closed it reports BLOCKED.
- **Interaction proof.** A real menu press still needs a hands-on check: unlock
  developer mode in a visible, disposable world. An unattended alternative is a
  hidden desktop, which is described but not implemented. Frames from the hidden
  window are not black, so that fallback is not needed for capture.
