# R00 ledger panel

The mod-owned **Industrial Frontier** panel is the primary ledger interaction
for retail 4.0.0.3169, Steam build 26536832. It shows the ledger mode,
revision, station, simulated balances, and feedback. A supported local host can
Initialize. The Dev build also offers Advance one tick, an R00 debug control
that the Player build hides and disables (ADR-010 amendment 7). The screen
reports why commands are disabled
when opened in a read-only context. A headless server has no player-facing
screen.

## Enable and use the panel

Enable the ledger through its existing opt-in route and set
`IF_R00_LEDGER_PANEL=1` for the game process. The panel stays disabled by
default. Its local input action is **Industrial Frontier panel**.
`IF_R00_LEDGER_PANEL_F3=1` explicitly tries to assign F3. This changes the
engine's live, global action mapping and can interact with other controls.
The plugin skips an existing F3 assignment and removes its own mapping
along with its input context when the client session detaches. The isolated
fixture leaves the physical key off and invokes the same toggle directly.
Close and the screen manager's default Escape action dismiss the panel.

On a fresh world the panel says **Initialize required**. Advance refuses
until the host initializes the ledger. Initialize starts Active at revision 0.
Advance then displays revision 1 and the updated simulated balances. An existing
world with a valid ledger displays its saved revision and balances on open.
Trade, Travel and Prepare for mod removal remain future actions.

## Retail integration

The controller gets `SharedUIComponent` from local client services and finds
`ViewModelFactorySessionComponent` under the client’s `IViewModelFactory` tag.
It logs which lookups succeed. It opens the Avalonia `ScreenView` through
`SharedUIComponent.CreateScreen<T>` with cursor visibility or falls back to
`UIEngineComponent.ScreenManager.CreateAndAddScreen<T>`. The controls use code
and the game's Fluent styles. The five new UI and input references are
compile-only. The package allowlist admits only project assemblies.

The engine update queue supplies immutable presentation snapshots.
`Dispatcher.UIThread` owns screen and control operations. The panel and the
legacy Debug Menu share `LedgerHostCommands`, which checks the current session
and the displayed revision, then authenticates the caller on the server scene.
See [Authority](AUTHORITY.md).

## Isolated retail fixture

`Test-SE2Lifecycle.ps1 -Mode Ledger -LedgerCase LedgerPanel` runs separate
default-off and opt-in launches. The driver uses `Ui: PanelAbsent` and
`Ui: Panel` with `IF_R00_LEDGER_DEBUG=1` for the fixture gate. Only the
opt-in launch sets `IF_R00_LEDGER_PANEL=1`. The positive probe invokes the
toggle, presses the named controls through their Avalonia automation peers,
and inspects the game's own rendered frames and control tree. The launcher
requires a hidden window, a clean exit, zero foreground samples and a saved
world whose metadata records `UsedDebugMenu=false`.

## Frame-history GIFs

`-FrameHistoryGif` (`-Mode Ledger` only) is off by default. With it, the
guarded Dev driver calls `RenderSystem.SetFrameHistoryEnabled(true)` when the
world loads. That keeps the renderer's own ring of downsampled frames, about
10 s at 512x288. These are frames of the game's final render target, so a GIF
never shows the desktop or another window. A dump goes through
`DumpFrameHistoryAnim` into the run's own `-appData`, at
`Temp/FrameHistory/if-<pid>-<name>.gif`. The engine logs
`[FrameHistory] Wrote N-frame GIF (WxH) to <path>` in the process's Render12 log
when the file is finished.

When a launch is ready to close, the runner writes
`frame-history-end.request`, which holds the run id, next to the observations.
The driver then dumps `end`. The runner waits up to 20 s for the Wrote line or
a refusal, then closes the window as usual. The runner copies every written
GIF to `<run>/evidence/frame-history/<launch>/` under the git-ignored
`artifacts/` and records it in the case summary. A Wrote line outside the run's
appdata fails the launch. The option cannot be combined with `Performance`.

`-LedgerCase PanelVisual -FrameHistoryGif` opens the mod panel through the Dev
seam (`Ui: Visual`, both panel flags, EmptyWorld, no save). It selects each tab
through its automation peer and sends three wheel notches to Diagnostics. At
each point (`ledger`, `exchange`, `diagnostics`, `diagnostics-scrolled`,
`settings`) it records:

- the button text layout: lines, ellipsis trimming, overflow, theme scale and
  whether the button is in the viewport;
