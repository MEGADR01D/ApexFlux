using System;
using System.Collections.Concurrent;
using PadForge.Engine;
using PadForge.Engine.ApexFlux;
using PadForge.Engine.Flydigi;
using PadForge.ViewModels;

namespace PadForge.Common.Input.ApexFlux
{
    /// <summary>
    /// Per-device runtime coordinator for ApexFlux audio loopback, DSP, and servo protection.
    /// </summary>
    internal static class ApexFluxRuntime
    {
        private sealed class RuntimeSwapRule
        {
            public ApexFluxWeaponSwapRule Rule;
            public string[] Tokens;
            public bool WasDown;
        }

        private sealed class DeviceRuntime : IDisposable
        {
            public readonly ApexFluxAudioPipeline Pipeline = new();
            public readonly ApexFluxServoGuard Guard = new();
            public volatile int LeftTriggerPos;
            public volatile int RightTriggerPos;
            public volatile bool AudioFallbackActive;
            public volatile bool GameForegroundActive;
            public volatile bool ForceSilence;
            public volatile bool EngineEnabled;
            public int LastStickX = 32768, LastStickY = 32768, LastStickRx = 32768, LastStickRy = 32768;
            public long LastAnyControllerActivityMs;
            public long LastPassiveAmbientTickMs;
            public string CachedWeaponPresetId;
            public long CachedWeaponStoreVersion = -1;
            public ApexFluxGameWeaponProfile CachedWeaponProfile;
            public RuntimeSwapRule[] SwapRules = Array.Empty<RuntimeSwapRule>();
            public ApexFluxWeaponClass LastReportedWeaponClass = ApexFluxWeaponClass.Light;
            public bool HasReportedWeaponClass;

            public void Dispose() => Pipeline.Dispose();
        }

        private static readonly ConcurrentDictionary<Guid, DeviceRuntime> s_devices = new();

        // Tactile confirmation pulse state:
        // 0 = none, 1 = start (750 ms), 2 = stop (400/200/400 ms), 3 = step (220 ms),
        // 4 = Loadout Cycle (low->high sweep), 5 = Fav ★1 (1 tap), 6 = Fav ★2 (2 taps), 7 = Fav ★3 (3 taps), 8 = Weapon Cycle
        private static long s_calPulseStartMs;
        private static int s_calPulseMode;
        private static int s_desiredInitialWeaponClass = -1;
        private static int s_desiredInitialManualLock;

        internal static void TriggerCalibrationPulse(bool isStop, long nowMs)
        {
            System.Threading.Volatile.Write(ref s_calPulseStartMs, nowMs);
            System.Threading.Volatile.Write(ref s_calPulseMode, isStop ? 2 : 1);
        }

        internal static void TriggerWeaponStepPulse(long nowMs)
        {
            System.Threading.Volatile.Write(ref s_calPulseStartMs, nowMs);
            System.Threading.Volatile.Write(ref s_calPulseMode, 3);
        }

        internal static void TriggerWeaponCyclePulse(long nowMs)
        {
            System.Threading.Volatile.Write(ref s_calPulseStartMs, nowMs);
            System.Threading.Volatile.Write(ref s_calPulseMode, 8);
        }

        internal static void SyncActiveWeaponAcrossDevices(
            ApexFluxGameWeaponProfile profile,
            ApexFluxWeaponClass targetClass,
            bool manualOverride = false)
        {
            System.Threading.Volatile.Write(ref s_desiredInitialWeaponClass, (int)targetClass);
            System.Threading.Volatile.Write(ref s_desiredInitialManualLock, manualOverride ? 1 : 0);
            foreach (var rt in s_devices.Values)
            {
                if (profile != null)
                    rt.CachedWeaponProfile = profile;
                rt.Guard.SetActiveWeaponFromCycle(targetClass, manualOverride);
                rt.LastReportedWeaponClass = targetClass;
                rt.HasReportedWeaponClass = true;
            }
        }

