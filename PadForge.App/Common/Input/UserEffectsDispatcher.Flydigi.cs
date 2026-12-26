using System;
using System.Collections.Generic;
using PadForge.Common.Input.ApexFlux;
using PadForge.Common.Input.Flydigi;
using PadForge.Engine.ApexFlux;
using PadForge.Engine.Data;
using PadForge.Engine.Flydigi;
using PadForge.Services;
using PadForge.ViewModels;

namespace PadForge.Common.Input
{
    /// <summary>
    /// The dispatcher's lane for Flydigi Apex pads (#586): each pass it
    /// resolves the DualSense effect block each trigger should show, in
    /// the DualSense lane's own order, and hands it to the pad's session,
    /// which plays it as the pad can.
    ///
    /// <para>The order, first one present wins: a game's effect on the
    /// slot's virtual DualSense, a game mod's hold (#529), a macro's
    /// effect (#531), the Impulse Triggers levels as a vibration, the
    /// steering lock's pulse and resistance (#94) on a trigger the
    /// Adaptive Triggers group leaves off, and the Adaptive Triggers
    /// group. The first three come
    /// latched from <see cref="TryGetInboundTriggerEffects(int, Span{byte}, Span{byte}, out bool, out bool)"/>:
    /// a trigger effect is set once and holds until it is replaced, on
    /// a DualSense and on these pads alike.</para>
    ///
    /// <para>A game's off stands for 100 ms before PadForge's own layers
    /// show through. Games set and clear an effect many times a second,
    /// and a release on each clear makes the trigger flutter
    /// (ApexSenseBridge AdaptiveTriggerBridge.cpp apply, and the same hold
    /// in Apex6HapticBridge.cpp, kTriggerClearHold).</para>
    /// </summary>
    internal sealed partial class UserEffectsDispatcher
    {
        internal const long FlydigiOffHoldMs = 100;
        internal const long StuckTriggerReleasedMs = 1500;
        internal const long StuckTriggerNeverPulledMs = 4000;
        internal const long ConfirmClearDelayMs = 120;
        internal const byte StuckTriggerReleaseThreshold = 12; // ~5% travel

        internal sealed class FlydigiSides
        {
            public readonly bool[] External = new bool[2];
            public readonly long[] OffSince = new long[2];
            public readonly byte[] LastEffectMode = new byte[2];
            public readonly long[] ReleasedSince = new long[2];
            public readonly bool[] WasPulled = new bool[2];
            public readonly bool[] WatchdogCleared = new bool[2];
            public readonly long[] ConfirmClearAt = new long[2];
            public readonly bool[] AudioActive = new bool[2];
            public readonly long[] AudioConfirmClearAt = new long[2];
        }

        private readonly Dictionary<Guid, FlydigiSides> _flydigiSides = new();
        private readonly Dictionary<Guid, ApexFluxArbiter> _apexFluxArbiters = new();
        private readonly Dictionary<Guid, uint> _pinnedGamePid = new();
        private readonly Dictionary<Guid, string> _lastAutoMatchedExe = new();
        private readonly Dictionary<Guid, uint> _lastAutoMatchedPid = new();
        private readonly Dictionary<Guid, bool> _yieldedToSpaceStation = new();
        private readonly Dictionary<Guid, bool> _wasApexFluxHybridEnabled = new();
        private long _lastSpaceStationWarnMs;
        private long _lastProcessExitCheckMs;

        /// <summary>A Flydigi pad on this slot shows a game's, a mod's or
        /// a macro's effect, so the writer keeps running: the effect ends
        /// at a time no event announces, the fifteen seconds after which a
        /// silent game is taken for gone.</summary>
        private volatile bool _flydigiHoldsExternal;

        /// <summary>One bit per slot whose last pass saw a Flydigi pad with
        /// a session, so a game's trigger write wakes that slot's
        /// dispatcher and no other's.</summary>
        private static int s_flydigiSlots;

        internal static bool SlotHasFlydigi(int padIndex)
            => (uint)padIndex < 32 && (System.Threading.Volatile.Read(ref s_flydigiSlots) & (1 << padIndex)) != 0;

