using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using PadForge.Engine.ApexFlux;
using PadForge.ViewModels;
using PadForge.Views;

namespace PadForge.Common.Input.ApexFlux
{
    /// <summary>
    /// Manages multi-pass audio calibration, the click-through corner overlay, the global
    /// toggle hotkey (default <c>Ctrl+Shift+F12</c>), and start/stop rumble confirmation pulses.
    /// </summary>
    internal static class ApexFluxCalibrationService
    {
        private const int VK_CONTROL = 0x11;
        private const int VK_SHIFT = 0x10;
        private const int VK_MENU = 0x12; // Alt
        private const int VK_ESCAPE = 0x1B;

        private static readonly int[] s_recordableVks = BuildRecordableVks();

        private static int[] BuildRecordableVks()
        {
            var list = new System.Collections.Generic.List<int>(96);
            for (int vk = 0x70; vk <= 0x87; vk++) list.Add(vk); // F1..F24
            for (int vk = 'A'; vk <= 'Z'; vk++) list.Add(vk);
            for (int vk = '0'; vk <= '9'; vk++) list.Add(vk);
            for (int vk = 0x60; vk <= 0x69; vk++) list.Add(vk); // Num0..Num9
            list.Add(0x2D); // Insert
            list.Add(0x2E); // Delete
            list.Add(0x24); // Home
            list.Add(0x23); // End
            list.Add(0x21); // PageUp
            list.Add(0x22); // PageDown
            list.Add(0x13); // Pause
            list.Add(0x91); // ScrollLock
            list.Add(0xBA); // ;
            list.Add(0xBB); // =
            list.Add(0xBC); // ,
            list.Add(0xBD); // -
            list.Add(0xBE); // .
            list.Add(0xBF); // /
            list.Add(0xC0); // `
            list.Add(0xDB); // [
            list.Add(0xDC); // \
            list.Add(0xDD); // ]
            list.Add(0xDE); // '
            return list.ToArray();
        }

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        private static readonly ApexFluxAutoCalibrator s_calibrator = new();
        private static readonly ApexFluxWeaponCalibrator s_weaponCalibrator = new();
        private static readonly ApexFluxControllerComboCapturer s_swapComboCapturer = new();
        private static readonly object s_uiGate = new();
        private static ApexFluxCalibrationOverlay s_overlay;
        private static DispatcherTimer s_timer;
        private static DeviceSlotConfig s_activeConfig;
        private static ApexFluxHotkey s_hotkey = ApexFluxHotkeyParser.Default;
        private static ApexFluxHotkey s_weaponHotkey = ApexFluxHotkeyParser.DefaultWeapon;
        private static ApexFluxHotkey s_weaponSkipHotkey = ApexFluxHotkeyParser.DefaultWeaponSkip;
        private static ApexFluxHotkey? s_loadoutCycleHotkey;
        private static ApexFluxHotkey? s_loadoutFav1Hotkey;
        private static ApexFluxHotkey? s_loadoutFav2Hotkey;
        private static ApexFluxHotkey? s_loadoutFav3Hotkey;
        private static ApexFluxHotkey? s_weaponCycleHotkey;
        private static string[] s_loadoutCyclePadTokens = Array.Empty<string>();
        private static string[] s_loadoutFav1PadTokens = Array.Empty<string>();
        private static string[] s_loadoutFav2PadTokens = Array.Empty<string>();
        private static string[] s_loadoutFav3PadTokens = Array.Empty<string>();
        private static string[] s_weaponCyclePadTokens = Array.Empty<string>();
        private static bool s_loadoutCyclePadWasDown;
        private static bool s_loadoutFav1PadWasDown;
        private static bool s_loadoutFav2PadWasDown;
        private static bool s_loadoutFav3PadWasDown;
        private static bool s_weaponCyclePadWasDown;
        private static readonly ApexFluxControllerComboCapturer s_loadoutPadCapturer = new();
        private static bool s_hotkeyWasDown;
        private static bool s_weaponHotkeyWasDown;
        private static bool s_weaponSkipHotkeyWasDown;
        private static bool s_loadoutCycleWasDown;
        private static bool s_loadoutFav1WasDown;
        private static bool s_loadoutFav2WasDown;
        private static bool s_loadoutFav3WasDown;
        private static bool s_weaponCycleWasDown;
        private static int s_capturingHotkeyTarget; // 0=none, 1=Profile, 2=WeaponSave, 3=WeaponSkip, 4=CycleLoadout, 5=Fav1, 6=Fav2, 7=Fav3, 8=CycleWeapon
        private static string s_capturingSwapRuleId;
        private static long s_toastUntilMs;
        private static ApexFluxWeaponClass s_liveWeaponClass = ApexFluxWeaponClass.Light;
        private static string s_liveWeaponName = "Light Weapon";
        private static bool s_forceFreshFromPass1;
        private static string s_lastPresetId;
        private static string s_weaponCalPresetId;

        public static event Action StatusChanged;
        public static event Action WeaponProfileChanged;

        public static ApexFluxWeaponClass LiveWeaponClass => s_liveWeaponClass;
        public static string LiveWeaponName => s_liveWeaponName;

        public static bool IsRecording => s_calibrator.IsRecording;
        public static bool IsWeaponCalibrating => s_weaponCalibrator.IsActive;
        public static bool IsAnyRecording => s_calibrator.IsRecording || s_weaponCalibrator.IsActive;
        public static string CapturingSwapRuleId => s_swapComboCapturer.IsCapturing ? s_capturingSwapRuleId : null;
        public static bool IsCapturingProfileHotkey => s_capturingHotkeyTarget == 1;
        public static bool IsCapturingWeaponHotkey => s_capturingHotkeyTarget == 2;
        public static bool IsCapturingWeaponSkipHotkey => s_capturingHotkeyTarget == 3;
        public static bool IsCapturingLoadoutCycleHotkey => s_capturingHotkeyTarget == 4;
        public static bool IsCapturingLoadoutFav1Hotkey => s_capturingHotkeyTarget == 5;
        public static bool IsCapturingLoadoutFav2Hotkey => s_capturingHotkeyTarget == 6;
        public static bool IsCapturingLoadoutFav3Hotkey => s_capturingHotkeyTarget == 7;
        public static bool IsCapturingWeaponCycleHotkey => s_capturingHotkeyTarget == 8;
        public static string LastWeaponCalWarning => s_weaponCalibrator.LastWarning;

