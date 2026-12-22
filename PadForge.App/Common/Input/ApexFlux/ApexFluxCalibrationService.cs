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
        private static bool s_hotkeyWasDown;
        private static bool s_forceFreshFromPass1;
        private static string s_lastPresetId;
        private static string s_weaponCalPresetId;

        public static event Action StatusChanged;
        public static event Action WeaponProfileChanged;

        public static bool IsRecording => s_calibrator.IsRecording;
        public static bool IsWeaponCalibrating => s_weaponCalibrator.IsActive;
        public static bool IsAnyRecording => s_calibrator.IsRecording || s_weaponCalibrator.IsActive;
        public static bool IsCapturingSwapCombo => s_swapComboCapturer.IsCapturing;

        public static string StatusSummary => s_calibrator.ComputeRecommendation().Summary;

        public static ApexFluxWeaponCalibratorStatus CurrentWeaponStatus =>
            s_weaponCalibrator.GetStatus(s_hotkey.DisplayText);

        public static string CurrentHotkeyDisplay => s_hotkey.DisplayText;

        public static void SetHotkey(string hotkeyText)
        {
            s_hotkey = ApexFluxHotkeyParser.ParseOrDefault(hotkeyText);
            StatusChanged?.Invoke();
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
                string presetId = s_activeConfig?.ApexFluxSelectedPresetId ?? "genre:balanced";
                var profile = ApexFluxWeaponProfileStore.Default.GetOrCreate(presetId);
                profile.WeaponSwapCombo = combo;
                ApexFluxWeaponProfileStore.Default.Save(profile);
                ApexFluxRuntime.TriggerWeaponStepPulse(Environment.TickCount64);
                NotifyWeaponChanged();
            }
            return true;
        }

        public static void BeginCaptureSwapCombo(DeviceSlotConfig targetConfig)
        {
            if (targetConfig != null) s_activeConfig = targetConfig;
            s_swapComboCapturer.BeginCapture();
            NotifyWeaponChanged();
        }

        public static void CancelCaptureSwapCombo()
        {
            s_swapComboCapturer.Cancel();
            NotifyWeaponChanged();
        }

        public static void StartWeaponWizard(DeviceSlotConfig targetConfig, ApexFluxWeaponClass weaponClass)
        {
            if (targetConfig != null)
            {
                s_activeConfig = targetConfig;
                s_hotkey = ApexFluxHotkeyParser.ParseOrDefault(targetConfig.ApexFluxCalibrationHotkey);
            }
            EnsureHotkeyMonitor(s_activeConfig);

            if (s_calibrator.IsRecording)
                TogglePass(s_activeConfig);

            string presetId = s_activeConfig?.ApexFluxSelectedPresetId ?? "genre:balanced";
            s_weaponCalPresetId = presetId;
            var profile = ApexFluxWeaponProfileStore.Default.GetOrCreate(presetId);
            long now = Environment.TickCount64;
            s_weaponCalibrator.StartWizard(profile, weaponClass, includeAmbientStep: !profile.HasAmbientBaseline, now);
            ApexFluxRuntime.TriggerCalibrationPulse(isStop: false, now);
            ShowWeaponOverlay();
            NotifyWeaponChanged();
        }

        public static void StartSingleWeaponMove(
            DeviceSlotConfig targetConfig,
            ApexFluxWeaponClass weaponClass,
            ApexFluxWeaponMoveKind move)
        {
            if (targetConfig != null)
            {
                s_activeConfig = targetConfig;
                s_hotkey = ApexFluxHotkeyParser.ParseOrDefault(targetConfig.ApexFluxCalibrationHotkey);
            }
            EnsureHotkeyMonitor(s_activeConfig);

            if (s_calibrator.IsRecording)
                TogglePass(s_activeConfig);

            string presetId = s_activeConfig?.ApexFluxSelectedPresetId ?? "genre:balanced";
            s_weaponCalPresetId = presetId;
            var profile = ApexFluxWeaponProfileStore.Default.GetOrCreate(presetId);
            long now = Environment.TickCount64;
            s_weaponCalibrator.StartSingleMove(profile, weaponClass, move, now);
            ApexFluxRuntime.TriggerCalibrationPulse(isStop: false, now);
            ShowWeaponOverlay();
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

        public static void EnsureHotkeyMonitor(DeviceSlotConfig config)
        {
            if (config != null)
            {
                s_activeConfig = config;
                s_hotkey = ApexFluxHotkeyParser.ParseOrDefault(config.ApexFluxCalibrationHotkey);
            }
            var app = Application.Current;
            if (app == null) return;
            app.Dispatcher.BeginInvoke(() =>
            {
                lock (s_uiGate)
                {
                    if (s_timer != null) return;
                    s_timer = new DispatcherTimer(DispatcherPriority.Background, app.Dispatcher)
                    {
                        Interval = TimeSpan.FromMilliseconds(100),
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
                            heavySubShareAnchor: result.HeavySubShareAnchor);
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

        private static void OnTimerTick(object sender, EventArgs e)
        {
            var hk = s_hotkey;
            bool ctrlOk = !hk.Ctrl || (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0;
            bool shiftOk = !hk.Shift || (GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0;
            bool altOk = !hk.Alt || (GetAsyncKeyState(VK_MENU) & 0x8000) != 0;
            bool keyOk = (GetAsyncKeyState(hk.VirtualKey) & 0x8000) != 0;
            bool down = ctrlOk && shiftOk && altOk && keyOk;
            if (down && !s_hotkeyWasDown)
            {
                s_hotkeyWasDown = true;
                if (s_weaponCalibrator.IsActive)
                    SkipWeaponStep();
                else
                    TogglePass(s_activeConfig);
                return;
            }
            if (!down) s_hotkeyWasDown = false;

            if (s_weaponCalibrator.IsActive && s_overlay != null)
            {
                var st = s_weaponCalibrator.GetStatus(hk.DisplayText);
                s_overlay.UpdateStatus(st.Headline, st.Instruction);
                StatusChanged?.Invoke();
                return;
            }

            if (s_calibrator.IsRecording && s_overlay != null)
            {
                long elapsedMs = s_calibrator.ElapsedRecordingMs(Environment.TickCount64);
                var rec = s_calibrator.ComputeRecommendation();
                string sensPart = rec.HasEnoughData ? $" | Rec Sens: {rec.RecommendedSensitivity:F1}" : string.Empty;
                s_overlay.UpdateStatus(
                    $"● REC [Pass {rec.PassCount}]  {elapsedMs / 1000.0:F1}s | Peaks: {rec.PeakCount}{sensPart}",
                    $"{PassHint(rec.PassCount)} | {hk.DisplayText} to Stop");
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
                        $"{PassHint(p)} | {s_hotkey.DisplayText} to Stop");
                    s_overlay.Show();
                }
            });
        }

        private static void ShowWeaponOverlay()
        {
            var app = Application.Current;
            if (app == null) return;
            app.Dispatcher.BeginInvoke(() =>
            {
                lock (s_uiGate)
                {
                    if (s_overlay == null)
                        s_overlay = new ApexFluxCalibrationOverlay();
                    var st = s_weaponCalibrator.GetStatus(s_hotkey.DisplayText);
                    s_overlay.UpdateStatus(st.Headline, st.Instruction);
                    s_overlay.Show();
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
