using System;
using PadForge.Engine.Flydigi;

namespace PadForge.Engine.ApexFlux
{
    /// <summary>Tuning parameters for <see cref="ApexFluxServoGuard"/>.</summary>
    public sealed record ApexFluxServoGuardConfig
    {
        /// <summary>Minimum trigger travel (0.0-1.0) required before dynamic audio-trigger
        /// effects engage (default 0.08 = 8%). Prevents idle trigger twitching.</summary>
        public float PullDeadzone { get; init; } = 0.08f;

        /// <summary>Separate peak transient threshold (0.0-1.0) that can override the pull
        /// deadzone on very sharp impacts.</summary>
        public float IdleSpikeThreshold { get; init; } = 0.78f;

        /// <summary>Minimum force delta (0.0-1.0) required before emitting a new FORCEADAPT
        /// update when mode is unchanged (default 0.06 = 6%).</summary>
        public float DeltaDeadband { get; init; } = 0.06f;

        /// <summary>Token-bucket write cap in Hz (clamped 25-50 Hz => 20-40 ms min interval).</summary>
        public float MaxRateHz { get; init; } = 35f;

        /// <summary>Maximum allowed trigger servo force (0.10-1.0).</summary>
        public float MaxTriggerForce { get; init; } = 0.85f;

        /// <summary>Grip rumble gain multiplier in AUDIO_FALLBACK (0.0-1.0).</summary>
        public float GripGain { get; init; } = 0.75f;

        /// <summary>When true, live non-zero game rumble takes priority over audio grip rumble.</summary>
        public bool PreferGameRumble { get; init; } = true;

        /// <summary>Fraction of MaxTriggerForce above which the sustained-load duty guard timer accumulates.</summary>
        public float SustainedHighFraction { get; init; } = 0.80f;

        /// <summary>Continuous seconds near max force before soft duty decay engages.</summary>
        public float SustainedMaxSeconds { get; init; } = 3.0f;

        /// <summary>Safe ceiling fraction of MaxTriggerForce after sustained-load decay.</summary>
        public float SustainedDutyCeiling { get; init; } = 0.45f;

        /// <summary>Exponential decay time constant (ms) once sustained-load duty guard engages.</summary>
        public float SustainedDecayTauMs { get; init; } = 1200f;

        /// <summary>Selectable trigger engine mode (Classic No-Latch vs. Combat-Aware Option A / Option B).</summary>
        public ApexFluxTriggerEngineMode EngineMode { get; init; } = ApexFluxTriggerEngineMode.CombatAwareRamp;

        /// <summary>Per-game trigger combat scheme (Symmetric, Melee, Shooter, Custom).</summary>
        public ApexFluxTriggerScheme TriggerScheme { get; init; } = ApexFluxTriggerScheme.Symmetric;

        /// <summary>Custom role for Left Trigger (L2) when <see cref="TriggerScheme"/> is Custom.</summary>
        public ApexFluxSingleTriggerRole CustomLeftRole { get; init; } = ApexFluxSingleTriggerRole.LightAttack;

        /// <summary>Custom role for Right Trigger (R2) when <see cref="TriggerScheme"/> is Custom.</summary>
        public ApexFluxSingleTriggerRole CustomRightRole { get; init; } = ApexFluxSingleTriggerRole.HeavyAttack;

        /// <summary>Optional calibrated light-weapon sub-bass share anchor.</summary>
        public float? LightSubShareAnchor { get; init; }

        /// <summary>Optional calibrated heavy-weapon sub-bass share anchor.</summary>
        public float? HeavySubShareAnchor { get; init; }

        /// <summary>Ramp speed for charged-attack Rattle strength.</summary>
        public ApexFluxChargeRampSpeed ChargeRampSpeed { get; init; } = ApexFluxChargeRampSpeed.Medium;

        /// <summary>Optional per-game calibrated weapon trigger signatures.</summary>
        public ApexFluxGameWeaponProfile WeaponProfile { get; init; }

        public float ClampedPullDeadzone => Math.Clamp(PullDeadzone, 0f, 0.35f);
        public float ClampedDeltaDeadband => Math.Clamp(DeltaDeadband, 0.03f, 0.15f);
        public float ClampedMaxRateHz => Math.Clamp(MaxRateHz, 25f, 50f);
        public float ClampedMaxTriggerForce => Math.Clamp(MaxTriggerForce, 0.10f, 1.0f);
        public float ClampedGripGain => Math.Clamp(GripGain, 0f, 1.0f);
    }

    /// <summary>
    /// Output of one <see cref="ApexFluxServoGuard.Evaluate"/> pass.
    /// Null trigger commands mean "do not emit a new HID write this pass"
    /// (suppressed by delta deadband or token-bucket rate limit).
    /// </summary>
    public readonly record struct ApexFluxServoOutput(
        byte GripLow,
        byte GripHigh,
        FlydigiTriggerCommand? LeftTriggerToEmit,
        FlydigiTriggerCommand? RightTriggerToEmit,
        float DutyMultiplier);

