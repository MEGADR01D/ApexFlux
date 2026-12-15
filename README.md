# ApexFlux

ApexFlux is a fork of [PadForge](https://github.com/hifihedgehog/PadForge) for the Flydigi Apex 5 (`37D7:2501`, vendor HID `0xFFA0`). It adds a hybrid DualSense + game-audio haptics engine, 12-zone screen-mirroring RGB, multi-store game detection, and multi-pass audio calibration.

It does not hook game memory, inject DLLs, or write to the controller's onboard flash profiles.

## What's added on top of PadForge

### Hybrid adaptive triggers and rumble
- Native DualSense trigger effects (`DualSense (PS5): Full`) and DSX game mods (`UDP 6969`) always take priority. When a game does not send DualSense haptics, or leaves gaps between native effects (like light melee attacks), Hybrid Audio Assist fills in from game audio.
- Captures audio only from the focused game process using Windows per-process WASAPI loopback (`AUDIOCLIENT_PROCESS_LOOPBACK_PARAMS`), so Discord, browsers, and system sounds are ignored.
- Splits audio into sub-bass (30-140 Hz) and mid-bass (140-380 Hz) with envelope tracking and hysteresis so steady background music settles down while hits, parries, and gunshots trigger feedback.
- Keeps grip rumble separate from the trigger servos, and guards the servos with a pull deadzone, delta deadband, write rate limit, and a 3-second sustained-load duty guard. A released-trigger watchdog sends a 2-shot `ForceClear` if a game drops a release packet (for example after letting go of a bow).
- Alt-Tabbing out of a game or toggling Manual Mute immediately resets both triggers to General mode and stops grip rumble.

### 12-zone screen mirroring and RGB
- Samples 12 configurable screen rectangles from a single HDR-aware DXGI frame and sends them to the Apex 5's 12 physical LEDs (banner left `1`, banner right `0`, lightbar left to right `2-11`).
- Uses 3-packet single-frame writes in 12-zone mode (capped at 33 ms wireless / 16 ms wired) and yields immediately whenever a trigger command is queued.
- Adds left-to-right `1-12` LED blink buttons, `Turn Off Selected` / `Turn On Selected` controls in Zone Colours, and configurable fast 5-second dock-wake retries.
- All lighting writes go to RAM only. Turning off Lighting Control or exiting restores whatever profile you saved in Space Station.

### Game detection, presets, and auto-calibration
- When a game takes focus, ApexFlux picks settings in this order: your saved calibrated profile, a matching game preset, an inferred genre preset, or Balanced (with Hybrid Audio Assist enabled).
- Includes 5 genre starters (Balanced, Action RPG / Melee, FPS / Shooter, 2D Platformer / Metroidvania, Racing / Sim) and 8 game presets (Where Winds Meet, Cyberpunk 2077, Monster Hunter Wilds, Hollow Knight: Silksong, Phantom Blade Zero, Crimson Desert, 007 First Light, Onimusha: Way of the Sword).
- Scans Steam (Registry + `libraryfolders.vdf`), Epic Games Store (`Manifests/*.item`), and any custom folders you add (GOG, Xbox, standalone) on startup, displayed in an expandable store/folder list.
- Press `Ctrl+Shift+F12` (customisable) in-game to record one or more combat passes across different weapons or skills. Shows a click-through corner pill in Borderless Windowed mode and gives rumble confirmation (750 ms start pulse, 2x 400 ms stop double-tap) in Exclusive Fullscreen. Saved calibrations are kept per game with timestamps.
- Includes a per-game Space Station Yield toggle if you want ApexFlux to release the controller back to Flydigi Space Station for a specific title.

## Apex 5 setup notes

1. **Drivers:** Install HidHide and HIDMaestro from PadForge under `Settings -> Drivers`.
2. **Space Station (one-time):**
   - Set onboard brightness and grip vibration to 90-100% in Space Station and save to controller memory. After that, use PadForge's normal Brightness and Overall Gain sliders.
   - To expose all 6 extra buttons (M1-M4, LM, RM) natively in PadForge, enable `Allow third-party apps to take over mappings` in Space Station, then close Space Station and stop `Flydigi Space Station Service` so it does not fight PadForge for `0xFFA0`.
3. **HidHide:** Add `PadForge.exe` to HidHide's Applications list and keep `Inverse application cloak` **unchecked**. Start PadForge (`Forging`) before launching a game so the physical controller is hidden cleanly. Leave `Keep HidHide cloaks between launches` off if you want Space Station to see the controller again as soon as you close PadForge.
4. **SignalRGB:** You can keep SignalRGB running for your dock and desk gear, just disable the virtual `Sony DualSense Controller` inside SignalRGB so it does not overwrite PadForge's lighting.
5. **Polling rate:** If the initial benchmark picked a lower rate, set `1000 Hz` directly under `Settings -> Polling Rate`.
6. **Start at login:** Uses a Task Scheduler XML task with working directory, 3-second logon delay, no battery block, and `HighestAvailable` elevation (no UAC prompt).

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

ApexFlux is an independent, unofficial fork of [PadForge](https://github.com/hifihedgehog/PadForge) (Copyright PadForge Contributors / hifihedgehog) and is not affiliated with or endorsed by PadForge or Flydigi. Changes made in this fork are summarized above; the original upstream README is kept in [README.PadForge.md](README.PadForge.md).

Licensed under [CC BY-NC-SA 4.0](https://creativecommons.org/licenses/by-nc-sa/4.0/) (see [LICENSE](LICENSE) for the full license text and all third-party notices and attributions). Non-commercial use only.
