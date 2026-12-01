# Input coverage

Every way a player (or another mod) can affect an uncrewed vessel, and how LightLag delays it.

Status: ✅ delayed, checked in game · 🧪 delayed in code, not yet checked in game · ⬜ not yet · ⚠️ partial · 🐞 broken · ➖ deliberately not delayed (reason given)

| Input | Entry point | Hook | Milestone | Status |
|---|---|---|---|---|
| Pitch, yaw, roll (keys, joystick, mouse) | `vessel.ctrlState`, first in `OnPreAutopilotUpdate` | `FlyByWireDelay` | M1 | 🧪 |
| Translation (RCS) | `vessel.ctrlState` | `FlyByWireDelay` | M1 | 🧪 |
| Throttle (keys, joystick, throttle cut/full) | `vessel.ctrlState.mainThrottle` | `FlyByWireDelay` | M1 | ✅ (harness test, 2026-11-25) |
| Wheel steer and throttle | `vessel.ctrlState` | `FlyByWireDelay` | M1 | 🧪 |
| Trim | `vessel.ctrlState` | `FlyByWireDelay` | M1 | 🧪 |
| Staging (stage key) | `StageManager.ActivateNextStage`, from `FlightInputHandler.Update` | `CommandHooks` prefix → `StageCommand`. The Stage group toggle that follows in the same frame rides along | M2 | 🧪 |
| Action groups by key: custom 1–10, abort, gear, lights, brakes | `ActionGroupList.ToggleGroup` / `SetGroup`, from `FlightInputHandler.Update` | `CommandHooks` prefix → `ActionGroupCommand` | M2 | 🧪 |
| SAS and RCS toggles (T, R, F held) | `ActionGroupList.ToggleGroup` / `SetGroup` (SAS and RCS groups), from `FlightInputHandler.Update` | `CommandHooks` prefix → `ActionGroupCommand` | M2 | 🧪 |
| SAS, RCS, gear, lights and brakes buttons (top-left UI) | `ActionGroupList.SetGroup`, from `ActionGroupToggleButton.SetToggle` | `CommandHooks` prefix → `ActionGroupCommand` | M2 | 🧪 |
| SAS mode buttons on the navball | `VesselAutopilot.SetMode`, from `VesselAutopilotUI.OnClickButton` | `CommandHooks` prefix → `SasModeCommand` | M2 | ✅ (harness test, 2026-11-25) |
| Part-menu buttons on the active vessel (stock and mods) | `BaseEvent.Invoke`, from `UIPartActionButton.OnClick` | `PartMenuHooks` prefix → `PartEventCommand`; symmetry counterparts in one command | M3 | 🧪 (harness test) |
| Part-menu controls on the active vessel: toggle, slider, cycle, option list, number field | `UIPartActionFieldItem.SetFieldValue` | `PartMenuHooks` prefix → `PartFieldCommand`; a slider drag merged into one | M3 | 🧪 |
| Part-menu buttons and controls listed in `Rules/*.cfg`, or marked `skip_control` | Same | ➖ Don't command the vessel: viewpoint, windows and readouts, names, targets and tallies, cosmetics (`PART_MENUS.md`) | — | ➖ |
| Part-menu buttons and controls marked `skip_delay` | Same | ➖ Need a signal, no delay (RemoteTech's marker) | — | ➖ |
| Part menus of other vessels' parts (EVA reach, setting a target) | Same | ➖ Not a command to the active vessel | — | ➖ |
| Science results dialog (Review Data): Transmit, Discard, Reset, Process in lab | `ExperimentsResultDialog.addPage` prefix wraps the page's callbacks (`ScienceHooks`) → `ScienceCommand`; the data stays on board until it runs. Keep is instant (changes nothing on board). Covers any module, stock or mod, that opens this dialog with its own method as the callback | M3 | ✅ (by hand, 2026-11-25) |
| Science Relay's Transfer (sends a result to another vessel from the Review Data dialog) | Prefix on `ScienceRelay.transferToVessel` (`ScienceRelayHooks`, by reflection, only with Science Relay loaded) → a `RelayCommand` per page sent; the dialog closes and the data stays on board until it runs, then it's sent the way Science Relay sends it. Not sent if the vessel isn't the active one by then (Science Relay would lose the data) | M3 | ⬜ (needs a test in game) |
| Buttons in other windows: robotics controller playback, KAS winch remote, Konstruction (Konstructor, Dekonstructor, KonFabricator), MKS Orbital Logistics (start, abort, resume), EL build window (build, pause, resume, cancel, restart, finish, release), RealAntennas dish targeting | `LIGHTLAG_WINDOW` nodes in `Rules/*.cfg`: the window's entry methods set player context, and prefixes on the listed methods (`Windows`, `WindowHooks`) → `MethodCommand`. Saved when the call is on a part module with simple arguments; otherwise held in memory only | M3 | 🧪 Not checked in game. Check each mod's window when its compat is worked on (`PART_MENUS.md`, "Adding a mod") |
| Robotics controller sequence editing (keyframes, length, presets) | `RoboticControllerWindow` | Not hooked: it edits the program in place | later | ⬜ |
| KAS fuel transfer window | `KASLinkResourceConnector.OnGUI` | Not hooked: a continuous transfer while a button is held, like other resource transfers | later | ⬜ |
| RealChute info window: predeployment and deployment sliders, copy to counterparts | `RealChuteModule.Window`, `Parachute.RenderGUI` | Not hooked: the draw code sets the chute's fields directly, with no method to delay. A prefix on the draw code that holds the changes would be needed | later | ⬜ |
| KerbNet window | — | ➖ View only (map modes, waypoints are bookkeeping) | — | ➖ |
| Part-menu resource flow and priority toggles | `UIPartActionResource*` (not `SetFieldValue`) | Not hooked | later | ⬜ |
| Commands other mods send through the API | `LightLagAPI.QueueCommand` | `ExternalCommand`: the caller's node, its callback run on arrival; saved | M4 | 🧪 (harness test) |
| Stopping a mod's executing command (Executing list, Stop) | `FlightComputerPanel`'s Stop on an `ExternalCommand` with `ReflectionActiveMethod` | `ExternalCommand.StopArrivalUT`: arrives after the delay, then `ReflectionStopMethod`; saved | M4 | 🧪 (harness test, not yet run) |
| MechJeb autopilots | LightLagMechJeb seams (SmartASS, Node Executor, Landing, Rendezvous, Docking, Ascent) | LightLagMechJeb queues them with `LightLagAPI.QueueCommand` | M4 | ✅ (LightLagMechJeb harness, 2026-11-30) |
| kOS | kOS connectivity manager | Needs kOS-side support | later | ⬜ |
| Staging, action groups and SAS modes called by KSP or other mods (SAS falling back to stability assist, SAS switching off, missions, MechJeb staging) | Same methods, outside the player entry points | ➖ `CommandHooks` act only inside `PlayerInput`'s entry points: these calls run on board. MechJeb's commands are LightLagMechJeb's job (M4) | — | ➖ (harness test passes, 2026-11-25) |
| Stock SAS corrections | `OnAutopilotUpdate` | ➖ Runs after `FlyByWireDelay`, on board: SAS acts on the delayed input without its own delay | — | ➖ |
| Autopilots on `OnFlyByWire` (MechJeb's attitude control and others) | `OnFlyByWire` | ➖ Run after `FlyByWireDelay`, on board. Their *commands* are LightLagMechJeb's job | — | ➖ |
| On-board control with no signal ("Require Signal for Control" on) | `Vessel.FeedInputFeed`; methods in `LIGHTLAG_ONBOARD_CONTROL` rules (stock engines' throttle, SAS, throttled generators; FAR control surfaces; Firespitter wheels) | `OnBoardControl`: a postfix propagates the control update, a transpiler makes those methods' control checks true; the vessel's own controls (autopilots, queued commands) still act, and the control level stays NONE, so the player is locked out | M1 | 🧪 |
| Science transmission | Stock / RA transmitters | ➖ Data flows *from* the vessel, so no command delay applies | — | ➖ |
| EVA kerbals, crewed pods with control | — | ➖ Local control: no delay | — | ➖ |
| Any input to a vessel with no signal, when stock's "Require Signal for Control" is off | `DelayService.Applies` returns false | ➖ Stock allows control without a signal, and there's no path to delay along | — | ➖ |
