<p align="center">
  <img src="docs/apexflux-banner.png" alt="ApexFlux - Adaptive triggers. Every game." width="100%" />
</p>

ApexFlux is a fork of [PadForge](https://github.com/hifihedgehog/PadForge) for the Flydigi Apex 5 (`37D7:2501`, vendor HID `0xFFA0`). It adds a combat-aware hybrid DualSense + game-audio haptics engine, weapon calibration and loadouts, 12-zone screen-mirroring RGB, and multi-store game detection.

It includes all base PadForge functionality (controller remapping, macros, gyro, racing wheels, VR, MIDI, plugins, and more). See the upstream [PadForge README](https://github.com/hifihedgehog/PadForge#readme) and [PadForge Documentation](https://padforge.org/docs/) for full guides on base features.

ApexFlux does not hook game memory, inject DLLs, or write to the controller's onboard flash profiles.

## What's added on top of PadForge

### Hybrid adaptive triggers and rumble
- Native DualSense trigger effects (`DualSense (PS5): Full`) and DSX game mods (`UDP 6969`) always take priority. When a game does not send DualSense haptics, or leaves gaps between native effects (like light melee attacks), **Fill Quiet DualSense Gaps (Audio Assist)** layers in audio-driven triggers and rumble.
- **ApexFlux Engine** master switch and **Lighting Control** are saved independently per custom profile (both on by default), so competitive games like Rocket League can automatically disable triggers and/or RGB and other games re-enable them when focused.
- Captures audio only from the focused game process using Windows per-process WASAPI loopback (`AUDIOCLIENT_PROCESS_LOOPBACK_PARAMS`), so Discord, browsers, and system sounds are ignored.
- Splits audio into three bands: sub-bass (30-140 Hz), mid-bass (140-380 Hz), and a 380-2500 Hz charge/wind sensor band used strictly for charge-hold detection so background wind effects never leak into grip rumble or regular swings.
- **Generalized Trigger Schemes:** Per-game and per-weapon **Trigger Scheme** (Melee L2 Light/R2 Heavy, Melee L2 Heavy/R2 Light, Shooter/Ranged L2 Aim/R2 Fire or L2 Fire/R2 Aim, Racing L2 Brake/R2 Throttle or L2 Throttle/R2 Brake, Symmetric, or Custom per-trigger roles) and **Charge Ramp Speed** (Fast 0.9s, Medium 1.5s, Slow 2.3s). Ranged and Firearms inside melee loadouts automatically use Shooter/Ranged trigger behavior while preserving `Hold-Release` swap rules (such as holding L1+R2 for a bow and returning seamlessly to your locked melee weapon).
- **Racing Pedals (Hook-Free):** Throttle uses progressive spring resistance with subtle engine-bass feel, and Brake applies a firm hydraulic wall that only pulses ABS/wheel-lock rattle on deep braking paired with tire-skid or impact spikes.
- Handles regular swings, **Auto-Execute** charged attacks, and **Hold-to-Release** charged attacks (with a 520 ms minimum hold floor on calibrated Hold-Release charges and an 8 s servo safety cap).
- Keeps grip rumble separate from the trigger servos, and guards the servos with a pull deadzone, delta deadband, write rate limit, and a 3-second sustained-load duty guard. A released-trigger watchdog sends a 2-shot `ForceClear` if a game drops a release packet.
- Passive true-controller-idle ambient floor tracking glides smoothly across quiet and noisy game areas when hands are off controls, removing the need for manual ambient recordings.
- Alt-Tabbing out of a game or toggling Manual Mute immediately resets both triggers to General mode and stops grip rumble.

### Weapons, loadouts, and swap rules
- **Named Weapon Library:** 10 read-only built-in Base weapon profiles across 4 genre-sorted groups (`Melee`: Light, Medium, Heavy; `Ranged`: Bow, Crossbow; `Special`: Magic / Skills; `Firearms`: Pistol, Shotgun, SMG, Auto-Rifle) with vector icons for base types and custom image support for user weapons.
- **Loadout Combo Sets:** Reorderable weapon slots inside each loadout with automatic acronym naming for 3+ weapons, Duplicate (`(Copy)`), smart `★1 / ★2 / ★3` favorite slots, and remappable shortcuts (keyboard combos OR direct controller / back-paddle `Pad:` bindings) for `Cycle Weapon`, `Cycle Loadout`, `★1..★3`, and `New Temp Loadout (1s Hold)`.
- **Zero-Alt-Tab Sequential Calibration & Temp Profiles:** Hold `New Temp Loadout` for 1.0 s in-game (while idle) to spawn a temporary genre-matched loadout, then calibrate every weapon sequentially from the corner overlay (`Tap -> Hold/Charge` grouped per trigger, `Mode` tap toggles `Auto/None` on a 3.0 s timer and flips `Hold-Release/Auto-Execute` after CA detection on a 3.5 s timer, and `Mode` 1.0 s hold or `Esc` aborts cleanly). Starting wizard on a Base weapon automatically creates a RAM-only `(Temp)` clone that auto-discards on exit unless renamed and saved in the UI.
- **Interactive Tour & Overlay Guide:** Welcome / What's New spotlight tour in the ApexFlux tab (with live HidHide status check and shortcut readiness alerts), `? Tour` replay button, and an Overlay Guide shown automatically on first game focus.
- **Weapon Swap Rules & Audio Correction:** Unlimited swap rules (`Cycle Loadout`, `Hold-Release`, and `Toggle`) with exact chord matching so held triggers do not trigger bare swap keys, paired with within-loadout audio auto-correction and a 900 ms post-charge lockout so loud charged slams never cause a false swap.
- **Single-Pass Weapon Calibration:** Record clean single passes for Light Attack (LA), Light Charged (LCA), Heavy Attack (HA), Heavy Charged (HCA), and Plunge (`Ctrl+Shift+F12` start/save, `Ctrl+Shift+F11` mode/skip/1s abort, or UI per-move Record/Clear/None/Auto controls).

### 12-zone screen mirroring and RGB
- Samples 12 configurable screen rectangles from a single HDR-aware DXGI frame and sends them to the Apex 5's 12 physical LEDs (banner left `1`, banner right `0`, lightbar left to right `2-11`).
- Waits 1600 ms after exclusive-fullscreen display resets (`DXGI_ERROR_ACCESS_LOST`) so HDR capture tools like HyperHDR can re-acquire HDR Desktop Duplication first without hitting busy-resource errors.
- Uses 3-packet single-frame writes in 12-zone mode (capped at 33 ms wireless / 16 ms wired) and yields immediately whenever a trigger command is queued.
- Adds left-to-right `1-12` LED blink buttons, `Turn Off Selected` / `Turn On Selected` controls in Zone Colours, and configurable fast 5-second dock-wake retries.
- All lighting writes go to RAM only. Turning off Lighting Control or exiting restores whatever profile you saved in Space Station.

### Game detection, presets, backups, and auto-calibration
- When a game takes focus, ApexFlux picks settings in this order: matching custom `.exe` profile, saved calibrated snapshot, matching curated game preset, inferred genre preset, or Balanced.
- Includes 5 genre starters (Balanced, Action RPG / Melee, FPS / Shooter, 2D Platformer / Metroidvania, Racing / Sim), 8 game presets (Where Winds Meet, Cyberpunk 2077, Monster Hunter Wilds, Hollow Knight: Silksong, Phantom Blade Zero, Crimson Desert, 007 First Light, Onimusha: Way of the Sword), plus full user-editable custom profiles.
- Scans Steam (Registry + `libraryfolders.vdf`), Epic Games Store (`Manifests/*.item`), and custom folders you add (GOG, Xbox, standalone) on startup, displayed in an expandable store/folder list.
- Press `Ctrl+Shift+F10` (customisable) in-game for **Game Profile Calibration** (sensitivity and grip gain), or `Ctrl+Shift+F12` for **Weapon Calibration**. Shows a click-through topmost corner overlay (with configurable opacity, fade duration, and per-action toggles) and rumble confirmation in fullscreen games.
- **Settings Backup & Restore:** `Backup Now` and `Restore / Import` snapshot `ApexFlux.xml` (automatically migrating from older `PadForge.xml` files) alongside all `%LOCALAPPDATA%\PadForge\apexflux_*.json` weapon, loadout, swap-rule, calibration, and custom profile files into timestamped folders. Includes a per-game Space Station Yield toggle.

## Installation and setup

1. **Portable install:** Extract the latest ApexFlux release zip anywhere and run `ApexFlux.exe` (Windows 10/11 x64; the .NET 10 runtime is bundled). Your existing `%LOCALAPPDATA%\PadForge` settings and profiles are preserved automatically.
2. **Drivers:** Install HidHide and HIDMaestro inside the app under `Settings -> Drivers`.
3. **HidHide:** Open HidHide Configuration Client, add `ApexFlux.exe` to the Applications list, and keep `Inverse application cloak` **unchecked**. If you are upgrading from an older `PadForge.exe` build, add `ApexFlux.exe` to HidHide as well. Start ApexFlux (`Forging`) before launching a game so the physical controller is hidden cleanly, and leave `Keep HidHide cloaks between launches` off if you want Space Station to see the controller again after closing ApexFlux.
4. **Space Station (one-time):**
   - Set onboard brightness and grip vibration to 90-100% in Space Station and save to controller memory. After that, use the app's normal Brightness and Overall Gain sliders.
   - To expose all 6 extra buttons (M1-M4, LM, RM) natively, enable `Allow third-party apps to take over mappings` in Space Station, then close Space Station and stop `Flydigi Space Station Service` so it does not fight for `0xFFA0`.
5. **SignalRGB:** You can keep SignalRGB running for your dock and desk gear, just disable the virtual `Sony DualSense Controller` inside SignalRGB so it does not overwrite Apex 5 lighting.
6. **Polling rate:** If the initial benchmark picked a lower rate, set `1000 Hz` directly under `Settings -> Polling Rate`.
7. **Start at login:** Uses a Task Scheduler XML task with working directory, normal priority, no battery block, `HighestAvailable` elevation (no UAC prompt), and tray icon recovery after sign-in or Explorer restarts.

## Building from source

Requirements:
- Windows 10 (19041+) or Windows 11 (x64)
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- Windows 11 SDK (`10.0.26100.0`)

```powershell
dotnet test PadForge.Tests/PadForge.Tests.csproj --filter "FullyQualifiedName~Flydigi|FullyQualifiedName~ApexFlux|FullyQualifiedName~Apex5TwelveZone"
dotnet build PadForge.App/PadForge.App.csproj -c Release
```

For a single-file portable build:
```powershell
dotnet publish PadForge.App/PadForge.App.csproj -c Release -r win-x64
```

## Attribution and license

ApexFlux is an independent, unofficial fork of [PadForge](https://github.com/hifihedgehog/PadForge) (Copyright PadForge Contributors / hifihedgehog) and is not affiliated with or endorsed by PadForge or Flydigi. Changes made in this fork are summarized above.

Licensed under [CC BY-NC-SA 4.0](https://creativecommons.org/licenses/by-nc-sa/4.0/) (see [LICENSE](LICENSE) for the full license text and all third-party notices and attributions). Non-commercial use only.