    /// <summary>
    /// Controller-state gating and servo protection sitting between
    /// <see cref="AudioHapticDspEngine"/> and <see cref="FlydigiTriggerCommand"/> output:
    /// <list type="bullet">
    /// <item>Decoupled grips vs. triggers (grips fire when audio gate opens; triggers require
    /// pull past deadzone or high-transient spike).</item>
    /// <item>5-8% force delta deadband + 25-50 Hz token-bucket write rate limiter.</item>
    /// <item>Sustained-load duty guard that softly decays continuous near-max force after a few
    /// seconds to prevent servo stalling/overheating.</item>
    /// </list>
    /// </summary>
    public sealed class ApexFluxServoGuard
    {
        private readonly object _gate = new();
        private ApexFluxServoGuardConfig _config;

        private sealed class TriggerChannel
        {
            public FlydigiTriggerCommand LastEmitted;
            public float LastEmittedForce;
            public bool HasEmitted;
            public long LastWriteMs;
            public float Tokens = 1f;
            public long LastTokenRefillMs;
            public float SustainedHighMs;
            public float DutyMultiplier = 1f;
            public float PullHoldMs;
            public float DeepHoldMs;
            public float ReleasedIdleMs;
            public float ChargeAudioAccumMs;
            public bool ChargeConfirmed;
            public bool ChargeExecutionPeakSeen;
            public bool ChargeDoneThisPull;
            public float ChargeElapsedMs;
            public float ChargeSilenceMs;
            public float PullStartFloor;
            public float PullStartAirFloor;
            public float PullEarlyPeakEnv;
            public float PullEarlyPeakAir;
            public float PullPostSwingMinEnv;
            public float PullPostSwingMinAir;
            public float PullPeakImpact;
            public bool WasPulledLastTick;
            public long LastActivePullMs;
            public long LastChargeReleaseMs;
        }

        private readonly TriggerChannel _left = new();
        private readonly TriggerChannel _right = new();
        private readonly ApexFluxWeaponWeightEstimator _weaponWeight = new();
        private float _adaptiveAmbientBassFloor;
        private float _adaptiveAmbientAirFloor;
        private bool _hasAdaptiveAmbientFloor;
        private ApexFluxWeaponClass _lastEvaluatedWeaponClass = ApexFluxWeaponClass.Light;
        private long _lastEvalMs;

        public float EstimatedWeaponWeight
        {
            get { lock (_gate) return _weaponWeight.CurrentWeight; }
        }

        public ApexFluxWeaponClass CurrentWeaponClass
        {
            get { lock (_gate) return _weaponWeight.CurrentWeaponClass; }
        }

        public void NotifyWeaponSwap()
        {
            lock (_gate) _weaponWeight.NotifyWeaponSwap();
        }

        public void SetActiveWeaponFromCycle(ApexFluxWeaponClass target, bool lockAgainstAutoCorrection = false)
        {
            lock (_gate) _weaponWeight.SetActiveWeaponFromCycle(target, lockAgainstAutoCorrection);
        }

        public void EnterTemporaryWeapon(ApexFluxWeaponClass target)
        {
            lock (_gate) _weaponWeight.EnterTemporaryWeapon(target);
        }

        public void ExitTemporaryWeapon()
        {
            lock (_gate) _weaponWeight.ExitTemporaryWeapon();
        }

        public void ToggleTargetWeapon(ApexFluxWeaponClass target)
        {
            lock (_gate) _weaponWeight.ToggleTargetWeapon(target);
        }

        public ApexFluxServoGuard(ApexFluxServoGuardConfig config = null)
        {
            _config = config ?? new ApexFluxServoGuardConfig();
            _weaponWeight.SetCalibrationAnchors(_config.LightSubShareAnchor, _config.HeavySubShareAnchor);
            _weaponWeight.SetWeaponProfile(_config.WeaponProfile);
        }

        public void UpdateConfig(ApexFluxServoGuardConfig config)
        {
            if (config == null) return;
            lock (_gate)
            {
                _config = config;
                _weaponWeight.SetCalibrationAnchors(_config.LightSubShareAnchor, _config.HeavySubShareAnchor);
                _weaponWeight.SetWeaponProfile(_config.WeaponProfile);
            }
        }

        public void SetWeaponProfilePreview(ApexFluxGameWeaponProfile profile)
        {
            lock (_gate)
            {
                _config = new ApexFluxServoGuardConfig
                {
                    EngineMode = _config.EngineMode,
                    TriggerScheme = _config.TriggerScheme,
                    CustomLeftRole = _config.CustomLeftRole,
                    CustomRightRole = _config.CustomRightRole,
                    PullDeadzone = _config.PullDeadzone,
                    DeltaDeadband = _config.DeltaDeadband,
                    MaxRateHz = _config.MaxRateHz,
                    MaxTriggerForce = _config.MaxTriggerForce,
                    LightSubShareAnchor = _config.LightSubShareAnchor,
                    HeavySubShareAnchor = _config.HeavySubShareAnchor,
                    ChargeRampSpeed = _config.ChargeRampSpeed,
                    WeaponProfile = profile,
                };
                _weaponWeight.SetWeaponProfile(profile);
            }
        }

