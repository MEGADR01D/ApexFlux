using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using PadForge.Engine.ApexFlux;
using PadForge.ViewModels;
using PadForge.Views;

namespace PadForge.Common.Input.ApexFlux
{
    internal static class ApexFluxOnboardingState
    {
        public const int CurrentMilestone = 1;
        private static SettingsViewModel s_settingsVm;

        public static bool PausedForSettingsDrivers { get; set; }
        public static bool SessionAutoHandled { get; set; }

        public static int SavedMilestone => s_settingsVm?.ApexFluxOnboardingMilestone ?? 0;

        public static void BindSettings(SettingsViewModel vm)
        {
            s_settingsVm = vm;
            if (vm != null && vm.ApexFluxOnboardingMilestone == 0)
                ApexFluxCalibrationService.ArmGameFocusOverlayGuide();
        }

        public static void MarkCompleted(int milestone)
        {
            if (s_settingsVm != null && milestone > s_settingsVm.ApexFluxOnboardingMilestone)
                s_settingsVm.ApexFluxOnboardingMilestone = milestone;
        }
    }

    /// <summary>
    /// Manages multi-pass audio calibration, sequential weapon calibration, direct keyboard/pad
    /// shortcuts (with per-shortcut Tap/Hold detection), click-through interactive overlays
    /// (Overlay Hub Menu, Loadout Manager, Weapon Swap Rules, Calibration), and distinct haptics.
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
            var list = new List<int>(96);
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

        private enum ShortcutActionId
        {
            ProfileCal = 0,       // target 1
            WeaponCal = 1,        // target 2
            WeaponMode = 2,       // target 3
            CycleLoadout = 3,     // target 4
            Fav1 = 4,             // target 5
            Fav2 = 5,             // target 6
            Fav3 = 6,             // target 7
            CycleWeapon = 7,      // target 8
            LoadoutManager = 8,   // target 9
            OverlayHub = 9,       // target 10
            SwapRules = 10,       // target 11
            Count = 11,
        }

        private sealed class ShortcutBindingState
        {
            public string RawText = string.Empty;
            public string DisplayText = string.Empty;
            public ApexFluxHotkey? Key;
            public string[] PadTokens = Array.Empty<string>();
            public bool IsHold;
            public volatile bool PadDown;
            public bool WasDown;
            public long DownStartMs;
            public bool HoldFired;
        }

        private enum OverlayScreenMode
        {
            None = 0,
            HubMenu = 1,
            LoadoutManager = 2,
            SwapRules = 3,
            WeaponCalibration = 4,
            ProfileCalibration = 5,
        }

        private enum OverlayPaddleControl
        {
            L1 = 0, // Top-Left: Option / Toggle / Reorder
            L2 = 1, // Bottom-Left: Prev / Back / Move Left
            R1 = 2, // Top-Right: Confirm / Select / Save (+ Hold Save & Exit)
            R2 = 3, // Bottom-Right: Next / Skip / Move Right (+ Hold Abort & Restore)
        }

        private enum LoadoutMgrView
        {
            LoadoutPicker = 0,
            SlotBrowser = 1,
            SlotActionPicker = 2,
            AddSlotPicker = 3,
            ExistingWeaponPicker = 4,
            ConfirmBack = 5,
        }

        private enum SwapRulesView
        {
            RuleList = 0,
            RuleEditor = 1,
            ConfirmBack = 2,
        }

        private static readonly ApexFluxAutoCalibrator s_calibrator = new();
        private static readonly ApexFluxWeaponCalibrator s_weaponCalibrator = new();
        private static readonly ApexFluxControllerComboCapturer s_swapComboCapturer = new();
        private static readonly ApexFluxControllerComboCapturer s_loadoutPadCapturer = new();
        private static readonly object s_uiGate = new();
        private static ApexFluxCalibrationOverlay s_overlay;
        private static DispatcherTimer s_timer;
        private static DeviceSlotConfig s_activeConfig;

        private static readonly ShortcutBindingState[] s_bindings = CreateBindings();
        private static int s_holdThresholdMs = 500;

        private static ShortcutBindingState[] CreateBindings()
        {
            var arr = new ShortcutBindingState[(int)ShortcutActionId.Count];
            for (int i = 0; i < arr.Length; i++) arr[i] = new ShortcutBindingState();
            return arr;
        }

        // Direct 4-paddle state inside active overlays (L1, L2, R1, R2)
        private static readonly bool[] s_overlayPadDown = new bool[4];
        private static readonly bool[] s_overlayPadWasDown = new bool[4];
        private static readonly long[] s_overlayPadStartMs = new long[4];
        private static readonly bool[] s_overlayPadHoldFired = new bool[4];
        private static readonly string[][] s_defaultPaddleTokens =
        {
            new[] { "Paddle L1" },
            new[] { "Paddle L2" },
            new[] { "Paddle R1" },
            new[] { "Paddle R2" },
        };

        // Keyboard fallback trackers inside overlays (Esc + WeaponCal/Mode + Loadout/WeaponCycle)
        private static bool s_calKeyR1WasDown;
        private static long s_calKeyR1StartMs;
        private static bool s_calKeyR1HoldFired;
        private static bool s_calKeyL1WasDown;
        private static long s_calKeyL1StartMs;
        private static bool s_calKeyL1HoldFired;
        private static bool s_calKeyL2WasDown;
        private static bool s_calKeyR2WasDown;

        private static int s_capturingHotkeyTarget; // 0=none, 1..11
        private static string s_capturingSwapRuleId;
        private static long s_toastUntilMs;
        private static bool s_overlayGuideShowing;
        private static volatile bool s_overlayGuideArmed;
        private static ApexFluxWeaponClass s_liveWeaponClass = ApexFluxWeaponClass.Light;
        private static string s_liveWeaponName = "Light Weapon";
        private static bool s_forceFreshFromPass1;
        private static string s_lastPresetId;
        private static string s_weaponCalPresetId;
        private static ApexFluxGameWeaponProfile s_preCalibrationBackupProfile;

        // Global Overlay State Machine
        private static OverlayScreenMode s_overlayMode = OverlayScreenMode.None;
        private static bool s_calConfirmBack;
        private static bool s_calReturnToLoadoutMgr;
        private static bool s_calSingleMoveMode;
        private static bool s_launchedFromHub;

        // Hub Menu state
        private static int s_hubCursor;
        private static int s_confirmCursor;
        private static bool s_hubCheatSheetOpen;

        // Loadout Manager state
        private static ApexFluxGameWeaponProfile s_lmWorking;
        private static ApexFluxGameWeaponProfile s_lmBackup;
        private static string s_lmPresetId = "genre:balanced";
        private static bool s_lmDirty;
        private static LoadoutMgrView s_lmView = LoadoutMgrView.LoadoutPicker;
        private static int s_lmLoadoutCursor;
        private static string s_lmOpenLoadoutId = string.Empty;
        private static int s_lmSlotCursor;
        private static bool s_lmReordering;
        private static int s_lmActionCursor;
        private static int s_lmExistingCursor;
        private static bool s_lmExistingReplaceMode;
        private static List<ApexFluxNamedWeaponProfile> s_lmExistingChoices = new();

        // Swap Rules Overlay state
        private static ApexFluxGameWeaponProfile s_srWorking;
        private static ApexFluxGameWeaponProfile s_srBackup;
        private static string s_srPresetId = "genre:balanced";
        private static bool s_srDirty;
        private static bool s_srEditingIsNewUntouched;
        private static SwapRulesView s_srView = SwapRulesView.RuleList;
        private static int s_srRuleCursor;
        private static string s_srEditingRuleId = string.Empty;
        private static int s_srFieldCursor;
        private static bool s_srCapturingCombo;

        public static event Action StatusChanged;
        public static event Action WeaponProfileChanged;

        public static ApexFluxWeaponClass LiveWeaponClass => s_liveWeaponClass;
        public static string LiveWeaponName => s_liveWeaponName;

        public static bool IsRecording => s_calibrator.IsRecording;
        public static bool IsWeaponCalibrating => s_weaponCalibrator.IsActive;
        public static bool IsAnyRecording => s_calibrator.IsRecording || s_weaponCalibrator.IsActive;
        public static bool IsAnyInteractiveOverlayOpen => s_overlayMode != OverlayScreenMode.None || IsAnyRecording;
        public static string CapturingSwapRuleId => s_swapComboCapturer.IsCapturing && !s_srCapturingCombo ? s_capturingSwapRuleId : null;
        public static bool IsCapturingProfileHotkey => s_capturingHotkeyTarget == 1;
        public static bool IsCapturingWeaponHotkey => s_capturingHotkeyTarget == 2;
        public static bool IsCapturingWeaponSkipHotkey => s_capturingHotkeyTarget == 3;
        public static bool IsCapturingLoadoutCycleHotkey => s_capturingHotkeyTarget == 4;
        public static bool IsCapturingLoadoutFav1Hotkey => s_capturingHotkeyTarget == 5;
        public static bool IsCapturingLoadoutFav2Hotkey => s_capturingHotkeyTarget == 6;
        public static bool IsCapturingLoadoutFav3Hotkey => s_capturingHotkeyTarget == 7;
        public static bool IsCapturingWeaponCycleHotkey => s_capturingHotkeyTarget == 8;
        public static bool IsCapturingNewLoadoutHotkey => s_capturingHotkeyTarget == 9;
        public static bool IsCapturingOverlayHubHotkey => s_capturingHotkeyTarget == 10;
        public static bool IsCapturingSwapRulesHotkey => s_capturingHotkeyTarget == 11;
        public static bool IsOverlayGuideArmed => s_overlayGuideArmed;
        public static string LastWeaponCalWarning => s_weaponCalibrator.LastWarning;

        public static string StatusSummary => s_calibrator.ComputeRecommendation().Summary;

        public static ApexFluxWeaponCalibratorStatus CurrentWeaponStatus =>
            s_weaponCalibrator.GetStatus(
                ShortcutLabel(ShortcutActionId.WeaponCal, "R1"),
                ShortcutLabel(ShortcutActionId.WeaponMode, "L1"),
                ShortcutLabel(ShortcutActionId.CycleWeapon, "R2"));

        public static string CurrentHotkeyDisplay => s_bindings[(int)ShortcutActionId.ProfileCal].DisplayText;
        public static string CurrentWeaponHotkeyDisplay => s_bindings[(int)ShortcutActionId.WeaponCal].DisplayText;
        public static string CurrentWeaponSkipHotkeyDisplay => s_bindings[(int)ShortcutActionId.WeaponMode].DisplayText;
        public static string CurrentWeaponCycleDisplay => s_bindings[(int)ShortcutActionId.CycleWeapon].DisplayText;
        public static string CurrentLoadoutCycleDisplay => s_bindings[(int)ShortcutActionId.CycleLoadout].DisplayText;
        public static string CurrentNewLoadoutDisplay => s_bindings[(int)ShortcutActionId.LoadoutManager].DisplayText;
        public static string CurrentOverlayHubDisplay => s_bindings[(int)ShortcutActionId.OverlayHub].DisplayText;
        public static string CurrentSwapRulesDisplay => s_bindings[(int)ShortcutActionId.SwapRules].DisplayText;

        private static string ShortcutLabel(ShortcutActionId id, string fallback)
        {
            string d = s_bindings[(int)id].DisplayText;
            return string.IsNullOrWhiteSpace(d) ? fallback : d;
        }

        private static string HoldSecondsText => $"{s_holdThresholdMs / 1000.0:0.##}s";

        public static void ArmGameFocusOverlayGuide()
        {
            s_overlayGuideArmed = true;
            NotifyWeaponChanged();
        }

        private static void ParseShortcutText(
            string hotkeyText,
            out ApexFluxHotkey? key,
            out string[] padTokens,
            out string display)
        {
            key = null;
            padTokens = Array.Empty<string>();
            display = string.Empty;

            if (string.IsNullOrWhiteSpace(hotkeyText)) return;
            string trimmed = hotkeyText.Trim();
            if (trimmed.StartsWith("Pad:", StringComparison.OrdinalIgnoreCase))
            {
                padTokens = ApexFluxControllerCombo.ParseTokens(trimmed.Substring(4).Trim());
                if (padTokens.Length > 0)
                    display = "Pad: " + ApexFluxControllerCombo.FormatTokens(padTokens);
            }
            else if (ApexFluxHotkeyParser.TryParse(trimmed, out var hk))
            {
                key = hk;
                display = hk.DisplayText;
            }
        }

        private static void BindSlot(ShortcutActionId id, string text)
        {
            var slot = s_bindings[(int)id];
            ParseShortcutText(text, out slot.Key, out slot.PadTokens, out slot.DisplayText);
            slot.RawText = slot.DisplayText;
            slot.WasDown = false;
            slot.HoldFired = false;
        }

        public static void SetHotkey(string hotkeyText)
        {
            BindSlot(ShortcutActionId.ProfileCal, hotkeyText);
            StatusChanged?.Invoke();
        }

        public static void SetWeaponHotkey(string hotkeyText)
        {
            BindSlot(ShortcutActionId.WeaponCal, hotkeyText);
            NotifyWeaponChanged();
        }

        public static void SetWeaponSkipHotkey(string hotkeyText)
        {
            BindSlot(ShortcutActionId.WeaponMode, hotkeyText);
            NotifyWeaponChanged();
        }

        public static void SetLoadoutHotkey(int slot, string hotkeyText)
        {
            var action = slot switch
            {
                0 => ShortcutActionId.CycleLoadout,
                1 => ShortcutActionId.Fav1,
                2 => ShortcutActionId.Fav2,
                3 => ShortcutActionId.Fav3,
                4 => ShortcutActionId.CycleWeapon,
                5 => ShortcutActionId.LoadoutManager,
                6 => ShortcutActionId.OverlayHub,
                _ => ShortcutActionId.SwapRules,
            };
            BindSlot(action, hotkeyText);
            NotifyWeaponChanged();
        }