        private void NoteFlydigiSlot(bool any, bool held)
        {
            _flydigiHoldsExternal = held;
            if ((uint)_padIndex >= 32) return;
            int bit = 1 << _padIndex;
            int seen, next;
            do
            {
                seen = System.Threading.Volatile.Read(ref s_flydigiSlots);
                next = any ? seen | bit : seen & ~bit;
            }
            while (seen != next && System.Threading.Interlocked.CompareExchange(ref s_flydigiSlots, next, seen) != seen);
        }

        /// <summary>Hands the pad's session both triggers' blocks for this
        /// pass. True when either shows an effect that is not PadForge's
        /// own.</summary>
        private bool DriveFlydigiTriggers(UserDevice ud, FlydigiApexSession session, DeviceSlotConfig devCfg,
            Guid testTarget, long nowMs)
        {
            Span<byte> left = stackalloc byte[11];
            Span<byte> right = stackalloc byte[11];
            TryGetInboundTriggerEffects(_padIndex, left, right, out bool haveLeft, out bool haveRight);

            // The Impulse Triggers levels, with the DualSense lane's linger:
            // a game drives the motor high and low between two passes, and
            // the vibration holds its mode for 100 ms after the last level
            // above zero.
            byte impulseRight = 0, impulseLeft = 0;
            bool targeted = testTarget == Guid.Empty || ud.InstanceGuid == testTarget;
            if (targeted)
                (impulseRight, impulseLeft) = SlotImpulseTriggerForDeviceProvider?.Invoke(_padIndex, ud.InstanceGuid)
                    ?? ((byte)0, (byte)0);
            if (impulseRight > 0) _impulseLastNonZeroTickRight[ud.InstanceGuid] = nowMs;
            if (impulseLeft > 0) _impulseLastNonZeroTickLeft[ud.InstanceGuid] = nowMs;
            bool rightLinger = targeted && _impulseLastNonZeroTickRight.TryGetValue(ud.InstanceGuid, out long lastRight)
                && nowMs - lastRight < ImpulseAtLingerMs;
            bool leftLinger = targeted && _impulseLastNonZeroTickLeft.TryGetValue(ud.InstanceGuid, out long lastLeft)
                && nowMs - lastLeft < ImpulseAtLingerMs;
            float steerVib = targeted ? SteeringTriggerVibProvider?.Invoke(_padIndex) ?? 0f : 0f;
            float steerRes = targeted ? SteeringAtResistanceProvider?.Invoke(_padIndex) ?? 0f : 0f;

            if (!_flydigiSides.TryGetValue(ud.InstanceGuid, out var sides))
                _flydigiSides[ud.InstanceGuid] = sides = new FlydigiSides();

            // Opt-in per-game Yield to Space Station: cleanly release Apex 5 triggers/rumble
            // so Flydigi Space Station can drive its official profile for this specific game.
            if (devCfg.ApexFluxYieldToSpaceStation && session.Identity.Model == FlydigiApexModel.Apex5)
            {
                ApexFluxRuntime.ClearHybridState(ud.InstanceGuid);
                if (!_yieldedToSpaceStation.TryGetValue(ud.InstanceGuid, out bool wasYielded) || !wasYielded)
                {
                    _yieldedToSpaceStation[ud.InstanceGuid] = true;
                    session.FlushCleanTeardown();
                }
                return false;
            }
            _yieldedToSpaceStation[ud.InstanceGuid] = false;

            // Run foreground game auto-matching even when a competitive profile disabled ApexFlux,
            // so switching out of e.g. Rocket League into another game re-enables the engine automatically.
            if (session.Identity.Model == FlydigiApexModel.Apex5)
            {
                TryAutoMatchApexFluxPreset(ud, devCfg);
            }

            // Opt-in ApexFlux hybrid arbiter for Flydigi Apex 5.
            if (devCfg.ApexFluxHybridEnabled && session.Identity.Model == FlydigiApexModel.Apex5)
            {
                _wasApexFluxHybridEnabled[ud.InstanceGuid] = true;
                return DriveApexFluxTriggers(ud, session, sides, devCfg, left, right, haveLeft, haveRight, nowMs);
            }

            // Hybrid arbiter is OFF: ensure no stale ForceSilence, trigger hold, or loopback remains active.
            ApexFluxRuntime.ClearHybridState(ud.InstanceGuid);
            if (_wasApexFluxHybridEnabled.TryGetValue(ud.InstanceGuid, out bool wasHybridOn) && wasHybridOn)
            {
                _wasApexFluxHybridEnabled[ud.InstanceGuid] = false;
                session.FlushCleanTeardown();
            }

            bool held = DriveFlydigiSide(session, sides, 1, FlydigiTriggerSide.Right, right, haveRight,
                impulseRight, rightLinger, steerVib, steerRes, devCfg, nowMs);
            held |= DriveFlydigiSide(session, sides, 0, FlydigiTriggerSide.Left, left, haveLeft,
                impulseLeft, leftLinger, steerVib, steerRes, devCfg, nowMs);
            return held;
        }