        private static DeviceRuntime CreateDeviceRuntime(Guid _)
        {
            var rt = new DeviceRuntime();
            int initCls = System.Threading.Volatile.Read(ref s_desiredInitialWeaponClass);
            if (initCls >= 0)
            {
                var target = (ApexFluxWeaponClass)initCls;
                bool manualLock = System.Threading.Volatile.Read(ref s_desiredInitialManualLock) != 0;
                rt.Guard.SetActiveWeaponFromCycle(target, manualLock);
                rt.LastReportedWeaponClass = target;
                rt.HasReportedWeaponClass = true;
            }
            return rt;
        }

        internal static void TriggerOverlayEnterPulse(long nowMs)
        {
            System.Threading.Volatile.Write(ref s_calPulseStartMs, nowMs);
            System.Threading.Volatile.Write(ref s_calPulseMode, 9);
        }

        internal static void TriggerConfirmSavePulse(long nowMs)
        {
            System.Threading.Volatile.Write(ref s_calPulseStartMs, nowMs);
            System.Threading.Volatile.Write(ref s_calPulseMode, 10);
        }

        internal static void TriggerAbortPulse(long nowMs)
        {
            System.Threading.Volatile.Write(ref s_calPulseStartMs, nowMs);
            System.Threading.Volatile.Write(ref s_calPulseMode, 11);
        }

        internal static void PushLiveWeaponProfilePreview(ApexFluxGameWeaponProfile profile)
        {
            if (profile == null) return;
            foreach (var rt in s_devices.Values)
            {
                rt.CachedWeaponProfile = profile;
                rt.Guard.SetWeaponProfilePreview(profile);
            }
        }

        internal static void TriggerLoadoutPulse(int favSlotOrZeroToCycle, long nowMs)
        {
            int mode = favSlotOrZeroToCycle switch
            {
                1 => 5, // ★1: 1 crisp tap
                2 => 6, // ★2: 2 crisp taps
                3 => 7, // ★3: 3 crisp taps
                _ => 4, // Cycle: low->high sweep
            };
            System.Threading.Volatile.Write(ref s_calPulseStartMs, nowMs);
            System.Threading.Volatile.Write(ref s_calPulseMode, mode);
        }

        private static bool TryGetCalibrationPulse(long nowMs, out byte low, out byte high)
        {
            int mode = System.Threading.Volatile.Read(ref s_calPulseMode);
            if (mode == 0) { low = 0; high = 0; return false; }

            long elapsed = nowMs - System.Threading.Volatile.Read(ref s_calPulseStartMs);
            if (elapsed < 0) { low = 0; high = 0; return false; }

            switch (mode)
            {
                case 1: // Start: 750 ms
                    if (elapsed < 750) { low = 150; high = 120; return true; }
                    break;
                case 2: // Stop: 400 on, 200 off, 400 on
                    if (elapsed < 400) { low = 150; high = 120; return true; }
                    if (elapsed < 600) { low = 0; high = 0; return true; }
                    if (elapsed < 1000) { low = 150; high = 120; return true; }
                    break;
                case 3: // Step: 220 ms
                    if (elapsed < 220) { low = 120; high = 140; return true; }
                    break;
                case 4: // Loadout Cycle: 1 long gentle left-motor thrum (420 ms, clearly distinct from ★1)
                    if (elapsed < 420) { low = 132; high = 0; return true; }
                    break;
                case 5: // Favorite ★1: 1 crisp right-motor tap (160 ms)
                    if (elapsed < 160) { low = 0; high = 210; return true; }
                    break;
                case 6: // Favorite ★2: 2 crisp right-motor taps (150 on, 220 off, 150 on)
                    if (elapsed < 150) { low = 0; high = 210; return true; }
                    if (elapsed < 370) { low = 0; high = 0; return true; }
                    if (elapsed < 520) { low = 0; high = 210; return true; }
                    break;
                case 7: // Favorite ★3: 3 crisp right-motor taps (140 on, 220 off, 140 on, 220 off, 140 on)
                    if (elapsed < 140) { low = 0; high = 210; return true; }
                    if (elapsed < 360) { low = 0; high = 0; return true; }
                    if (elapsed < 500) { low = 0; high = 210; return true; }
                    if (elapsed < 720) { low = 0; high = 0; return true; }
                    if (elapsed < 860) { low = 0; high = 210; return true; }
                    break;
                case 8: // Weapon Cycle: crisp low->high zip (95 ms low, 95 ms high)
                    if (elapsed < 95) { low = 145; high = 0; return true; }
                    if (elapsed < 190) { low = 0; high = 195; return true; }
                    break;
                case 9: // Overlay / Hold Enter: ascending dual pulse
                    if (elapsed < 100) { low = 110; high = 175; return true; }
                    if (elapsed < 170) { low = 0; high = 0; return true; }
                    if (elapsed < 310) { low = 165; high = 225; return true; }
                    break;
                case 10: // Confirm / Save & Exit: firm dual-motor lock bump
                    if (elapsed < 220) { low = 180; high = 180; return true; }
                    break;
                case 11: // Abort & Restore: descending low buzz
                    if (elapsed < 120) { low = 200; high = 0; return true; }
                    if (elapsed < 240) { low = 105; high = 0; return true; }
                    break;
            }

            System.Threading.Volatile.Write(ref s_calPulseMode, 0);
            low = 0; high = 0; return false;
        }

