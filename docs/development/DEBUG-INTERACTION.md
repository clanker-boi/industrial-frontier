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
