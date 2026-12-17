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
            public float PullPeakImpact;
            public bool WasPulledLastTick;
            public long LastActivePullMs;
        }

        private readonly TriggerChannel _left = new();
        private readonly TriggerChannel _right = new();
        private readonly ApexFluxWeaponWeightEstimator _weaponWeight = new();
        private long _lastEvalMs;

        public float EstimatedWeaponWeight
        {
            get { lock (_gate) return _weaponWeight.CurrentWeight; }
        }

        public ApexFluxServoGuard(ApexFluxServoGuardConfig config = null)
        {
            _config = config ?? new ApexFluxServoGuardConfig();
            _weaponWeight.SetCalibrationAnchors(_config.LightSubShareAnchor, _config.HeavySubShareAnchor);
        }

        public void UpdateConfig(ApexFluxServoGuardConfig config)
        {
            if (config == null) return;
            lock (_gate)
            {
                _config = config;
                _weaponWeight.SetCalibrationAnchors(_config.LightSubShareAnchor, _config.HeavySubShareAnchor);
            }
        }

        public void Reset()
        {
            lock (_gate)
            {
                ResetChannel(_left);
                ResetChannel(_right);
                _weaponWeight.Reset();
                _lastEvalMs = 0;
            }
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

                // Update weapon-weight estimator when either trigger was recently pulled.
                float dz = _config.ClampedPullDeadzone;
                if (leftTriggerPos / 255f >= dz) _left.LastActivePullMs = nowMs;
                if (rightTriggerPos / 255f >= dz) _right.LastActivePullMs = nowMs;
                bool recentAttackPull = (_left.LastActivePullMs > 0 && nowMs - _left.LastActivePullMs <= 350)
                    || (_right.LastActivePullMs > 0 && nowMs - _right.LastActivePullMs <= 350);
                _weaponWeight.ObserveTransient(in dsp, recentAttackPull);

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

            // Track unbroken deep-hold charge state and fresh-pull contact impact.
            if (pulled)
            {
                if (!ch.WasPulledLastTick)
                {
                    // New pull: freeze the pre-pull ambient SlowFloor so continuous charge-up audio
                    // stays detectable even after the DSP's adaptive SlowFloor rises and closes GateGain.
                    ch.PullPeakImpact = 0f;
                    ch.PullStartFloor = MathF.Max(dsp.SlowFloor, 0.002f);
                }
                ch.WasPulledLastTick = true;
                ch.ReleasedIdleMs = 0f;
                ch.PullHoldMs += dtMs;

                // Capture fresh rising transients during this pull with a crisp 180 ms decay.
                float decay = MathF.Exp(-dtMs / 180f);
                ch.PullPeakImpact *= decay;
                if (dsp.GateOpen && dsp.GateGain >= 0.25f && liveImpact > ch.PullPeakImpact)
                    ch.PullPeakImpact = liveImpact;

                // Scale charge-arm hold window by continuous WeaponWeight (320 ms Light -> 420 ms Heavy)
                // so a Heavy Weapon's longer L2 light-swing echo never falsely arms Rattle.
                float minChargeHoldMs = ApexFluxCombatTriggerModel.ChargeAudioConfirmMinHoldLightWeaponMs
                    + (ApexFluxCombatTriggerModel.ChargeAudioConfirmMinHoldHeavyWeaponMs
                       - ApexFluxCombatTriggerModel.ChargeAudioConfirmMinHoldLightWeaponMs) * _weaponWeight.CurrentWeight;

                if (pullNorm >= ApexFluxCombatTriggerModel.ChargeDeepPullThreshold)
                {
                    ch.DeepHoldMs += dtMs;
                    float chargeAudioThreshold = MathF.Max(0.010f, ch.PullStartFloor * 1.35f);

                    if (!ch.ChargeConfirmed && !ch.ChargeDoneThisPull)
                    {
                        // Compare raw ungated FastEnvelope against the frozen pre-pull ambient floor
                        // so sustained charge hums are detected even after dsp.GateGain closes.
                        if (ch.DeepHoldMs >= minChargeHoldMs
                            && dsp.FastEnvelope >= chargeAudioThreshold)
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
                        float execThreshold = MathF.Max(0.045f, ch.PullStartFloor * 3.5f);
                        if (ch.ChargeElapsedMs >= ApexFluxCombatTriggerModel.ChargeExecPeakMinElapsedMs
                            && (liveImpact >= ApexFluxCombatTriggerModel.ChargeExecPeakImpactThreshold
                                || (dsp.GateOpen && dsp.FastEnvelope >= execThreshold)))
                        {
                            ch.ChargeExecutionPeakSeen = true;
                        }

                        // Case 1 (auto-executed charge finished): after an execution peak, cut cleanly
                        // to Off once FastEnvelope returns near PullStartFloor for 350 ms.
                        // Case 2 (hold-to-release quiet/windy late stage): sustains smoothly up to 6 s cap.
                        if (ch.ChargeExecutionPeakSeen)
                        {
                            float quietThreshold = MathF.Max(0.012f, ch.PullStartFloor * 1.25f);
                            if (dsp.FastEnvelope < quietThreshold && liveImpact < ApexFluxCombatTriggerModel.ChargePostExecQuietImpact)
                                ch.ChargeSilenceMs += dtMs;
                            else
                                ch.ChargeSilenceMs = MathF.Max(0f, ch.ChargeSilenceMs - dtMs * 2f);
                        }

                        bool doneAfterExec = ch.ChargeExecutionPeakSeen
                            && ch.ChargeSilenceMs >= ApexFluxCombatTriggerModel.ChargePostExecSilenceMs;
                        bool doneMaxCap = ch.ChargeElapsedMs >= ApexFluxCombatTriggerModel.ChargeMaxDurationMs;

                        if (doneAfterExec || doneMaxCap)
                        {
                            ch.ChargeConfirmed = false;
                            ch.ChargeDoneThisPull = true;
                        }
                    }
                }
                else
                {
                    // Lifting below 45% breaks deep hold immediately -> prevents rapid combo
                    // spamming (90% -> 20% -> 90%) from ever accumulating DeepHoldMs or mini-rattling!
                    ClearChargeState(ch);
                }
            }
            else
            {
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
                var role = ApexFluxCombatTriggerModel.ResolveRole(
                    _config.TriggerScheme, side, _config.CustomLeftRole, _config.CustomRightRole);

                active = ApexFluxCombatTriggerModel.ComputeCombatCommand(
                    side: side,
                    engineMode: _config.EngineMode,
                    role: role,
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