        public static void NotifyShortcutModesChanged(DeviceSlotConfig cfg)
        {
            if (cfg == null) return;
            s_activeConfig = cfg;
            s_holdThresholdMs = Math.Clamp(cfg.ApexFluxShortcutHoldMs, 300, 1500);
            s_bindings[(int)ShortcutActionId.ProfileCal].IsHold = cfg.ApexFluxCalibrationHotkeyIsHold;
            s_bindings[(int)ShortcutActionId.WeaponCal].IsHold = cfg.ApexFluxWeaponCalibrationHotkeyIsHold;
            s_bindings[(int)ShortcutActionId.WeaponMode].IsHold = cfg.ApexFluxWeaponSkipHotkeyIsHold;
            s_bindings[(int)ShortcutActionId.CycleLoadout].IsHold = cfg.ApexFluxLoadoutCycleHotkeyIsHold;
            s_bindings[(int)ShortcutActionId.Fav1].IsHold = cfg.ApexFluxLoadoutFav1HotkeyIsHold;
            s_bindings[(int)ShortcutActionId.Fav2].IsHold = cfg.ApexFluxLoadoutFav2HotkeyIsHold;
            s_bindings[(int)ShortcutActionId.Fav3].IsHold = cfg.ApexFluxLoadoutFav3HotkeyIsHold;
            s_bindings[(int)ShortcutActionId.CycleWeapon].IsHold = cfg.ApexFluxWeaponCycleHotkeyIsHold;
            s_bindings[(int)ShortcutActionId.LoadoutManager].IsHold = cfg.ApexFluxNewLoadoutHotkeyIsHold;
            s_bindings[(int)ShortcutActionId.OverlayHub].IsHold = cfg.ApexFluxOverlayHubHotkeyIsHold;
            s_bindings[(int)ShortcutActionId.SwapRules].IsHold = cfg.ApexFluxSwapRulesHotkeyIsHold;
            NotifyWeaponChanged();
            if (s_overlayMode != OverlayScreenMode.None)
                RefreshActiveOverlay();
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
                foreach (int vk in s_recordableVks) _ = GetAsyncKeyState(vk);
                s_loadoutPadCapturer.BeginCapture();
            }
            NotifyWeaponChanged();
        }

        private static bool IsEngineEnabled =>
            s_activeConfig != null
            && s_activeConfig.ApexFluxHybridEnabled
            && !s_activeConfig.ApexFluxYieldToSpaceStation;

        private static void AssignCapturedShortcut(int target, string formatted)
        {
            var cfg = s_activeConfig;
            if (cfg == null) return;
            var app = Application.Current;
            void Apply()
            {
                switch (target)
                {
                    case 1: cfg.ApexFluxCalibrationHotkey = formatted; break;
                    case 2: cfg.ApexFluxWeaponCalibrationHotkey = formatted; break;
                    case 3: cfg.ApexFluxWeaponSkipHotkey = formatted; break;
                    case 4: cfg.ApexFluxLoadoutCycleHotkey = formatted; break;
                    case 5: cfg.ApexFluxLoadoutFav1Hotkey = formatted; break;
                    case 6: cfg.ApexFluxLoadoutFav2Hotkey = formatted; break;
                    case 7: cfg.ApexFluxLoadoutFav3Hotkey = formatted; break;
                    case 8: cfg.ApexFluxWeaponCycleHotkey = formatted; break;
                    case 9: cfg.ApexFluxNewLoadoutHotkey = formatted; break;
                    case 10: cfg.ApexFluxOverlayHubHotkey = formatted; break;
                    case 11: cfg.ApexFluxSwapRulesHotkey = formatted; break;
                }
            }
            if (app != null && !app.Dispatcher.CheckAccess()) app.Dispatcher.BeginInvoke(Apply);
            else Apply();
        }

        /// <summary>
        /// Feeds polled controller state for shortcut capture AND runtime Pad-bound shortcuts/overlays.
        /// Returns true if consumed by capture.
        /// </summary>
        public static bool ProcessControllerInputForLoadoutShortcuts(PadForge.Engine.CustomInputState state, bool inMenu)
        {
            if (s_capturingHotkeyTarget >= 1 && s_capturingHotkeyTarget <= 11 && s_loadoutPadCapturer.IsCapturing)
            {
                if (s_loadoutPadCapturer.TryFeed(state, out string padCombo) && !string.IsNullOrWhiteSpace(padCombo))
                {
                    int target = s_capturingHotkeyTarget;
                    s_capturingHotkeyTarget = 0;
                    AssignCapturedShortcut(target, "Pad: " + padCombo);
                    ApexFluxRuntime.TriggerWeaponStepPulse(Environment.TickCount64);
                    NotifyWeaponChanged();
                }
                return true;
            }

            // Update raw PadDown state for all 11 bindings + direct overlay paddles L1/L2/R1/R2
            for (int i = 0; i < s_bindings.Length; i++)
            {
                var tokens = s_bindings[i].PadTokens;
                s_bindings[i].PadDown = tokens.Length > 0 && ApexFluxControllerCombo.IsComboPressed(state, tokens);
            }
            for (int p = 0; p < 4; p++)
            {
                s_overlayPadDown[p] = ApexFluxControllerCombo.IsComboPressed(state, s_defaultPaddleTokens[p]);
            }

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
                    FinishCalibrationAndPersist(savedProfile);
                }
                else if (stepCompleted)
                {
                    ApexFluxRuntime.TriggerWeaponStepPulse(Environment.TickCount64);
                    RefreshActiveOverlay();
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
            if (s_swapComboCapturer.TryFeed(state, out string combo, ignoreBackPaddles: s_srCapturingCombo) && !string.IsNullOrWhiteSpace(combo))
            {
                if (s_srCapturingCombo && s_overlayMode == OverlayScreenMode.SwapRules && s_srWorking != null)
                {
                    s_srCapturingCombo = false;
                    var rule = s_srWorking.SwapRules.Find(r => string.Equals(r.Id, s_srEditingRuleId, StringComparison.OrdinalIgnoreCase));
                    if (rule != null)
                    {
                        rule.Combo = combo;
                        s_srEditingIsNewUntouched = false;
                        s_srDirty = true;
                    }
                    // Suppress immediate R1 re-trigger while button is still held right after capture
                    s_overlayPadWasDown[(int)OverlayPaddleControl.R1] = true;
                    s_overlayPadHoldFired[(int)OverlayPaddleControl.R1] = true;
                    ApexFluxRuntime.TriggerWeaponStepPulse(Environment.TickCount64);
                    RefreshActiveOverlay();
                    return true;
                }

                string ruleId = s_capturingSwapRuleId;
                s_capturingSwapRuleId = null;
                string presetId = s_activeConfig?.ApexFluxSelectedPresetId ?? "genre:balanced";
                var profile = ApexFluxWeaponProfileStore.Default.GetOrCreate(presetId);
                var ruleUi = profile.SwapRules.Find(r => string.Equals(r.Id, ruleId, StringComparison.OrdinalIgnoreCase));
                if (ruleUi != null)
                {
                    ruleUi.Combo = combo;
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
            s_srCapturingCombo = false;
            s_capturingSwapRuleId = ruleId;
            s_swapComboCapturer.BeginCapture();
            NotifyWeaponChanged();
        }

        public static void CancelCaptureSwapCombo()
        {
            s_capturingSwapRuleId = null;
            s_srCapturingCombo = false;
            s_swapComboCapturer.Cancel();
            NotifyWeaponChanged();
        }

        public static void StartWeaponWizard(
            DeviceSlotConfig targetConfig,
            ApexFluxWeaponClass weaponClass,
            string targetWeaponId = null,
            bool invokedFromInGameShortcut = false)
        {
            if (targetConfig != null) s_activeConfig = targetConfig;
            EnsureHotkeyMonitor(s_activeConfig);

            if (s_calibrator.IsRecording)
                TogglePass(s_activeConfig);

            var cfg = s_activeConfig;
            string presetId = cfg?.ApexFluxSelectedPresetId ?? "genre:balanced";
            s_weaponCalPresetId = presetId;
            var profile = ApexFluxWeaponProfileStore.Default.GetOrCreate(presetId);
            s_preCalibrationBackupProfile = profile.Clone();

            var gameScheme = cfg?.ApexFluxTriggerScheme ?? ApexFluxTriggerScheme.MeleeL2LightR2Heavy;
            var gameLeft = cfg?.ApexFluxCustomLeftTriggerRole ?? ApexFluxSingleTriggerRole.LightAttack;
            var gameRight = cfg?.ApexFluxCustomRightTriggerRole ?? ApexFluxSingleTriggerRole.HeavyAttack;
            long now = Environment.TickCount64;

            var activeLoadout = profile.GetActiveLoadout();
            activeLoadout.EnsureWeaponIdsMigrated();

            // Only target live equipped weapon when invoked in-game while game window is foreground active.
            // When launched from UI or while ApexFlux app window is focused, honor the UI dropdown's selected weapon!
            bool inGameFocus = invokedFromInGameShortcut && ApexFluxRuntime.IsAnyGameForegroundActive;

            if (inGameFocus && activeLoadout.IsTemporary && activeLoadout.WeaponIds.Count > 0)
            {
                bool changed = false;
                for (int i = 0; i < activeLoadout.WeaponIds.Count; i++)
                {
                    var slotW = profile.FindNamedWeapon(activeLoadout.WeaponIds[i]);
                    if (slotW != null && slotW.IsBuiltInBase)
                    {
                        var clone = CloneAsTempWeapon(profile, slotW, DateTime.Now);
                        activeLoadout.WeaponIds[i] = clone.Id;
                        changed = true;
                    }
                }
                if (changed)
                {
                    profile.SyncActiveLoadoutToSlots();
                    ApexFluxWeaponProfileStore.Default.Save(profile);
                }

                s_calConfirmBack = false;
                s_calReturnToLoadoutMgr = false;
                s_overlayMode = OverlayScreenMode.WeaponCalibration;
                s_weaponCalibrator.StartSequentialLoadoutWizard(
                    profile, activeLoadout.WeaponIds, now, gameScheme, gameLeft, gameRight, enterDoneScreenAtEnd: true);
                ApexFluxRuntime.TriggerOverlayEnterPulse(now);
                RefreshActiveOverlay();
                NotifyWeaponChanged();
                return;
            }

            string resolvedId = targetWeaponId;
            if (inGameFocus)
            {
                var liveInLoadout = activeLoadout.WeaponIds
                    .Select(id => profile.FindNamedWeapon(id))
                    .FirstOrDefault(w => w != null && w.Category == s_liveWeaponClass);
                if (liveInLoadout != null)
                    resolvedId = liveInLoadout.Id;
            }

            var targetW = profile.FindNamedWeapon(resolvedId);
            if (targetW == null || targetW.IsBuiltInBase)
            {
                var sourceW = targetW ?? ApexFluxGameWeaponProfile.FindBuiltInTemplate(null, weaponClass);
                var clone = CloneAsTempWeapon(profile, sourceW, DateTime.Now);

                if (targetW != null)
                {
                    int idx = activeLoadout.WeaponIds.FindIndex(id => string.Equals(id, targetW.Id, StringComparison.OrdinalIgnoreCase));
                    if (idx >= 0) activeLoadout.WeaponIds[idx] = clone.Id;
                }
                profile.SyncActiveLoadoutToSlots();
                ApexFluxWeaponProfileStore.Default.Save(profile);

                resolvedId = clone.Id;
                weaponClass = clone.Category;
                SelectWeaponInConfigUi(clone);
            }
            else
            {
                weaponClass = targetW.Category;
            }

            s_calConfirmBack = false;
            s_calReturnToLoadoutMgr = false;
            s_calSingleMoveMode = false;
            s_launchedFromHub = false;
            s_overlayMode = OverlayScreenMode.WeaponCalibration;
            s_weaponCalibrator.StartWizard(
                profile, weaponClass, includeAmbientStep: false, now, resolvedId,
                gameScheme, gameLeft, gameRight, startInReadyPhase: true);
            ApexFluxRuntime.TriggerOverlayEnterPulse(now);
            RefreshActiveOverlay();
            NotifyWeaponChanged();
        }

        private static void SelectWeaponInConfigUi(ApexFluxNamedWeaponProfile w)
        {
            var cfg = s_activeConfig;
            if (cfg == null || w == null) return;
            var app = Application.Current;
            void DoSelect()
            {
                cfg.ApexFluxSelectedWeaponClass = w.Category;
                cfg.ApexFluxSelectedNamedWeaponId = w.Id;
            }
            if (app != null && !app.Dispatcher.CheckAccess()) app.Dispatcher.BeginInvoke(DoSelect);
            else DoSelect();
        }

        private static ApexFluxNamedWeaponProfile CloneAsTempWeapon(
            ApexFluxGameWeaponProfile profile,
            ApexFluxNamedWeaponProfile source,
            DateTime localNow)
        {
            var existingNames = profile.NamedWeapons.Select(w => w.Name);
            var clone = new ApexFluxNamedWeaponProfile
            {
                Name = ApexFluxGameWeaponProfile.FormatTempWeaponName(source.Name, localNow, existingNames),
                Category = source.Category,
                IsBuiltInBase = false,
                IsTemporary = true,
                TempCreatedUtc = DateTime.UtcNow,
                BaseTemplateId = string.IsNullOrWhiteSpace(source.BaseTemplateId) ? source.Id : source.BaseTemplateId,
                BuiltInIconKey = string.IsNullOrWhiteSpace(source.BuiltInIconKey) ? source.Id : source.BuiltInIconKey,
                CustomIconPath = source.CustomIconPath ?? string.Empty,
                Data = source.Data?.Clone() ?? new() { WeaponClass = source.Category },
            };
            profile.NamedWeapons.Add(clone);
            return clone;
        }

        public static void StartSingleWeaponMove(
            DeviceSlotConfig targetConfig,
            ApexFluxWeaponClass weaponClass,
            ApexFluxWeaponMoveKind move,
            string targetWeaponId = null)
        {
            if (targetConfig != null) s_activeConfig = targetConfig;
            EnsureHotkeyMonitor(s_activeConfig);

            if (s_calibrator.IsRecording)
                TogglePass(s_activeConfig);

            var cfg = s_activeConfig;
            string presetId = cfg?.ApexFluxSelectedPresetId ?? "genre:balanced";
            s_weaponCalPresetId = presetId;
            var profile = ApexFluxWeaponProfileStore.Default.GetOrCreate(presetId);
            s_preCalibrationBackupProfile = profile.Clone();

            long now = Environment.TickCount64;
            s_calConfirmBack = false;
            s_calReturnToLoadoutMgr = false;
            s_calSingleMoveMode = true;
            s_launchedFromHub = false;
            s_overlayMode = OverlayScreenMode.WeaponCalibration;
            s_weaponCalibrator.StartSingleMove(
                profile,
                weaponClass,
                move,
                now,
                targetWeaponId,
                cfg?.ApexFluxTriggerScheme ?? ApexFluxTriggerScheme.MeleeL2LightR2Heavy,
                cfg?.ApexFluxCustomLeftTriggerRole ?? ApexFluxSingleTriggerRole.LightAttack,
                cfg?.ApexFluxCustomRightTriggerRole ?? ApexFluxSingleTriggerRole.HeavyAttack);
            ApexFluxRuntime.TriggerOverlayEnterPulse(now);
            RefreshActiveOverlay();
            NotifyWeaponChanged();
        }

        private static void ShowOverlayBanner(string message)
        {
            var app = Application.Current;
            if (app == null || string.IsNullOrWhiteSpace(message)) return;
            app.Dispatcher.BeginInvoke(() =>
            {
                lock (s_uiGate)
                {
                    s_overlay?.ShowConfirmationBanner(message, holdMs: 2600, fadeOutMs: 600);
                }
            });
        }

        private static void FinishCalibrationAndPersist(ApexFluxGameWeaponProfile savedProfile, bool returnToReady = true)
        {
            long now = Environment.TickCount64;
            var backup = s_preCalibrationBackupProfile;
            s_preCalibrationBackupProfile = null;
            bool wasSingleMove = s_calSingleMoveMode;
            s_calSingleMoveMode = false;

            if (savedProfile != null)
            {
                DateTime utcNow = DateTime.UtcNow;
                // Commit persistent 1-step Undo history for modified non-temporary weapons!
                if (backup != null)
                {
                    foreach (var w in savedProfile.NamedWeapons)
                    {
                        if (w.IsTemporary)
                        {
                            w.TempCreatedUtc ??= utcNow;
                            continue;
                        }
                        if (w.IsBuiltInBase) continue;
                        var prevW = backup.FindNamedWeapon(w.Id);
                        if (prevW?.Data != null && HasWeaponDataChanged(prevW.Data, w.Data))
                        {
                            var newData = w.Data.Clone();
                            w.Data = prevW.Data.Clone();
                            w.CommitCalibrationWithUndo(newData);
                        }
                    }
                    foreach (var l in savedProfile.Loadouts)
                    {
                        if (l.IsTemporary && !l.TempCreatedUtc.HasValue)
                            l.TempCreatedUtc = utcNow;
                    }
                }
                savedProfile.SyncActiveLoadoutToSlots();
                ApexFluxWeaponProfileStore.Default.Save(savedProfile);
                ApexFluxRuntime.PushLiveWeaponProfilePreview(savedProfile);
                SyncLiveWeaponWithLoadout(savedProfile, notify: false, clearManualLock: true);

                if (s_calReturnToLoadoutMgr)
                {
                    s_calReturnToLoadoutMgr = false;
                    s_lmWorking = savedProfile.Clone();
                    s_lmBackup = savedProfile.Clone();
                    s_lmDirty = false;
                    s_overlayMode = OverlayScreenMode.LoadoutManager;
                    s_lmView = LoadoutMgrView.SlotBrowser;
                    ApexFluxRuntime.TriggerConfirmSavePulse(now);
                    RefreshActiveOverlay();
                    ShowOverlayBanner("✓ Weapon calibrated & saved");
                    NotifyWeaponChanged();
                    return;
                }

                if (returnToReady && !wasSingleMove && s_activeConfig != null)
                {
                    bool wasHub = s_launchedFromHub;
                    s_preCalibrationBackupProfile = savedProfile.Clone();
                    s_calConfirmBack = false;
                    s_calReturnToLoadoutMgr = false;
                    s_launchedFromHub = wasHub;
                    s_overlayMode = OverlayScreenMode.WeaponCalibration;
                    s_weaponCalibrator.StartWizard(
                        savedProfile,
                        s_liveWeaponClass,
                        includeAmbientStep: false,
                        now,
                        s_activeConfig.ApexFluxSelectedNamedWeaponId,
                        s_activeConfig.ApexFluxTriggerScheme,
                        s_activeConfig.ApexFluxCustomLeftTriggerRole,
                        s_activeConfig.ApexFluxCustomRightTriggerRole,
                        startInReadyPhase: true);
                    ApexFluxRuntime.TriggerConfirmSavePulse(now);
                    RefreshActiveOverlay();
                    ShowOverlayBanner("✓ Weapon calibrated & saved");
                    NotifyWeaponChanged();
                    return;
                }
            }

            s_overlayMode = OverlayScreenMode.None;
            s_calReturnToLoadoutMgr = false;
            s_launchedFromHub = false;
            LatchAllGameplayBindings();
            ApexFluxRuntime.TriggerConfirmSavePulse(now);
            HideOverlay();
            NotifyWeaponChanged();
        }

        private static bool HasWeaponDataChanged(ApexFluxWeaponClassProfile a, ApexFluxWeaponClassProfile b)
        {
            if (a == null || b == null) return true;
            return a.LightAttack?.IsCalibrated != b.LightAttack?.IsCalibrated
                || a.LightAttack?.IsDisabled != b.LightAttack?.IsDisabled
                || MathF.Abs((a.LightAttack?.DurationMs ?? 0) - (b.LightAttack?.DurationMs ?? 0)) > 1f
                || a.HeavyAttack?.IsCalibrated != b.HeavyAttack?.IsCalibrated
                || a.HeavyAttack?.IsDisabled != b.HeavyAttack?.IsDisabled
                || MathF.Abs((a.HeavyAttack?.DurationMs ?? 0) - (b.HeavyAttack?.DurationMs ?? 0)) > 1f
                || a.PlungeAttack?.IsCalibrated != b.PlungeAttack?.IsCalibrated
                || a.PlungeAttack?.IsDisabled != b.PlungeAttack?.IsDisabled
                || a.LightCharged?.Mode != b.LightCharged?.Mode
                || a.LightCharged?.ReleaseType != b.LightCharged?.ReleaseType
                || a.HeavyCharged?.Mode != b.HeavyCharged?.Mode
                || a.HeavyCharged?.ReleaseType != b.HeavyCharged?.ReleaseType
                || a.TriggerSchemeMode != b.TriggerSchemeMode;
        }

        public static void ShowTransientToast(
            string headline,
            string subline,
            string builtInIconKey = null,
            ApexFluxWeaponClass iconCategory = ApexFluxWeaponClass.Light,
            string customImagePath = null,
            string footerLine = null,
            long? durationOverrideMs = null,
            IReadOnlyList<ApexFluxOverlayFooterChip> footerChips = null,
            IReadOnlyList<ApexFluxOverlaySection> sections = null,
            string screenHeader = null,
            string screenHeaderGlyph = null)
        {
            if (s_overlayMode != OverlayScreenMode.None) return;
            var cfg = s_activeConfig;
            double opacity = (cfg?.ApexFluxOverlayOpacityPercent ?? 85) / 100.0;
            long holdMs = durationOverrideMs ?? Math.Clamp((long)Math.Round((cfg?.ApexFluxOverlayDurationSeconds ?? 1.5) * 1000.0), 400, 5000);
            s_toastUntilMs = Environment.TickCount64 + holdMs;
            s_overlayGuideShowing = durationOverrideMs.HasValue;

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
                    s_overlay.UpdateStatus(
                        headline, subline, opacity, vecIcon, customImg,
                        isRecordingAccent: false, footerLine: footerLine,
                        footerChips: footerChips,
                        sections: sections,
                        screenHeader: screenHeader,
                        screenHeaderGlyph: screenHeaderGlyph);
                    s_overlay.Show();
                    s_overlay.EnsureTopmostNoActivate();
                }
            });
        }

        private static string FormatShortBinding(ShortcutActionId id)
        {
            var b = s_bindings[(int)id];
            if (string.IsNullOrWhiteSpace(b.DisplayText)) return "Unmapped";
            string s = b.DisplayText.Trim();
            if (s.StartsWith("Pad: Paddle ", StringComparison.OrdinalIgnoreCase))
                return s["Pad: Paddle ".Length..];
            return s;
        }

        private static IReadOnlyList<ApexFluxOverlaySection> BuildCheatSheetSections()
        {
            return new[]
            {
                new ApexFluxOverlaySection(
                    "TAPS",
                    new[]
                    {
                        new ApexFluxOverlayFooterChip("\uE734", $"{FormatShortBinding(ShortcutActionId.Fav1)}: ★1", ApexFluxOverlayChipTone.Confirm),
                        new ApexFluxOverlayFooterChip("\uE734", $"{FormatShortBinding(ShortcutActionId.Fav2)}: ★2", ApexFluxOverlayChipTone.Confirm),
                        new ApexFluxOverlayFooterChip("\uE8AB", $"{FormatShortBinding(ShortcutActionId.CycleWeapon)}: Cycle Wpn", ApexFluxOverlayChipTone.Navigate),
                        new ApexFluxOverlayFooterChip("\uE72C", $"{FormatShortBinding(ShortcutActionId.CycleLoadout)}: Cycle Loadout", ApexFluxOverlayChipTone.Navigate),
                    }),
                new ApexFluxOverlaySection(
                    $"HOLDS ({HoldSecondsText})",
                    new[]
                    {
                        new ApexFluxOverlayFooterChip("\uE71D", $"{FormatShortBinding(ShortcutActionId.OverlayHub)}: Main Menu", ApexFluxOverlayChipTone.Option),
                        new ApexFluxOverlayFooterChip("\uE895", $"{FormatShortBinding(ShortcutActionId.SwapRules)}: Weapon Swap Rules", ApexFluxOverlayChipTone.Option),
                        new ApexFluxOverlayFooterChip("\uE768", $"{FormatShortBinding(ShortcutActionId.WeaponCal)}: Weapon Calibration", ApexFluxOverlayChipTone.Option),
                        new ApexFluxOverlayFooterChip("\uE8F1", $"{FormatShortBinding(ShortcutActionId.LoadoutManager)}: Loadout Management", ApexFluxOverlayChipTone.Option),
                    }),
            };
        }

        private static string BuildCompactShortcutFooter(bool includeUnmappedAlerts)
        {
            string fmt(string label, ShortcutActionId id, string suffix = "")
            {
                var b = s_bindings[(int)id];
                if (string.IsNullOrWhiteSpace(b.DisplayText))
                    return includeUnmappedAlerts ? $"{label}: ⚠ Unmapped" : $"{label}: —";
                string h = b.IsHold ? " (Hold)" : suffix;
                return $"{label}: {b.DisplayText}{h}";
            }

            var parts = new List<string>(5)
            {
                fmt("Main Menu", ShortcutActionId.OverlayHub),
                fmt("Loadout Management", ShortcutActionId.LoadoutManager),
                fmt("Weapon Swap Rules", ShortcutActionId.SwapRules),
                fmt("Weapon Calibration", ShortcutActionId.WeaponCal),
            };
            return string.Join("  •  ", parts);
        }

        private static ApexFluxGenre ResolveActiveGenre(DeviceSlotConfig cfg)
        {
            string presetId = cfg?.ApexFluxSelectedPresetId ?? "genre:balanced";
            var builtIn = ApexFluxPresets.FindById(presetId);
            if (builtIn != null) return builtIn.Genre;

            var custom = ApexFluxCustomPresetStore.Default.FindById(presetId);
            if (custom != null)
            {
                var inferred = ApexFluxPresets.InferGenrePreset(custom.DisplayName, string.Empty, custom.ExecutableHint);
                if (inferred.Genre != ApexFluxGenre.Balanced)
                    return inferred.Genre;
            }

            return (cfg?.ApexFluxTriggerScheme ?? ApexFluxTriggerScheme.Symmetric) switch
            {
                ApexFluxTriggerScheme.RacingL2BrakeR2Throttle or ApexFluxTriggerScheme.RacingL2ThrottleR2Brake => ApexFluxGenre.RacingSim,
                ApexFluxTriggerScheme.ShooterL2AimR2Fire or ApexFluxTriggerScheme.ShooterL2FireR2Aim => ApexFluxGenre.FpsShooter,
                ApexFluxTriggerScheme.MeleeL2LightR2Heavy or ApexFluxTriggerScheme.MeleeL2HeavyR2Light => ApexFluxGenre.ActionRpgMelee,
                _ => ApexFluxGenre.Balanced,
            };
        }

        private static void CreateTempLoadoutAndStartCalibration(ApexFluxGameWeaponProfile targetProfile = null, bool returnToLoadoutMgr = false)
        {
            if (s_activeConfig == null || !IsEngineEnabled) return;
            var cfg = s_activeConfig;
            string presetId = cfg.ApexFluxSelectedPresetId ?? "genre:balanced";
            var genre = ResolveActiveGenre(cfg);
            if (genre == ApexFluxGenre.RacingSim)
            {
                ShowTransientToast(
                    "Racing Profile Active",
                    "Weapon loadouts aren't used for Racing profiles.");
                return;
            }

            var templateIds = ApexFluxPresets.GetDefaultLoadoutBaseTemplateIds(presetId, genre);
            if (templateIds.Length == 0) return;

            var profile = targetProfile?.Clone() ?? ApexFluxWeaponProfileStore.Default.GetOrCreate(presetId);
            s_weaponCalPresetId = presetId;
            s_preCalibrationBackupProfile = targetProfile?.Clone() ?? profile.Clone();

            var nowDt = DateTime.Now;
            var utcNow = DateTime.UtcNow;
            var newWeaponIds = new List<string>(templateIds.Length);
            foreach (string tplId in templateIds)
            {
                var tpl = ApexFluxGameWeaponProfile.FindBuiltInTemplate(tplId, ApexFluxWeaponClass.Light);
                var cloned = CloneAsTempWeapon(profile, tpl, nowDt);
                newWeaponIds.Add(cloned.Id);
            }

            var existingLoadoutNames = profile.Loadouts.Select(l =>
                string.IsNullOrWhiteSpace(l.CustomName) ? profile.GetLoadoutDisplayName(l) : l.CustomName);
            var tempLoadout = new ApexFluxWeaponLoadout
            {
                CustomName = ApexFluxGameWeaponProfile.FormatTempLoadoutName(nowDt, existingLoadoutNames),
                WeaponIds = newWeaponIds,
                IsTemporary = true,
                TempCreatedUtc = utcNow,
                FavoriteSlot = 0,
            };
            profile.Loadouts.Add(tempLoadout);
            profile.ActiveLoadoutId = tempLoadout.Id;
            profile.SyncActiveLoadoutToSlots();
            SyncLiveWeaponWithLoadout(profile, notify: false, clearManualLock: true);
            ApexFluxWeaponProfileStore.Default.Save(profile);
            ApexFluxRuntime.PushLiveWeaponProfilePreview(profile);

            var gameScheme = cfg.ApexFluxTriggerScheme;
            var gameLeft = cfg.ApexFluxCustomLeftTriggerRole;
            var gameRight = cfg.ApexFluxCustomRightTriggerRole;
            long now = Environment.TickCount64;

            s_calConfirmBack = false;
            s_calReturnToLoadoutMgr = returnToLoadoutMgr;
            s_launchedFromHub = false;
            s_overlayMode = OverlayScreenMode.WeaponCalibration;
            s_weaponCalibrator.StartSequentialLoadoutWizard(
                profile, tempLoadout.WeaponIds, now, gameScheme, gameLeft, gameRight, enterDoneScreenAtEnd: true);
            ApexFluxRuntime.TriggerOverlayEnterPulse(now);
            RefreshActiveOverlay();
            NotifyWeaponChanged();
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

            if (s_activeConfig?.ApexFluxOverlayWeaponSwapEnabled == true && s_overlayMode == OverlayScreenMode.None)
            {
                ShowTransientToast(
                    s_liveWeaponName,
                    reason ?? "Active Weapon Switched",
                    matched?.BuiltInIconKey ?? ApexFluxGameWeaponProfile.FindBuiltInTemplate(null, newClass).Id,
                    newClass,
                    matched?.CustomIconPath,
                    footerLine: BuildCompactShortcutFooter(includeUnmappedAlerts: false));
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

        public static void TriggerReadyWeaponGroupCycle()
        {
            if (!s_weaponCalibrator.IsActive) return;
            long now = Environment.TickCount64;
            if (s_weaponCalibrator.CycleWeaponGroupInReadyPhase(now))
            {
                ApexFluxRuntime.TriggerWeaponStepPulse(now);
                RefreshActiveOverlay();
                NotifyWeaponChanged();
            }
        }

        public static void TriggerWeaponCycleInLoadout(string reason = "Cycled Weapon in Loadout", DeviceSlotConfig configOverride = null)
        {
            if (s_overlayMode == OverlayScreenMode.WeaponCalibration && s_weaponCalibrator.IsActive)
            {
                TriggerReadyWeaponGroupCycle();
                return;
            }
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
            if (s_activeConfig == null || !IsEngineEnabled || s_overlayMode != OverlayScreenMode.None) return;
            string presetId = s_activeConfig.ApexFluxSelectedPresetId ?? "genre:balanced";
            var profile = ApexFluxWeaponProfileStore.Default.GetOrCreate(presetId);
            if (profile.Loadouts.Count == 0) return;

            ApexFluxWeaponLoadout target;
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
                    favSlotOrZeroToCycle == 0 ? "Cycled Active Weapon Loadout" : $"Favourite Slot ★{favSlotOrZeroToCycle}",
                    firstW?.BuiltInIconKey ?? "base-lw",
                    firstW?.Category ?? ApexFluxWeaponClass.Light,
                    firstW?.CustomIconPath,
                    footerLine: BuildCompactShortcutFooter(includeUnmappedAlerts: false));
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
                FinishCalibrationAndPersist(savedProfile);
            }
            else
            {
                ApexFluxRuntime.TriggerWeaponStepPulse(now);
                RefreshActiveOverlay();
                NotifyWeaponChanged();
            }
        }

        public static void TriggerWeaponContextMode()
        {
            if (!s_weaponCalibrator.IsActive) return;
            long now = Environment.TickCount64;
            if (s_weaponCalibrator.TriggerContextModeAction(now, out _))
            {
                var preview = s_weaponCalibrator.GetWorkingProfileSnapshot();
                if (preview != null)
                    ApexFluxRuntime.PushLiveWeaponProfilePreview(preview);
                ApexFluxRuntime.TriggerWeaponStepPulse(now);
                RefreshActiveOverlay();
                NotifyWeaponChanged();
            }
        }

        public static void SkipWeaponStep()
        {
            if (!s_weaponCalibrator.IsActive) return;
            long now = Environment.TickCount64;
            bool finished = s_weaponCalibrator.SkipCurrentStep(now, out var savedProfile);
            if (finished)
            {
                FinishCalibrationAndPersist(savedProfile);
            }
            else
            {
                ApexFluxRuntime.TriggerWeaponStepPulse(now);
                RefreshActiveOverlay();
                NotifyWeaponChanged();
            }
        }

        public static void AbortWeaponCalibration()
        {
            long now = Environment.TickCount64;
            if (s_weaponCalibrator.IsActive)
                s_weaponCalibrator.StopAndCancel();
            if (s_preCalibrationBackupProfile != null)
            {
                ApexFluxWeaponProfileStore.Default.Save(s_preCalibrationBackupProfile);
                ApexFluxRuntime.PushLiveWeaponProfilePreview(s_preCalibrationBackupProfile);
                s_preCalibrationBackupProfile = null;
            }
            s_calConfirmBack = false;
            s_calReturnToLoadoutMgr = false;
            s_launchedFromHub = false;
            s_overlayMode = OverlayScreenMode.None;
            LatchAllGameplayBindings();
            ApexFluxRuntime.TriggerAbortPulse(now);
            ShowTransientToast(
                "Weapon Calibration Aborted",
                "Unsaved changes discarded & previous state restored.",
                durationOverrideMs: 1100,
                screenHeader: "Weapon Calibration",
                screenHeaderGlyph: "\uE768");
            NotifyWeaponChanged();
        }

        public static void StopWeaponCalibration()
        {
            if (!s_weaponCalibrator.IsActive) return;
            var partial = s_weaponCalibrator.StopAndCancel();
            FinishCalibrationAndPersist(partial, returnToReady: false);
        }

        // ── Overlay Hub Menu / Loadout Manager / Swap Rules Opening ─────────────────

        private static void LatchAllGameplayBindings()
        {
            for (int i = 0; i < s_bindings.Length; i++)
            {
                var b = s_bindings[i];
                bool keyDown = b.Key.HasValue && IsHotkeyDown(b.Key.Value);
                b.WasDown = b.PadDown || keyDown;
                b.HoldFired = true;
            }
        }

        private static void ReturnToHubMenu()
        {
            s_launchedFromHub = false;
            s_calConfirmBack = false;
            s_calReturnToLoadoutMgr = false;
            s_srCapturingCombo = false;
            s_swapComboCapturer.Cancel();
            s_lmWorking = null;
            s_lmBackup = null;
            s_srWorking = null;
            s_srBackup = null;
            s_srEditingIsNewUntouched = false;
            s_overlayMode = OverlayScreenMode.HubMenu;
            s_hubCheatSheetOpen = false;
            ApexFluxRuntime.TriggerWeaponStepPulse(Environment.TickCount64);
            RefreshActiveOverlay();
            NotifyWeaponChanged();
        }

        private static void OpenOverlayHub()
        {
            if (s_activeConfig == null || !IsEngineEnabled) return;
            if (s_overlayMode == OverlayScreenMode.HubMenu)
            {
                CloseInteractiveOverlay();
                return;
            }
            s_toastUntilMs = 0;
            s_overlayGuideShowing = false;
            s_launchedFromHub = false;
            s_hubCursor = 0;
            s_hubCheatSheetOpen = false;
            s_overlayMode = OverlayScreenMode.HubMenu;
            ApexFluxRuntime.TriggerOverlayEnterPulse(Environment.TickCount64);
            RefreshActiveOverlay();
        }

        private static void OpenLoadoutManagerOverlay(bool fromHub = false)
        {
            if (s_activeConfig == null || !IsEngineEnabled) return;
            string presetId = s_activeConfig.ApexFluxSelectedPresetId ?? "genre:balanced";
            var profile = ApexFluxWeaponProfileStore.Default.GetOrCreate(presetId);
            s_toastUntilMs = 0;
            s_overlayGuideShowing = false;
            s_launchedFromHub = fromHub;
            s_lmPresetId = presetId;
            s_lmWorking = profile.Clone();
            s_lmBackup = profile.Clone();
            s_lmDirty = false;
            s_lmReordering = false;
            s_lmView = LoadoutMgrView.LoadoutPicker;
            int activeIdx = s_lmWorking.Loadouts.FindIndex(l =>
                string.Equals(l.Id, s_lmWorking.ActiveLoadoutId, StringComparison.OrdinalIgnoreCase));
            s_lmLoadoutCursor = activeIdx >= 0 ? activeIdx : 0;
            s_overlayMode = OverlayScreenMode.LoadoutManager;
            ApexFluxRuntime.TriggerOverlayEnterPulse(Environment.TickCount64);
            RefreshActiveOverlay();
        }

        private static void OpenSwapRulesOverlay(bool fromHub = false)
        {
            if (s_activeConfig == null || !IsEngineEnabled) return;
            string presetId = s_activeConfig.ApexFluxSelectedPresetId ?? "genre:balanced";
            var profile = ApexFluxWeaponProfileStore.Default.GetOrCreate(presetId);
            s_toastUntilMs = 0;
            s_overlayGuideShowing = false;
            s_launchedFromHub = fromHub;
            s_srPresetId = presetId;
            s_srWorking = profile.Clone();
            s_srBackup = profile.Clone();
            s_srDirty = false;
            s_srEditingIsNewUntouched = false;
            s_srCapturingCombo = false;
            s_srView = SwapRulesView.RuleList;
            s_srRuleCursor = 0;
            s_overlayMode = OverlayScreenMode.SwapRules;
            ApexFluxRuntime.TriggerOverlayEnterPulse(Environment.TickCount64);
            RefreshActiveOverlay();
        }

        private static void CloseInteractiveOverlay()
        {
            s_overlayMode = OverlayScreenMode.None;
            s_calConfirmBack = false;
            s_calReturnToLoadoutMgr = false;
            s_launchedFromHub = false;
            s_srCapturingCombo = false;
            s_srEditingIsNewUntouched = false;
            s_swapComboCapturer.Cancel();
            LatchAllGameplayBindings();
            HideOverlay();
            NotifyWeaponChanged();
        }

        private static void GlobalAbortCurrentOverlay()
        {
            long now = Environment.TickCount64;
            s_launchedFromHub = false;
            if (s_overlayMode == OverlayScreenMode.WeaponCalibration)
            {
                AbortWeaponCalibration();
                return;
            }
            if (s_overlayMode == OverlayScreenMode.ProfileCalibration && s_calibrator.IsRecording)
            {
                TogglePass(s_activeConfig);
                return;
            }
            if (s_overlayMode == OverlayScreenMode.LoadoutManager)
            {
                if (s_lmBackup != null)
                {
                    ApexFluxWeaponProfileStore.Default.Save(s_lmBackup);
                    ApexFluxRuntime.PushLiveWeaponProfilePreview(s_lmBackup);
                }
                s_lmWorking = null;
                s_lmBackup = null;
                s_overlayMode = OverlayScreenMode.None;
                LatchAllGameplayBindings();
                ApexFluxRuntime.TriggerAbortPulse(now);
                ShowTransientToast(
                    "Loadout Management Cancelled",
                    "Unsaved edits discarded.",
                    durationOverrideMs: 1100,
                    screenHeader: "Loadout Management",
                    screenHeaderGlyph: "\uE8F1");
                NotifyWeaponChanged();
                return;
            }
            if (s_overlayMode == OverlayScreenMode.SwapRules)
            {
                s_swapComboCapturer.Cancel();
                s_srCapturingCombo = false;
                if (s_srBackup != null)
                {
                    ApexFluxWeaponProfileStore.Default.Save(s_srBackup);
                    ApexFluxRuntime.PushLiveWeaponProfilePreview(s_srBackup);
                }
                s_srWorking = null;
                s_srBackup = null;
                s_srEditingIsNewUntouched = false;
                s_overlayMode = OverlayScreenMode.None;
                LatchAllGameplayBindings();
                ApexFluxRuntime.TriggerAbortPulse(now);
                ShowTransientToast(
                    "Weapon Swap Rules Cancelled",
                    "Unsaved changes discarded.",
                    durationOverrideMs: 1100,
                    screenHeader: "Weapon Swap Rules",
                    screenHeaderGlyph: "\uE895");
                NotifyWeaponChanged();
                return;
            }
            if (s_overlayMode == OverlayScreenMode.HubMenu)
            {
                ApexFluxRuntime.TriggerWeaponStepPulse(now);
                CloseInteractiveOverlay();
            }
        }

        private static void SaveAndExitCurrentOverlay()
        {
            long now = Environment.TickCount64;
            if (s_overlayMode == OverlayScreenMode.WeaponCalibration)
            {
                bool onReadyScreen = s_weaponCalibrator.CurrentPhase == ApexFluxWeaponCalPhase.ReadyForWeapon;
                if (s_weaponCalibrator.SaveAndExitEarly(now, out var saved))
                {
                    FinishCalibrationAndPersist(saved, returnToReady: !onReadyScreen);
                }
                return;
            }
            if (s_overlayMode == OverlayScreenMode.LoadoutManager && s_lmWorking != null)
            {
                if (s_lmView != LoadoutMgrView.LoadoutPicker)
                {
                    s_lmWorking.SyncActiveLoadoutToSlots();
                    ApexFluxWeaponProfileStore.Default.Save(s_lmWorking);
                    ApexFluxRuntime.PushLiveWeaponProfilePreview(s_lmWorking);
                    SyncLiveWeaponWithLoadout(s_lmWorking, notify: false, clearManualLock: true);
                    s_lmBackup = s_lmWorking.Clone();
                    s_lmDirty = false;
                    s_lmReordering = false;
                    s_lmView = (s_lmView == LoadoutMgrView.SlotBrowser || s_lmView == LoadoutMgrView.ConfirmBack)
                        ? LoadoutMgrView.LoadoutPicker
                        : LoadoutMgrView.SlotBrowser;
                    ApexFluxRuntime.TriggerConfirmSavePulse(now);
                    RefreshActiveOverlay();
                    ShowOverlayBanner("✓ Loadout saved");
                    NotifyWeaponChanged();
                    return;
                }
                s_lmWorking.SyncActiveLoadoutToSlots();
                ApexFluxWeaponProfileStore.Default.Save(s_lmWorking);
                ApexFluxRuntime.PushLiveWeaponProfilePreview(s_lmWorking);
                SyncLiveWeaponWithLoadout(s_lmWorking, notify: false, clearManualLock: true);
                s_lmWorking = null;
                s_lmBackup = null;
                s_lmDirty = false;
                s_launchedFromHub = false;
                s_overlayMode = OverlayScreenMode.None;
                LatchAllGameplayBindings();
                ApexFluxRuntime.TriggerConfirmSavePulse(now);
                HideOverlay();
                NotifyWeaponChanged();
                return;
            }
            if (s_overlayMode == OverlayScreenMode.SwapRules && s_srWorking != null)
            {
                s_srCapturingCombo = false;
                s_swapComboCapturer.Cancel();
                if (s_srView != SwapRulesView.RuleList)
                {
                    if (s_srEditingIsNewUntouched)
                    {
                        s_srWorking.SwapRules.RemoveAll(x => string.Equals(x.Id, s_srEditingRuleId, StringComparison.OrdinalIgnoreCase));
                        s_srEditingIsNewUntouched = false;
                        s_srRuleCursor = Math.Clamp(s_srRuleCursor, 0, s_srWorking.SwapRules.Count);
                        s_srView = SwapRulesView.RuleList;
                        RefreshActiveOverlay();
                        return;
                    }
                    ApexFluxWeaponProfileStore.Default.Save(s_srWorking);
                    ApexFluxRuntime.PushLiveWeaponProfilePreview(s_srWorking);
                    s_srBackup = s_srWorking.Clone();
                    s_srDirty = false;
                    s_srEditingIsNewUntouched = false;
                    s_srView = SwapRulesView.RuleList;
                    ApexFluxRuntime.TriggerConfirmSavePulse(now);
                    RefreshActiveOverlay();
                    ShowOverlayBanner("✓ Swap rule saved");
                    NotifyWeaponChanged();
                    return;
                }
                ApexFluxWeaponProfileStore.Default.Save(s_srWorking);
                ApexFluxRuntime.PushLiveWeaponProfilePreview(s_srWorking);
                s_srWorking = null;
                s_srBackup = null;
                s_srDirty = false;
                s_srEditingIsNewUntouched = false;
                s_launchedFromHub = false;
                s_overlayMode = OverlayScreenMode.None;
                LatchAllGameplayBindings();
                ApexFluxRuntime.TriggerConfirmSavePulse(now);
                HideOverlay();
                NotifyWeaponChanged();
            }
        }

        // ── Unified 4-Paddle Router Inside Any Active Overlay ───────────────────────

        private static void HandleOverlayControl(OverlayPaddleControl ctrl, bool isHold)
        {
            if (s_overlayMode == OverlayScreenMode.None) return;

            if (isHold)
            {
                if (ctrl == OverlayPaddleControl.R2)
                {
                    GlobalAbortCurrentOverlay();
                    return;
                }
                if (ctrl == OverlayPaddleControl.L1 && s_overlayMode == OverlayScreenMode.HubMenu)
                {
                    if (!s_hubCheatSheetOpen)
                    {
                        ApexFluxRuntime.TriggerWeaponStepPulse(Environment.TickCount64);
                        CloseInteractiveOverlay();
                    }
                    return;
                }
                if (ctrl == OverlayPaddleControl.R1)
                {
                    SaveAndExitCurrentOverlay();
                    return;
                }
                if (ctrl == OverlayPaddleControl.L2)
                {
                    if (s_overlayMode == OverlayScreenMode.HubMenu)
                    {
                        if (s_hubCheatSheetOpen)
                        {
                            s_hubCheatSheetOpen = false;
                            ApexFluxRuntime.TriggerWeaponStepPulse(Environment.TickCount64);
                            RefreshActiveOverlay();
                        }
                        else
                        {
                            ApexFluxRuntime.TriggerWeaponStepPulse(Environment.TickCount64);
                            CloseInteractiveOverlay();
                        }
                        return;
                    }
                    if (s_overlayMode == OverlayScreenMode.LoadoutManager)
                    {
                        if (s_lmView == LoadoutMgrView.ConfirmBack)
                        {
                            s_lmView = LoadoutMgrView.SlotBrowser;
                            RefreshActiveOverlay();
                            return;
                        }
                        if (s_lmView == LoadoutMgrView.SlotActionPicker
                            || s_lmView == LoadoutMgrView.AddSlotPicker
                            || s_lmView == LoadoutMgrView.ExistingWeaponPicker)
                        {
                            s_lmView = LoadoutMgrView.SlotBrowser;
                            ApexFluxRuntime.TriggerWeaponStepPulse(Environment.TickCount64);
                            RefreshActiveOverlay();
                            return;
                        }
                        if (s_lmView == LoadoutMgrView.SlotBrowser)
                        {
                            if (s_lmDirty) { s_confirmCursor = 0; s_lmView = LoadoutMgrView.ConfirmBack; }
                            else { s_lmView = LoadoutMgrView.LoadoutPicker; s_lmReordering = false; }
                            RefreshActiveOverlay();
                            return;
                        }
                        if (s_lmView == LoadoutMgrView.LoadoutPicker)
                        {
                            if (s_lmDirty && s_lmWorking != null)
                            {
                                s_lmWorking.SyncActiveLoadoutToSlots();
                                ApexFluxWeaponProfileStore.Default.Save(s_lmWorking);
                            }
                            else if (s_lmBackup != null)
                            {
                                ApexFluxWeaponProfileStore.Default.Save(s_lmBackup);
                            }
                            ReturnToHubMenu();
                            return;
                        }
                    }
                    if (s_overlayMode == OverlayScreenMode.SwapRules)
                    {
                        if (s_srView == SwapRulesView.ConfirmBack)
                        {
                            s_srView = SwapRulesView.RuleEditor;
                            RefreshActiveOverlay();
                            return;
                        }
                        if (s_srView == SwapRulesView.RuleEditor)
                        {
                            if (s_srEditingIsNewUntouched)
                            {
                                s_srWorking?.SwapRules.RemoveAll(x => string.Equals(x.Id, s_srEditingRuleId, StringComparison.OrdinalIgnoreCase));
                                s_srEditingIsNewUntouched = false;
                                if (s_srWorking != null) s_srRuleCursor = Math.Clamp(s_srRuleCursor, 0, s_srWorking.SwapRules.Count);
                                s_srView = SwapRulesView.RuleList;
                            }
                            else if (s_srDirty) { s_confirmCursor = 0; s_srView = SwapRulesView.ConfirmBack; }
                            else { s_srView = SwapRulesView.RuleList; }
                            RefreshActiveOverlay();
                            return;
                        }
                        if (s_srView == SwapRulesView.RuleList)
                        {
                            if (s_srBackup != null)
                                ApexFluxWeaponProfileStore.Default.Save(s_srBackup);
                            ReturnToHubMenu();
                            return;
                        }
                    }
                    if (s_overlayMode == OverlayScreenMode.WeaponCalibration)
                    {
                        if (s_calConfirmBack)
                        {
                            s_calConfirmBack = false;
                            RefreshActiveOverlay();
                            return;
                        }
                        if (s_weaponCalibrator.IsActive && s_weaponCalibrator.CurrentPhase != ApexFluxWeaponCalPhase.ReadyForWeapon)
                        {
                            long now = Environment.TickCount64;
                            if (s_weaponCalibrator.StepBack(now, forceDiscard: false, out bool needsConfirm, out _))
                            {
                                ApexFluxRuntime.TriggerWeaponStepPulse(now);
                                RefreshActiveOverlay();
                                NotifyWeaponChanged();
                                return;
                            }
                            if (needsConfirm)
                            {
                                s_confirmCursor = 0;
                                s_calConfirmBack = true;
                                RefreshActiveOverlay();
                                return;
                            }
                        }
                        if (s_weaponCalibrator.IsActive)
                            s_weaponCalibrator.StopAndCancel();
                        if (s_calReturnToLoadoutMgr && s_lmWorking != null)
                        {
                            s_calReturnToLoadoutMgr = false;
                            s_overlayMode = OverlayScreenMode.LoadoutManager;
                            s_lmView = LoadoutMgrView.SlotBrowser;
                            ApexFluxRuntime.TriggerWeaponStepPulse(Environment.TickCount64);
                            RefreshActiveOverlay();
                            return;
                        }
                        if (s_preCalibrationBackupProfile != null)
                        {
                            ApexFluxWeaponProfileStore.Default.Save(s_preCalibrationBackupProfile);
                            ApexFluxRuntime.PushLiveWeaponProfilePreview(s_preCalibrationBackupProfile);
                            s_preCalibrationBackupProfile = null;
                        }
                        ReturnToHubMenu();
                        return;
                    }
                    if (s_overlayMode == OverlayScreenMode.ProfileCalibration && s_calibrator.IsRecording)
                    {
                        s_calibrator.StopPass(Environment.TickCount64);
                        StatusChanged?.Invoke();
                        ReturnToHubMenu();
                        return;
                    }
                    return;
                }
                return;
            }

            // Short taps
            switch (s_overlayMode)
            {
                case OverlayScreenMode.HubMenu:
                    HandleHubTap(ctrl);
                    break;
                case OverlayScreenMode.LoadoutManager:
                    HandleLoadoutMgrTap(ctrl);
                    break;
                case OverlayScreenMode.SwapRules:
                    HandleSwapRulesTap(ctrl);
                    break;
                case OverlayScreenMode.WeaponCalibration:
                    HandleWeaponCalTap(ctrl);
                    break;
                case OverlayScreenMode.ProfileCalibration:
                    if (ctrl == OverlayPaddleControl.R1)
                        TogglePass(s_activeConfig);
                    else if (ctrl == OverlayPaddleControl.L2)
                        GlobalAbortCurrentOverlay();
                    break;
            }
        }

        private static void HandleHubTap(OverlayPaddleControl ctrl)
        {
            const int hubCount = 5;
            if (s_hubCheatSheetOpen)
            {
                return;
            }

            if (ctrl == OverlayPaddleControl.L2)
            {
                s_hubCursor = (s_hubCursor - 1 + hubCount) % hubCount;
                RefreshActiveOverlay();
            }
            else if (ctrl == OverlayPaddleControl.R2)
            {
                s_hubCursor = (s_hubCursor + 1) % hubCount;
                RefreshActiveOverlay();
            }
            else if (ctrl == OverlayPaddleControl.R1)
            {
                switch (s_hubCursor)
                {
                    case 0: OpenLoadoutManagerOverlay(fromHub: true); break;
                    case 1:
                        if (s_activeConfig != null)
                        {
                            StartWeaponWizard(s_activeConfig, s_activeConfig.ApexFluxSelectedWeaponClass, s_activeConfig.ApexFluxSelectedNamedWeaponId, invokedFromInGameShortcut: true);
                            s_launchedFromHub = true;
                            RefreshActiveOverlay();
                        }
                        break;
                    case 2: OpenSwapRulesOverlay(fromHub: true); break;
                    case 3:
                        if (s_activeConfig != null)
                        {
                            TogglePass(s_activeConfig);
                            s_launchedFromHub = true;
                            RefreshActiveOverlay();
                        }
                        break;
                    case 4:
                        s_hubCheatSheetOpen = true;
                        RefreshActiveOverlay();
                        break;
                }
            }
        }

        private static void HandleLoadoutMgrTap(OverlayPaddleControl ctrl)
        {
            if (s_lmWorking == null) return;
            long now = Environment.TickCount64;

            switch (s_lmView)
            {
                case LoadoutMgrView.LoadoutPicker:
                {
                    int total = s_lmWorking.Loadouts.Count + 1; // + [+ Create New Loadout]
                    if (ctrl == OverlayPaddleControl.L2) { s_lmLoadoutCursor = (s_lmLoadoutCursor - 1 + total) % total; RefreshActiveOverlay(); }
                    else if (ctrl == OverlayPaddleControl.R2) { s_lmLoadoutCursor = (s_lmLoadoutCursor + 1) % total; RefreshActiveOverlay(); }
                    else if (ctrl == OverlayPaddleControl.L1) { OpenSwapRulesOverlay(); }
                    else if (ctrl == OverlayPaddleControl.R1)
                    {
                        if (s_lmLoadoutCursor >= s_lmWorking.Loadouts.Count)
                        {
                            CreateTempLoadoutAndStartCalibration(s_lmWorking, returnToLoadoutMgr: false);
                        }
                        else
                        {
                            var picked = s_lmWorking.Loadouts[s_lmLoadoutCursor];
                            picked.EnsureWeaponIdsMigrated();
                            s_lmOpenLoadoutId = picked.Id;
                            s_lmWorking.ActiveLoadoutId = picked.Id;
                            s_lmWorking.SyncActiveLoadoutToSlots();
                            s_lmSlotCursor = 0;
                            s_lmReordering = false;
                            s_lmView = LoadoutMgrView.SlotBrowser;
                            if (s_activeConfig != null && !s_activeConfig.ApexFluxSeenLoadoutManagerTip)
                            {
                                s_activeConfig.ApexFluxSeenLoadoutManagerTip = true;
                            }
                            ApexFluxRuntime.TriggerWeaponStepPulse(now);
                            RefreshActiveOverlay();
                        }
                    }
                    break;
                }

                case LoadoutMgrView.SlotBrowser:
                {
                    var loadout = s_lmWorking.Loadouts.Find(l => string.Equals(l.Id, s_lmOpenLoadoutId, StringComparison.OrdinalIgnoreCase));
                    if (loadout == null) { s_lmView = LoadoutMgrView.LoadoutPicker; RefreshActiveOverlay(); return; }
                    loadout.EnsureWeaponIdsMigrated();
                    int slotCount = loadout.WeaponIds.Count;
                    int totalPills = slotCount + 1; // + [+ Add Weapon]

                    if (ctrl == OverlayPaddleControl.L1)
                    {
                        if (s_lmSlotCursor < slotCount)
                        {
                            s_lmReordering = !s_lmReordering;
                            ApexFluxRuntime.TriggerWeaponStepPulse(now);
                            RefreshActiveOverlay();
                        }
                        return;
                    }

                    if (s_lmReordering && s_lmSlotCursor < slotCount)
                    {
                        if (ctrl == OverlayPaddleControl.L2 && s_lmSlotCursor > 0)
                        {
                            (loadout.WeaponIds[s_lmSlotCursor], loadout.WeaponIds[s_lmSlotCursor - 1]) =
                                (loadout.WeaponIds[s_lmSlotCursor - 1], loadout.WeaponIds[s_lmSlotCursor]);
                            s_lmSlotCursor--;
                            s_lmDirty = true;
                            RefreshActiveOverlay();
                        }
                        else if (ctrl == OverlayPaddleControl.R2 && s_lmSlotCursor + 1 < slotCount)
                        {
                            (loadout.WeaponIds[s_lmSlotCursor], loadout.WeaponIds[s_lmSlotCursor + 1]) =
                                (loadout.WeaponIds[s_lmSlotCursor + 1], loadout.WeaponIds[s_lmSlotCursor]);
                            s_lmSlotCursor++;
                            s_lmDirty = true;
                            RefreshActiveOverlay();
                        }
                        else if (ctrl == OverlayPaddleControl.R1)
                        {
                            s_lmReordering = false;
                            RefreshActiveOverlay();
                        }
                        return;
                    }

                    if (ctrl == OverlayPaddleControl.L2) { s_lmSlotCursor = (s_lmSlotCursor - 1 + totalPills) % totalPills; RefreshActiveOverlay(); }
                    else if (ctrl == OverlayPaddleControl.R2) { s_lmSlotCursor = (s_lmSlotCursor + 1) % totalPills; RefreshActiveOverlay(); }
                    else if (ctrl == OverlayPaddleControl.R1)
                    {
                        s_lmActionCursor = 0;
                        s_lmView = s_lmSlotCursor < slotCount ? LoadoutMgrView.SlotActionPicker : LoadoutMgrView.AddSlotPicker;
                        ApexFluxRuntime.TriggerWeaponStepPulse(now);
                        RefreshActiveOverlay();
                    }
                    break;
                }

                case LoadoutMgrView.SlotActionPicker:
                {
                    const int actCount = 4; // Recalibrate, Replace Existing, Replace w/ New & Cal, Remove Slot
                    if (ctrl == OverlayPaddleControl.L1) { s_lmView = LoadoutMgrView.SlotBrowser; RefreshActiveOverlay(); }
                    else if (ctrl == OverlayPaddleControl.L2) { s_lmActionCursor = (s_lmActionCursor - 1 + actCount) % actCount; RefreshActiveOverlay(); }
                    else if (ctrl == OverlayPaddleControl.R2) { s_lmActionCursor = (s_lmActionCursor + 1) % actCount; RefreshActiveOverlay(); }
                    else if (ctrl == OverlayPaddleControl.R1)
                    {
                        var loadout = s_lmWorking.Loadouts.Find(l => string.Equals(l.Id, s_lmOpenLoadoutId, StringComparison.OrdinalIgnoreCase));
                        if (loadout == null || s_lmSlotCursor >= loadout.WeaponIds.Count) { s_lmView = LoadoutMgrView.SlotBrowser; RefreshActiveOverlay(); return; }
                        string wid = loadout.WeaponIds[s_lmSlotCursor];
                        var slotW = s_lmWorking.FindNamedWeapon(wid);

                        if (s_lmActionCursor == 0) // Recalibrate Current
                        {
                            LaunchWeaponCalFromLoadoutManager(slotW, replaceInSlotIndex: s_lmSlotCursor, spawnNewTemp: slotW?.IsBuiltInBase == true);
                        }
                        else if (s_lmActionCursor == 1) // Replace with Existing
                        {
                            BuildExistingChoicesForGame(s_lmWorking);
                            s_lmExistingReplaceMode = true;
                            s_lmExistingCursor = 0;
                            s_lmView = LoadoutMgrView.ExistingWeaponPicker;
                            RefreshActiveOverlay();
                        }
                        else if (s_lmActionCursor == 2) // Replace with New & Calibrate
                        {
                            LaunchWeaponCalFromLoadoutManager(slotW, replaceInSlotIndex: s_lmSlotCursor, spawnNewTemp: true);
                        }
                        else if (s_lmActionCursor == 3) // Remove Slot
                        {
                            loadout.WeaponIds.RemoveAt(s_lmSlotCursor);
                            s_lmSlotCursor = Math.Clamp(s_lmSlotCursor, 0, loadout.WeaponIds.Count);
                            s_lmDirty = true;
                            s_lmView = LoadoutMgrView.SlotBrowser;
                            RefreshActiveOverlay();
                        }
                    }
                    break;
                }

                case LoadoutMgrView.AddSlotPicker:
                {
                    if (ctrl == OverlayPaddleControl.L1) { s_lmView = LoadoutMgrView.SlotBrowser; RefreshActiveOverlay(); }
                    else if (ctrl == OverlayPaddleControl.L2 || ctrl == OverlayPaddleControl.R2)
                    {
                        s_lmActionCursor = (s_lmActionCursor + 1) % 2;
                        RefreshActiveOverlay();
                    }
                    else if (ctrl == OverlayPaddleControl.R1)
                    {
                        if (s_lmActionCursor == 0) // Add Existing
                        {
                            BuildExistingChoicesForGame(s_lmWorking);
                            s_lmExistingReplaceMode = false;
                            s_lmExistingCursor = 0;
                            s_lmView = LoadoutMgrView.ExistingWeaponPicker;
                            RefreshActiveOverlay();
                        }
                        else // Add New & Calibrate
                        {
                            LaunchWeaponCalFromLoadoutManager(null, replaceInSlotIndex: -1, spawnNewTemp: true);
                        }
                    }
                    break;
                }

                case LoadoutMgrView.ExistingWeaponPicker:
                {
                    if (ctrl == OverlayPaddleControl.L1 || s_lmExistingChoices.Count == 0)
                    {
                        s_lmView = LoadoutMgrView.SlotBrowser;
                        RefreshActiveOverlay();
                        return;
                    }
                    int total = s_lmExistingChoices.Count;
                    if (ctrl == OverlayPaddleControl.L2) { s_lmExistingCursor = (s_lmExistingCursor - 1 + total) % total; RefreshActiveOverlay(); }
                    else if (ctrl == OverlayPaddleControl.R2) { s_lmExistingCursor = (s_lmExistingCursor + 1) % total; RefreshActiveOverlay(); }
                    else if (ctrl == OverlayPaddleControl.R1)
                    {
                        var picked = s_lmExistingChoices[s_lmExistingCursor];
                        var loadout = s_lmWorking.Loadouts.Find(l => string.Equals(l.Id, s_lmOpenLoadoutId, StringComparison.OrdinalIgnoreCase));
                        if (loadout != null)
                        {
                            if (s_lmExistingReplaceMode && s_lmSlotCursor < loadout.WeaponIds.Count)
                                loadout.WeaponIds[s_lmSlotCursor] = picked.Id;
                            else
                                loadout.WeaponIds.Add(picked.Id);
                            s_lmDirty = true;
                        }
                        s_lmView = LoadoutMgrView.SlotBrowser;
                        ApexFluxRuntime.TriggerWeaponStepPulse(now);
                        RefreshActiveOverlay();
                    }
                    break;
                }

                case LoadoutMgrView.ConfirmBack:
                {
                    if (ctrl == OverlayPaddleControl.L2) { s_confirmCursor = (s_confirmCursor + 2) % 3; RefreshActiveOverlay(); }
                    else if (ctrl == OverlayPaddleControl.R2) { s_confirmCursor = (s_confirmCursor + 1) % 3; RefreshActiveOverlay(); }
                    else if (ctrl == OverlayPaddleControl.R1)
                    {
                        if (s_confirmCursor == 0)
                        {
                            s_lmWorking.SyncActiveLoadoutToSlots();
                            ApexFluxWeaponProfileStore.Default.Save(s_lmWorking);
                            s_lmBackup = s_lmWorking.Clone();
                            s_lmDirty = false;
                            s_lmView = LoadoutMgrView.LoadoutPicker;
                            ApexFluxRuntime.TriggerConfirmSavePulse(now);
                            RefreshActiveOverlay();
                            ShowOverlayBanner("✓ Loadout saved");
                            return;
                        }
                        else if (s_confirmCursor == 1)
                        {
                            s_lmWorking = s_lmBackup.Clone();
                            s_lmDirty = false;
                            s_lmView = LoadoutMgrView.LoadoutPicker;
                            ApexFluxRuntime.TriggerAbortPulse(now);
                        }
                        else
                        {
                            s_lmView = LoadoutMgrView.SlotBrowser;
                        }
                        RefreshActiveOverlay();
                    }
                    break;
                }
            }
        }

        private static void BuildExistingChoicesForGame(ApexFluxGameWeaponProfile profile)
        {
            s_lmExistingChoices = profile.NamedWeapons
                .Where(w => w != null)
                .OrderBy(w => w.IsBuiltInBase ? 1 : 0)
                .ThenBy(w => w.Category)
                .ThenBy(w => w.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static void LaunchWeaponCalFromLoadoutManager(ApexFluxNamedWeaponProfile sourceWeapon, int replaceInSlotIndex, bool spawnNewTemp)
        {
            var cfg = s_activeConfig;
            var profile = s_lmWorking;
            if (cfg == null || profile == null) return;
            var loadout = profile.Loadouts.Find(l => string.Equals(l.Id, s_lmOpenLoadoutId, StringComparison.OrdinalIgnoreCase));
            if (loadout == null) return;

            s_weaponCalPresetId = s_lmPresetId;
            s_preCalibrationBackupProfile = s_lmBackup?.Clone() ?? profile.Clone();

            string targetId;
            ApexFluxWeaponClass targetClass;
            if (spawnNewTemp || sourceWeapon == null || sourceWeapon.IsBuiltInBase)
            {
                var tpl = sourceWeapon ?? ApexFluxGameWeaponProfile.FindBuiltInTemplate(null, ApexFluxWeaponClass.Light);
                var clone = CloneAsTempWeapon(profile, tpl, DateTime.Now);
                if (replaceInSlotIndex >= 0 && replaceInSlotIndex < loadout.WeaponIds.Count)
                    loadout.WeaponIds[replaceInSlotIndex] = clone.Id;
                else
                    loadout.WeaponIds.Add(clone.Id);
                targetId = clone.Id;
                targetClass = clone.Category;
            }
            else
            {
                targetId = sourceWeapon.Id;
                targetClass = sourceWeapon.Category;
            }

            profile.ActiveLoadoutId = loadout.Id;
            profile.SyncActiveLoadoutToSlots();

            long now = Environment.TickCount64;
            s_calConfirmBack = false;
            s_calReturnToLoadoutMgr = true;
            s_calSingleMoveMode = false;
            s_overlayMode = OverlayScreenMode.WeaponCalibration;
            s_weaponCalibrator.StartWizard(
                profile, targetClass, includeAmbientStep: false, now, targetId,
                cfg.ApexFluxTriggerScheme, cfg.ApexFluxCustomLeftTriggerRole, cfg.ApexFluxCustomRightTriggerRole,
                startInReadyPhase: true);
            ApexFluxRuntime.TriggerOverlayEnterPulse(now);
            RefreshActiveOverlay();
            NotifyWeaponChanged();
        }

        private static void HandleSwapRulesTap(OverlayPaddleControl ctrl)
        {
            if (s_srWorking == null || s_srCapturingCombo) return;
            long now = Environment.TickCount64;

            switch (s_srView)
            {
                case SwapRulesView.RuleList:
                {
                    int total = s_srWorking.SwapRules.Count + 1; // + [+ Add Rule]
                    if (ctrl == OverlayPaddleControl.L2) { s_srRuleCursor = (s_srRuleCursor - 1 + total) % total; RefreshActiveOverlay(); }
                    else if (ctrl == OverlayPaddleControl.R2) { s_srRuleCursor = (s_srRuleCursor + 1) % total; RefreshActiveOverlay(); }
                    else if (ctrl == OverlayPaddleControl.R1)
                    {
                        if (s_activeConfig != null && !s_activeConfig.ApexFluxSeenSwapRulesTip)
                            s_activeConfig.ApexFluxSeenSwapRulesTip = true;

                        if (s_srRuleCursor >= s_srWorking.SwapRules.Count)
                        {
                            var nr = new ApexFluxWeaponSwapRule
                            {
                                Mode = ApexFluxSwapRuleMode.HoldReleaseTarget,
                                TargetCategory = ApexFluxWeaponClass.BowCrossbow,
                            };
                            s_srWorking.SwapRules.Add(nr);
                            s_srEditingRuleId = nr.Id;
                            s_srEditingIsNewUntouched = true;
                            s_srFieldCursor = 0;
                            s_srView = SwapRulesView.RuleEditor;
                        }
                        else
                        {
                            s_srEditingRuleId = s_srWorking.SwapRules[s_srRuleCursor].Id;
                            s_srEditingIsNewUntouched = false;
                            s_srFieldCursor = 0;
                            s_srView = SwapRulesView.RuleEditor;
                        }
                        RefreshActiveOverlay();
                    }
                    break;
                }

                case SwapRulesView.RuleEditor:
                {
                    var rule = s_srWorking.SwapRules.Find(r => string.Equals(r.Id, s_srEditingRuleId, StringComparison.OrdinalIgnoreCase));
                    if (rule == null) { s_srView = SwapRulesView.RuleList; RefreshActiveOverlay(); return; }
                    // Fields: [0=Combo, 1=Action, 2=Target (only if !Cycle), last=Remove]
                    bool hasTarget = rule.Mode != ApexFluxSwapRuleMode.CycleLoadout;
                    int fieldCount = hasTarget ? 4 : 3;

                    if (ctrl == OverlayPaddleControl.L1)
                    {
                        rule.Mode = (ApexFluxSwapRuleMode)(((int)rule.Mode + 1) % 3);
                        s_srEditingIsNewUntouched = false;
                        s_srDirty = true;
                        if (rule.Mode == ApexFluxSwapRuleMode.CycleLoadout && s_srFieldCursor >= 2)
                            s_srFieldCursor = 1;
                        RefreshActiveOverlay();
                    }
                    else if (ctrl == OverlayPaddleControl.L2) { s_srFieldCursor = (s_srFieldCursor - 1 + fieldCount) % fieldCount; RefreshActiveOverlay(); }
                    else if (ctrl == OverlayPaddleControl.R2) { s_srFieldCursor = (s_srFieldCursor + 1) % fieldCount; RefreshActiveOverlay(); }
                    else if (ctrl == OverlayPaddleControl.R1)
                    {
                        int removeIdx = hasTarget ? 3 : 2;
                        if (s_srFieldCursor == 0)
                        {
                            s_srCapturingCombo = true;
                            s_swapComboCapturer.BeginCapture();
                            RefreshActiveOverlay();
                        }
                        else if (s_srFieldCursor == 1)
                        {
                            rule.Mode = (ApexFluxSwapRuleMode)(((int)rule.Mode + 1) % 3);
                            s_srEditingIsNewUntouched = false;
                            s_srDirty = true;
                            RefreshActiveOverlay();
                        }
                        else if (hasTarget && s_srFieldCursor == 2)
                        {
                            rule.TargetCategory = (ApexFluxWeaponClass)(((int)rule.TargetCategory + 1) % 6);
                            s_srEditingIsNewUntouched = false;
                            s_srDirty = true;
                            RefreshActiveOverlay();
                        }
                        else if (s_srFieldCursor == removeIdx)
                        {
                            s_srWorking.SwapRules.RemoveAll(x => string.Equals(x.Id, rule.Id, StringComparison.OrdinalIgnoreCase));
                            s_srRuleCursor = Math.Clamp(s_srRuleCursor, 0, s_srWorking.SwapRules.Count);
                            if (!s_srEditingIsNewUntouched)
                                s_srDirty = true;
                            s_srEditingIsNewUntouched = false;
                            s_srView = SwapRulesView.RuleList;
                            RefreshActiveOverlay();
                        }
                    }
                    break;
                }

                case SwapRulesView.ConfirmBack:
                {
                    if (ctrl == OverlayPaddleControl.L2) { s_confirmCursor = (s_confirmCursor + 2) % 3; RefreshActiveOverlay(); }
                    else if (ctrl == OverlayPaddleControl.R2) { s_confirmCursor = (s_confirmCursor + 1) % 3; RefreshActiveOverlay(); }
                    else if (ctrl == OverlayPaddleControl.R1)
                    {
                        if (s_confirmCursor == 0)
                        {
                            ApexFluxWeaponProfileStore.Default.Save(s_srWorking);
                            s_srBackup = s_srWorking.Clone();
                            s_srDirty = false;
                            s_srView = SwapRulesView.RuleList;
                            ApexFluxRuntime.TriggerConfirmSavePulse(now);
                            RefreshActiveOverlay();
                            ShowOverlayBanner("✓ Swap rule saved");
                            return;
                        }
                        else if (s_confirmCursor == 1)
                        {
                            s_srWorking = s_srBackup.Clone();
                            s_srDirty = false;
                            s_srView = SwapRulesView.RuleList;
                            ApexFluxRuntime.TriggerAbortPulse(now);
                        }
                        else
                        {
                            s_srView = SwapRulesView.RuleEditor;
                        }
                        RefreshActiveOverlay();
                    }
                    break;
                }
            }
        }

        private static void HandleWeaponCalTap(OverlayPaddleControl ctrl)
        {
            long now = Environment.TickCount64;
            if (!s_weaponCalibrator.IsActive) return;

            if (s_calConfirmBack)
            {
                if (ctrl == OverlayPaddleControl.L2) { s_confirmCursor = (s_confirmCursor + 2) % 3; RefreshActiveOverlay(); }
                else if (ctrl == OverlayPaddleControl.R2) { s_confirmCursor = (s_confirmCursor + 1) % 3; RefreshActiveOverlay(); }
                else if (ctrl == OverlayPaddleControl.R1)
                {
                    s_calConfirmBack = false;
                    if (s_confirmCursor == 0)
                    {
                        var partial = s_weaponCalibrator.GetWorkingProfileSnapshot();
                        if (partial != null) ApexFluxRuntime.PushLiveWeaponProfilePreview(partial);
                        s_weaponCalibrator.StepBack(now, forceDiscard: false, out _, out _);
                        while (s_weaponCalibrator.CurrentPhase == ApexFluxWeaponCalPhase.RecordingMove)
                            if (!s_weaponCalibrator.StepBack(now, forceDiscard: false, out _, out _)) break;
                        RefreshActiveOverlay();
                        ShowOverlayBanner("✓ Weapon edits saved");
                        return;
                    }
                    else if (s_confirmCursor == 1)
                    {
                        s_weaponCalibrator.StepBack(now, forceDiscard: true, out _, out _);
                        ApexFluxRuntime.PushLiveWeaponProfilePreview(s_weaponCalibrator.GetWorkingProfileSnapshot());
                    }
                    RefreshActiveOverlay();
                }
                return;
            }

            var phase = s_weaponCalibrator.CurrentPhase;
            switch (ctrl)
            {
                case OverlayPaddleControl.L1:
                    if (phase == ApexFluxWeaponCalPhase.LoadoutDone)
                    {
                        // + Add Another Weapon in LoadoutDone!
                        var snap = s_weaponCalibrator.GetWorkingProfileSnapshot();
                        if (snap != null)
                        {
                            var activeL = snap.GetActiveLoadout();
                            var tpl = ApexFluxGameWeaponProfile.FindBuiltInTemplate("base-bow", ApexFluxWeaponClass.BowCrossbow);
                            var newW = CloneAsTempWeapon(snap, tpl, DateTime.Now);
                            activeL.WeaponIds.Add(newW.Id);
                            snap.SyncActiveLoadoutToSlots();
                            s_weaponCalibrator.AppendWeaponToSequentialSession(snap, newW.Id, now);
                            ApexFluxRuntime.TriggerWeaponStepPulse(now);
                            RefreshActiveOverlay();
                            NotifyWeaponChanged();
                        }
                    }
                    else
                    {
                        TriggerWeaponContextMode();
                    }
                    break;

                case OverlayPaddleControl.L2:
                    if (s_weaponCalibrator.StepBack(now, forceDiscard: false, out bool needsConfirm, out bool steppedBeforeStart))
                    {
                        ApexFluxRuntime.TriggerWeaponStepPulse(now);
                        RefreshActiveOverlay();
                        NotifyWeaponChanged();
                    }
                    else if (needsConfirm)
                    {
                        s_confirmCursor = 0;
                        s_calConfirmBack = true;
                        RefreshActiveOverlay();
                    }
                    else if (steppedBeforeStart)
                    {
                        if (s_calReturnToLoadoutMgr && s_lmWorking != null)
                        {
                            s_weaponCalibrator.StopAndCancel();
                            s_overlayMode = OverlayScreenMode.LoadoutManager;
                            s_lmView = LoadoutMgrView.SlotBrowser;
                            RefreshActiveOverlay();
                        }
                        else if (phase == ApexFluxWeaponCalPhase.ReadyForWeapon)
                        {
                            s_weaponCalibrator.CycleWeaponTypeInReadyPhase(now, -1);
                            RefreshActiveOverlay();
                        }
                    }
                    break;

                case OverlayPaddleControl.R1:
                    SaveAndAdvanceWeaponStep();
                    break;

                case OverlayPaddleControl.R2:
                    if (phase == ApexFluxWeaponCalPhase.ReadyForWeapon)
                    {
                        if (s_weaponCalibrator.CycleWeaponTypeInReadyPhase(now, +1))
                        {
                            ApexFluxRuntime.TriggerWeaponStepPulse(now);
                            RefreshActiveOverlay();
                            NotifyWeaponChanged();
                        }
                    }
                    else if (phase != ApexFluxWeaponCalPhase.LoadoutDone)
                    {
                        SkipWeaponStep();
                    }
                    break;
            }
        }

        // ── Timer & Main Dispatcher Update ──────────────────────────────────────────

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
                config.HookCalibrationEvents();
                SetHotkey(config.ApexFluxCalibrationHotkey);
                SetWeaponHotkey(config.ApexFluxWeaponCalibrationHotkey);
                SetWeaponSkipHotkey(config.ApexFluxWeaponSkipHotkey);
                SetLoadoutHotkey(0, config.ApexFluxLoadoutCycleHotkey);
                SetLoadoutHotkey(1, config.ApexFluxLoadoutFav1Hotkey);
                SetLoadoutHotkey(2, config.ApexFluxLoadoutFav2Hotkey);
                SetLoadoutHotkey(3, config.ApexFluxLoadoutFav3Hotkey);
                SetLoadoutHotkey(4, config.ApexFluxWeaponCycleHotkey);
                SetLoadoutHotkey(5, config.ApexFluxNewLoadoutHotkey);
                SetLoadoutHotkey(6, config.ApexFluxOverlayHubHotkey);
                SetLoadoutHotkey(7, config.ApexFluxSwapRulesHotkey);
                NotifyShortcutModesChanged(config);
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
                SetHotkey(targetConfig.ApexFluxCalibrationHotkey);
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

                s_overlayMode = OverlayScreenMode.ProfileCalibration;
                s_calibrator.StartPass(now);
                ApexFluxRuntime.TriggerCalibrationPulse(isStop: false, now);
                RefreshActiveOverlay();
            }
            else
            {
                bool wasInOverlay = s_overlayMode == OverlayScreenMode.ProfileCalibration;
                var result = s_calibrator.StopPass(now);
                ApexFluxRuntime.TriggerCalibrationPulse(isStop: true, now);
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

                if (wasInOverlay)
                {
                    ReturnToHubMenu();
                    ShowOverlayBanner(result.HasEnoughData
                        ? $"✓ Game Profile Pass {result.PassCount} applied"
                        : "Game Profile pass stopped (no new peaks)");
                }
                else
                {
                    s_overlayMode = OverlayScreenMode.None;
                    s_launchedFromHub = false;
                    LatchAllGameplayBindings();
                    HideOverlay();
                }
            }
            StatusChanged?.Invoke();
        }

        public static void Reset()
        {
            s_forceFreshFromPass1 = true;
            s_calibrator.Reset();
            if (s_overlayMode == OverlayScreenMode.ProfileCalibration)
                s_overlayMode = OverlayScreenMode.None;
            HideOverlay();
            StatusChanged?.Invoke();
        }

        private static bool IsHotkeyDown(in ApexFluxHotkey hk, bool includeTransitionBit = false)
        {
            bool ctrlDown = (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0;
            bool shiftDown = (GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0;
            bool altDown = (GetAsyncKeyState(VK_MENU) & 0x8000) != 0;
            if (hk.Ctrl != ctrlDown || hk.Shift != shiftDown || hk.Alt != altDown) return false;
            short ks = GetAsyncKeyState(hk.VirtualKey);
            return includeTransitionBit ? (ks & 0x8001) != 0 : (ks & 0x8000) != 0;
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
                        foreach (var b in s_bindings) { b.WasDown = true; b.HoldFired = true; }
                        AssignCapturedShortcut(target, formatted);
                        NotifyWeaponChanged();
                        return;
                    }
                }
                return;
            }

            long nowMs = Environment.TickCount64;
            bool escPressed = (GetAsyncKeyState(VK_ESCAPE) & 0x8001) != 0;
            if (escPressed)
            {
                if (s_overlayMode != OverlayScreenMode.None)
                {
                    GlobalAbortCurrentOverlay();
                    return;
                }
                if (s_overlayGuideShowing)
                {
                    s_toastUntilMs = 0;
                    s_overlayGuideShowing = false;
                    FadeOutOverlay();
                    return;
                }
            }

            // Auto-hide transient toasts ONLY when no interactive overlay is open.
            if (s_toastUntilMs > 0 && s_overlayMode == OverlayScreenMode.None && nowMs >= s_toastUntilMs)
            {
                s_toastUntilMs = 0;
                s_overlayGuideShowing = false;
                FadeOutOverlay();
            }

            // Automatic 4-Paddle Cheat Sheet the first time a game comes into focus after the Tour
            bool gameFocusedNow = ApexFluxRuntime.IsAnyGameForegroundActive;
            if (s_overlayGuideArmed && gameFocusedNow && s_overlayMode == OverlayScreenMode.None && IsEngineEnabled && s_activeConfig != null)
            {
                s_overlayGuideArmed = false;
                var preset = ApexFluxPresets.FindById(s_activeConfig.ApexFluxSelectedPresetId ?? "genre:balanced");
                string presetTitle = preset?.DisplayName
                    ?? ApexFluxCustomPresetStore.Default.FindById(s_activeConfig.ApexFluxSelectedPresetId)?.DisplayName
                    ?? "Balanced (Default)";
                ShowTransientToast(
                    $"ApexFlux Ready — {presetTitle}",
                    $"Trigger Scheme: {s_activeConfig.ApexFluxTriggerScheme}  ·  L1 Top-Left · L2 Bottom-Left · R1 Top-Right · R2 Bottom-Right",
                    builtInIconKey: "base-lw",
                    iconCategory: s_liveWeaponClass,
                    footerChips: new[]
                    {
                        new ApexFluxOverlayFooterChip("\uE711", "Esc or Any Tap: Dismiss", ApexFluxOverlayChipTone.Neutral),
                    },
                    sections: BuildCheatSheetSections(),
                    durationOverrideMs: 12000,
                    screenHeader: "ApexFlux Shortcuts",
                    screenHeaderGlyph: "\uE765");
            }

            // If an interactive overlay is active, route L1/L2/R1/R2 paddles + keyboard fallbacks cleanly!
            if (s_overlayMode != OverlayScreenMode.None)
            {
                if (s_srCapturingCombo) return;

                for (int p = 0; p < 4; p++)
                {
                    bool down = s_overlayPadDown[p];
                    if (down && !s_overlayPadWasDown[p])
                    {
                        s_overlayPadWasDown[p] = true;
                        s_overlayPadStartMs[p] = nowMs;
                        s_overlayPadHoldFired[p] = false;
                    }
                    else if (down && s_overlayPadWasDown[p] && !s_overlayPadHoldFired[p] && (nowMs - s_overlayPadStartMs[p]) >= s_holdThresholdMs)
                    {
                        s_overlayPadHoldFired[p] = true;
                        HandleOverlayControl((OverlayPaddleControl)p, isHold: true);
                        return;
                    }
                    else if (!down && s_overlayPadWasDown[p])
                    {
                        bool fireTap = !s_overlayPadHoldFired[p];
                        s_overlayPadWasDown[p] = false;
                        s_overlayPadHoldFired[p] = false;
                        if (fireTap)
                        {
                            HandleOverlayControl((OverlayPaddleControl)p, isHold: false);
                            return;
                        }
                    }
                }

                // Keyboard fallbacks when paddles aren't used
                var r1Key = s_bindings[(int)ShortcutActionId.WeaponCal].Key;
                bool r1KeyDown = r1Key.HasValue && IsHotkeyDown(r1Key.Value);
                if (r1KeyDown && !s_calKeyR1WasDown) { s_calKeyR1WasDown = true; s_calKeyR1StartMs = nowMs; s_calKeyR1HoldFired = false; }
                else if (r1KeyDown && !s_calKeyR1HoldFired && (nowMs - s_calKeyR1StartMs) >= s_holdThresholdMs)
                { s_calKeyR1HoldFired = true; HandleOverlayControl(OverlayPaddleControl.R1, isHold: true); return; }
                else if (!r1KeyDown && s_calKeyR1WasDown)
                { bool tap = !s_calKeyR1HoldFired; s_calKeyR1WasDown = false; s_calKeyR1HoldFired = false; if (tap) { HandleOverlayControl(OverlayPaddleControl.R1, isHold: false); return; } }

                var l1Key = s_bindings[(int)ShortcutActionId.WeaponMode].Key;
                bool l1KeyDown = l1Key.HasValue && IsHotkeyDown(l1Key.Value);
                if (l1KeyDown && !s_calKeyL1WasDown) { s_calKeyL1WasDown = true; s_calKeyL1StartMs = nowMs; s_calKeyL1HoldFired = false; }
                else if (l1KeyDown && !s_calKeyL1HoldFired && (nowMs - s_calKeyL1StartMs) >= s_holdThresholdMs)
                { s_calKeyL1HoldFired = true; HandleOverlayControl(OverlayPaddleControl.R2, isHold: true); return; } // Ctrl+Shift+F11 Hold aborts safely
                else if (!l1KeyDown && s_calKeyL1WasDown)
                { bool tap = !s_calKeyL1HoldFired; s_calKeyL1WasDown = false; s_calKeyL1HoldFired = false; if (tap) { HandleOverlayControl(OverlayPaddleControl.L1, isHold: false); return; } }

                var l2Key = s_bindings[(int)ShortcutActionId.CycleLoadout].Key;
                bool l2KeyDown = l2Key.HasValue && IsHotkeyDown(l2Key.Value);
                if (l2KeyDown && !s_calKeyL2WasDown) { s_calKeyL2WasDown = true; HandleOverlayControl(OverlayPaddleControl.L2, isHold: false); return; }
                else if (!l2KeyDown) s_calKeyL2WasDown = false;

                var r2Key = s_bindings[(int)ShortcutActionId.CycleWeapon].Key;
                bool r2KeyDown = r2Key.HasValue && IsHotkeyDown(r2Key.Value);
                if (r2KeyDown && !s_calKeyR2WasDown) { s_calKeyR2WasDown = true; HandleOverlayControl(OverlayPaddleControl.R2, isHold: false); return; }
                else if (!r2KeyDown) s_calKeyR2WasDown = false;

                if (s_overlayMode == OverlayScreenMode.ProfileCalibration)
                    RefreshActiveOverlay();
                return;
            }

            // Reset overlay key trackers when idle
            for (int p = 0; p < 4; p++) { s_overlayPadWasDown[p] = s_overlayPadDown[p]; s_overlayPadHoldFired[p] = true; }
            s_calKeyR1WasDown = false;
            s_calKeyL1WasDown = false;
            s_calKeyL2WasDown = false;
            s_calKeyR2WasDown = false;

            // Normal Gameplay Shortcut Router with Tap vs Hold Disambiguation
            static bool CanFireKey(in ApexFluxHotkey hk, bool inGame)
                => inGame || hk.Ctrl || hk.Shift || hk.Alt || (hk.VirtualKey >= 0x7C && hk.VirtualKey <= 0x87);

            bool engineOk = IsEngineEnabled;

            // Build pressed map + check shared bindings cleanly
            for (int i = 0; i < s_bindings.Length; i++)
            {
                var b = s_bindings[i];
                bool keyOk = b.Key.HasValue && CanFireKey(b.Key.Value, gameFocusedNow) && IsHotkeyDown(b.Key.Value);
                bool down = b.PadDown || keyOk;

                if (!engineOk && !s_calibrator.IsRecording)
                {
                    b.WasDown = false;
                    b.HoldFired = false;
                    continue;
                }

                bool sharesWithOppositeMode = false;
                if (!string.IsNullOrEmpty(b.RawText))
                {
                    for (int j = 0; j < s_bindings.Length; j++)
                    {
                        if (j != i && s_bindings[j].IsHold != b.IsHold
                            && string.Equals(s_bindings[j].RawText, b.RawText, StringComparison.OrdinalIgnoreCase))
                        {
                            sharesWithOppositeMode = true;
                            break;
                        }
                    }
                }

                if (down && !b.WasDown)
                {
                    b.WasDown = true;
                    b.DownStartMs = nowMs;
                    b.HoldFired = false;
                    if (!b.IsHold && !sharesWithOppositeMode)
                    {
                        ExecuteGameplayShortcut((ShortcutActionId)i);
                        return;
                    }
                }
                else if (down && b.WasDown && b.IsHold && !b.HoldFired && (nowMs - b.DownStartMs) >= s_holdThresholdMs)
                {
                    b.HoldFired = true;
                    // Also mark any opposite-mode sibling as HoldFired so release won't trigger its Tap!
                    if (!string.IsNullOrEmpty(b.RawText))
                    {
                        for (int j = 0; j < s_bindings.Length; j++)
                            if (string.Equals(s_bindings[j].RawText, b.RawText, StringComparison.OrdinalIgnoreCase))
                                s_bindings[j].HoldFired = true;
                    }
                    ExecuteGameplayShortcut((ShortcutActionId)i);
                    return;
                }
                else if (!down && b.WasDown)
                {
                    bool fireDelayedTap = !b.IsHold && sharesWithOppositeMode && !b.HoldFired;
                    b.WasDown = false;
                    b.HoldFired = false;
                    if (fireDelayedTap)
                    {
                        ExecuteGameplayShortcut((ShortcutActionId)i);
                        return;
                    }
                }
            }
        }

        private static void ExecuteGameplayShortcut(ShortcutActionId id)
        {
            if (s_overlayGuideShowing)
            {
                s_toastUntilMs = 0;
                s_overlayGuideShowing = false;
            }

            switch (id)
            {
                case ShortcutActionId.ProfileCal:
                    TogglePass(s_activeConfig);
                    break;
                case ShortcutActionId.WeaponCal:
                    if (s_activeConfig != null)
                        StartWeaponWizard(s_activeConfig, s_activeConfig.ApexFluxSelectedWeaponClass, s_activeConfig.ApexFluxSelectedNamedWeaponId, invokedFromInGameShortcut: true);
                    break;
                case ShortcutActionId.CycleLoadout:
                    TriggerLoadoutSwitch(0);
                    break;
                case ShortcutActionId.Fav1:
                    TriggerLoadoutSwitch(1);
                    break;
                case ShortcutActionId.Fav2:
                    TriggerLoadoutSwitch(2);
                    break;
                case ShortcutActionId.Fav3:
                    TriggerLoadoutSwitch(3);
                    break;
                case ShortcutActionId.CycleWeapon:
                    TriggerWeaponCycleInLoadout("Cycled Weapon (Shortcut)");
                    break;
                case ShortcutActionId.LoadoutManager:
                    OpenLoadoutManagerOverlay();
                    break;
                case ShortcutActionId.OverlayHub:
                    OpenOverlayHub();
                    break;
                case ShortcutActionId.SwapRules:
                    OpenSwapRulesOverlay();
                    break;
            }
        }

        // ── Unified Overlay Rendering (Hub / Loadout Mgr / Swap Rules / Calibration) ─

        private static void RefreshActiveOverlay()
        {
            double opacity = (s_activeConfig?.ApexFluxOverlayOpacityPercent ?? 90) / 100.0;
            var app = Application.Current;
            if (app == null) return;

            app.Dispatcher.BeginInvoke(() =>
            {
                lock (s_uiGate)
                {
                    if (s_overlayMode == OverlayScreenMode.None)
                    {
                        if (s_toastUntilMs <= 0)
                            FadeOutOverlay();
                        return;
                    }
                    if (s_overlay == null) s_overlay = new ApexFluxCalibrationOverlay();

                    string title = string.Empty;
                    string hint = string.Empty;
                    string screenHeader = null;
                    string screenHeaderGlyph = null;
                    string iconKey = null;
                    ApexFluxWeaponClass iconCat = s_liveWeaponClass;
                    string customIcon = null;
                    List<ApexFluxOverlayPill> pills = null;
                    List<ApexFluxOverlayFooterChip> chips = null;
                    IReadOnlyList<ApexFluxOverlaySection> sections = null;
                    bool recAccent = false;

                    string r1 = ShortcutLabel(ShortcutActionId.WeaponCal, "Paddle R1");
                    string r2 = ShortcutLabel(ShortcutActionId.LoadoutManager, "Paddle R2");
                    string l1 = ShortcutLabel(ShortcutActionId.OverlayHub, "Paddle L1");
                    string l2 = ShortcutLabel(ShortcutActionId.SwapRules, "Paddle L2");
                    string viewKey = null;
                    _ = l1; _ = l2; _ = r1; _ = r2;

                    switch (s_overlayMode)
                    {
                        case OverlayScreenMode.HubMenu:
                        {
                            if (s_hubCheatSheetOpen)
                            {
                                viewKey = "hub:sheet";
                                screenHeader = "ApexFlux Shortcuts";
                                screenHeaderGlyph = "\uE765";
                                title = "Shortcut Guide";
                                hint = "L1: Top-Left · L2: Bottom-Left · R1: Top-Right · R2: Bottom-Right";
                                sections = BuildCheatSheetSections();
                                chips = new List<ApexFluxOverlayFooterChip>
                                {
                                    new("\uE72B", "L2 (Hold): Main Menu", ApexFluxOverlayChipTone.Navigate),
                                    new("\uE711", "R2 (Hold): Close", ApexFluxOverlayChipTone.Danger),
                                };
                                break;
                            }
                            viewKey = "hub";
                            screenHeader = "ApexFlux Main Menu";
                            screenHeaderGlyph = "\uE71D";
                            string[] labels = { "Loadout Management", "Weapon Calibration", "Weapon Swap Rules", "Game Profile Calibration", "ApexFlux Shortcuts" };
                            ApexFluxOverlayChipTone[] tones =
                            {
                                ApexFluxOverlayChipTone.Confirm, ApexFluxOverlayChipTone.Option,
                                ApexFluxOverlayChipTone.Navigate, ApexFluxOverlayChipTone.Option, ApexFluxOverlayChipTone.Neutral,
                            };
                            pills = new List<ApexFluxOverlayPill>(labels.Length);
                            for (int i = 0; i < labels.Length; i++)
                                pills.Add(new ApexFluxOverlayPill(labels[i], IsSelected: i == s_hubCursor, Tone: tones[i]));
                            title = null;
                            hint = "Select an overlay tool for the active game profile.";
                            chips = new List<ApexFluxOverlayFooterChip>
                            {
                                new("\uE8AB", "L2/R2: Prev / Next", ApexFluxOverlayChipTone.Navigate),
                                new("\uE73E", "R1: Open", ApexFluxOverlayChipTone.Confirm),
                                new("\uE711", "L2 (Hold): Close", ApexFluxOverlayChipTone.Danger),
                            };
                            break;
                        }

                        case OverlayScreenMode.LoadoutManager when s_lmWorking != null:
                        {
                            recAccent = true;
                            screenHeader = "Loadout Management";
                            screenHeaderGlyph = "\uE8F1";
                            if (s_lmView == LoadoutMgrView.LoadoutPicker)
                            {
                                viewKey = "lm:picker";
                                title = "Choose Loadout";
                                hint = "Pick a loadout for this game, or create & calibrate a new Temporary loadout.";
                                pills = new List<ApexFluxOverlayPill>();
                                for (int i = 0; i < s_lmWorking.Loadouts.Count; i++)
                                    pills.Add(new ApexFluxOverlayPill(s_lmWorking.GetLoadoutDisplayName(s_lmWorking.Loadouts[i]), IsSelected: i == s_lmLoadoutCursor));
                                pills.Add(new ApexFluxOverlayPill("+ Create New Loadout", IsSelected: s_lmLoadoutCursor == s_lmWorking.Loadouts.Count, Tone: ApexFluxOverlayChipTone.Confirm));
                                chips = new List<ApexFluxOverlayFooterChip>
                                {
                                    new("\uE8AB", "L2/R2: Prev / Next", ApexFluxOverlayChipTone.Navigate),
                                    new("\uE73E", "R1: Open (Hold Save & Close)", ApexFluxOverlayChipTone.Confirm),
                                    new("\uE895", "L1: Weapon Swap Rules", ApexFluxOverlayChipTone.Option),
                                    new("\uE72B", "L2 (Hold): Main Menu", ApexFluxOverlayChipTone.Navigate),
                                    new("\uE711", "R2 (Hold): Abort", ApexFluxOverlayChipTone.Danger),
                                };
                            }
                            else if (s_lmView == LoadoutMgrView.ConfirmBack)
                            {
                                viewKey = "lm:confirm";
                                title = "Unsaved Loadout Changes";
                                hint = "Save edits before returning to the Loadout Picker?";
                                pills = new List<ApexFluxOverlayPill>
                                {
                                    new("Save & Return", s_confirmCursor == 0, Tone: ApexFluxOverlayChipTone.Confirm),
                                    new("Discard & Return", s_confirmCursor == 1, Tone: ApexFluxOverlayChipTone.Danger),
                                    new("Stay Here", s_confirmCursor == 2, Tone: ApexFluxOverlayChipTone.Navigate),
                                };
                                chips = new List<ApexFluxOverlayFooterChip>
                                {
                                    new("\uE8AB", "L2/R2: Prev / Next", ApexFluxOverlayChipTone.Navigate),
                                    new("\uE73E", "R1: Confirm", ApexFluxOverlayChipTone.Confirm),
                                    new("\uE72B", "L2 (Hold): Return", ApexFluxOverlayChipTone.Navigate),
                                    new("\uE711", "R2 (Hold): Abort", ApexFluxOverlayChipTone.Danger),
                                };
                            }
                            else
                            {
                                var l = s_lmWorking.Loadouts.Find(x => string.Equals(x.Id, s_lmOpenLoadoutId, StringComparison.OrdinalIgnoreCase));
                                string lTitle = l != null ? s_lmWorking.GetLoadoutDisplayName(l) : "Loadout";
                                if (s_lmView == LoadoutMgrView.SlotBrowser && l != null)
                                {
                                    viewKey = "lm:slots:" + l.Id;
                                    l.EnsureWeaponIdsMigrated();
                                    l.WeaponIds.RemoveAll(id => string.IsNullOrWhiteSpace(id) || s_lmWorking.FindNamedWeapon(id) == null);
                                    if (s_lmSlotCursor > l.WeaponIds.Count) s_lmSlotCursor = l.WeaponIds.Count;
                                    title = $"Edit Loadout: {lTitle}";
                                    hint = s_lmReordering
                                        ? "Reordering slot — tap L2/R2 to shift position, L1 or R1 to place."
                                        : (s_activeConfig?.ApexFluxSeenLoadoutManagerTip == false
                                            ? "Tip: Leave Hold-Release / Toggle weapons (like Bows) out of your main Loadout."
                                            : "Browse slots (4 shown) or pick [+ Add Weapon].");
                                    pills = new List<ApexFluxOverlayPill>();
                                    for (int i = 0; i < l.WeaponIds.Count; i++)
                                    {
                                        var w = s_lmWorking.FindNamedWeapon(l.WeaponIds[i]);
                                        if (w == null) continue;
                                        bool sel = i == s_lmSlotCursor;
                                        pills.Add(new ApexFluxOverlayPill(w.Name, sel, IsReordering: sel && s_lmReordering));
                                    }
                                    pills.Add(new ApexFluxOverlayPill("+ Add Weapon", IsSelected: s_lmSlotCursor == l.WeaponIds.Count, Tone: ApexFluxOverlayChipTone.Confirm));
                                    chips = new List<ApexFluxOverlayFooterChip>
                                    {
                                        new("\uE72C", s_lmReordering ? "L1: Place" : "L1: Reorder", ApexFluxOverlayChipTone.Option),
                                        new("\uE8AB", $"L2/R2: {(s_lmReordering ? "Move" : "Prev / Next")}", ApexFluxOverlayChipTone.Navigate),
                                        new("\uE73E", "R1: Actions (Hold Save & Return)", ApexFluxOverlayChipTone.Confirm),
                                        new("\uE72B", "L2 (Hold): Return", ApexFluxOverlayChipTone.Navigate),
                                        new("\uE711", "R2 (Hold): Abort", ApexFluxOverlayChipTone.Danger),
                                    };
                                }
                                else if (s_lmView == LoadoutMgrView.SlotActionPicker)
                                {
                                    viewKey = "lm:actions";
                                    title = $"Slot Actions — {lTitle}";
                                    hint = "Choose an action for the selected weapon slot.";
                                    string[] acts = { "Recalibrate Current", "Replace Existing", "Replace w/ New & Cal", "Remove Slot" };
                                    pills = new List<ApexFluxOverlayPill>();
                                    for (int i = 0; i < acts.Length; i++)
                                        pills.Add(new ApexFluxOverlayPill(acts[i], i == s_lmActionCursor, Tone: i == 3 ? ApexFluxOverlayChipTone.Danger : ApexFluxOverlayChipTone.Option));
                                    chips = new List<ApexFluxOverlayFooterChip>
                                    {
                                        new("\uE8AB", "L2/R2: Prev / Next", ApexFluxOverlayChipTone.Navigate),
                                        new("\uE73E", "R1: Confirm", ApexFluxOverlayChipTone.Confirm),
                                        new("\uE72B", "L2 (Hold): Return", ApexFluxOverlayChipTone.Navigate),
                                        new("\uE711", "R2 (Hold): Abort", ApexFluxOverlayChipTone.Danger),
                                    };
                                }
                                else if (s_lmView == LoadoutMgrView.AddSlotPicker)
                                {
                                    viewKey = "lm:add";
                                    title = $"Add Weapon — {lTitle}";
                                    hint = "Append an existing weapon from this game or create & calibrate a new one.";
                                    pills = new List<ApexFluxOverlayPill>
                                    {
                                        new("Add Existing", s_lmActionCursor == 0, Tone: ApexFluxOverlayChipTone.Navigate),
                                        new("Add New & Calibrate", s_lmActionCursor == 1, Tone: ApexFluxOverlayChipTone.Confirm),
                                    };
                                    chips = new List<ApexFluxOverlayFooterChip>
                                    {
                                        new("\uE8AB", "L2/R2: Prev / Next", ApexFluxOverlayChipTone.Navigate),
                                        new("\uE73E", "R1: Confirm", ApexFluxOverlayChipTone.Confirm),
                                        new("\uE72B", "L2 (Hold): Return", ApexFluxOverlayChipTone.Navigate),
                                        new("\uE711", "R2 (Hold): Abort", ApexFluxOverlayChipTone.Danger),
                                    };
                                }
                                else if (s_lmView == LoadoutMgrView.ExistingWeaponPicker)
                                {
                                    viewKey = "lm:existing";
                                    title = s_lmExistingReplaceMode ? "Replace with Existing (This Game)" : "Add Existing Weapon (This Game)";
                                    hint = "Choose from calibrated or Base weapons in the current game.";
                                    pills = new List<ApexFluxOverlayPill>();
                                    for (int i = 0; i < s_lmExistingChoices.Count; i++)
                                        pills.Add(new ApexFluxOverlayPill(s_lmExistingChoices[i].Name, i == s_lmExistingCursor));
                                    chips = new List<ApexFluxOverlayFooterChip>
                                    {
                                        new("\uE8AB", "L2/R2: Prev / Next", ApexFluxOverlayChipTone.Navigate),
                                        new("\uE73E", "R1: Confirm", ApexFluxOverlayChipTone.Confirm),
                                        new("\uE72B", "L2 (Hold): Return", ApexFluxOverlayChipTone.Navigate),
                                        new("\uE711", "R2 (Hold): Abort", ApexFluxOverlayChipTone.Danger),
                                    };
                                }
                            }
                            break;
                        }

                        case OverlayScreenMode.SwapRules when s_srWorking != null:
                        {
                            recAccent = true;
                            screenHeader = "Weapon Swap Rules";
                            screenHeaderGlyph = "\uE895";
                            if (s_srView == SwapRulesView.ConfirmBack)
                            {
                                viewKey = "sr:confirm";
                                title = "Unsaved Swap Rule Changes";
                                hint = "Save swap rules before returning to the list?";
                                pills = new List<ApexFluxOverlayPill>
                                {
                                    new("Save & Return", s_confirmCursor == 0, Tone: ApexFluxOverlayChipTone.Confirm),
                                    new("Discard & Return", s_confirmCursor == 1, Tone: ApexFluxOverlayChipTone.Danger),
                                    new("Stay", s_confirmCursor == 2, Tone: ApexFluxOverlayChipTone.Navigate),
                                };
                                chips = new List<ApexFluxOverlayFooterChip>
                                {
                                    new("\uE8AB", "L2/R2: Prev / Next", ApexFluxOverlayChipTone.Navigate),
                                    new("\uE73E", "R1: Confirm", ApexFluxOverlayChipTone.Confirm),
                                    new("\uE72B", "L2 (Hold): Return", ApexFluxOverlayChipTone.Navigate),
                                    new("\uE711", "R2 (Hold): Abort", ApexFluxOverlayChipTone.Danger),
                                };
                            }
                            else if (s_srView == SwapRulesView.RuleEditor)
                            {
                                viewKey = "sr:editor:" + s_srEditingRuleId;
                                var rule = s_srWorking.SwapRules.Find(r => string.Equals(r.Id, s_srEditingRuleId, StringComparison.OrdinalIgnoreCase));
                                if (rule != null)
                                {
                                    title = s_srCapturingCombo ? "Press 1 or 2 Controller Buttons Now..." : "Edit Weapon Swap Rule";
                                    hint = "Pause your game or open a menu before capturing combos (paddles are ignored). Hold-Rel / Toggle stay outside Loadout.";
                                    bool hasTarget = rule.Mode != ApexFluxSwapRuleMode.CycleLoadout;
                                    string modeName = rule.Mode switch
                                    {
                                        ApexFluxSwapRuleMode.HoldReleaseTarget => "Hold-Release →",
                                        ApexFluxSwapRuleMode.ToggleTarget => "Toggle →",
                                        _ => "Cycle Weapon",
                                    };
                                    pills = new List<ApexFluxOverlayPill>
                                    {
                                        new($"Combo: {(string.IsNullOrWhiteSpace(rule.Combo) ? "Unset" : rule.Combo)}", s_srFieldCursor == 0, Tone: s_srCapturingCombo ? ApexFluxOverlayChipTone.Option : ApexFluxOverlayChipTone.Neutral),
                                        new($"Action: {modeName}", s_srFieldCursor == 1, Tone: ApexFluxOverlayChipTone.Option),
                                    };
                                    if (hasTarget)
                                        pills.Add(new ApexFluxOverlayPill($"Target: {ApexFluxGameWeaponProfile.DefaultWeaponName(rule.TargetCategory)}", s_srFieldCursor == 2, Tone: ApexFluxOverlayChipTone.Navigate));
                                    pills.Add(new ApexFluxOverlayPill("Remove Rule", s_srFieldCursor == (hasTarget ? 3 : 2), Tone: ApexFluxOverlayChipTone.Danger));

                                    chips = new List<ApexFluxOverlayFooterChip>
                                    {
                                        new("\uE8AB", "L2/R2: Prev / Next", ApexFluxOverlayChipTone.Navigate),
                                        new("\uE73E", "R1: Capture / Cycle (Hold Save & Return)", ApexFluxOverlayChipTone.Confirm),
                                        new("\uE72C", "L1: Quick Action", ApexFluxOverlayChipTone.Option),
                                        new("\uE72B", "L2 (Hold): Return", ApexFluxOverlayChipTone.Navigate),
                                        new("\uE711", "R2 (Hold): Abort", ApexFluxOverlayChipTone.Danger),
                                    };
                                }
                            }
                            else
                            {
                                viewKey = "sr:list";
                                title = "Configured Swap Rules (Pause Game Before Capturing)";
                                hint = "Hold-Release & Toggle targets automatically return to your previous active weapon.";
                                pills = new List<ApexFluxOverlayPill>();
                                for (int i = 0; i < s_srWorking.SwapRules.Count; i++)
                                {
                                    var r = s_srWorking.SwapRules[i];
                                    string c = string.IsNullOrWhiteSpace(r.Combo) ? "New" : r.Combo;
                                    string m = r.Mode == ApexFluxSwapRuleMode.CycleLoadout ? "Cycle" : ApexFluxGameWeaponProfile.DefaultWeaponName(r.TargetCategory);
                                    pills.Add(new ApexFluxOverlayPill($"{c} ({m})", i == s_srRuleCursor));
                                }
                                pills.Add(new ApexFluxOverlayPill("+ Add Rule", IsSelected: s_srRuleCursor == s_srWorking.SwapRules.Count, Tone: ApexFluxOverlayChipTone.Confirm));
                                chips = new List<ApexFluxOverlayFooterChip>
                                {
                                    new("\uE8AB", "L2/R2: Prev / Next", ApexFluxOverlayChipTone.Navigate),
                                    new("\uE73E", "R1: Edit / Add (Hold Save & Close)", ApexFluxOverlayChipTone.Confirm),
                                    new("\uE72B", "L2 (Hold): Main Menu", ApexFluxOverlayChipTone.Navigate),
                                    new("\uE711", "R2 (Hold): Abort", ApexFluxOverlayChipTone.Danger),
                                };
                            }
                            break;
                        }

                        case OverlayScreenMode.WeaponCalibration when s_weaponCalibrator.IsActive:
                        {
                            recAccent = true;
                            screenHeader = "Weapon Calibration";
                            screenHeaderGlyph = "\uE768";
                            var st = CurrentWeaponStatus;
                            var wpSnapshot = s_weaponCalibrator.GetWorkingProfileSnapshot();
                            var activeW = wpSnapshot?.NamedWeapons.FirstOrDefault(w =>
                                string.Equals(w.Name, st.WeaponName, StringComparison.OrdinalIgnoreCase) && w.Category == st.WeaponClass);
                            iconCat = st.WeaponClass;
                            iconKey = activeW?.BuiltInIconKey ?? ApexFluxGameWeaponProfile.FindBuiltInTemplate(null, st.WeaponClass).Id;
                            customIcon = activeW?.CustomIconPath;

                            if (s_calConfirmBack)
                            {
                                viewKey = "wcal:confirm";
                                title = $"Unsaved Edits on {st.WeaponName}";
                                hint = "Save calibrated attacks before returning to the Ready screen?";
                                pills = new List<ApexFluxOverlayPill>
                                {
                                    new("Save & Return", s_confirmCursor == 0, Tone: ApexFluxOverlayChipTone.Confirm),
                                    new("Discard & Return", s_confirmCursor == 1, Tone: ApexFluxOverlayChipTone.Danger),
                                    new("Stay Here", s_confirmCursor == 2, Tone: ApexFluxOverlayChipTone.Navigate),
                                };
                                chips = new List<ApexFluxOverlayFooterChip>
                                {
                                    new("\uE8AB", "L2/R2: Prev / Next", ApexFluxOverlayChipTone.Navigate),
                                    new("\uE73E", "R1: Confirm", ApexFluxOverlayChipTone.Confirm),
                                    new("\uE72B", "L2 (Hold): Return", ApexFluxOverlayChipTone.Navigate),
                                    new("\uE711", "R2 (Hold): Abort", ApexFluxOverlayChipTone.Danger),
                                };
                                break;
                            }

                            title = st.Headline;
                            hint = st.Instruction;

                            if (st.Phase == ApexFluxWeaponCalPhase.ReadyForWeapon)
                            {
                                viewKey = "wcal:ready";
                                chips = new List<ApexFluxOverlayFooterChip>
                                {
                                    new("\uE72C", "L1: Cycle Category", ApexFluxOverlayChipTone.Option),
                                    new("\uE8AB", "L2/R2: Prev / Next Weapon", ApexFluxOverlayChipTone.Navigate),
                                    new("\uE73E", s_calReturnToLoadoutMgr ? "R1: Start (Hold Save & Return)" : "R1: Start (Hold Save & Close)", ApexFluxOverlayChipTone.Confirm),
                                    new("\uE72B", s_calReturnToLoadoutMgr ? "L2 (Hold): Return" : "L2 (Hold): Main Menu", ApexFluxOverlayChipTone.Navigate),
                                    new("\uE711", "R2 (Hold): Abort", ApexFluxOverlayChipTone.Danger),
                                };
                            }
                            else if (st.Phase == ApexFluxWeaponCalPhase.LoadoutDone)
                            {
                                viewKey = "wcal:done";
                                chips = new List<ApexFluxOverlayFooterChip>
                                {
                                    new("\uE710", "L1: + Add Weapon", ApexFluxOverlayChipTone.Option),
                                    new("\uE72B", "L2: Back", ApexFluxOverlayChipTone.Navigate),
                                    new("\uE73E", "R1: Finish & Activate", ApexFluxOverlayChipTone.Confirm),
                                    new("\uE711", "R2 (Hold): Abort", ApexFluxOverlayChipTone.Danger),
                                };
                            }
                            else if (st.Phase == ApexFluxWeaponCalPhase.ReviewChargedType)
                            {
                                viewKey = "wcal:review:" + st.CurrentMove;
                                chips = new List<ApexFluxOverlayFooterChip>
                                {
                                    new("\uE72C", "L1: Toggle Hold-Rel / Auto-Exec", ApexFluxOverlayChipTone.Option),
                                    new("\uE72B", "L2: Back", ApexFluxOverlayChipTone.Navigate),
                                    new("\uE73E", "R1: Confirm (Hold Save & Return)", ApexFluxOverlayChipTone.Confirm),
                                    new("\uE711", "R2 (Hold): Abort", ApexFluxOverlayChipTone.Danger),
                                };
                            }
                            else
                            {
                                viewKey = "wcal:step:" + st.CurrentMove;
                                chips = new List<ApexFluxOverlayFooterChip>
                                {
                                    new("\uE72C", "L1: Mode (Rec / Auto / None)", ApexFluxOverlayChipTone.Option),
                                    new("\uE72B", "L2: Back", ApexFluxOverlayChipTone.Navigate),
                                    new("\uE893", "R2: Skip", ApexFluxOverlayChipTone.Navigate),
                                    new("\uE73E", "R1: Save Step (Hold Save & Return)", ApexFluxOverlayChipTone.Confirm),
                                    new("\uE711", "R2 (Hold): Abort", ApexFluxOverlayChipTone.Danger),
                                };
                            }
                            break;
                        }

                        case OverlayScreenMode.ProfileCalibration when s_calibrator.IsRecording:
                        {
                            viewKey = "pcal";
                            recAccent = true;
                            screenHeader = "Game Profile Calibration";
                            screenHeaderGlyph = "\uE9D9";
                            long elapsedMs = s_calibrator.ElapsedRecordingMs(Environment.TickCount64);
                            var rec = s_calibrator.ComputeRecommendation();
                            string sensPart = rec.HasEnoughData ? $" | Rec Sens: {rec.RecommendedSensitivity:F1}" : string.Empty;
                            title = $"● REC [Pass {rec.PassCount}]  {elapsedMs / 1000.0:F1}s | Peaks: {rec.PeakCount}{sensPart}";
                            hint = PassHint(rec.PassCount);
                            chips = new List<ApexFluxOverlayFooterChip>
                            {
                                new("\uE73E", $"R1 / {CurrentHotkeyDisplay}: Stop & Apply", ApexFluxOverlayChipTone.Confirm),
                                new("\uE72B", "L2 (Hold): Main Menu", ApexFluxOverlayChipTone.Navigate),
                                new("\uE711", "R2 (Hold) / Esc: Stop", ApexFluxOverlayChipTone.Danger),
                            };
                            break;
                        }
                    }

                    var cImg = ApexFluxWeaponIcons.TryLoadCustomImage(customIcon);
                    var vIcon = cImg == null && !string.IsNullOrWhiteSpace(iconKey)
                        ? ApexFluxWeaponIcons.GetVectorIcon(iconKey, iconCat)
                        : null;

                    s_overlay.UpdateStatus(
                        title, hint, opacity, vIcon, cImg,
                        isRecordingAccent: recAccent,
                        pills: pills,
                        footerChips: chips,
                        viewKey: viewKey,
                        sections: sections,
                        screenHeader: screenHeader,
                        screenHeaderGlyph: screenHeaderGlyph);
                    s_overlay.Show();
                    s_overlay.EnsureTopmostNoActivate();
                }
            });
        }

        private static string PassHint(int passCount) => passCount switch
        {
            <= 1 => "Tip: Start with your lightest weapon/attacks (or mix freely)",
            2 => "Tip: Heavy weapon/attacks (optional second pass)",
            _ => "Tip: Medium weapon / extra skills (optional)",
        };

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
                    closing.FadeOutAndClose(600, null);
                }
            });
        }

        private static void HideOverlay()
        {
            FadeOutOverlay();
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
                s_overlayMode = OverlayScreenMode.None;
            }
        }
    }
}
