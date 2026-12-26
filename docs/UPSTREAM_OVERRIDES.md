# ApexFlux Upstream Overrides & Merge Guide

Reference inventory of every ApexFlux modification on top of upstream `PadForge` (`PadForge-main` branch). Consult this checklist whenever merging a new upstream release from `PadForge-main` into `main` so no fork override, branding fix, or safety guard is accidentally dropped during conflict resolution.

---

## 1. Upstream Sync Workflow

- Keep `PadForge-main` as a clean mirror of `upstream/main` (never commit ApexFlux changes directly to `PadForge-main`).
- Sync upstream via:
  ```powershell
  git fetch upstream
  git checkout PadForge-main
  git merge --ff-only upstream/main
  git checkout main
  git merge PadForge-main
  ```
- Note on merge conflicts: every file below must preserve ApexFlux behavior while adopting upstream bugfixes and features.

---

## 2. Branding, Legal, Icons & Removed Upstream Files

### Deleted upstream files (keep deleted on `main` if upstream updates them)
- `.github/workflows/sabbath-lock.yml`
- `.github/workflows/sabbath-unlock.yml`
- `PadForge.Tests/AboutInvitationTests.cs`
- `README.PadForge.md`

### Modified shared branding / packaging / localization files
| File | ApexFlux Override | Merge Resolution Rule |
| :--- | :--- | :--- |
| `LICENSE` | Added `Copyright (c) 2026 MEGADR01D (ApexFlux modifications)` below line 9; removed religious epigraph/doxology. | Keep ApexFlux copyright line and attribution free of religious quotes; adopt any upstream license text updates carefully. |
| `README.md`, `RELEASE_NOTES.md`, `docs/apexflux-banner.png` | ApexFlux documentation and `1600x440` README banner. | Always keep `main` versions; take upstream feature notes only as reference. |
| `PadForge.App/PadForge.App.csproj` | Output `AssemblyName` is `ApexFlux` (Release) / `ApexFlux_Debug` (Debug). | Keep ApexFlux `AssemblyName`; accept new upstream files, analyzers, or NuGet packages. |
| `PadForge.Tests/PadForge.Tests.csproj` | References updated output assembly names (`ApexFlux` / `ApexFlux_Debug`). | Keep ApexFlux assembly reference names alongside any upstream test additions. |
| `PadForge.App/Properties/AssemblyInfo.cs` | `Product = "ApexFlux"`, `Company = "MEGADR01D"`. | Keep ApexFlux product/company metadata; take upstream version updates via `SharedVersion.cs`. |
| `SharedVersion.cs` | Uses 4th-part revision digit for ApexFlux updates on the same upstream PadForge base (e.g. `6.1.4.1` -> `6.1.4-r1`). | Bump major.minor.patch when upstream updates, reset/increment 4th-part revision for ApexFlux releases. |
| `PadForge.App/Services/UpdateService.cs` | `ExeName = "ApexFlux.exe"`; targets `MEGADR01D/ApexFlux`; `BuildIdentity.VersionText`, `ParseTag`, and `CompareVersions` support optional `-rN` / 4-part revisions while still rejecting `-rc1`. | Keep `ApexFlux.exe`, `MEGADR01D/ApexFlux`, and `-rN` parsing/comparison; merge upstream updater bugfixes cleanly. |
| `PadForge.App/Common/Recording/NativeCrashRecord.cs` | Process/crash metadata uses `ApexFlux`. | Keep ApexFlux binary name; merge upstream crash fields. |
| `PadForge.App/Resources/PadForge-icon.png`, `PadForge-logo.png`, `PadForge.ico` | Replaced in place with Version 2 ApexFlux icon (256x256 RGBA PNG and 7-frame `16..256` ICO). Keeping upstream filenames avoids `.csproj` / XAML churn. | Always keep `main` binary icon assets (`git checkout --ours`). |
| `PadForge.App/Resources/Strings/Strings*.resx` (106 files) | Stripped `About_Testimony*` keys across all locale `.resx` files. Note: watch for duplicate UTF-8 BOM (`EF BB BF EF BB BF`) if batch-editing `.resx` in PowerShell. | Accept upstream translation additions, then verify `About_Testimony*` keys stay removed if re-introduced. |
| `PadForge.App/Resources/Strings/Strings.Designer.cs` | `BrandForApexFlux()` runtime string replacement turns standalone `PadForge` / `PadForge.xml` into `ApexFlux` / `ApexFlux.xml` while preserving `About_*`, `PadForge Contributors`, and `padforge.org`. | Accept upstream generated property additions; preserve `BrandForApexFlux` call in string lookup so zero `.resx` merge conflicts occur on normal UI text. |
| `PadForge.App/Views/AboutPage.xaml`, `AboutPage.xaml.cs`, `PadForge.Tests/AboutPageTests.cs` | Removed religious invitation text/controls while preserving CC BY-NC-SA 4.0 upstream credit ("Based on PadForge"). | Keep `AboutPage` clean of religious text; merge upstream About layout improvements. |
| `PadForge.App/Common/TextFaces.cs`, `MainWindow.xaml`, `MainWindow.xaml.cs`, `Dialogs.xaml`, `DialogWindow.cs`, `answer.html`, `index.html`, `tools/l10n/*` | Branded titles/window names to `ApexFlux`; stripped religious filters/words; `MainWindow.OpenSettingsDrivers()` helper for onboarding tour resume. | Preserve `ApexFlux` naming, `OpenSettingsDrivers()`, and clean localization rules. |