        /// <summary>
        /// Called on the input poll thread for candidate Flydigi Apex pads.
        /// Captures latest trigger travel (0-255) and detects active stick/trigger gameplay
        /// input (ignoring D-pad / face buttons so pause/inventory menus softly attenuate).
        /// </summary>
        internal static void OnPolledInput(Guid device, CustomInputState state, long nowMs)
        {
            if (state?.Axis == null || state.Axis.Length < 6) return;
            if (!s_devices.TryGetValue(device, out var rt)) return;

            int lt = Math.Clamp(state.Axis[2], 0, 65535) >> 8;
            int rtPos = Math.Clamp(state.Axis[5], 0, 65535) >> 8;
            rt.LeftTriggerPos = lt;
            rt.RightTriggerPos = rtPos;

            bool anyInput = lt > 4 || rtPos > 4
                || ApexFluxControllerCombo.GetPressedTokens(state).Count > 0
                || Math.Abs(state.Axis[0] - 32768) > 4000
                || Math.Abs(state.Axis[1] - 32768) > 4000
                || Math.Abs(state.Axis[3] - 32768) > 4000
                || Math.Abs(state.Axis[4] - 32768) > 4000;
            if (anyInput || rt.LastAnyControllerActivityMs == 0)
                rt.LastAnyControllerActivityMs = nowMs;

            ApexFluxCalibrationService.RecordTriggerState((byte)lt, (byte)rtPos, nowMs);

            if (!ApexFluxCalibrationService.TryFeedControllerInputForSwapCapture(state))
            {
                // Ignore swap/loadout presses while idle in a menu (MenuAttenuation < 0.85).
                bool inMenu = rt.Pipeline.LatestFrame.MenuAttenuation > 0f && rt.Pipeline.LatestFrame.MenuAttenuation < 0.85f;
                if (ApexFluxCalibrationService.ProcessControllerInputForLoadoutShortcuts(state, inMenu))
                    return;
                var rules = rt.SwapRules;
                if (rules != null)
                {
                    if (!rt.EngineEnabled)
                    {
                        for (int i = 0; i < rules.Length; i++)
                            rules[i].WasDown = false;
                    }
                    else
                    {
                        for (int i = 0; i < rules.Length; i++)
                        {
                            var r = rules[i];
                            if (r.Tokens == null || r.Tokens.Length == 0) continue;
                            bool down = ApexFluxControllerCombo.IsComboPressed(state, r.Tokens);
                            if (down && !r.WasDown && !inMenu)
                            {
                                if (r.Rule.Mode == ApexFluxSwapRuleMode.CycleLoadout)
                                {
                                    rt.Guard.NotifyWeaponSwap();
                                    rt.LastReportedWeaponClass = rt.Guard.CurrentWeaponClass;
                                    rt.HasReportedWeaponClass = true;
                                    ApexFluxCalibrationService.NotifyLiveActiveWeaponChanged(
                                        rt.CachedWeaponProfile, rt.LastReportedWeaponClass, $"Swapped ({r.Rule.Combo})");
                                }
                                else if (r.Rule.Mode == ApexFluxSwapRuleMode.HoldReleaseTarget)
                                {
                                    rt.Guard.EnterTemporaryWeapon(r.Rule.TargetCategory);
                                    rt.LastReportedWeaponClass = rt.Guard.CurrentWeaponClass;
                                    rt.HasReportedWeaponClass = true;
                                    ApexFluxCalibrationService.NotifyLiveActiveWeaponChanged(
                                        rt.CachedWeaponProfile, rt.LastReportedWeaponClass, $"Held ({r.Rule.Combo})");
                                }
                                else if (r.Rule.Mode == ApexFluxSwapRuleMode.ToggleTarget)
                                {
                                    rt.Guard.ToggleTargetWeapon(r.Rule.TargetCategory);
                                    rt.LastReportedWeaponClass = rt.Guard.CurrentWeaponClass;
                                    rt.HasReportedWeaponClass = true;
                                    ApexFluxCalibrationService.NotifyLiveActiveWeaponChanged(
                                        rt.CachedWeaponProfile, rt.LastReportedWeaponClass, $"Toggled ({r.Rule.Combo})");
                                }
                            }
                            else if (!down && r.WasDown && r.Rule.Mode == ApexFluxSwapRuleMode.HoldReleaseTarget)
                            {
                                rt.Guard.ExitTemporaryWeapon();
                                rt.LastReportedWeaponClass = rt.Guard.CurrentWeaponClass;
                                rt.HasReportedWeaponClass = true;
                                ApexFluxCalibrationService.NotifyLiveActiveWeaponChanged(
                                    rt.CachedWeaponProfile, rt.LastReportedWeaponClass, "Returned to previous weapon");
                            }
                            r.WasDown = down;
                        }
                    }
                }
            }

            // Stick deflection >15% from center (or noticeable movement) or trigger pull >5%
            // counts as active gameplay input for the menu-inactivity attenuator.
            int lx = state.Axis[0];
            int ly = state.Axis[1];
            int rx = state.Axis[3];
            int ry = state.Axis[4];

            const int Center = 32768;
            const int StickDeadzone = 5000;
            const int MoveThreshold = 2500;
            bool stickActive = Math.Abs(lx - Center) > StickDeadzone
                || Math.Abs(ly - Center) > StickDeadzone
                || Math.Abs(rx - Center) > StickDeadzone
                || Math.Abs(ry - Center) > StickDeadzone
                || Math.Abs(lx - rt.LastStickX) > MoveThreshold
                || Math.Abs(ly - rt.LastStickY) > MoveThreshold
                || Math.Abs(rx - rt.LastStickRx) > MoveThreshold
                || Math.Abs(ry - rt.LastStickRy) > MoveThreshold;

            rt.LastStickX = lx;
            rt.LastStickY = ly;
            rt.LastStickRx = rx;
            rt.LastStickRy = ry;

            if (stickActive || lt > 12 || rtPos > 12)
                rt.Pipeline.NotifyActiveGameplayInput(nowMs);
        }