        public static string StatusSummary => s_calibrator.ComputeRecommendation().Summary;

        public static ApexFluxWeaponCalibratorStatus CurrentWeaponStatus =>
            s_weaponCalibrator.GetStatus(s_weaponHotkey.DisplayText, s_weaponSkipHotkey.DisplayText);

        public static string CurrentHotkeyDisplay => s_hotkey.DisplayText;
        public static string CurrentWeaponHotkeyDisplay => s_weaponHotkey.DisplayText;
        public static string CurrentWeaponSkipHotkeyDisplay => s_weaponSkipHotkey.DisplayText;

        public static void SetHotkey(string hotkeyText)
        {
            s_hotkey = ApexFluxHotkeyParser.ParseOrDefault(hotkeyText, ApexFluxHotkeyParser.Default);
            StatusChanged?.Invoke();
        }

        public static void SetWeaponHotkey(string hotkeyText)
        {
            s_weaponHotkey = ApexFluxHotkeyParser.ParseOrDefault(hotkeyText, ApexFluxHotkeyParser.DefaultWeapon);
            NotifyWeaponChanged();
        }

        public static void SetWeaponSkipHotkey(string hotkeyText)
        {
            s_weaponSkipHotkey = ApexFluxHotkeyParser.ParseOrDefault(hotkeyText, ApexFluxHotkeyParser.DefaultWeaponSkip);
            NotifyWeaponChanged();
        }

        public static void SetLoadoutHotkey(int slot, string hotkeyText)
        {
            ApexFluxHotkey? parsed = null;
            string[] padTokens = Array.Empty<string>();

            if (!string.IsNullOrWhiteSpace(hotkeyText))
            {
                string trimmed = hotkeyText.Trim();
                if (trimmed.StartsWith("Pad:", StringComparison.OrdinalIgnoreCase))
                {
                    padTokens = ApexFluxControllerCombo.ParseTokens(trimmed.Substring(4).Trim());
                }
                else if (ApexFluxHotkeyParser.TryParse(trimmed, out var hk))
                {
                    parsed = hk;
                }
            }

            if (slot == 0) { s_loadoutCycleHotkey = parsed; s_loadoutCyclePadTokens = padTokens; }
            else if (slot == 1) { s_loadoutFav1Hotkey = parsed; s_loadoutFav1PadTokens = padTokens; }
            else if (slot == 2) { s_loadoutFav2Hotkey = parsed; s_loadoutFav2PadTokens = padTokens; }
            else if (slot == 3) { s_loadoutFav3Hotkey = parsed; s_loadoutFav3PadTokens = padTokens; }
            else if (slot == 4) { s_weaponCycleHotkey = parsed; s_weaponCyclePadTokens = padTokens; }
            NotifyWeaponChanged();
        }

        public static void ToggleCaptureHotkey(DeviceSlotConfig config, int target)
        {
            if (config != null) s_activeConfig = config;
            EnsureHotkeyMonitor(s_activeConfig);
            if (s_capturingHotkeyTarget == target)
            {
                s_capturingHotkeyTarget = 0;
                s_loadoutPadCapturer.Cancel();
            }
            else
            {
                s_capturingHotkeyTarget = target;
                // Clear stale GetAsyncKeyState low bits before listening so old keypresses don't fire immediately.
                foreach (int vk in s_recordableVks) _ = GetAsyncKeyState(vk);
                // For Loadout/Weapon shortcuts (targets 4..8), ALSO listen for direct controller buttons / back paddles!
                if (target >= 4 && target <= 8) s_loadoutPadCapturer.BeginCapture();
                else s_loadoutPadCapturer.Cancel();
            }
            NotifyWeaponChanged();
        }

        private static bool IsEngineEnabled =>
            s_activeConfig != null
            && s_activeConfig.ApexFluxHybridEnabled
            && !s_activeConfig.ApexFluxYieldToSpaceStation;