---

## 3. Default Theme Overrides (Low Conflict Risk)

- Intentionally left `App.xaml` and `EmberTheme.cs` untouched so upstream brush additions never conflict with ApexFlux branding.
- **Overridden in 5 places:**
  - `PadForge.App/Common/Themes/ThemeManager.cs`: `ApexFluxStockSeeds(bool dark)`, `ApexFluxStockSwatch(bool dark)`, `ActiveSeeds` live theme seed property, fallback `SwatchOf`, and `else if (!contrast && ApplicationThemeManager.GetAppTheme() != ApplicationTheme.HighContrast)` inside `Reapply()` (applies midnight-navy `#0B101E` + cyan `#18C4FF` + violet `#9D72FF` + logo-purple attention `#C084FC` on Dark/System Default, and `#F3F6FC` + `#0078C8` + `#6D45D6` + `#7E22CE` on Light while letting Windows High Contrast take precedence).
  - `PadForge.App/Views/Controls/ThemeGallery.xaml.cs`: `BuildTiles()` uses `ThemeManager.ApexFluxStockSwatch(false/true)` instead of `ThemeEngine.StockSwatch`.
  - `PadForge.App/Views/ColorPickerControl.xaml.cs`: added `e.Handled = true` to `SvCanvas` and `HueCanvas` mouse down/move/up handlers so `DialogWindow.DragMove()` does not steal pointer capture while sliding inside New Theme Creator.
  - `PadForge.App/Views/ThemeBuilderDialog.xaml.cs`: unlocks `SteamGameArt` when `ApexFluxDynamicThemeService.DynamicThemeOptInActive` is enabled (in addition to `EnableCommunityConfigLookup`).
  - `PadForge.App/Common/Themes/SteamGameArt.cs`: merges `ApexFluxDynamicThemeService.SearchKnownGames(query)` into `SearchAsync` so delisted/Epic games (e.g. Rocket League `252950`) and numeric AppId queries resolve Steam CDN hero/logo art cleanly.
- **Conflict rule:** Note that `PadForge.Tests/ThemeTests.Follow.cs` is upstream; do not assume `ThemeManager.Apply(2, null)` matches orange `EmberTheme.Accent` if running full UI theme tests.

---

## 4. Settings Persistence & Migration (High Merge Sensitivity)

- `PadForge.App/Services/SettingsService.cs`:
  - Uses `ApexFlux.xml` and `<ApexFluxSettings>` root tag with automatic fallback read + migration from legacy `PadForge.xml` / `<PadForgeSettings>`.
  - Serializes app-level `ApexFluxOnboardingMilestone` (`SettingsViewModel.ApexFluxOnboardingMilestone`) and all ApexFlux per-device attributes (`ApexFluxHybridEnabled`, `ApexFluxManualMute`, `ApexFluxPullDeadzonePercent`, `ApexFluxMaxTriggerForcePercent`, `ApexFluxGripGainPercent`, `ApexFluxHoldoverMs`, `ApexFluxTransientSensitivity`, `ApexFluxTelemetryLogEnabled`, `ApexFluxAudioAssistInDualSense`, `ApexFluxAutoMatchCuratedGames`, `ApexFluxYieldToSpaceStation`, `ApexFluxSelectedPresetId`, hotkeys `ApexFluxCalibrationHotkey`, `ApexFluxWeaponCalibrationHotkey`, `ApexFluxWeaponSkipHotkey`, `ApexFluxLoadoutCycleHotkey`, `ApexFluxLoadoutFav1Hotkey..3`, `ApexFluxWeaponCycleHotkey`, `ApexFluxNewLoadoutHotkey`, `ApexFluxOverlayHubHotkey`, `ApexFluxSwapRulesHotkey`, per-shortcut `*IsHold` flags, `ApexFluxShortcutHoldMs`, `ApexFluxDefaultsSeeded`, `ApexFluxSeenLoadoutManagerTip`, `ApexFluxSeenSwapRulesTip`, overlay toggles/opacity/duration, `ApexFluxTriggerScheme`, `ApexFluxCustomLeft/RightTriggerRole`, `ApexFluxChargeRampSpeed`, `Apex5Custom12ZoneEnabled`, `Apex5Custom12ZoneLayout`, `Apex5DockFastRetries`).