- a 1280x720 still of the game's own render target, copied to
  `evidence/stills/panel-visual`;
- a GIF.

The case passes when this evidence is complete. What the evidence shows, for
example trimmed text or a wheel that did not scroll, is printed and stored as
findings. Findings do not fail the case. Synthetic coverage is in
`tests/scripts/Test-FrameHistoryPolicy.ps1`.

## Other candidates considered

Static observations from installed retail API metadata and XML documentation.

| Candidate | Public API and extension point | Single player / dedicated server | Caller identity | Shutdown concerns |
| --- | --- | --- | --- | --- |
| Chat or console | No plugin command registry was found in the inspected Game2 and VRage API surfaces. A messaging API alone would need a separate, verified command registration point. | No verified plugin command ingress in either mode. | No supported sender context found for plugin commands. | No test. Avoid routing arbitrary command errors to engine warnings. |
| Debug Menu | `Keen.VRage.Core.DebugMenu.DebugMenuManager.RegisterDebugObject(string, string, IAccessible, Action<object>?)`, `RefreshObjectValues(IAccessible)`, and `UnregisterObject(IAccessible)`. `AccessibleTypeInfo` and `ButtonAttribute` describe the object's fields and actions. The engine also discovers `[DebugScreen]` components through its metadata index, but direct registration needs no new DCS component. | Client graphical Debug Menu in single player. Dedicated server offers no local graphical menu and no remote command path is added. | Menu callbacks carry no player ID. In-process host provenance and the server's `IInProcessClientProvider.LocalClientId` to `IdentitiesSessionComponent.LocalIdentity` map can constrain this local-only route. | Duplicate category/name causes a native Warning. Register once and unregister the same object. Opening the stock menu can set the world's native used-debug-menu flag. |
| HUD notifications | `Keen.Game2.Client.UI.InGame.InGameUI.ShowNotification(HudNotification)` and `HudNotification.CreateTextNotification(ResourceHandle<GUIAsset>, LocKey, NotificationPriority, NotificationType, bool)`. | Local client output in single player. Dedicated server would need separate client delivery. | Output only. It supplies no command sender or action registration. | Normal notification rendering is distinct from a log entry. Dispatch or plugin errors should stay out of warning/error severity. |
| Terminal custom data or LCD | No supported custom terminal tab or custom-data command registration was verified. `Keen.Game2.Simulation.WorldObjects.CubeBlocks.Lcd.LcdMultiPanelComponent.GetSurfaceState(int)` and `SetSurfaceText(int, string)` are public for existing panels. | LCD state is server-owned and client-rendered. A dedicated server can host block state, but the text property does not provide a plugin command callback. | A text state contains no author. Reading it cannot establish who issued a command. | Entity lifetime and synchronization must be respected. Native warning behavior for a plugin-triggered screen update was not tested. |
| Input binding | `Keen.VRage.Input.InputContext(InputContextDefinition)`, `SetHandler<T>(InputActionDefinition, Action<T, ControlActivation>, ControlActivationFlags)`, and `IInputProcessor.ActivateContext(InputContext)` / `DeactivateContext(InputContext)`. These bind a local input context. A plugin-defined persistent keyboard-settings registration was not verified. | Single-player client input. No local physical keyboard route for a headless server. | Callback carries a local control activation and no server-authenticated sender. | Context activation and teardown and collisions with game controls would need runtime checks. |

## Legacy Debug Menu evidence, EDGE-016 and EDGE-017

- **Host lookup.** Retail adds the game-session host component only under its
  provider tags, so an untagged lookup returns nothing. The entry looks the host
  up under `IHostedGameSessionProvider`. With that fix it registers once for the
  local host in a hidden-window run, and the Initialize and Advance buttons work
  through the registered object.
- **The stock menu is not open to ordinary players.** `IDebugMenu.ToggleView`
  opens the menu only after developer mode is on. Developer mode needs a hashed
  developer key chord and an in-game confirmation dialog. Without them the menu
  view is created but stays closed, and `SelectTab` still succeeds. The
  mod-owned panel avoids the developer-mode workflow.
- **Opt-in UI probe.** The EDGE-017 driver option `"Ui": "Probe"` is test-only
  and runs only with `IF_R00_LEDGER_DEBUG=1`. It captures the game's own render
  output, dumps the menu screen's control tree, and presses buttons through
  Avalonia automation peers, but only while the engine reports the menu open.
  With the gate closed it reports BLOCKED.