        /// <summary>
        /// Syncs WASAPI loopback target PID and DSP/Guard config for one arbiter tick,
        /// and evaluates gated trigger commands when audio fallback or assist is active.
        /// </summary>
        internal static void OnArbiterTick(
            Guid device,
            DeviceSlotConfig cfg,
            in ApexFluxArbiterDecision decision,
            uint foregroundPid,
            long nowMs,
            out FlydigiTriggerCommand? leftTrigger,
            out FlydigiTriggerCommand? rightTrigger)
        {
            leftTrigger = null;
            rightTrigger = null;

            // Ensure overlay/hotkey service is always bound on cold startup even before user opens calibration UI.
            ApexFluxCalibrationService.EnsureActiveConfigBound(cfg);

            var rt = s_devices.GetOrAdd(device, CreateDeviceRuntime);
            rt.EngineEnabled = cfg.ApexFluxHybridEnabled && !cfg.ApexFluxYieldToSpaceStation;
            string presetId = cfg.ApexFluxSelectedPresetId ?? "genre:balanced";
            long storeVer = ApexFluxWeaponProfileStore.Default.Version;
            if (!string.Equals(rt.CachedWeaponPresetId, presetId, StringComparison.OrdinalIgnoreCase)
                || rt.CachedWeaponStoreVersion != storeVer)
            {
                rt.CachedWeaponPresetId = presetId;
                rt.CachedWeaponStoreVersion = storeVer;
                rt.CachedWeaponProfile = ApexFluxWeaponProfileStore.Default.Get(presetId);
                var rawRules = rt.CachedWeaponProfile?.SwapRules;
                if (rawRules != null && rawRules.Count > 0)
                {
                    var compiled = new RuntimeSwapRule[rawRules.Count];
                    for (int i = 0; i < rawRules.Count; i++)
                    {
                        compiled[i] = new RuntimeSwapRule
                        {
                            Rule = rawRules[i],
                            Tokens = ApexFluxControllerCombo.ParseTokens(rawRules[i].Combo),
                        };
                    }
                    rt.SwapRules = compiled;
                }
                else
                {
                    rt.SwapRules = Array.Empty<RuntimeSwapRule>();
                }
            }

            rt.Pipeline.SetTelemetryEnabled(cfg.ApexFluxTelemetryLogEnabled);
            rt.Pipeline.UpdateConfig(new AudioHapticDspConfig
            {
                Sensitivity = (float)cfg.ApexFluxTransientSensitivity,
            });
            rt.Guard.UpdateConfig(new ApexFluxServoGuardConfig
            {
                PullDeadzone = cfg.ApexFluxPullDeadzonePercent / 100f,
                MaxTriggerForce = cfg.ApexFluxMaxTriggerForcePercent / 100f,
                GripGain = cfg.ApexFluxGripGainPercent / 100f,
                PreferGameRumble = true,
                EngineMode = cfg.ApexFluxTriggerEngineMode,
                TriggerScheme = cfg.ApexFluxTriggerScheme,
                CustomLeftRole = cfg.ApexFluxCustomLeftTriggerRole,
                CustomRightRole = cfg.ApexFluxCustomRightTriggerRole,
                LightSubShareAnchor = cfg.ApexFluxCalibratedLightSubShare,
                HeavySubShareAnchor = cfg.ApexFluxCalibratedHeavySubShare,
                ChargeRampSpeed = cfg.ApexFluxChargeRampSpeed,
                WeaponProfile = rt.CachedWeaponProfile,
            });

            bool wantAudio = foregroundPid != 0 && (
                decision.State == ApexFluxArbiterState.AudioFallback
                || (decision.State == ApexFluxArbiterState.NativeDualSense && cfg.ApexFluxAudioAssistInDualSense));
            bool wantDryRun = (cfg.ApexFluxTelemetryLogEnabled || ApexFluxCalibrationService.IsAnyRecording)
                && !decision.ShouldHoldSilent
                && foregroundPid != 0;

            rt.ForceSilence = decision.ShouldHoldSilent;
            rt.AudioFallbackActive = wantAudio;
            rt.GameForegroundActive = foregroundPid != 0 && !decision.ShouldHoldSilent;
            rt.Pipeline.SetTargetProcess(wantAudio || wantDryRun ? foregroundPid : 0u);

            if (decision.RequiresCleanTeardown || !wantAudio)
            {
                if (decision.RequiresCleanTeardown) rt.Guard.Reset(preserveActiveWeapon: true);
                return;
            }

            if (rt.LastAnyControllerActivityMs == 0)
                rt.LastAnyControllerActivityMs = nowMs;
            float ambientDtMs = rt.LastPassiveAmbientTickMs > 0
                ? Math.Clamp(nowMs - rt.LastPassiveAmbientTickMs, 1f, 200f)
                : 16f;
            rt.LastPassiveAmbientTickMs = nowMs;
            bool isTrueIdle = rt.GameForegroundActive
                && !ApexFluxCalibrationService.IsAnyRecording
                && (nowMs - rt.LastAnyControllerActivityMs) >= 1500;

            var dsp = rt.Pipeline.LatestFrame;
            rt.Guard.ObservePassiveAmbientIdle(in dsp, ambientDtMs, isTrueIdle);
            var output = rt.Guard.Evaluate(
                in dsp,
                (byte)Math.Clamp(rt.LeftTriggerPos, 0, 255),
                (byte)Math.Clamp(rt.RightTriggerPos, 0, 255),
                gameRumbleLow: 0,
                gameRumbleHigh: 0,
                nowMs);

            leftTrigger = output.LeftTriggerToEmit;
            rightTrigger = output.RightTriggerToEmit;

            // Detect 3-swing audio self-correction weapon switches and reflect them in UI/overlay!
            var curClass = rt.Guard.CurrentWeaponClass;
            if (!rt.HasReportedWeaponClass)
            {
                rt.HasReportedWeaponClass = true;
                rt.LastReportedWeaponClass = curClass;
            }
            else if (curClass != rt.LastReportedWeaponClass)
            {
                rt.LastReportedWeaponClass = curClass;
                ApexFluxCalibrationService.NotifyLiveActiveWeaponChanged(
                    rt.CachedWeaponProfile, curClass, "Verified by Audio");
            }
        }