- `PadForge.App/ViewModels/DeviceSlotConfig.cs`:
  - Holds all ApexFlux properties, commands, presets, weapon library/loadout/swap-rule UI bindings, `Backup Now` / `Restore / Import` (targeting `%LOCALAPPDATA%\PadForge` + `ApexFlux.xml` / `apexflux_*.json`), and Debug-only `Export Settings -> Release` / `Import Settings <- Release`.
  - Keep both upstream settings attributes and ApexFlux attributes during any merge.

---

## 5. Dedicated ApexFlux Tab & UI

- `PadForge.App/ViewModels/PadViewModel.Sections.cs`: defines `ApexFluxSection = 6` and `ApexFluxTabIndex = 18`.
- `PadForge.App/Views/PadPage.xaml` & `PadPage.xaml.cs`:
  - `ApexFluxEngineGeometry` vector mark in `PadPage` resources.
  - `SectionApexFlux` (`Tag="6"`) positioned as **2nd tab** in `SectionStrip` (after `SectionButtons`, keeping `SectionButtons` `IsChecked="True"` by default).
  - Full-width centered `MaxWidth="1160"` `Section 6: ApexFlux` tab containing: Master Header + 3 grouped toggle pills (`Manual Mute`, `Lighting Control (Saved per Profile)`, `Yield Apex 5 to Space Station`), Triggers & Haptics Tuning, Game Profiles & Calibration, Weapons/Loadouts/Swap Rules (`Cycle Weapon`, `FoldCard` shortcuts, `Active Now`), Apex 5 Lighting (12-Zone Screen Mirroring with header toggle + wrapped map grid), Installed Game Libraries, Settings Backup & Diagnostics, and Debug-only Sync card.
- `PadForge.App/ViewModels/KeyColorsCardViewModel.cs` & `MainViewModel.cs`: Zone Colours Turn Off / Turn On Selected helpers and ApexFlux initialization/shutdown hooks.

---

## 6. Flydigi Apex 5, Audio Haptics, 12-Zone RGB & DXGI Capture

| File | ApexFlux Override |
| :--- | :--- |
| `PadForge.Engine/Flydigi/FlydigiApexProtocol.cs`, `FlydigiTriggerEngine.cs` | Vendor HID `0xFFA0` protocol tweaks and trigger command helpers for servo protection / General reset. |
| `PadForge.App/Common/Input/Flydigi/FlydigiApexService.cs`, `FlydigiApexSession.cs` | Single-writer `TakeRumble`, `TakeTrigger`, docked 5s wake retry loop (`Apex5DockFastRetries`), trigger preemption yield for 12-zone RGB, `ForceClear` safety watchdogs. |
| `PadForge.App/Common/Input/UserEffectsDispatcher.cs`, `UserEffectsDispatcher.Flydigi.cs` | Routes focused game PID, DualSense vs audio fallback arbiter (`ApexFluxArbiter`), per-exe profile auto-switching, `ApexFlux` shutdown/mute cleanup, `ClearHybridState`, and `ApexFlux.exe` branding. |
| `PadForge.App/Common/Input/InputManager.Step2.UpdateInputStates.cs` | Polled input routing to `ApexFluxRuntime.OnPolledInput` (trigger travel, menu inactivity detection, loadout/weapon shortcuts, swap rules). |
| `PadForge.App/Common/Input/Peripherals/HidFamilies/FlydigiApexLighting.cs`, `HidLightingBackend.cs`, `PeripheralLinker.cs` | 3-packet 12-zone screen mirroring writes, rate cap (33 ms wireless / 16 ms wired), Space Station memory restore on Lighting Control OFF / exit. |
| `PadForge.App/Common/Input/ScreenColor/ScreenCaptureWorker.cs`, `ScreenColorSource.cs` | Post-mode-change DXGI reset settle delay (`1600 ms`, `WaitRetryMaxMs = 2000`) so HDR capture tools (e.g. HyperHDR) re-acquire Desktop Duplication first after exclusive-fullscreen Alt-Tabs without `DXGI_ERROR_NOT_CURRENTLY_AVAILABLE`. |
| `PadForge.App/Services/ForegroundMonitorService.cs` | Tracks foreground game `.exe` / PID transitions for profile auto-apply and per-process WASAPI loopback audio switching. |