        public void Reset(bool preserveActiveWeapon = false)
        {
            lock (_gate)
            {
                ResetChannel(_left);
                ResetChannel(_right);
                _weaponWeight.Reset(preserveActiveWeapon);
                _lastEvaluatedWeaponClass = _weaponWeight.CurrentWeaponClass;
                _lastEvalMs = 0;
            }
        }

        /// <summary>
        /// Updates the continuous passive ambient floor when the controller is genuinely idle
        /// (no buttons pressed, sticks centered, triggers released) so quiet vs windy/loud game
        /// areas adapt smoothly both up and down without a manual recording step.
        /// </summary>
        public void ObservePassiveAmbientIdle(in AudioHapticDspFrame dsp, float dtMs, bool isTrueControllerIdle)
        {
            if (!isTrueControllerIdle || dsp.GateOpen) return;
            lock (_gate)
            {
                float targetBass = Math.Clamp(dsp.SlowFloor, 0.002f, 0.08f);
                float targetAir = Math.Clamp(dsp.ChargeAirSlowFloor, 0.002f, 0.12f);
                if (!_hasAdaptiveAmbientFloor)
                {
                    _adaptiveAmbientBassFloor = targetBass;
                    _adaptiveAmbientAirFloor = targetAir;
                    _hasAdaptiveAmbientFloor = true;
                }
                else
                {
                    float alpha = 1f - MathF.Exp(-Math.Clamp(dtMs, 1f, 200f) / 2200f);
                    _adaptiveAmbientBassFloor += (targetBass - _adaptiveAmbientBassFloor) * alpha;
                    _adaptiveAmbientAirFloor += (targetAir - _adaptiveAmbientAirFloor) * alpha;
                }
            }
        }

        private static void ResetInFlightChargeOnTransition(TriggerChannel ch)
        {
            ClearChargeState(ch);
            ch.PullHoldMs = 0f;
            ch.PullPeakImpact = 0f;
        }

        /// <summary>
        /// Clears combat hold/charge state for a trigger currently owned by native DualSense
        /// (for example a bow draw on L1+R2) so returning to audio assist starts fresh.
        /// </summary>
        public void NotifyExternalOverride(FlydigiTriggerSide side)
        {
            lock (_gate)
            {
                var ch = side == FlydigiTriggerSide.Left ? _left : _right;
                ClearChargeState(ch);
                ch.PullHoldMs = 0f;
                ch.PullPeakImpact = 0f;
                ch.WasPulledLastTick = false;
                ch.HasEmitted = false;
                ch.LastEmitted = default;
                ch.LastEmittedForce = 0f;
            }
        }

        private static void ClearChargeState(TriggerChannel ch)
        {
            ch.DeepHoldMs = 0f;
            ch.ChargeAudioAccumMs = 0f;
            ch.ChargeConfirmed = false;
            ch.ChargeExecutionPeakSeen = false;
            ch.ChargeDoneThisPull = false;
            ch.ChargeElapsedMs = 0f;
            ch.ChargeSilenceMs = 0f;
        }

        private static void ResetChannel(TriggerChannel ch)
        {
            ch.LastEmitted = default;
            ch.LastEmittedForce = 0f;
            ch.HasEmitted = false;
            ch.LastWriteMs = 0;
            ch.Tokens = 1f;
            ch.LastTokenRefillMs = 0;
            ch.SustainedHighMs = 0f;
            ch.DutyMultiplier = 1f;
            ch.PullHoldMs = 0f;
            ch.ReleasedIdleMs = 0f;
            ch.PullPeakImpact = 0f;
            ch.WasPulledLastTick = false;
            ch.LastActivePullMs = 0;
            ch.LastChargeReleaseMs = 0;
            ClearChargeState(ch);
        }

        /// <summary>
        /// Pure grip-rumble evaluation for the high-rate rumble thread. Never mutates trigger
        /// channel state so it cannot swallow trigger Off transitions from <see cref="Evaluate"/>.
        /// </summary>
        public (byte GripLow, byte GripHigh) EvaluateGripOnly(
            in AudioHapticDspFrame dsp,
            byte gameRumbleLow,
            byte gameRumbleHigh)
        {
            ApexFluxServoGuardConfig cfg;
            lock (_gate) cfg = _config;

            float gripGain = cfg.ClampedGripGain;
            float lowScaled = dsp.LeftGripTarget * gripGain;
            float highScaled = dsp.RightGripTarget * gripGain;
            // Suppress faint <6% ambient/swing-tail trickle so grips stay quiet when idle/holding.
            byte audioLow = lowScaled < 0.06f ? (byte)0 : (byte)Math.Clamp((int)MathF.Round(lowScaled * 255f), 0, 255);
            byte audioHigh = highScaled < 0.06f ? (byte)0 : (byte)Math.Clamp((int)MathF.Round(highScaled * 255f), 0, 255);

            if (cfg.PreferGameRumble && (gameRumbleLow > 0 || gameRumbleHigh > 0))
                return (gameRumbleLow, gameRumbleHigh);

            return (Math.Max(gameRumbleLow, audioLow), Math.Max(gameRumbleHigh, audioHigh));
        }