        /// <summary>
        /// Feeds polled controller state for Loadout &amp; Weapon shortcut capture AND runtime Pad-bound switching.
        /// Returns true if consumed by capture.
        /// </summary>
        public static bool ProcessControllerInputForLoadoutShortcuts(PadForge.Engine.CustomInputState state, bool inMenu)
        {
            if (s_capturingHotkeyTarget >= 4 && s_capturingHotkeyTarget <= 8 && s_loadoutPadCapturer.IsCapturing)
            {
                if (s_loadoutPadCapturer.TryFeed(state, out string padCombo) && !string.IsNullOrWhiteSpace(padCombo))
                {
                    int target = s_capturingHotkeyTarget;
                    s_capturingHotkeyTarget = 0;
                    string formatted = "Pad: " + padCombo;
                    var cfg = s_activeConfig;
                    if (cfg != null)
                    {
                        var app = Application.Current;
                        void Apply()
                        {
                            if (target == 4) cfg.ApexFluxLoadoutCycleHotkey = formatted;
                            else if (target == 5) cfg.ApexFluxLoadoutFav1Hotkey = formatted;
                            else if (target == 6) cfg.ApexFluxLoadoutFav2Hotkey = formatted;
                            else if (target == 7) cfg.ApexFluxLoadoutFav3Hotkey = formatted;
                            else if (target == 8) cfg.ApexFluxWeaponCycleHotkey = formatted;
                        }
                        if (app != null && !app.Dispatcher.CheckAccess()) app.Dispatcher.BeginInvoke(Apply);
                        else Apply();
                    }
                    ApexFluxRuntime.TriggerWeaponStepPulse(Environment.TickCount64);
                    NotifyWeaponChanged();
                }
                return true;
            }

            if (IsAnyRecording || inMenu || !IsEngineEnabled)
            {
                s_loadoutCyclePadWasDown = false;
                s_loadoutFav1PadWasDown = false;
                s_loadoutFav2PadWasDown = false;
                s_loadoutFav3PadWasDown = false;
                s_weaponCyclePadWasDown = false;
                return false;
            }

            void CheckPad(string[] tokens, ref bool wasDown, Action onTrigger)
            {
                if (tokens == null || tokens.Length == 0) { wasDown = false; return; }
                bool down = ApexFluxControllerCombo.IsComboPressed(state, tokens);
                if (down && !wasDown)
                {
                    wasDown = true;
                    onTrigger();
                }
                else if (!down)
                {
                    wasDown = false;
                }
            }

            CheckPad(s_loadoutCyclePadTokens, ref s_loadoutCyclePadWasDown, () => TriggerLoadoutSwitch(0));
            CheckPad(s_loadoutFav1PadTokens, ref s_loadoutFav1PadWasDown, () => TriggerLoadoutSwitch(1));
            CheckPad(s_loadoutFav2PadTokens, ref s_loadoutFav2PadWasDown, () => TriggerLoadoutSwitch(2));
            CheckPad(s_loadoutFav3PadTokens, ref s_loadoutFav3PadWasDown, () => TriggerLoadoutSwitch(3));
            CheckPad(s_weaponCyclePadTokens, ref s_weaponCyclePadWasDown, () => TriggerWeaponCycleInLoadout("Cycled Weapon (Shortcut)"));
            return false;
        }

        public static void RecordFrame(in AudioHapticDspFrame frame)
        {
            if (s_calibrator.IsRecording)
                s_calibrator.RecordFrame(in frame);

            if (s_weaponCalibrator.IsActive)
            {
                s_weaponCalibrator.RecordFrame(
                    in frame,
                    out bool stepCompleted,
                    out bool sessionFinished,
                    out var savedProfile);

                if (sessionFinished)
                {
                    if (savedProfile != null)
                        ApexFluxWeaponProfileStore.Default.Save(savedProfile);
                    ApexFluxRuntime.TriggerCalibrationPulse(isStop: true, Environment.TickCount64);
                    HideOverlay();
                    NotifyWeaponChanged();
                }
                else if (stepCompleted)
                {
                    ApexFluxRuntime.TriggerWeaponStepPulse(Environment.TickCount64);
                    NotifyWeaponChanged();
                }
            }
        }

        public static void RecordTriggerState(byte leftTrigger, byte rightTrigger, long nowMs)
        {
            if (s_weaponCalibrator.IsActive)
                s_weaponCalibrator.RecordTriggerState(leftTrigger, rightTrigger, nowMs);
        }

        public static bool TryFeedControllerInputForSwapCapture(PadForge.Engine.CustomInputState state)
        {
            if (!s_swapComboCapturer.IsCapturing) return false;
            if (s_swapComboCapturer.TryFeed(state, out string combo) && !string.IsNullOrWhiteSpace(combo))
            {
                string ruleId = s_capturingSwapRuleId;
                s_capturingSwapRuleId = null;
                string presetId = s_activeConfig?.ApexFluxSelectedPresetId ?? "genre:balanced";
                var profile = ApexFluxWeaponProfileStore.Default.GetOrCreate(presetId);
                var rule = profile.SwapRules.Find(r => string.Equals(r.Id, ruleId, StringComparison.OrdinalIgnoreCase));
                if (rule != null)
                {
                    rule.Combo = combo;
                    ApexFluxWeaponProfileStore.Default.Save(profile);
                }
                ApexFluxRuntime.TriggerWeaponStepPulse(Environment.TickCount64);
                NotifyWeaponChanged();
            }
            return true;
        }

        public static void BeginCaptureSwapRule(DeviceSlotConfig targetConfig, string ruleId)
        {
            if (targetConfig != null) s_activeConfig = targetConfig;
            s_capturingSwapRuleId = ruleId;
            s_swapComboCapturer.BeginCapture();
            NotifyWeaponChanged();
        }

        public static void CancelCaptureSwapCombo()
        {
            s_capturingSwapRuleId = null;
            s_swapComboCapturer.Cancel();
            NotifyWeaponChanged();
        }

        public static void StartWeaponWizard(DeviceSlotConfig targetConfig, ApexFluxWeaponClass weaponClass, string targetWeaponId = null)
        {
            if (targetConfig != null)
            {
                s_activeConfig = targetConfig;
                s_hotkey = ApexFluxHotkeyParser.ParseOrDefault(targetConfig.ApexFluxCalibrationHotkey, ApexFluxHotkeyParser.Default);
                s_weaponHotkey = ApexFluxHotkeyParser.ParseOrDefault(targetConfig.ApexFluxWeaponCalibrationHotkey, ApexFluxHotkeyParser.DefaultWeapon);
                s_weaponSkipHotkey = ApexFluxHotkeyParser.ParseOrDefault(targetConfig.ApexFluxWeaponSkipHotkey, ApexFluxHotkeyParser.DefaultWeaponSkip);
            }
            EnsureHotkeyMonitor(s_activeConfig);

            if (s_calibrator.IsRecording)
                TogglePass(s_activeConfig);

            string presetId = s_activeConfig?.ApexFluxSelectedPresetId ?? "genre:balanced";
            s_weaponCalPresetId = presetId;
            var profile = ApexFluxWeaponProfileStore.Default.GetOrCreate(presetId);
            long now = Environment.TickCount64;
            s_weaponCalibrator.StartWizard(profile, weaponClass, includeAmbientStep: !profile.HasAmbientBaseline, now, targetWeaponId);
            ApexFluxRuntime.TriggerCalibrationPulse(isStop: false, now);
            ShowWeaponOverlay();
            NotifyWeaponChanged();
        }

