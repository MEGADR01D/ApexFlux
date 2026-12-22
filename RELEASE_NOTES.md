# ApexFlux Release Notes

Built on top of upstream PadForge v6.1.4 for the Flydigi Apex 5 (`37D7:2501`, vendor HID `0xFFA0`), with zero game hooks, zero DLL injection, and RAM-only writes. The portable executable is now named `ApexFlux.exe` (if upgrading from an older `PadForge.exe` build, add `ApexFlux.exe` in HidHide once).

## What's new in this release

### Combat-aware trigger engine & 3-band DSP
- Added a dedicated 380-2500 Hz charge/wind sensor band strictly for charge-hold tracking, separate from the 30-140 Hz sub-bass and 140-380 Hz mid-bass bands so wind effects do not leak into grip rumble or regular attacks.
- Added per-game **Trigger Combat Scheme** (Melee L2 Light / R2 Heavy, swapped L2 Heavy / R2 Light, Shooter / Hybrid L2 Aim / R2 Fire, Symmetric, or Custom per-trigger roles) and **Charge Ramp Speed** (Fast 0.9s, Medium 1.5s, Slow 2.3s).
- Separated **Auto-Execute** vs. **Hold-to-Release** charged attacks with macro decay rejection, a 520 ms minimum deep-hold floor on calibrated Hold-Release charges (preventing lingered regular taps from rattling), an 8 s servo safety cap, and a 900 ms post-charge lockout against false weapon switches.
- Clarified **ApexFlux Engine** (master switch) vs. **Fill Quiet DualSense Gaps (Audio Assist)** toggles under a recessed dark header bar.

### Weapons, Loadouts, Swap Rules & Calibration
- Added **Named Weapon Library** with 10 read-only built-in Base types across 4 genre-sorted groups (`Melee`, `Ranged`, `Special / Skills`, `Firearms`), SVG icons for base profiles, and custom image support for user weapons.
- Added **Loadout Combo Sets** with reorderable slots, acronym auto-naming for 3+ weapons, smart `★1 / ★2 / ★3` favorites (picks the next open favorite slot automatically), and remappable Loadout shortcuts (`Cycle`, `★1`, `★2`, `★3`) supporting both keyboard combos and direct controller / back-paddle bindings.
- Added distinct tactile grip-rumble signatures for Loadout shortcuts (long left-grip thrum for Cycle; 1/2/3 right-grip taps for Favorites) plus a toggle to disable Loadout shortcut rumble.
- Added unlimited **Weapon Swap Rules** (`Cycle Loadout`, `Hold-Release`, and `Toggle`) with exact chord matching (so held triggers never fire bare swap buttons) and confidence-based within-loadout audio self-correction.
- Separated **Game Profile Calibration** (`Ctrl+Shift+F10`) from single-pass **Weapon Calibration** (`Ctrl+Shift+F12` start/save, `Ctrl+Shift+F11` skip) for LA, HA, LCA, HCA, height-agnostic Plunge, and Ambient Baseline, with majority-vote + IQR timing detection.

### Per-profile competitive toggles & full Backup/Restore
- Custom profiles now save **ApexFlux Engine**, **Lighting Control**, **12-Zone Screen Mirroring**, **Trigger Combat Scheme**, and **Charge Ramp Speed** independently (all on by default). Selecting a `.exe` for competitive games like Rocket League automatically turns triggers and/or RGB off when focused and turns them back on for other games.
- Added **Backup Now** and **Restore / Import** (with a timestamped backup dropdown and folder picker) to snapshot and reload `PadForge.xml` together with all `%LOCALAPPDATA%\PadForge\apexflux_*.json` weapon libraries, loadouts, swap rules, calibrations, and custom profiles.
- Debug builds also keep Diagnostic CSV Telemetry enabled by default (off by default in Release) and include **Export Settings -> Release** / **Import Settings <- Release** buttons.

### Overlay & display compatibility fixes
- Fixed cold-start overlay binding, rapid toast fade-out cancellation, and topmost Z-order persistence across repeated Alt-Tabs in games (`SetWindowPos` `HWND_TOPMOST | SWP_NOACTIVATE`).
- Gated unmodified single-key loadout shortcuts to active game focus so typing while Alt-Tabbed never switches loadouts in the background (while modifier combos, `F13-F24`, and controller button binds remain global).
- Raised `ScreenCaptureWorker`'s post-mode-change DXGI settle delay to 1600 ms (`WaitRetryMaxMs = 2000`) so HDR capture apps like HyperHDR cleanly re-acquire Desktop Duplication after exclusive-fullscreen Alt-Tabs without `DXGI_ERROR_NOT_CURRENTLY_AVAILABLE`.

### Upstream PadForge v6.1.3 - v6.1.4 fixes included
- **Start at Login & tray recovery (v6.1.4):** Runs Start at Login tasks on battery power without 72-hour stops, sets normal process priority and the exe's working directory, and lets Windows `TaskbarCreated` notifications through UIPI so the tray icon reappears automatically after sign-in or Explorer restarts.
- **Deadlock fixes (v6.1.3):** Fixed UI/thread hangs when resetting or modifying the lightbar palette during Color Cycle or Input Reactive lighting, and when loading saved MIDI mappings while a controller reconnects under a new ID.