        public ApexFluxServoOutput Evaluate(
            in AudioHapticDspFrame dsp,
            byte leftTriggerPos,
            byte rightTriggerPos,
            byte gameRumbleLow,
            byte gameRumbleHigh,
            long nowMs)
        {
            lock (_gate)
            {
                float dtMs = _lastEvalMs > 0 ? Math.Clamp(nowMs - _lastEvalMs, 0, 250) : 8f;
                _lastEvalMs = nowMs;

                // 1. Decoupled grip rumble (fires even with fingers off triggers).
                var (gripLow, gripHigh) = EvaluateGripOnly(in dsp, gameRumbleLow, gameRumbleHigh);

                // Update weapon-weight estimator ONLY on regular non-charged swings (NEVER during a deep
                // hold / charged attack so loud LCA audio can never flip Light -> Heavy mid-charge!).
                float dz = _config.ClampedPullDeadzone;
                if (leftTriggerPos / 255f >= dz) _left.LastActivePullMs = nowMs;
                if (rightTriggerPos / 255f >= dz) _right.LastActivePullMs = nowMs;
                bool anyChargingOrDeepHeld = _left.ChargeConfirmed || _right.ChargeConfirmed
                    || _left.DeepHoldMs >= 140f || _right.DeepHoldMs >= 140f
                    || (_left.LastChargeReleaseMs > 0 && nowMs - _left.LastChargeReleaseMs <= 900)
                    || (_right.LastChargeReleaseMs > 0 && nowMs - _right.LastChargeReleaseMs <= 900);
                bool recentAttackPull = !anyChargingOrDeepHeld
                    && ((_left.LastActivePullMs > 0 && nowMs - _left.LastActivePullMs <= 350)
                        || (_right.LastActivePullMs > 0 && nowMs - _right.LastActivePullMs <= 350));
                _weaponWeight.ObserveTransient(in dsp, recentAttackPull);

                var currentWeaponClass = _weaponWeight.CurrentWeaponClass;
                if (currentWeaponClass != _lastEvaluatedWeaponClass)
                {
                    // Guard weapon transitions (e.g. releasing a Hold-Release Bow swap) so an in-flight
                    // pull never leaks leftover charge timers into the newly restored weapon.
                    ResetInFlightChargeOnTransition(_left);
                    ResetInFlightChargeOnTransition(_right);
                    _lastEvaluatedWeaponClass = currentWeaponClass;
                }

                // 2. Per-trigger controller-state gating, duty guard, deadband & token bucket.
                var emitLeft = EvaluateTriggerLocked(_left, FlydigiTriggerSide.Left, in dsp, leftTriggerPos, dtMs, nowMs);
                var emitRight = EvaluateTriggerLocked(_right, FlydigiTriggerSide.Right, in dsp, rightTriggerPos, dtMs, nowMs);

                float worstDuty = MathF.Min(_left.DutyMultiplier, _right.DutyMultiplier);
                return new ApexFluxServoOutput(gripLow, gripHigh, emitLeft, emitRight, worstDuty);
            }
        }