        public static void StartSingleWeaponMove(
            DeviceSlotConfig targetConfig,
            ApexFluxWeaponClass weaponClass,
            ApexFluxWeaponMoveKind move,
            string targetWeaponId = null)
        {
            if (targetConfig != null)
            {
                s_activeConfig = targetConfig;
                s_hotkey = ApexFluxHotkeyParser.ParseOrDefault(targetConfig.ApexFluxCalibrationHotkey, ApexFluxHotkeyParser.Default);
                s_weaponHotkey = ApexFluxHotkeyParser.ParseOrDefault(targetConfig.ApexFluxWeaponCalibrationHotkey, ApexFluxHotkeyParser.DefaultWeapon);
                s_weaponSkipHotkey = ApexFluxHotkeyParser.ParseOrDefault(targetConfig.ApexFluxWeaponSkipHotkey, ApexFluxHotkeyParser.DefaultWeaponSkip);
            }
            EnsureHotkeyMonitor(s_activeConfig);

            if (s_calibrator.IsRecording)
                TogglePass(s_activeConfig);

            string presetId = s_activeConfig?.ApexFluxSelectedPresetId ?? "genre:balanced";
            s_weaponCalPresetId = presetId;
            var profile = ApexFluxWeaponProfileStore.Default.GetOrCreate(presetId);
            long now = Environment.TickCount64;
            s_weaponCalibrator.StartSingleMove(profile, weaponClass, move, now, targetWeaponId);
            ApexFluxRuntime.TriggerCalibrationPulse(isStop: false, now);
            ShowWeaponOverlay();
            NotifyWeaponChanged();
        }

        public static void ShowTransientToast(
            string headline,
            string subline,
            string builtInIconKey = null,
            ApexFluxWeaponClass iconCategory = ApexFluxWeaponClass.Light,
            string customImagePath = null)
        {
            if (IsAnyRecording) return;
            var cfg = s_activeConfig;
            double opacity = (cfg?.ApexFluxOverlayOpacityPercent ?? 82) / 100.0;
            long holdMs = Math.Clamp((long)Math.Round((cfg?.ApexFluxOverlayDurationSeconds ?? 1.5) * 1000.0), 400, 5000);
            s_toastUntilMs = Environment.TickCount64 + holdMs;

            var app = Application.Current;
            if (app == null) return;
            app.Dispatcher.BeginInvoke(() =>
            {
                lock (s_uiGate)
                {
                    if (s_overlay == null)
                        s_overlay = new ApexFluxCalibrationOverlay();
                    var customImg = ApexFluxWeaponIcons.TryLoadCustomImage(customImagePath);
                    var vecIcon = customImg == null && !string.IsNullOrWhiteSpace(builtInIconKey)
                        ? ApexFluxWeaponIcons.GetVectorIcon(builtInIconKey, iconCategory)
                        : null;
                    s_overlay.UpdateStatus(headline, subline, opacity, vecIcon, customImg, isRecordingAccent: false);
                    s_overlay.Show();
                    s_overlay.EnsureTopmostNoActivate();
                }
            });
        }

        public static void NotifyLiveActiveWeaponChanged(
            ApexFluxGameWeaponProfile profile,
            ApexFluxWeaponClass newClass,
            string reason)
        {
            s_liveWeaponClass = newClass;
            ApexFluxNamedWeaponProfile matched = null;
            if (profile != null)
            {
                var activeLoadout = profile.GetActiveLoadout();
                foreach (string wid in activeLoadout.WeaponIds)
                {
                    var w = profile.FindNamedWeapon(wid);
                    if (w != null && w.Category == newClass)
                    {
                        matched = w;
                        break;
                    }
                }
                matched ??= profile.NamedWeapons?.Find(w => w.Category == newClass);
            }

            s_liveWeaponName = matched?.Name ?? ApexFluxGameWeaponProfile.DefaultWeaponName(newClass);
            NotifyWeaponChanged();

            if (s_activeConfig?.ApexFluxOverlayWeaponSwapEnabled == true && !IsAnyRecording)
            {
                ShowTransientToast(
                    s_liveWeaponName,
                    reason ?? "Active Weapon Switched",
                    matched?.BuiltInIconKey ?? ApexFluxGameWeaponProfile.FindBuiltInTemplate(null, newClass).Id,
                    newClass,
                    matched?.CustomIconPath);
            }
        }

        public static void SyncLiveWeaponWithLoadout(ApexFluxGameWeaponProfile profile, bool notify = false, bool clearManualLock = false)
        {
            if (profile == null) return;
            var activeLoadout = profile.GetActiveLoadout();
            activeLoadout.EnsureWeaponIdsMigrated();
            ApexFluxNamedWeaponProfile matched = null;
            ApexFluxNamedWeaponProfile first = null;
            foreach (string wid in activeLoadout.WeaponIds)
            {
                var w = profile.FindNamedWeapon(wid);
                if (w == null) continue;
                first ??= w;
                if (w.Category == s_liveWeaponClass)
                {
                    matched = w;
                    break;
                }
            }

            if (matched != null)
            {
                s_liveWeaponName = matched.Name;
                if (clearManualLock)
                    ApexFluxRuntime.SyncActiveWeaponAcrossDevices(profile, matched.Category, manualOverride: false);
            }
            else if (first != null)
            {
                s_liveWeaponClass = first.Category;
                s_liveWeaponName = first.Name;
                ApexFluxRuntime.SyncActiveWeaponAcrossDevices(profile, first.Category, manualOverride: false);
            }
            if (notify) NotifyWeaponChanged();
        }

