# ApexFlux

A fork of [PadForge](https://github.com/hifihedgehog/PadForge) focused on the **Flydigi Apex 5** (`37D7:2501`, vendor HID `0xFFA0`), adding a hybrid native-DualSense + audio-gated haptics engine, per-zone 12-LED screen mirroring, multi-store game detection, and multi-pass audio calibration.

No game-memory hooks, no DLL injection, and no flash writes to onboard controller profiles.

---

## What ApexFlux Adds Over Upstream PadForge

### Hybrid Adaptive Trigger & Rumble Engine
- **Native DualSense first, audio fallback second:** Virtual `DualSense (PS5): Full` trigger effects and DSX game mods (`UDP 6969`) take top priority. When a game does not send DualSense trigger/rumble data—or leaves quiet gaps between native effects (such as light melee combos)—gated game audio fills in automatically via **Hybrid Audio Assist**.
- **Per-process WASAPI loopback:** Captures only the focused game's audio (`AUDIOCLIENT_PROCESS_LOOPBACK_PARAMS`), ignoring Discord, browser tabs, and system sounds.
- **Dual-band transient DSP:** Splits sub-bass (`30–140 Hz`) and mid-bass (`140–380 Hz`) with fast/slow envelope tracking and hysteresis so sustained background music settles out while weapon impacts, parries, and shots punch through.
- **Servo protection & stuck-trigger watchdog:** Decouples grip rumble from trigger servos, enforces a pull deadzone, delta deadband, write rate limiter, and 3-second sustained-load duty guard. Includes a released-trigger watchdog with 2-shot `ForceClear` so triggers never stay stiff if a game drops a clear packet (e.g. after releasing a bow).
- **Clean Alt-Tab & manual mute teardown:** Switching away from the game or toggling Manual Mute immediately resets both triggers to `General` mode and silences grip rumble.

### 12-Zone Custom Screen Mirroring & RGB Controls
- **12 independent zones:** Samples 12 configurable screen rectangles from a single HDR-aware DXGI frame and routes them directly to the Apex 5's physical LEDs (banner left `1`, banner right `0`, lightbar left-to-right `2–11`).
- **Fast single-frame RGB path:** Uses 3-packet single-frame writes in 12-zone mode (auto-capped at 33 ms wireless / 16 ms wired) and yields immediately whenever a trigger command is queued so RGB never delays trigger writes.
- **Zone tools:** Left-to-right `1–12` LED blink buttons, `Turn Off Selected` / `Turn On Selected` buttons in Zone Colours, and fast 5-second dock-wake recovery retries.
- **Safe RAM-only writes:** Never writes to onboard flash. Turning off Lighting Control or exiting restores your saved Space Station profile automatically.

### Game Library Auto-Detection, Presets & Multi-Pass Calibration
- **Preset cascade:** Auto-applies on game focus in order: user custom profile (never overwritten) -> curated game preset -> inferred genre starter -> Balanced (Hybrid Audio Assist on).
- **Built-in presets:** 5 genre starters (*Balanced*, *Action RPG / Melee*, *FPS / Shooter*, *2D Platformer / Metroidvania*, *Racing / Sim*) and 8 curated game presets (*Where Winds Meet*, *Cyberpunk 2077*, *Monster Hunter Wilds*, *Hollow Knight: Silksong*, *Phantom Blade Zero*, *Crimson Desert*, *007 First Light*, *Onimusha: Way of the Sword*).
- **Multi-store scanner:** Auto-scans Steam (via Registry + `libraryfolders.vdf`), Epic Games Store (`Manifests/*.item`), and user-selected folders (GOG, Xbox, standalone) on launch, shown in a collapsible store/folder tree.
- **Multi-pass Auto-Calibrate:** Press `Ctrl+Shift+F12` (customisable) in-game to record multiple combat passes across different weapons or abilities. Shows a click-through topmost corner status pill in Borderless Windowed mode plus tactile rumble confirmation (750 ms start pulse, 2x 400 ms stop double-tap) for Exclusive Fullscreen.
- **Per-game Space Station yield:** Optional toggle to cleanly hand the Apex 5 back to Flydigi Space Station for any game where you prefer an official Space Station profile.

---

## Setup Notes (Flydigi Apex 5)

1. **Drivers:** Install **HidHide** and **HIDMaestro** (bundled/linked in PadForge's Settings -> Drivers).
2. **Space Station (one-time setup):**
   - Set onboard brightness and grip vibration to **90–100%** in Space Station and save to controller memory, then adjust your preferred level anytime in PadForge using the normal Brightness and Overall Gain sliders.
   - Close Space Station and stop `Flydigi Space Station Service` while running ApexFlux so both apps do not contend for `0xFFA0`.
3. **HidHide:** Keep `Keep HidHide cloaks between launches` **Off** if you want closing ApexFlux to immediately make the Apex 5 visible to Space Station again. Always start ApexFlux (`Forging`) before launching a game so HidHide cloaks the physical XInput device cleanly.
4. **SignalRGB users:** Keep SignalRGB running for your desk/dock peripherals, but **disable the virtual `Sony DualSense Controller`** inside SignalRGB so it does not overwrite ApexFlux lighting modes.
5. **Polling Rate:** Under **Settings -> Polling Rate**, select **`1000 Hz`** directly if the first-run automatic benchmark chose a lower rate.
6. **Back paddles (M1–M4) & top mouse buttons (LM/RM) / PS5 Touchpad:** In XInput mode, bind M1–M4 / LM / RM in Space Station's onboard profile. To map one to **PS5 Touchpad Click** without conflicting with the 14 standard gamepad buttons, bind a paddle to an unused key like `F13` in Space Station, add your Keyboard to `PlayStation #1` in PadForge, and map `F13 -> Touchpad Click`.
7. **Start at Login:** Uses a Task Scheduler XML task with working directory, 3-second logon delay, no battery block, and `HighestAvailable` elevation (no UAC prompt at logon).

---

## Building From Source

### Prerequisites
- Windows 10 (19041+) or Windows 11 (x64)
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- Windows 11 SDK (`10.0.26100.0`)

### Build & Test
```powershell
dotnet test PadForge.Tests/PadForge.Tests.csproj --filter "FullyQualifiedName~Flydigi|FullyQualifiedName~ApexFlux|FullyQualifiedName~Apex5TwelveZone"
dotnet build PadForge.App/PadForge.App.csproj -c Release
```

---

## Attribution & License

ApexFlux is built on **[PadForge](https://github.com/hifihedgehog/PadForge)** by hifihedgehog. The original PadForge documentation is preserved in [README.PadForge.md](README.PadForge.md).

Licensed under **[CC BY-NC-SA 4.0](LICENSE)** (same as upstream PadForge). See [THIRD-PARTY-NOTICES](THIRD-PARTY-NOTICES) for third-party component licenses.
