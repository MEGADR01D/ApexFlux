using System;
using PadForge.Engine.Flydigi;

namespace PadForge.Engine.ApexFlux
{
    /// <summary>
    /// Tuning parameters for <see cref="ApexFluxServoGuard"/> (Phase 3).
    /// </summary>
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
    /// Phase 3 controller-state gating and servo-protection layer sitting between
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
        }

        private readonly TriggerChannel _left = new();
        private readonly TriggerChannel _right = new();
        private long _lastEvalMs;

        public ApexFluxServoGuard(ApexFluxServoGuardConfig config = null)
        {
            _config = config ?? new ApexFluxServoGuardConfig();
        }

        public void UpdateConfig(ApexFluxServoGuardConfig config)
        {
            if (config == null) return;
            lock (_gate) _config = config;
        }

        public void Reset()
        {
            lock (_gate)
            {
                ResetChannel(_left);
                ResetChannel(_right);
                _lastEvalMs = 0;
            }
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
                float gripGain = _config.ClampedGripGain;
                byte audioLow = (byte)Math.Clamp((int)MathF.Round(dsp.LeftGripTarget * gripGain * 255f), 0, 255);
                byte audioHigh = (byte)Math.Clamp((int)MathF.Round(dsp.RightGripTarget * gripGain * 255f), 0, 255);

                byte gripLow, gripHigh;
                if (_config.PreferGameRumble && (gameRumbleLow > 0 || gameRumbleHigh > 0))
                {
                    gripLow = gameRumbleLow;
                    gripHigh = gameRumbleHigh;
                }
                else
                {
                    gripLow = Math.Max(gameRumbleLow, audioLow);
                    gripHigh = Math.Max(gameRumbleHigh, audioHigh);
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
            float peakTarget = MathF.Max(dsp.TriggerTensionTarget, dsp.TriggerRattleTarget);

            bool pulled = pullNorm >= _config.ClampedPullDeadzone;
            bool spikeOverride = peakTarget >= _config.IdleSpikeThreshold;
            bool active = dsp.GateGain > 0.01f && peakTarget > 0.03f && (pulled || spikeOverride);

            FlydigiTriggerCommand desired;
            float desiredForce;

            if (!active)
            {
                // Cool down sustained-load timer when trigger is idle.
                ch.SustainedHighMs = MathF.Max(0f, ch.SustainedHighMs - dtMs * 2f);
                ch.DutyMultiplier = MathF.Min(1f, ch.DutyMultiplier + dtMs / 1000f);
                desired = FlydigiTriggerCommand.Off(side);
                desiredForce = 0f;
            }
            else
            {
                float rawForce = Math.Clamp(peakTarget * maxForce, 0f, maxForce);

                // Sustained-load duty guard: decay if held near max force for > SustainedMaxSeconds.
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

                desiredForce = Math.Clamp(rawForce * ch.DutyMultiplier, 0f, maxForce);
                byte forceByte = (byte)Math.Clamp((int)MathF.Round(desiredForce * 255f), 1, 255);
                byte startByte = (byte)Math.Clamp((int)MathF.Round(_config.ClampedPullDeadzone * 255f), 0, 180);

                // Sub-bass dominant -> smooth Race tension swell; mid-bass punch dominant -> crisp Rattle.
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
            bool isRelease = desired.IsOff && ch.HasEmitted && !ch.LastEmitted.IsOff;
            float forceDelta = MathF.Abs(desiredForce - ch.LastEmittedForce);

            // Suppress redundant identical Off frames.
            if (desired.IsOff && ch.HasEmitted && ch.LastEmitted.IsOff)
                return null;

            // Delta deadband: suppress small force jitter when mode hasn't changed.
            if (!modeChanged && !isRelease && forceDelta < _config.ClampedDeltaDeadband)
                return null;

            // Token-bucket rate limit (always allow immediate release to Off so servo never sticks).
            if (!isRelease && (ch.Tokens < 1f || (ch.HasEmitted && (nowMs - ch.LastWriteMs) < (long)MathF.Floor(minIntervalMs))))
                return null;

            if (!isRelease)
                ch.Tokens = MathF.Max(0f, ch.Tokens - 1f);

            ch.HasEmitted = true;
            ch.LastEmitted = desired;
            ch.LastEmittedForce = desiredForce;
            ch.LastWriteMs = nowMs;
            return desired;
        }
    }
}