        public static void TriggerWeaponCycleInLoadout(string reason = "Cycled Weapon in Loadout", DeviceSlotConfig configOverride = null)
        {
            if (configOverride != null) EnsureActiveConfigBound(configOverride);
            var cfg = configOverride ?? s_activeConfig;
            if (cfg == null || !cfg.ApexFluxHybridEnabled || cfg.ApexFluxYieldToSpaceStation) return;
            string presetId = cfg.ApexFluxSelectedPresetId ?? "genre:balanced";
            var profile = ApexFluxWeaponProfileStore.Default.GetOrCreate(presetId);
            ApexFluxWeaponClass nextClass = ApexFluxWeaponWeightEstimator.ComputeNextWeaponInLoadout(profile, s_liveWeaponClass);
            ApexFluxRuntime.SyncActiveWeaponAcrossDevices(profile, nextClass, manualOverride: true);
            if (cfg.ApexFluxLoadoutRumbleEnabled)
                ApexFluxRuntime.TriggerWeaponCyclePulse(Environment.TickCount64);
            NotifyLiveActiveWeaponChanged(profile, nextClass, reason);
        }

        private static void TriggerLoadoutSwitch(int favSlotOrZeroToCycle)
        {
            if (s_activeConfig == null || !IsEngineEnabled) return;
            string presetId = s_activeConfig.ApexFluxSelectedPresetId ?? "genre:balanced";
            var profile = ApexFluxWeaponProfileStore.Default.GetOrCreate(presetId);
            if (profile.Loadouts.Count == 0) return;

            ApexFluxWeaponLoadout target = null;
            if (favSlotOrZeroToCycle == 0)
            {
                int idx = profile.Loadouts.FindIndex(l => string.Equals(l.Id, profile.ActiveLoadoutId, StringComparison.OrdinalIgnoreCase));
                target = profile.Loadouts[(idx + 1) % profile.Loadouts.Count];
            }
            else
            {
                target = profile.Loadouts.Find(l => l.FavoriteSlot == favSlotOrZeroToCycle);
            }

            if (target == null) return;
            profile.ActiveLoadoutId = target.Id;
            profile.SyncActiveLoadoutToSlots();
            SyncLiveWeaponWithLoadout(profile, notify: false, clearManualLock: true);
            ApexFluxWeaponProfileStore.Default.Save(profile);

            string name = profile.GetLoadoutDisplayName(target);
            if (s_activeConfig.ApexFluxLoadoutRumbleEnabled)
                ApexFluxRuntime.TriggerLoadoutPulse(favSlotOrZeroToCycle, Environment.TickCount64);

            if (s_activeConfig.ApexFluxOverlayLoadoutSwitchEnabled)
            {
                var firstW = target.WeaponIds.Count > 0 ? profile.FindNamedWeapon(target.WeaponIds[0]) : null;
                ShowTransientToast(
                    $"Loadout: {name}",
                    favSlotOrZeroToCycle == 0 ? "Cycled Active Weapon Loadout" : $"Favorite Slot ★{favSlotOrZeroToCycle}",
                    firstW?.BuiltInIconKey ?? "base-lw",
                    firstW?.Category ?? ApexFluxWeaponClass.Light,
                    firstW?.CustomIconPath);
            }
            NotifyWeaponChanged();
        }

        public static void SaveAndAdvanceWeaponStep()
        {
            if (!s_weaponCalibrator.IsActive) return;
            long now = Environment.TickCount64;
            bool finished = s_weaponCalibrator.SaveCurrentStepAndAdvance(now, out var savedProfile, out _);
            if (finished)
            {
                if (savedProfile != null)
                    ApexFluxWeaponProfileStore.Default.Save(savedProfile);
                ApexFluxRuntime.TriggerCalibrationPulse(isStop: true, now);
                HideOverlay();
            }
            else
            {
                ApexFluxRuntime.TriggerWeaponStepPulse(now);
            }
            NotifyWeaponChanged();
        }

        public static void SkipWeaponStep()
        {
            if (!s_weaponCalibrator.IsActive) return;
            long now = Environment.TickCount64;
            bool finished = s_weaponCalibrator.SkipCurrentStep(now, out var savedProfile);
            if (finished)
            {
                if (savedProfile != null)
                    ApexFluxWeaponProfileStore.Default.Save(savedProfile);
                ApexFluxRuntime.TriggerCalibrationPulse(isStop: true, now);
                HideOverlay();
            }
            else
            {
                ApexFluxRuntime.TriggerWeaponStepPulse(now);
            }
            NotifyWeaponChanged();
        }

        public static void StopWeaponCalibration()
        {
            if (!s_weaponCalibrator.IsActive) return;
            var partial = s_weaponCalibrator.StopAndCancel();
            if (partial != null)
                ApexFluxWeaponProfileStore.Default.Save(partial);
            ApexFluxRuntime.TriggerCalibrationPulse(isStop: true, Environment.TickCount64);
            HideOverlay();
            NotifyWeaponChanged();
        }

        private static void NotifyWeaponChanged()
        {
            StatusChanged?.Invoke();
            WeaponProfileChanged?.Invoke();
        }

        public static void EnsureActiveConfigBound(DeviceSlotConfig config)
        {
            if (config == null) return;
            if (ReferenceEquals(s_activeConfig, config) && s_timer != null) return;
            EnsureHotkeyMonitor(config);
        }