---

## 7. Pure ApexFlux-Owned Files (Zero Merge Conflict Risk)

- `PadForge.Engine/ApexFlux/`: `Apex5RgbZoneConfig.cs`, `ApexFluxArbiter.cs`, `ApexFluxAutoCalibrator.cs`, `ApexFluxCalibrationStore.cs`, `ApexFluxCombatTriggerModel.cs`, `ApexFluxControllerCombo.cs`, `ApexFluxCustomPresetStore.cs`, `ApexFluxGameLibraryScanner.cs`, `ApexFluxGenreLookupService.cs` (must keep using `OutboundNetworkGate.NewHttpClient()` so `TestHostFenceTests` passes), `ApexFluxHotkeyParser.cs`, `ApexFluxPresets.cs`, `ApexFluxServoGuard.cs`, `ApexFluxState.cs`, `ApexFluxWeaponCalibrator.cs`, `ApexFluxWeaponProfileStore.cs`, `AudioHapticDspConfig.cs`, `AudioHapticDspEngine.cs`.
- `PadForge.App/Common/Input/ApexFlux/`: `ApexFluxAudioPipeline.cs`, `ApexFluxCalibrationService.cs`, `ApexFluxRuntime.cs`, `ApexFluxWeaponIcons.cs`, `AudioGateTelemetryLogger.cs`, `WasapiProcessLoopbackCapture.cs`.
- `PadForge.App/Common/Input/ScreenColor/Apex5TwelveZoneSampler.cs`
- `PadForge.App/ViewModels/ApexFluxLibraryViewModels.cs`, `ApexFluxWeaponUiModels.cs`
- `PadForge.App/Views/ApexFluxCalibrationOverlay.cs`, `PadForge.App/Views/Controls/ApexFluxTourOverlay.cs`, `PadForge.App/Views/Controls/Apex5ZoneMapEditor.cs`
- `PadForge.Tests/Apex5TwelveZoneTests.cs`, `ApexFluxArbiterTests.cs`, `ApexFluxAudioDspTests.cs`, `ApexFluxPhase5Tests.cs`, `ApexFluxServoGuardTests.cs`

---

## 8. Post-Merge Verification & Release / OTA Checklist

1. **Close running `ApexFlux.exe` / `ApexFlux_Debug.exe`** before Release builds (`PadForge.Engine.dll` locks during intermediate copy).
2. **Run core test suite:**
   ```powershell
   dotnet test PadForge.Tests/PadForge.Tests.csproj -c Debug --filter "FullyQualifiedName~Flydigi|FullyQualifiedName~ApexFlux|FullyQualifiedName~Apex5TwelveZone|FullyQualifiedName~StartAtLoginTask|FullyQualifiedName~LightbarPaletteLock|FullyQualifiedName~MidiLoadLockOrder|FullyQualifiedName~TestHostFence"
   ```
3. **Commit and push `main` BEFORE `dotnet publish`:** `PadForgeBuildIdentity.g.cs` stamps HEAD commit SHA; `UpdateService.LookUpReplacementAsync` requires the published binary's embedded commit SHA to match or descend along the GitHub release tag history.
4. **Release tag & zip rules for OTA updates:**
   - Git tag can use either 3-part `vX.Y.Z` (or one-time 4-part `v6.1.4.1` bridge tag for `v6.1.4` clients) or `vX.Y.Z-rN` (supported by `UpdateService.ParseTag` from `6.1.4-r1` onward; pre-release suffixes like `-rc1` remain rejected).
   - Commit and push `main` BEFORE `dotnet publish` so `PadForgeBuildIdentity.g.cs` matches the release tag commit SHA.
   - Release zip must end in `-win-x64.zip` (hyphen, not underscore): e.g. `ApexFlux-v6.1.4-r1-win-x64.zip`.
   - Publish to `PadForge.App/bin/Release/staging/` (or ask before publishing to `publish/`) so an installed OTA test copy is not overwritten unexpectedly.