        private void TryAutoMatchApexFluxPreset(UserDevice ud, DeviceSlotConfig devCfg)
        {
            // Check whether the last auto-matched game process has actually exited (not merely Alt-Tabbed).
            long nowTicks = Environment.TickCount64;
            if (_lastAutoMatchedPid.TryGetValue(ud.InstanceGuid, out uint activeGamePid)
                && (nowTicks - _lastProcessExitCheckMs) >= 1000)
            {
                _lastProcessExitCheckMs = nowTicks;
                if (!IsProcessAlive(activeGamePid))
                {
                    _lastAutoMatchedPid.Remove(ud.InstanceGuid);
                    _lastAutoMatchedExe.Remove(ud.InstanceGuid);
                    if (devCfg.ApexFluxAutoMatchCuratedGames)
                        devCfg.ApplyDefaultApexFluxPreset();
                    PadForge.Common.Themes.ApexFluxDynamicThemeService.ClearGameTheme();
                }
            }

            if (!devCfg.ApexFluxAutoMatchCuratedGames) return;
            string matchedProfile = ForegroundMonitorService.CurrentMatchedProfileId;
            string fgExe = ForegroundMonitorService.CurrentForegroundExePath;
            uint fgPid = ForegroundMonitorService.CurrentForegroundPid;
            bool fgIsNonGame = fgPid == 0 || IsDesktopOrNonGameExe(fgExe);
            if (fgIsNonGame || string.IsNullOrEmpty(fgExe)) return;

            if (_lastAutoMatchedExe.TryGetValue(ud.InstanceGuid, out string prevExe)
                && string.Equals(prevExe, fgExe, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            _lastAutoMatchedExe[ud.InstanceGuid] = fgExe;
            _lastAutoMatchedPid[ud.InstanceGuid] = fgPid;
            if (!string.IsNullOrEmpty(matchedProfile)) return;

            DiscoveredGame scannedFg = null;
            bool fgIsKnownGame = ApexFluxGameLibraryScanner.TryLookupScannedGame(fgExe, out scannedFg)
                || ApexFluxPresets.TryMatchGame(null, null, fgExe, out _);

            var customMatch = ApexFluxCustomPresetStore.Default.FindByExecutable(fgExe);
            if (customMatch != null)
            {
                devCfg.ApplyCustomApexFluxPreset(customMatch);
                PadForge.Common.Themes.ApexFluxDynamicThemeService.ApplyForDetectedGame(
                    customMatch.Id,
                    scannedFg?.DisplayName ?? customMatch.DisplayName,
                    scannedFg?.SteamAppId,
                    devCfg.ApexFluxDynamicGameThemeEnabled);
                return;
            }

            ApexFluxPreset chosen = null;
            if (ApexFluxPresets.TryMatchGame(scannedFg?.DisplayName, scannedFg?.LibraryFolder, fgExe, out var curated))
                chosen = curated;
            else if (fgIsKnownGame)
                chosen = ApexFluxPresets.InferGenrePreset(scannedFg?.DisplayName, scannedFg?.LibraryFolder, fgExe, scannedFg?.SteamAppId);

            if (chosen != null)
            {
                var latestCal = ApexFluxCalibrationStore.Default.GetLatestForPreset(chosen.Id);
                if (latestCal != null)
                    devCfg.ApplyCalibratedSnapshot(latestCal);
                else
                    devCfg.ApplyApexFluxPreset(chosen);

                string title = scannedFg?.DisplayName ?? (!chosen.IsGenreStarter ? chosen.DisplayName : System.IO.Path.GetFileNameWithoutExtension(fgExe));
                PadForge.Common.Themes.ApexFluxDynamicThemeService.ApplyForDetectedGame(
                    chosen.Id,
                    title,
                    scannedFg?.SteamAppId,
                    devCfg.ApexFluxDynamicGameThemeEnabled);
            }
            else if (fgIsKnownGame && scannedFg != null)
            {
                PadForge.Common.Themes.ApexFluxDynamicThemeService.ApplyForDetectedGame(
                    string.Empty,
                    scannedFg.DisplayName,
                    scannedFg.SteamAppId,
                    devCfg.ApexFluxDynamicGameThemeEnabled);
            }
        }

        private bool DriveApexFluxTriggers(UserDevice ud, FlydigiApexSession session, FlydigiSides sides, DeviceSlotConfig devCfg,
            ReadOnlySpan<byte> left, ReadOnlySpan<byte> right, bool haveLeft, bool haveRight, long nowMs)
        {
            if (!_apexFluxArbiters.TryGetValue(ud.InstanceGuid, out var arbiter))
                _apexFluxArbiters[ud.InstanceGuid] = arbiter = new ApexFluxArbiter();

            arbiter.UpdateConfig(new ApexFluxArbiterConfig(HoldoverGraceMs: devCfg.ApexFluxHoldoverMs));

            string matchedProfile = ForegroundMonitorService.CurrentMatchedProfileId;
            string fgExe = ForegroundMonitorService.CurrentForegroundExePath;
            uint fgPid = ForegroundMonitorService.CurrentForegroundPid;
            bool fgIsNonGame = fgPid == 0 || IsDesktopOrNonGameExe(fgExe);
            bool fgIsKnownGame = !fgIsNonGame
                && (ApexFluxGameLibraryScanner.TryLookupScannedGame(fgExe, out _)
                    || ApexFluxPresets.TryMatchGame(null, null, fgExe, out _));

            // Tracked game detection:
            // - With Auto-Profile Switching configured, the matched profile owns focus.
            // - On Default profile, focusing any scanned/curated game immediately pins its PID;
            //   otherwise a non-desktop app receiving DualSense packets pins once. Switching to
            //   any other window pauses & tears down L2/R2 immediately.
            bool hasAutoProfiles = SettingsManager.EnableAutoProfileSwitching
                && SettingsManager.Profiles != null && SettingsManager.Profiles.Count > 0;

            bool trackedRunning;
            bool trackedForeground;
            string sessionKey;

            if (hasAutoProfiles)
            {
                trackedRunning = !string.IsNullOrEmpty(matchedProfile) || (!fgIsNonGame && (haveLeft || haveRight));
                trackedForeground = trackedRunning && !fgIsNonGame;
                sessionKey = matchedProfile ?? fgExe ?? string.Empty;
            }
            else
            {
                _pinnedGamePid.TryGetValue(ud.InstanceGuid, out uint pinnedPid);
                if (fgIsKnownGame)
                {
                    if (pinnedPid != fgPid)
                    {
                        pinnedPid = fgPid;
                        _pinnedGamePid[ud.InstanceGuid] = pinnedPid;
                    }
                }
                else if (pinnedPid != 0 && !IsProcessAlive(pinnedPid))
                {
                    pinnedPid = 0;
                    _pinnedGamePid.Remove(ud.InstanceGuid);
                }
                else if (pinnedPid == 0 && !fgIsNonGame && (haveLeft || haveRight))
                {
                    pinnedPid = fgPid;
                    _pinnedGamePid[ud.InstanceGuid] = pinnedPid;
                }

                if (pinnedPid != 0)
                {
                    trackedRunning = true;
                    trackedForeground = fgPid == pinnedPid;
                    sessionKey = "pid:" + pinnedPid;
                }
                else
                {
                    trackedRunning = !fgIsNonGame;
                    trackedForeground = !fgIsNonGame;
                    sessionKey = fgExe ?? string.Empty;
                }
            }

            bool hasStaticPreset = devCfg.LeftTriggerMode != AdaptiveTriggerMode.Off
                || devCfg.RightTriggerMode != AdaptiveTriggerMode.Off;
            bool vendorConflict = session.Failed && !string.IsNullOrEmpty(FlydigiServiceWatch.Running);

            var input = new ApexFluxArbiterInput(
                TrackedGameRunning: trackedRunning,
                TrackedGameForeground: trackedForeground,
                GameSessionKey: sessionKey,
                ControllerConnected: !session.Failed,
                ManualMute: devCfg.ApexFluxManualMute,
                VendorConflictDetected: vendorConflict,
                HasStaticPreset: hasStaticPreset,
                DualSenseReportReceivedThisTick: trackedForeground && (haveLeft || haveRight),
                DualSenseBridgeReconnected: false);

            var decision = arbiter.Evaluate(in input, nowMs);

            if (decision.PauseReason == ApexFluxPauseReason.VendorInterfaceConflict
                && nowMs - _lastSpaceStationWarnMs > 10_000)
            {
                _lastSpaceStationWarnMs = nowMs;
                PadForge.Engine.SdlDiagLog.WriteLine(
                    $"APEXFLUX fail-closed: vendor HID conflict while Space Station is running ({FlydigiServiceWatch.Running}). Close Space Station / stop SpaceStationService.exe.");
            }

            if (decision.RequiresCleanTeardown)
            {
                sides.External[0] = false;
                sides.External[1] = false;
                sides.OffSince[0] = 0;
                sides.OffSince[1] = 0;
                sides.LastEffectMode[0] = 0;
                sides.LastEffectMode[1] = 0;
                sides.ReleasedSince[0] = 0;
                sides.ReleasedSince[1] = 0;
                sides.WasPulled[0] = false;
                sides.WasPulled[1] = false;
                sides.WatchdogCleared[0] = false;
                sides.WatchdogCleared[1] = false;
                sides.ConfirmClearAt[0] = 0;
                sides.ConfirmClearAt[1] = 0;
                sides.AudioActive[0] = false;
                sides.AudioActive[1] = false;
                sides.AudioConfirmClearAt[0] = 0;
                sides.AudioConfirmClearAt[1] = 0;
                session.FlushCleanTeardown();
            }

            ApexFluxRuntime.OnArbiterTick(
                ud.InstanceGuid,
                devCfg,
                in decision,
                ForegroundMonitorService.CurrentForegroundPid,
                nowMs,
                out var audioLeftTrigger,
                out var audioRightTrigger);

            switch (decision.State)
            {
                case ApexFluxArbiterState.PausedSuspended:
                case ApexFluxArbiterState.IdlePassthrough:
                    // Keep the Flydigi dispatcher lane awake while ApexFluxHybridEnabled is ON
                    // so Alt-Tabbing back into the game immediately clears ForceSilence and
                    // resumes audio fallback without needing a bow/DualSense packet to wake it.
                    return true;

                case ApexFluxArbiterState.StaticPreset:
                {
                    Span<byte> ownL = stackalloc byte[11];
                    Span<byte> ownR = stackalloc byte[11];
                    Ds5EffectSynthesizer.EncodeUserTrigger(devCfg, right: false, ownL);
                    Ds5EffectSynthesizer.EncodeUserTrigger(devCfg, right: true, ownR);
                    session.SetTriggerBlock(FlydigiTriggerSide.Left, ownL, ours: true);
                    session.SetTriggerBlock(FlydigiTriggerSide.Right, ownR, ours: true);
                    return true;
                }

                case ApexFluxArbiterState.NativeDualSense:
                    DriveNativeDualSenseSide(ud.InstanceGuid, session, sides, 0, FlydigiTriggerSide.Left, left, haveLeft,
                        ApexFluxRuntime.GetTriggerPos(ud.InstanceGuid, FlydigiTriggerSide.Left), nowMs,
                        devCfg.ApexFluxAudioAssistInDualSense ? audioLeftTrigger : null);
                    DriveNativeDualSenseSide(ud.InstanceGuid, session, sides, 1, FlydigiTriggerSide.Right, right, haveRight,
                        ApexFluxRuntime.GetTriggerPos(ud.InstanceGuid, FlydigiTriggerSide.Right), nowMs,
                        devCfg.ApexFluxAudioAssistInDualSense ? audioRightTrigger : null);
                    return true;

                case ApexFluxArbiterState.DsHoldover:
                    // Hold safe state during grace window to prevent flapping.
                    return true;

                case ApexFluxArbiterState.AudioFallback:
                    DriveAudioFallbackSide(session, sides, 0, FlydigiTriggerSide.Left, audioLeftTrigger, nowMs);
                    DriveAudioFallbackSide(session, sides, 1, FlydigiTriggerSide.Right, audioRightTrigger, nowMs);
                    return true;

                default:
                    return true;
            }
        }

        /// <summary>
        /// Evaluates whether an active inbound trigger block has gone stale while the user's
        /// physical trigger is released (e.g., a game forgot to send 0x00 after bow release).
        /// Tracks effect mode (inbound[0]) rather than raw parameter bytes so minor 1-byte
        /// jitter while the finger is off the trigger never resets the release timer.
        /// Returns true when the watchdog has tripped and the side should be treated as idle.
        /// </summary>
        internal static bool EvaluateStuckTriggerWatchdog(FlydigiSides sides, int index,
            ReadOnlySpan<byte> inbound, bool have, byte triggerPos, long nowMs, out bool justTripped)
        {
            justTripped = false;
            bool activeBlock = have && inbound.Length >= 11 && inbound[0] != 0x00 && inbound[0] != 0x05;
            if (!activeBlock)
            {
                sides.LastEffectMode[index] = 0;
                sides.ReleasedSince[index] = 0;
                sides.WasPulled[index] = false;
                sides.WatchdogCleared[index] = false;
                return false;
            }

            byte mode = inbound[0];
            if (mode != sides.LastEffectMode[index])
            {
                sides.LastEffectMode[index] = mode;
                sides.ReleasedSince[index] = 0;
                sides.WasPulled[index] = triggerPos > StuckTriggerReleaseThreshold;
                sides.WatchdogCleared[index] = false;
                return false;
            }

            if (triggerPos > StuckTriggerReleaseThreshold)
            {
                sides.WasPulled[index] = true;
                sides.ReleasedSince[index] = 0;
                // Keep cleared if watchdog already tripped on this stale mode until the game
                // sends an idle clear or switches to a different effect mode.
                return sides.WatchdogCleared[index];
            }

            if (sides.WatchdogCleared[index])
                return true;

            if (sides.ReleasedSince[index] == 0)
            {
                sides.ReleasedSince[index] = nowMs;
                return false;
            }

            long limit = sides.WasPulled[index] ? StuckTriggerReleasedMs : StuckTriggerNeverPulledMs;
            if (nowMs - sides.ReleasedSince[index] >= limit)
            {
                sides.WatchdogCleared[index] = true;
                sides.External[index] = false;
                sides.OffSince[index] = 0;
                justTripped = true;
                return true;
            }
            return false;
        }

        private static void DriveAudioFallbackSide(FlydigiApexSession session, FlydigiSides sides, int index,
            FlydigiTriggerSide side, FlydigiTriggerCommand? cmd, long nowMs)
        {
            if (cmd.HasValue)
            {
                if (!cmd.Value.IsOff)
                {
                    sides.AudioActive[index] = true;
                    sides.AudioConfirmClearAt[index] = 0;
                    session.SetDirectTriggerCommand(cmd.Value);
                }
                else
                {
                    sides.AudioActive[index] = false;
                    sides.AudioConfirmClearAt[index] = nowMs + ConfirmClearDelayMs;
                    session.Triggers?.ForceClear(side);
                }
                return;
            }

            if (sides.AudioConfirmClearAt[index] != 0 && nowMs >= sides.AudioConfirmClearAt[index])
            {
                sides.AudioConfirmClearAt[index] = 0;
                session.Triggers?.ForceClear(side);
            }
        }

        private static void DriveNativeDualSenseSide(Guid deviceId, FlydigiApexSession session, FlydigiSides sides, int index,
            FlydigiTriggerSide side, ReadOnlySpan<byte> inbound, bool have, byte triggerPos, long nowMs,
            FlydigiTriggerCommand? audioAssistTrigger)
        {
            if (EvaluateStuckTriggerWatchdog(sides, index, inbound, have, triggerPos, nowMs, out bool justTripped))
            {
                if (justTripped)
                {
                    sides.ConfirmClearAt[index] = nowMs + ConfirmClearDelayMs;
                    sides.AudioActive[index] = false;
                    session.Triggers?.ForceClear(side);
                    return;
                }
                if (sides.ConfirmClearAt[index] != 0 && nowMs >= sides.ConfirmClearAt[index])
                {
                    sides.ConfirmClearAt[index] = 0;
                    session.Triggers?.ForceClear(side);
                    return;
                }
                if (audioAssistTrigger.HasValue && !audioAssistTrigger.Value.IsOff)
                {
                    sides.AudioActive[index] = true;
                    sides.AudioConfirmClearAt[index] = 0;
                    session.SetDirectTriggerCommand(audioAssistTrigger.Value);
                    return;
                }
                if (sides.AudioActive[index] || (audioAssistTrigger.HasValue && audioAssistTrigger.Value.IsOff))
                {
                    sides.AudioActive[index] = false;
                    sides.AudioConfirmClearAt[index] = nowMs + ConfirmClearDelayMs;
                    session.Triggers?.ForceClear(side);
                    return;
                }
                if (sides.AudioConfirmClearAt[index] != 0 && nowMs >= sides.AudioConfirmClearAt[index])
                {
                    sides.AudioConfirmClearAt[index] = 0;
                    session.Triggers?.ForceClear(side);
                    return;
                }
                session.Triggers?.Clear(side);
                return;
            }

            bool wasExternal = sides.External[index];
            if (FlydigiTakesInbound(sides.External, sides.OffSince, index, inbound, have, nowMs, out bool held))
            {
                sides.ConfirmClearAt[index] = 0;
                sides.AudioActive[index] = false;
                sides.AudioConfirmClearAt[index] = 0;
                ApexFluxRuntime.NotifyExternalTriggerActive(deviceId, side);
                session.SetTriggerBlock(side, inbound, ours: false);
                return;
            }
            if (held) return;

            if (audioAssistTrigger.HasValue && !audioAssistTrigger.Value.IsOff)
            {
                sides.ConfirmClearAt[index] = 0;
                sides.AudioActive[index] = true;
                sides.AudioConfirmClearAt[index] = 0;
                session.SetDirectTriggerCommand(audioAssistTrigger.Value);
                return;
            }

            bool wasAudioActive = sides.AudioActive[index] || (audioAssistTrigger.HasValue && audioAssistTrigger.Value.IsOff);
            if (wasAudioActive)
            {
                sides.AudioActive[index] = false;
                sides.AudioConfirmClearAt[index] = nowMs + ConfirmClearDelayMs;
                session.Triggers?.ForceClear(side);
                return;
            }

            // Emit ONE explicit ForceClear on active -> idle plus a 120 ms confirm ForceClear
            // so a single dropped unacknowledged 2.4 GHz dongle packet can never leave L2/R2 stuck.
            if (wasExternal)
            {
                sides.ConfirmClearAt[index] = nowMs + ConfirmClearDelayMs;
                session.Triggers?.ForceClear(side);
            }
            else if (sides.ConfirmClearAt[index] != 0 && nowMs >= sides.ConfirmClearAt[index])
            {
                sides.ConfirmClearAt[index] = 0;
                session.Triggers?.ForceClear(side);
            }
            else if (sides.AudioConfirmClearAt[index] != 0 && nowMs >= sides.AudioConfirmClearAt[index])
            {
                sides.AudioConfirmClearAt[index] = 0;
                session.Triggers?.ForceClear(side);
            }
            else
            {
                session.Triggers?.Clear(side);
            }
        }

        private static readonly HashSet<string> s_nonGameExes = new(StringComparer.OrdinalIgnoreCase)
        {
            "ApexFlux.exe", "ApexFlux_Debug.exe", "PadForge.exe", "explorer.exe", "SearchHost.exe", "ShellExperienceHost.exe",
            "StartMenuExperienceHost.exe", "ApplicationFrameHost.exe", "LockApp.exe",
            "Antigravity.exe", "Code.exe", "devenv.exe", "chrome.exe", "msedge.exe",
            "firefox.exe", "brave.exe", "opera.exe", "vivaldi.exe", "Discord.exe",
            "steam.exe", "steamwebhelper.exe", "EpicGamesLauncher.exe", "GalaxyClient.exe",
            "Taskmgr.exe", "powershell.exe", "pwsh.exe", "WindowsTerminal.exe", "cmd.exe",
            "notepad.exe", "SignalRgb.exe", "Flydigi Space Station.exe",
        };

        internal static bool IsDesktopOrNonGameExe(string exePath)
        {
            if (string.IsNullOrEmpty(exePath)) return true;
            string name = System.IO.Path.GetFileName(exePath);
            return string.IsNullOrEmpty(name) || s_nonGameExes.Contains(name);
        }

        private static bool IsProcessAlive(uint pid)
        {
            try
            {
                using var p = System.Diagnostics.Process.GetProcessById(unchecked((int)pid));
                return !p.HasExited;
            }
            catch
            {
                return false;
            }
        }

        private static bool DriveFlydigiSide(FlydigiApexSession session, FlydigiSides sides, int index,
            FlydigiTriggerSide side, ReadOnlySpan<byte> inbound, bool have, byte impulse, bool linger,
            float steerVib, float steerRes, DeviceSlotConfig devCfg, long nowMs)
        {
            if (FlydigiTakesInbound(sides.External, sides.OffSince, index, inbound, have, nowMs, out bool held))
            {
                session.SetTriggerBlock(side, inbound, ours: false);
                return true;
            }
            if (held) return true;

            Span<byte> own = stackalloc byte[11];
            bool right = side == FlydigiTriggerSide.Right;
            var mode = right ? devCfg.RightTriggerMode : devCfg.LeftTriggerMode;
            if (linger)
                Ds5EffectSynthesizer.BuildAtVibrationOverrideBlock(impulse).CopyTo(own);
            else if (mode == AdaptiveTriggerMode.Off && steerVib > 0f)
                Ds5EffectSynthesizer.BuildAtVibrationOverrideBlock((byte)Math.Clamp((int)(steerVib * 255f), 0, 255)).CopyTo(own);
            else if (mode == AdaptiveTriggerMode.Off && steerRes > 0f)
                Ds5EffectSynthesizer.BuildAtResistanceOverrideBlock((byte)Math.Clamp((int)(steerRes * 255f), 0, 255)).CopyTo(own);
            else
                Ds5EffectSynthesizer.EncodeUserTrigger(devCfg, right, own);
            session.SetTriggerBlock(side, own, ours: true);
            return false;
        }

        /// <summary>Whether a trigger shows the inbound block this pass.
        /// True for a block that names an effect. For an inbound off, or
        /// none, false, with <paramref name="held"/> true while the off
        /// has stood for less than <see cref="FlydigiOffHoldMs"/> after an
        /// effect: the trigger then keeps what it has. Pure over its
        /// arguments.</summary>
        internal static bool FlydigiTakesInbound(bool[] external, long[] offSince, int index,
            ReadOnlySpan<byte> inbound, bool have, long nowMs, out bool held)
        {
            held = false;
            if (have && inbound.Length >= 11 && inbound[0] != 0x00 && inbound[0] != 0x05)
            {
                external[index] = true;
                offSince[index] = 0;
                return true;
            }
            if (!external[index]) return false;
            if (offSince[index] == 0) offSince[index] = nowMs;
            if (nowMs - offSince[index] < FlydigiOffHoldMs)
            {
                held = true;
                return false;
            }
            external[index] = false;
            offSince[index] = 0;
            return false;
        }
    }
}