        public static void EnsureHotkeyMonitor(DeviceSlotConfig config)
        {
            if (config != null)
            {
                s_activeConfig = config;
                s_hotkey = ApexFluxHotkeyParser.ParseOrDefault(config.ApexFluxCalibrationHotkey, ApexFluxHotkeyParser.Default);
                s_weaponHotkey = ApexFluxHotkeyParser.ParseOrDefault(config.ApexFluxWeaponCalibrationHotkey, ApexFluxHotkeyParser.DefaultWeapon);
                s_weaponSkipHotkey = ApexFluxHotkeyParser.ParseOrDefault(config.ApexFluxWeaponSkipHotkey, ApexFluxHotkeyParser.DefaultWeaponSkip);
                SetLoadoutHotkey(0, config.ApexFluxLoadoutCycleHotkey);
                SetLoadoutHotkey(1, config.ApexFluxLoadoutFav1Hotkey);
                SetLoadoutHotkey(2, config.ApexFluxLoadoutFav2Hotkey);
                SetLoadoutHotkey(3, config.ApexFluxLoadoutFav3Hotkey);
                SetLoadoutHotkey(4, config.ApexFluxWeaponCycleHotkey);
            }
            var app = Application.Current;
            if (app == null) return;
            app.Dispatcher.BeginInvoke(() =>
            {
                lock (s_uiGate)
                {
                    if (s_timer != null) return;
                    s_timer = new DispatcherTimer(DispatcherPriority.Normal, app.Dispatcher)
                    {
                        Interval = TimeSpan.FromMilliseconds(25),
                    };
                    s_timer.Tick += OnTimerTick;
                    s_timer.Start();
                }
            });
        }

        public static void SyncWithSavedHistory(string presetId)
        {
            if (s_calibrator.IsRecording) return;
            s_lastPresetId = presetId;
            s_forceFreshFromPass1 = false;
            int latestSaved = ApexFluxCalibrationStore.Default.GetLatestForPreset(presetId)?.PassCount ?? 0;
            s_calibrator.SyncPassCount(latestSaved);
            StatusChanged?.Invoke();
        }

        public static void TogglePass(DeviceSlotConfig targetConfig)
        {
            if (targetConfig != null)
            {
                s_activeConfig = targetConfig;
                s_hotkey = ApexFluxHotkeyParser.ParseOrDefault(targetConfig.ApexFluxCalibrationHotkey);
            }
            EnsureHotkeyMonitor(s_activeConfig);

            long now = Environment.TickCount64;
            if (!s_calibrator.IsRecording)
            {
                string presetId = s_activeConfig?.ApexFluxSelectedPresetId ?? "genre:balanced";
                if (s_forceFreshFromPass1)
                {
                    s_forceFreshFromPass1 = false;
                    s_calibrator.Reset();
                }
                else
                {
                    int latestSaved = ApexFluxCalibrationStore.Default.GetLatestForPreset(presetId)?.PassCount ?? 0;
                    if (!string.Equals(s_lastPresetId, presetId, StringComparison.OrdinalIgnoreCase)
                        || s_calibrator.PassCount != latestSaved)
                    {
                        s_calibrator.SyncPassCount(latestSaved);
                    }
                }
                s_lastPresetId = presetId;

                s_calibrator.StartPass(now);
                ApexFluxRuntime.TriggerCalibrationPulse(isStop: false, now);
                ShowOverlay();
            }
            else
            {
                var result = s_calibrator.StopPass(now);
                ApexFluxRuntime.TriggerCalibrationPulse(isStop: true, now);
                HideOverlay();
                if (result.HasEnoughData && s_activeConfig != null)
                {
                    var cfg = s_activeConfig;
                    var app = Application.Current;
                    void Apply()
                    {
                        cfg.ApexFluxTransientSensitivity = result.RecommendedSensitivity;
                        cfg.ApexFluxGripGainPercent = result.RecommendedGripGainPercent;
                        cfg.ApexFluxCalibratedLightSubShare = result.LightSubShareAnchor;
                        cfg.ApexFluxCalibratedHeavySubShare = result.HeavySubShareAnchor;
                        ApexFluxCalibrationStore.Default.AddSnapshot(
                            cfg.ApexFluxSelectedPresetId,
                            result.PassCount,
                            result.RecommendedSensitivity,
                            result.RecommendedGripGainPercent,
                            cfg.ApexFluxPullDeadzonePercent,
                            cfg.ApexFluxMaxTriggerForcePercent,
                            cfg.ApexFluxAudioAssistInDualSense,
                            lightSubShareAnchor: result.LightSubShareAnchor,
                            heavySubShareAnchor: result.HeavySubShareAnchor,
                            triggerScheme: cfg.ApexFluxTriggerScheme,
                            chargeRampSpeed: cfg.ApexFluxChargeRampSpeed);
                        cfg.RefreshCalibratedHistory();
                    }
                    if (app != null && !app.Dispatcher.CheckAccess())
                        app.Dispatcher.BeginInvoke(Apply);
                    else
                        Apply();
                }
            }
            StatusChanged?.Invoke();
        }

        public static void Reset()
        {
            s_forceFreshFromPass1 = true;
            s_calibrator.Reset();
            HideOverlay();
            StatusChanged?.Invoke();
        }