        private FlydigiTriggerCommand? EvaluateTriggerLocked(
            TriggerChannel ch,
            FlydigiTriggerSide side,
            in AudioHapticDspFrame dsp,
            byte triggerPos,
            float dtMs,
            long nowMs)
        {
            float maxForce = _config.ClampedMaxTriggerForce;
            float pullNorm = triggerPos / 255f;
            float dz = _config.ClampedPullDeadzone;
            bool pulled = pullNorm >= dz;

            float liveImpact = Math.Clamp(MathF.Max(dsp.TriggerTensionTarget, dsp.TriggerRattleTarget), 0f, 1f);

            var activeWeapon = _config.WeaponProfile?.GetWeapon(_weaponWeight.CurrentWeaponClass);
            ApexFluxWeaponClassProfile.ResolveEffectiveScheme(
                activeWeapon,
                _config.TriggerScheme,
                _config.CustomLeftRole,
                _config.CustomRightRole,
                out var effectiveScheme,
                out var effectiveLeft,
                out var effectiveRight);

            var role = ApexFluxCombatTriggerModel.ResolveRole(
                effectiveScheme, side, effectiveLeft, effectiveRight);

            ApexFluxChargedMoveSignature calibratedCharge = null;
            bool regularMoveExplicitlyDisabled = false;
            bool isWeaponSlotRole = role is ApexFluxSingleTriggerRole.LightAttack
                or ApexFluxSingleTriggerRole.HeavyAttack
                or ApexFluxSingleTriggerRole.AimDraw
                or ApexFluxSingleTriggerRole.FireRanged;

            if (activeWeapon != null && _config.WeaponProfile != null && _config.WeaponProfile.HasAnyCalibratedWeapon && isWeaponSlotRole)
            {
                bool useLightSlot = role == ApexFluxSingleTriggerRole.LightAttack
                    || role == ApexFluxSingleTriggerRole.AimDraw
                    || (role != ApexFluxSingleTriggerRole.HeavyAttack && role != ApexFluxSingleTriggerRole.FireRanged && side == FlydigiTriggerSide.Left);

                calibratedCharge = useLightSlot ? activeWeapon.LightCharged : activeWeapon.HeavyCharged;
                regularMoveExplicitlyDisabled = useLightSlot
                    ? (activeWeapon.LightAttack?.IsDisabled ?? false)
                    : (activeWeapon.HeavyAttack?.IsDisabled ?? false);
            }

            bool chargeExplicitlyDisabled = !isWeaponSlotRole
                || regularMoveExplicitlyDisabled
                || calibratedCharge?.Mode == ApexFluxChargeMoveMode.None;
            bool chargeIsCalibrated = isWeaponSlotRole
                && !regularMoveExplicitlyDisabled
                && calibratedCharge?.Mode == ApexFluxChargeMoveMode.Calibrated;

            // Track unbroken deep-hold charge state and fresh-pull contact impact.
            if (pulled)
            {
                if (!ch.WasPulledLastTick)
                {
                    // New pull: freeze pre-pull ambient floors (blending optional calibrated / adaptive idle floor)
                    // so continuous charge-up audio stays detectable even after SlowFloor adapts upward.
                    float idleBass = _hasAdaptiveAmbientFloor ? _adaptiveAmbientBassFloor * 0.5f : 0f;
                    float idleAir = _hasAdaptiveAmbientFloor ? _adaptiveAmbientAirFloor * 0.5f : 0f;
                    float calBass = (_config.WeaponProfile?.HasAmbientBaseline == true)
                        ? _config.WeaponProfile.AmbientBassFloor * 0.5f : idleBass;
                    float calAir = (_config.WeaponProfile?.HasAmbientBaseline == true)
                        ? _config.WeaponProfile.AmbientAirFloor * 0.5f : idleAir;

                    ch.PullPeakImpact = 0f;
                    ch.PullStartFloor = MathF.Max(MathF.Max(dsp.SlowFloor, calBass), 0.002f);
                    ch.PullStartAirFloor = MathF.Max(MathF.Max(dsp.ChargeAirSlowFloor, calAir), 0.002f);
                    ch.PullEarlyPeakEnv = 0f;
                    ch.PullEarlyPeakAir = 0f;
                    ch.PullPostSwingMinEnv = float.MaxValue;
                    ch.PullPostSwingMinAir = float.MaxValue;
                }
                ch.WasPulledLastTick = true;
                ch.ReleasedIdleMs = 0f;
                ch.PullHoldMs += dtMs;

                // Track macro envelope shape: initial swing peak (0..250 ms) vs. post-swing valley (>200 ms)
                // so a pure decaying single-swing reverb tail (e.g. HW LA) can be distinguished from a
                // rising/sustained charge hum or follow-up onset.
                if (ch.PullHoldMs <= 250f)
                {
                    if (dsp.FastEnvelope > ch.PullEarlyPeakEnv) ch.PullEarlyPeakEnv = dsp.FastEnvelope;
                    if (dsp.ChargeAirFastEnv > ch.PullEarlyPeakAir) ch.PullEarlyPeakAir = dsp.ChargeAirFastEnv;
                }
                else
                {
                    if (dsp.FastEnvelope < ch.PullPostSwingMinEnv) ch.PullPostSwingMinEnv = dsp.FastEnvelope;
                    if (dsp.ChargeAirFastEnv < ch.PullPostSwingMinAir) ch.PullPostSwingMinAir = dsp.ChargeAirFastEnv;
                }

                // Capture fresh rising transients during this pull with a crisp 180 ms decay.
                float decay = MathF.Exp(-dtMs / 180f);
                ch.PullPeakImpact *= decay;
                if (dsp.GateOpen && dsp.GateGain >= 0.25f && liveImpact > ch.PullPeakImpact)
                    ch.PullPeakImpact = liveImpact;

                // Scale charge-arm hold window by continuous WeaponWeight (320 ms Light -> 420 ms Heavy).
                // For calibrated Hold-to-Release CAs, require a minimum 520 ms deep hold before arming
                // so a slightly lingered regular HA/LA tap never accidentally triggers Rattle.
                float minChargeHoldMs = ApexFluxCombatTriggerModel.ChargeAudioConfirmMinHoldLightWeaponMs
                    + (ApexFluxCombatTriggerModel.ChargeAudioConfirmMinHoldHeavyWeaponMs
                       - ApexFluxCombatTriggerModel.ChargeAudioConfirmMinHoldLightWeaponMs) * _weaponWeight.CurrentWeight;
                if (chargeIsCalibrated && calibratedCharge.ReleaseType == ApexFluxChargeReleaseType.HoldToRelease)
                    minChargeHoldMs = MathF.Max(minChargeHoldMs, 520f);

                if (pullNorm >= ApexFluxCombatTriggerModel.ChargeDeepPullThreshold && !chargeExplicitlyDisabled)
                {
                    ch.DeepHoldMs += dtMs;
                    float bassChargeThreshold = MathF.Max(0.010f, ch.PullStartFloor * 1.35f);
                    float airChargeThreshold = MathF.Max(0.014f, ch.PullStartAirFloor * 1.55f);

                    if (!ch.ChargeConfirmed && !ch.ChargeDoneThisPull)
                    {
                        bool bassActive = dsp.FastEnvelope >= bassChargeThreshold;
                        bool airActive = dsp.ChargeAirFastEnv >= airChargeThreshold;

                        // Macro single-peak decay rejection: if there was a loud single swing in 0..250 ms
                        // and both bass and 380-2500 Hz air bands are simply fading down with no new rising
                        // onset or sustained wind/charge hum, reject it as a non-charged reverb tail.
                        bool hasNewBassOnset = ch.PullPostSwingMinEnv < float.MaxValue
                            && dsp.FastEnvelope >= ch.PullPostSwingMinEnv * 1.35f
                            && dsp.FastEnvelope >= bassChargeThreshold;
                        bool hasNewAirOnset = ch.PullPostSwingMinAir < float.MaxValue
                            && dsp.ChargeAirFastEnv >= ch.PullPostSwingMinAir * 1.35f
                            && dsp.ChargeAirFastEnv >= airChargeThreshold;

                        bool isPureBassDecayTail = ch.PullEarlyPeakEnv >= 0.045f
                            && dsp.FastEnvelope < ch.PullEarlyPeakEnv * 0.72f
                            && !hasNewBassOnset;
                        bool isPureAirDecayTail = !airActive
                            || (ch.PullEarlyPeakAir >= 0.055f
                                && dsp.ChargeAirFastEnv < ch.PullEarlyPeakAir * 0.72f
                                && !hasNewAirOnset);

                        bool sustainedChargeAudio;
                        if (chargeIsCalibrated)
                        {
                            float calBassThresh = MathF.Max(0.006f, MathF.Min(bassChargeThreshold, calibratedCharge.ChargeSustainedEnv * 0.40f));
                            float calAirThresh = MathF.Max(0.006f, MathF.Min(airChargeThreshold, calibratedCharge.ChargeSustainedAirEnv * 0.40f));
                            sustainedChargeAudio = calibratedCharge.UsesAirBand
                                ? (dsp.ChargeAirFastEnv >= calAirThresh || dsp.FastEnvelope >= calBassThresh)
                                : (dsp.FastEnvelope >= calBassThresh || (airActive && !isPureAirDecayTail));
                        }
                        else
                        {
                            sustainedChargeAudio = (bassActive && !isPureBassDecayTail)
                                || (airActive && !isPureAirDecayTail);
                        }

                        if (ch.DeepHoldMs >= minChargeHoldMs && sustainedChargeAudio)
                        {
                            ch.ChargeAudioAccumMs += dtMs;
                            if (ch.ChargeAudioAccumMs >= ApexFluxCombatTriggerModel.ChargeAudioRequiredAccumMs)
                            {
                                ch.ChargeConfirmed = true;
                                ch.ChargeElapsedMs = 0f;
                                ch.ChargeSilenceMs = 0f;
                                ch.ChargeExecutionPeakSeen = false;
                            }
                        }
                        else
                        {
                            ch.ChargeAudioAccumMs = MathF.Max(0f, ch.ChargeAudioAccumMs - dtMs * 1.25f);
                        }
                    }
                    else if (ch.ChargeConfirmed && !ch.ChargeDoneThisPull)
                    {
                        ch.ChargeElapsedMs += dtMs;

                        // Case 2 calibrated as HoldToRelease: never cut off early on mid-charge
                        // stage-up thuds; sustain smoothly until release (or 8 s servo safety cap).
                        bool isCalibratedHoldToRelease = chargeIsCalibrated
                            && calibratedCharge.ReleaseType == ApexFluxChargeReleaseType.HoldToRelease;

                        if (!isCalibratedHoldToRelease)
                        {
                            float execThreshold = chargeIsCalibrated && calibratedCharge.ExecutionPeakEnv > 0.03f
                                ? MathF.Max(0.025f, MathF.Min(calibratedCharge.ExecutionPeakEnv * 0.65f, ch.PullStartFloor * 2.2f))
                                : MathF.Max(0.028f, ch.PullStartFloor * 2.2f);

                            if (ch.ChargeElapsedMs >= ApexFluxCombatTriggerModel.ChargeExecPeakMinElapsedMs
                                && (liveImpact >= ApexFluxCombatTriggerModel.ChargeExecPeakImpactThreshold
                                    || (dsp.GateOpen && dsp.FastEnvelope >= execThreshold)))
                            {
                                ch.ChargeExecutionPeakSeen = true;
                            }

                            bool isCalibratedAutoExec = chargeIsCalibrated
                                && calibratedCharge.ReleaseType == ApexFluxChargeReleaseType.AutoExecute;
                            if (ch.ChargeExecutionPeakSeen)
                            {
                                float quietThreshold = isCalibratedAutoExec
                                    ? MathF.Max(0.018f, ch.PullStartFloor * 1.45f)
                                    : MathF.Max(0.012f, ch.PullStartFloor * 1.25f);
                                bool airQuiet = !chargeIsCalibrated || !calibratedCharge.UsesAirBand
                                    || dsp.ChargeAirFastEnv < MathF.Max(isCalibratedAutoExec ? 0.018f : 0.014f, ch.PullStartAirFloor * 1.35f);
                                if (dsp.FastEnvelope < quietThreshold
                                    && liveImpact < ApexFluxCombatTriggerModel.ChargePostExecQuietImpact
                                    && airQuiet)
                                {
                                    ch.ChargeSilenceMs += dtMs;
                                }
                                else
                                {
                                    ch.ChargeSilenceMs = MathF.Max(0f, ch.ChargeSilenceMs - dtMs * 2f);
                                }
                            }
                        }

                        float postExecSilenceTarget = (chargeIsCalibrated && calibratedCharge.ReleaseType == ApexFluxChargeReleaseType.AutoExecute)
                            ? 120f
                            : ApexFluxCombatTriggerModel.ChargePostExecSilenceMs;
                        bool doneAfterExec = !isCalibratedHoldToRelease
                            && ch.ChargeExecutionPeakSeen
                            && ch.ChargeSilenceMs >= postExecSilenceTarget;
                        bool doneCalibratedAutoExecDur = chargeIsCalibrated
                            && calibratedCharge.ReleaseType == ApexFluxChargeReleaseType.AutoExecute
                            && ch.ChargeExecutionPeakSeen
                            && calibratedCharge.TypicalDurationMs >= 500f
                            && ch.ChargeElapsedMs >= MathF.Max(1500f, calibratedCharge.TypicalDurationMs + 600f);
                        bool doneMaxCap = ch.ChargeElapsedMs >= ApexFluxCombatTriggerModel.ChargeMaxDurationMs;

                        if (doneAfterExec || doneCalibratedAutoExecDur || doneMaxCap)
                        {
                            ch.ChargeConfirmed = false;
                            ch.ChargeDoneThisPull = true;
                        }
                    }
                }
                else
                {
                    // Lifting below 45% (or explicit Mode == None) breaks deep hold immediately.
                    if (ch.ChargeConfirmed || ch.DeepHoldMs >= 140f)
                        ch.LastChargeReleaseMs = nowMs;
                    ClearChargeState(ch);
                }
            }
            else
            {
                if (ch.ChargeConfirmed || ch.DeepHoldMs >= 140f)
                    ch.LastChargeReleaseMs = nowMs;
                ch.WasPulledLastTick = false;
                ch.PullHoldMs = 0f;
                ch.PullPeakImpact = 0f;
                ClearChargeState(ch);
                ch.ReleasedIdleMs = pullNorm <= 0.05f ? ch.ReleasedIdleMs + dtMs : 0f;
            }

            FlydigiTriggerCommand desired;
            float desiredForce;
            bool active;

            if (_config.EngineMode == ApexFluxTriggerEngineMode.ClassicNoLatch)
            {
                float peakTarget = MathF.Max(dsp.TriggerTensionTarget, dsp.TriggerRattleTarget);
                bool spikeOverride = peakTarget >= _config.IdleSpikeThreshold;
                active = dsp.GateGain > 0.01f && peakTarget > 0.03f && (pulled || spikeOverride);

                if (!active)
                {
                    ch.SustainedHighMs = MathF.Max(0f, ch.SustainedHighMs - dtMs * 2f);
                    ch.DutyMultiplier = MathF.Min(1f, ch.DutyMultiplier + dtMs / 1000f);
                    desired = FlydigiTriggerCommand.Off(side);
                    desiredForce = 0f;
                }
                else
                {
                    float rawForce = Math.Clamp(peakTarget * maxForce, 0f, maxForce);
                    UpdateDutyGuard(ch, rawForce, maxForce, dtMs);
                    desiredForce = Math.Clamp(rawForce * ch.DutyMultiplier, 0f, maxForce);
                    byte forceByte = (byte)Math.Clamp((int)MathF.Round(desiredForce * 255f), 1, 255);
                    byte startByte = (byte)Math.Clamp((int)MathF.Round(dz * 255f), 0, 180);

                    if (dsp.TriggerRattleTarget > dsp.TriggerTensionTarget * 1.15f)
                    {
                        byte freqByte = (byte)Math.Clamp(18 + (int)(dsp.TriggerRattleTarget * 28f), 15, 50);
                        desired = new FlydigiTriggerCommand(
                            Side: side,
                            Mode: FlydigiTriggerMode.Rattle,
                            P0: startByte,
                            P1: Math.Max((byte)1, (byte)(forceByte / 2)),
                            P2: forceByte,
                            P3: freqByte,
                            P4: 0);
                    }
                    else
                    {
                        desired = new FlydigiTriggerCommand(
                            Side: side,
                            Mode: FlydigiTriggerMode.Race,
                            P0: startByte,
                            P1: forceByte,
                            P2: 0,
                            P3: 0,
                            P4: 0);
                    }
                }
            }
            else
            {
                active = ApexFluxCombatTriggerModel.ComputeCombatCommand(
                    side: side,
                    engineMode: _config.EngineMode,
                    role: regularMoveExplicitlyDisabled ? ApexFluxSingleTriggerRole.Off : role,
                    dsp: in dsp,
                    pullNorm: pullNorm,
                    pullDeadzone: dz,
                    pullHoldMs: ch.PullHoldMs,
                    chargeElapsedMs: ch.ChargeElapsedMs,
                    chargeConfirmed: ch.ChargeConfirmed,
                    chargeDoneThisPull: ch.ChargeDoneThisPull,
                    freshImpact: ch.PullPeakImpact,
                    chargeRampSpeed: _config.ChargeRampSpeed,
                    weaponWeight: _weaponWeight.CurrentWeight,
                    maxForce: maxForce,
                    dutyMultiplier: ch.DutyMultiplier,
                    command: out desired,
                    desiredForce: out desiredForce,
                    rawForce: out float rawForce);

                if (!active)
                {
                    ch.SustainedHighMs = MathF.Max(0f, ch.SustainedHighMs - dtMs * 2f);
                    ch.DutyMultiplier = MathF.Min(1f, ch.DutyMultiplier + dtMs / 1000f);
                }
                else
                {
                    UpdateDutyGuard(ch, rawForce, maxForce, dtMs);
                }
            }

            // Released-trigger safety net: if finger has been off the trigger (<= 5%) for >= 200 ms,
            // force an immediate Off command so a trigger can never remain latched.
            bool forceReleaseSafety = ch.ReleasedIdleMs >= 200f && ch.HasEmitted && !ch.LastEmitted.IsOff;
            if (forceReleaseSafety)
            {
                desired = FlydigiTriggerCommand.Off(side);
                desiredForce = 0f;
            }

            // Refill token bucket (25-50 Hz => 20-40 ms minimum interval).
            float rateHz = _config.ClampedMaxRateHz;
            float minIntervalMs = 1000f / rateHz;
            if (ch.LastTokenRefillMs == 0)
            {
                ch.LastTokenRefillMs = nowMs;
                ch.Tokens = 1f;
            }
            else
            {
                float elapsedMs = Math.Max(0f, nowMs - ch.LastTokenRefillMs);
                ch.LastTokenRefillMs = nowMs;
                ch.Tokens = MathF.Min(1f, ch.Tokens + elapsedMs / minIntervalMs);
            }

            bool modeChanged = !ch.HasEmitted || desired.Mode != ch.LastEmitted.Mode;
            bool isRelease = forceReleaseSafety || (desired.IsOff && ch.HasEmitted && !ch.LastEmitted.IsOff);
            // Always allow immediate Off -> Active engagement so rapid L2/R2 combo spamming never drops a hit.
            bool isEngage = !desired.IsOff && (!ch.HasEmitted || ch.LastEmitted.IsOff);
            float forceDelta = MathF.Abs(desiredForce - ch.LastEmittedForce);

            // Suppress redundant identical Off frames.
            if (desired.IsOff && ch.HasEmitted && ch.LastEmitted.IsOff && !forceReleaseSafety)
                return null;

            // Delta deadband: suppress small force jitter when mode hasn't changed.
            if (!modeChanged && !isRelease && !isEngage && forceDelta < _config.ClampedDeltaDeadband)
                return null;

            // Token-bucket rate limit (always allow immediate release to Off and immediate Off -> Active engage).
            if (!isRelease && !isEngage && (ch.Tokens < 1f || (ch.HasEmitted && (nowMs - ch.LastWriteMs) < (long)MathF.Floor(minIntervalMs))))
                return null;

            if (!isRelease && !isEngage)
                ch.Tokens = MathF.Max(0f, ch.Tokens - 1f);

            ch.HasEmitted = true;
            ch.LastEmitted = desired;
            ch.LastEmittedForce = desiredForce;
            ch.LastWriteMs = nowMs;
            return desired;
        }

        private void UpdateDutyGuard(TriggerChannel ch, float rawForce, float maxForce, float dtMs)
        {
            float highThreshold = maxForce * _config.SustainedHighFraction;
            if (rawForce >= highThreshold)
            {
                ch.SustainedHighMs += dtMs;
                if (ch.SustainedHighMs >= _config.SustainedMaxSeconds * 1000f)
                {
                    float alpha = 1f - MathF.Exp(-dtMs / MathF.Max(100f, _config.SustainedDecayTauMs));
                    ch.DutyMultiplier += (_config.SustainedDutyCeiling - ch.DutyMultiplier) * alpha;
                }
            }
            else
            {
                ch.SustainedHighMs = MathF.Max(0f, ch.SustainedHighMs - dtMs * 1.5f);
                ch.DutyMultiplier = MathF.Min(1f, ch.DutyMultiplier + dtMs / 1500f);
            }
        }
    }
}
