# ApexFlux v6.1.4.1 Release Notes

Built on top of upstream [PadForge](https://github.com/hifihedgehog/PadForge) v6.1.4 for the Flydigi Apex 5 (`37D7:2501`, vendor HID `0xFFA0`), with zero game hooks, zero DLL injection, and RAM-only controller writes. The portable executable is `ApexFlux.exe` (add `ApexFlux.exe` to HidHide once; existing `%LOCALAPPDATA%\PadForge` settings and profiles migrate automatically to `ApexFlux.xml`).

> **Note on versioning:** `v6.1.4.1` serves as a one-time 4-part bridge release so existing `v6.1.4` installs automatically receive this OTA update, while enabling `-rN` revision tags (`v6.1.4-r2`, etc.) from this build onward.

## What's new in v6.1.4.1

### In-Game Overlay Main Menu & Unified 4-Paddle Flow
- **5-Tool Overlay Main Menu & Canonical Headers:** Access **Loadout Management**, **Weapon Calibration**, **Weapon Swap Rules**, **Game Profile Calibration**, and **ApexFlux Shortcuts** from the Main Menu (`L1 Hold`) or dedicated Tap/Hold shortcuts — each showing its matching accented header across every view.
- **Consistent 4-Paddle Navigation:** `L2/R2` moves Prev/Next across every menu and confirmation prompt, `R1` confirms/selects, `L2 (Hold)` returns up one level / Main Menu / Close, and `R2 (Hold)` aborts cleanly with a `600 ms` fade-out and full backup restore.
- **Nested Save & Return vs. Top-Level Save & Close:** Holding `R1` inside a nested editor (or finishing Weapon Calibration) saves and returns to its parent list/selected screen with a fading green confirmation banner (`2.6 s` + `600 ms` fade-out), while Game Profile Calibration returns straight to the Main Menu after `Stop & Apply` so you can continue setting up without re-opening the overlay.
- **Live Theme Sync & Spring Pill Viewport:** Overlay colours adapt live to your active or dynamic game theme, each screen locks its card width so scrolling never shifts the window, and scrollable pill strips glide with a damped-oscillator spring settle.

### Interactive 16:9 12-Zone Visual LED Map
- **Click, Drag & Resize Zone Editor:** Replaced the raw `x,y,w,h:led` wall with an interactive 16:9 screen map displaying all 12 normalised regions (`1–12`), live screen-mirroring colour tinting, white LED blink-on-click (`0.7 s`), `5%` grid drag/resize (`Shift` for `1%`), inline `LED` / `X% Y% W% H%` fields, and a collapsible **Raw** string toggle.

### Dynamic Game Themes, Default Profile & Steam/Epic Art
- **Opt-In Dynamic Game Themes & Custom Banners:** Automatically applies matched Steam/Epic art and palette themes when launching detected games (including delisted games such as Rocket League) and reverts cleanly to your base theme on exit, with custom banner overrides per profile.
- **Configurable Default Startup Profile & Safe Cleanup:** Set any curated or custom preset as your startup/idle default (`Set as Default` / reset) with automatic revert when a game exits, and automatic pruning of orphaned weapon IDs.

### Shortcuts, Sliders & Interactive Spotlight Tour
- **Unified Tap/Hold Shortcuts & Hold Duration Slider:** Replaced Hold checkboxes with `Tap`/`Hold` switches paired with compact reset icons, moved the `Hold Duration` slider (`0.3s–1.5s`, default `0.5s`) under **Overlay & Toast Settings** alongside compact reset icons for Opacity, Toast Duration, and Hold Duration.
- **3-Day Temp Retention, Swap Safety & Responsive UI:** Unsaved Temporary loadouts/weapons persist for 3 days across restarts with 1-step calibration Undo; swap-rule combo capture ignores back-paddle inputs and discards untouched `+ Add Rule` drafts cleanly; cards expand cleanly to fill wider windows alongside an updated interactive `? Tour` and Overlay Guide.

### Base ApexFlux v6.1.4 capabilities included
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