        private static bool IsHotkeyDown(in ApexFluxHotkey hk, bool includeTransitionBit = false)
        {
            bool ctrlDown = (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0;
            bool shiftDown = (GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0;
            bool altDown = (GetAsyncKeyState(VK_MENU) & 0x8000) != 0;
            bool ctrlOk = hk.Ctrl == ctrlDown;
            bool shiftOk = hk.Shift == shiftDown;
            bool altOk = hk.Alt == altDown;
            short ks = GetAsyncKeyState(hk.VirtualKey);
            bool keyOk = includeTransitionBit ? (ks & 0x8001) != 0 : (ks & 0x8000) != 0;
            return ctrlOk && shiftOk && altOk && keyOk;
        }

        private static void OnTimerTick(object sender, EventArgs e)
        {
            if (s_capturingHotkeyTarget != 0)
            {
                if ((GetAsyncKeyState(VK_ESCAPE) & 0x8001) != 0)
                {
                    s_capturingHotkeyTarget = 0;
                    s_loadoutPadCapturer.Cancel();
                    NotifyWeaponChanged();
                    return;
                }

                bool ctrl = (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0;
                bool shift = (GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0;
                bool alt = (GetAsyncKeyState(VK_MENU) & 0x8000) != 0;

                foreach (int vk in s_recordableVks)
                {
                    if ((GetAsyncKeyState(vk) & 0x8001) != 0
                        && ApexFluxHotkeyParser.TryFormatVirtualKey(ctrl, shift, alt, vk, out string formatted))
                    {
                        int target = s_capturingHotkeyTarget;
                        s_capturingHotkeyTarget = 0;
                        s_loadoutPadCapturer.Cancel();
                        s_hotkeyWasDown = true;
                        s_weaponHotkeyWasDown = true;
                        s_weaponSkipHotkeyWasDown = true;
                        s_loadoutCycleWasDown = true;
                        s_loadoutFav1WasDown = true;
                        s_loadoutFav2WasDown = true;
                        s_loadoutFav3WasDown = true;
                        s_weaponCycleWasDown = true;

                        var cfg = s_activeConfig;
                        if (cfg != null)
                        {
                            if (target == 1) cfg.ApexFluxCalibrationHotkey = formatted;
                            else if (target == 2) cfg.ApexFluxWeaponCalibrationHotkey = formatted;
                            else if (target == 3) cfg.ApexFluxWeaponSkipHotkey = formatted;
                            else if (target == 4) cfg.ApexFluxLoadoutCycleHotkey = formatted;
                            else if (target == 5) cfg.ApexFluxLoadoutFav1Hotkey = formatted;
                            else if (target == 6) cfg.ApexFluxLoadoutFav2Hotkey = formatted;
                            else if (target == 7) cfg.ApexFluxLoadoutFav3Hotkey = formatted;
                            else if (target == 8) cfg.ApexFluxWeaponCycleHotkey = formatted;
                        }
                        NotifyWeaponChanged();
                        return;
                    }
                }
                return;
            }

            // Auto-hide transient loadout/swap toast with smooth fade-out after duration expires.
            if (s_toastUntilMs > 0 && !IsAnyRecording && Environment.TickCount64 >= s_toastUntilMs)
            {
                s_toastUntilMs = 0;
                FadeOutOverlay();
            }

            var hk = s_hotkey;
            bool profileDown = IsHotkeyDown(in hk);
            if (profileDown && !s_hotkeyWasDown)
            {
                s_hotkeyWasDown = true;
                if (IsEngineEnabled || s_calibrator.IsRecording)
                    TogglePass(s_activeConfig);
                return;
            }
            if (!profileDown) s_hotkeyWasDown = false;

            var whk = s_weaponHotkey;
            bool weaponDown = IsHotkeyDown(in whk);
            if (weaponDown && !s_weaponHotkeyWasDown)
            {
                s_weaponHotkeyWasDown = true;
                if (s_weaponCalibrator.IsActive)
                    SaveAndAdvanceWeaponStep();
                else if (IsEngineEnabled && s_activeConfig != null)
                    StartWeaponWizard(s_activeConfig, s_activeConfig.ApexFluxSelectedWeaponClass, s_activeConfig.ApexFluxSelectedNamedWeaponId);
                return;
            }
            if (!weaponDown) s_weaponHotkeyWasDown = false;

            var wsk = s_weaponSkipHotkey;
            bool weaponSkipDown = IsHotkeyDown(in wsk);
            if (weaponSkipDown && !s_weaponSkipHotkeyWasDown)
            {
                s_weaponSkipHotkeyWasDown = true;
                if (s_weaponCalibrator.IsActive)
                    SkipWeaponStep();
                return;
            }
            if (!weaponSkipDown) s_weaponSkipHotkeyWasDown = false;

            // Loadout & Weapon keyboard shortcuts (inactive when recording or when ApexFlux Engine is disabled).
            if (!IsAnyRecording && IsEngineEnabled)
            {
                bool gameFocused = ApexFluxRuntime.IsAnyGameForegroundActive;
                static bool CanFireKey(in ApexFluxHotkey hk, bool inGame)
                    => inGame || hk.Ctrl || hk.Shift || hk.Alt || (hk.VirtualKey >= 0x7C && hk.VirtualKey <= 0x87);

                if (s_loadoutCycleHotkey.HasValue)
                {
                    var lhk = s_loadoutCycleHotkey.Value;
                    bool d = CanFireKey(in lhk, gameFocused) && IsHotkeyDown(in lhk, includeTransitionBit: false);
                    if (d && !s_loadoutCycleWasDown) { s_loadoutCycleWasDown = true; TriggerLoadoutSwitch(0); return; }
                    if (!d) s_loadoutCycleWasDown = false;
                }
                if (s_loadoutFav1Hotkey.HasValue)
                {
                    var lhk = s_loadoutFav1Hotkey.Value;
                    bool d = CanFireKey(in lhk, gameFocused) && IsHotkeyDown(in lhk, includeTransitionBit: false);
                    if (d && !s_loadoutFav1WasDown) { s_loadoutFav1WasDown = true; TriggerLoadoutSwitch(1); return; }
                    if (!d) s_loadoutFav1WasDown = false;
                }
                if (s_loadoutFav2Hotkey.HasValue)
                {
                    var lhk = s_loadoutFav2Hotkey.Value;
                    bool d = CanFireKey(in lhk, gameFocused) && IsHotkeyDown(in lhk, includeTransitionBit: false);
                    if (d && !s_loadoutFav2WasDown) { s_loadoutFav2WasDown = true; TriggerLoadoutSwitch(2); return; }
                    if (!d) s_loadoutFav2WasDown = false;
                }
                if (s_loadoutFav3Hotkey.HasValue)
                {
                    var lhk = s_loadoutFav3Hotkey.Value;
                    bool d = CanFireKey(in lhk, gameFocused) && IsHotkeyDown(in lhk, includeTransitionBit: false);
                    if (d && !s_loadoutFav3WasDown) { s_loadoutFav3WasDown = true; TriggerLoadoutSwitch(3); return; }
                    if (!d) s_loadoutFav3WasDown = false;
                }
                if (s_weaponCycleHotkey.HasValue)
                {
                    var whk2 = s_weaponCycleHotkey.Value;
                    bool d = CanFireKey(in whk2, gameFocused) && IsHotkeyDown(in whk2, includeTransitionBit: false);
                    if (d && !s_weaponCycleWasDown) { s_weaponCycleWasDown = true; TriggerWeaponCycleInLoadout("Cycled Weapon (Shortcut)"); return; }
                    if (!d) s_weaponCycleWasDown = false;
                }
            }
            else
            {
                s_loadoutCycleWasDown = false;
                s_loadoutFav1WasDown = false;
                s_loadoutFav2WasDown = false;
                s_loadoutFav3WasDown = false;
                s_weaponCycleWasDown = false;
            }

            if (s_weaponCalibrator.IsActive && s_overlay != null)
            {
                double opacity = (s_activeConfig?.ApexFluxOverlayOpacityPercent ?? 100) / 100.0;
                var st = s_weaponCalibrator.GetStatus(whk.DisplayText, wsk.DisplayText);
                s_overlay.UpdateStatus(st.Headline, st.Instruction, opacity, isRecordingAccent: true);
                StatusChanged?.Invoke();
                return;
            }

            if (s_calibrator.IsRecording && s_overlay != null)
            {
                double opacity = (s_activeConfig?.ApexFluxOverlayOpacityPercent ?? 100) / 100.0;
                long elapsedMs = s_calibrator.ElapsedRecordingMs(Environment.TickCount64);
                var rec = s_calibrator.ComputeRecommendation();
                string sensPart = rec.HasEnoughData ? $" | Rec Sens: {rec.RecommendedSensitivity:F1}" : string.Empty;
                s_overlay.UpdateStatus(
                    $"● REC [Pass {rec.PassCount}]  {elapsedMs / 1000.0:F1}s | Peaks: {rec.PeakCount}{sensPart}",
                    $"{PassHint(rec.PassCount)} | {hk.DisplayText} to Stop",
                    opacity,
                    isRecordingAccent: true);
                StatusChanged?.Invoke();
            }
        }

        private static string PassHint(int passCount) => passCount switch
        {
            <= 1 => "Tip: Light weapon/attacks (or mix freely)",
            2 => "Tip: Heavy weapon/attacks (optional)",
            _ => "Tip: Medium weapon / extra skills (optional)",
        };

        private static void ShowOverlay()
        {
            if (s_activeConfig?.ApexFluxOverlayProfileCalEnabled == false) return;
            double opacity = (s_activeConfig?.ApexFluxOverlayOpacityPercent ?? 100) / 100.0;
            var app = Application.Current;
            if (app == null) return;
            app.Dispatcher.BeginInvoke(() =>
            {
                lock (s_uiGate)
                {
                    if (s_overlay == null)
                        s_overlay = new ApexFluxCalibrationOverlay();
                    int p = s_calibrator.PassCount;
                    s_overlay.UpdateStatus(
                        $"● REC [Pass {p}]  0.0s",
                        $"{PassHint(p)} | {s_hotkey.DisplayText} to Stop",
                        opacity,
                        isRecordingAccent: true);
                    s_overlay.Show();
                }
            });
        }

        private static void ShowWeaponOverlay()
        {
            if (s_activeConfig?.ApexFluxOverlayWeaponCalEnabled == false) return;
            double opacity = (s_activeConfig?.ApexFluxOverlayOpacityPercent ?? 100) / 100.0;
            var app = Application.Current;
            if (app == null) return;
            app.Dispatcher.BeginInvoke(() =>
            {
                lock (s_uiGate)
                {
                    if (s_overlay == null)
                        s_overlay = new ApexFluxCalibrationOverlay();
                    var st = s_weaponCalibrator.GetStatus(s_weaponHotkey.DisplayText, s_weaponSkipHotkey.DisplayText);
                    s_overlay.UpdateStatus(st.Headline, st.Instruction, opacity, isRecordingAccent: true);
                    s_overlay.Show();
                }
            });
        }

        private static void FadeOutOverlay()
        {
            var app = Application.Current;
            if (app == null) return;
            app.Dispatcher.BeginInvoke(() =>
            {
                lock (s_uiGate)
                {
                    if (s_overlay == null) return;
                    var closing = s_overlay;
                    s_overlay = null;
                    closing.FadeOutAndClose(350, null);
                }
            });
        }

        private static void HideOverlay()
        {
            var app = Application.Current;
            if (app == null) return;
            app.Dispatcher.BeginInvoke(() =>
            {
                lock (s_uiGate)
                {
                    if (s_overlay != null)
                    {
                        try { s_overlay.Close(); } catch { }
                        s_overlay = null;
                    }
                }
            });
        }

        /// <summary>
        /// Stops the calibration hotkey timer and closes any open overlay window so WPF
        /// can exit cleanly on app shutdown.
        /// </summary>
        public static void Shutdown()
        {
            lock (s_uiGate)
            {
                if (s_timer != null)
                {
                    s_timer.Stop();
                    s_timer = null;
                }
                if (s_overlay != null)
                {
                    try { s_overlay.Close(); } catch { }
                    s_overlay = null;
                }
                s_activeConfig = null;
            }
        }
    }
}