        internal static bool IsAnyGameForegroundActive
        {
            get
            {
                foreach (var rt in s_devices.Values)
                {
                    if (rt.GameForegroundActive)
                        return true;
                }
                return false;
            }
        }

        /// <summary>
        /// Mixes gated grip rumble into the single-writer <see cref="Flydigi.FlydigiApexService.TakeRumble"/>
        /// path when audio fallback or assist is active. Live game rumble takes priority.
        /// </summary>
        internal static bool TryMixAudioGripRumble(
            Guid device, byte gameLow, byte gameHigh, out byte outLow, out byte outHigh)
        {
            outLow = gameLow;
            outHigh = gameHigh;

            if (TryGetCalibrationPulse(Environment.TickCount64, out byte pulseLow, out byte pulseHigh))
            {
                outLow = pulseLow;
                outHigh = pulseHigh;
                return true;
            }

            if (!s_devices.TryGetValue(device, out var rt))
                return false;

            // When ApexFlux is in PAUSED_SUSPENDED (Alt-Tab / Manual Mute / conflict) or
            // IDLE_PASSTHROUGH, clamp stale latched game rumble to zero so InputManager
            // cannot re-enable rumble 1 ms after FlushCleanTeardown().
            if (rt.ForceSilence)
            {
                outLow = 0;
                outHigh = 0;
                return true;
            }

            if (!rt.AudioFallbackActive)
                return false;

            if (gameLow > 0 || gameHigh > 0)
                return true; // Prioritize live game rumble.

            var dsp = rt.Pipeline.LatestFrame;
            var (gripLow, gripHigh) = rt.Guard.EvaluateGripOnly(in dsp, gameLow, gameHigh);
            outLow = gripLow;
            outHigh = gripHigh;
            return true;
        }

        internal static void NotifyExternalTriggerActive(Guid device, FlydigiTriggerSide side)
        {
            if (s_devices.TryGetValue(device, out var rt))
                rt.Guard.NotifyExternalOverride(side);
        }

        internal static byte GetTriggerPos(Guid device, FlydigiTriggerSide side)
        {
            if (!s_devices.TryGetValue(device, out var rt)) return 0;
            int raw = side == FlydigiTriggerSide.Left ? rt.LeftTriggerPos : rt.RightTriggerPos;
            return (byte)Math.Clamp(raw, 0, 255);
        }

        internal static void ClearHybridState(Guid device)
        {
            if (!s_devices.TryGetValue(device, out var rt)) return;
            rt.EngineEnabled = false;
            rt.ForceSilence = false;
            rt.AudioFallbackActive = false;
            rt.GameForegroundActive = false;
            rt.Pipeline.SetTargetProcess(0u);
        }

        internal static void ReleaseDevice(Guid device)
        {
            if (s_devices.TryRemove(device, out var rt))
                rt.Dispose();
        }

        internal static void Shutdown()
        {
            foreach (var key in s_devices.Keys)
                ReleaseDevice(key);
        }
    }
}
