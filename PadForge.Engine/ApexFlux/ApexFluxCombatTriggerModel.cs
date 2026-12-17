using System;
using PadForge.Engine.Flydigi;

namespace PadForge.Engine.ApexFlux
{
    /// <summary>
    /// Selectable adaptive trigger engine mode (Debug A/B comparison dropdown).
    /// </summary>
    public enum ApexFluxTriggerEngineMode
    {
        /// <summary>Original audio-gated Race/Rattle formula, with all zero-latch fixes.</summary>
        ClassicNoLatch = 0,

        /// <summary>Combat-aware state machine with smooth Race ramp for regular Light &amp; Heavy combos,
        /// sustained progressive tension + Rattle recoil for Charged attacks (Option A).</summary>
        CombatAwareRamp = 1,

        /// <summary>Combat-aware state machine with soft Race for Light combos, tactile Break snap-wall
        /// for Heavy combos, and sustained tension + Rattle recoil for Charged attacks (Option B).</summary>
        CombatAwareBreak = 2,
    }

    /// <summary>
    /// High-level per-game trigger combat scheme.
    /// </summary>
    public enum ApexFluxTriggerScheme
    {
        /// <summary>Both triggers follow the same audio-driven curve (Racing, Platformer, Balanced).</summary>
        Symmetric = 0,

        /// <summary>L2 = Light Attack, R2 = Heavy Attack (Action RPG / Melee default).</summary>
        MeleeL2LightR2Heavy = 1,

        /// <summary>L2 = Heavy Attack, R2 = Light Attack (swapped melee bindings).</summary>
        MeleeL2HeavyR2Light = 2,

        /// <summary>L2 = Aim / Draw tension, R2 = Fire / Ranged recoil (FPS / Shooter / Hybrid).</summary>
        ShooterL2AimR2Fire = 3,

        /// <summary>User-selected independent roles for L2 and R2.</summary>
        Custom = 4,
    }

    /// <summary>
    /// Individual trigger role used by <see cref="ApexFluxTriggerScheme.Custom"/> and resolved schemes.
    /// </summary>
    public enum ApexFluxSingleTriggerRole
    {
        AutoAudio = 0,
        LightAttack = 1,
        HeavyAttack = 2,
        AimDraw = 3,
        FireRanged = 4,
        Off = 5,
    }

    /// <summary>
    /// Resolves effective per-trigger roles and estimates continuous weapon weight
    /// (0.0 = Light weapon, 0.5 = Medium weapon, 1.0 = Heavy weapon) from dual-band audio.
    /// </summary>
    public sealed class ApexFluxWeaponWeightEstimator
    {
        private const float DefaultLightSubShare = 0.34f;
        private const float DefaultHeavySubShare = 0.64f;
        private const float WeightEmaAlpha = 0.30f;

        private float _weight = 0.35f; // Start slightly below medium so light weapons feel swift immediately.
        private float _lightAnchor = DefaultLightSubShare;
        private float _heavyAnchor = DefaultHeavySubShare;

        public float CurrentWeight => _weight;

        public void SetCalibrationAnchors(float? lightSubShare, float? heavySubShare)
        {
            if (lightSubShare.HasValue && heavySubShare.HasValue
                && heavySubShare.Value - lightSubShare.Value >= 0.08f)
            {
                _lightAnchor = Math.Clamp(lightSubShare.Value, 0.15f, 0.70f);
                _heavyAnchor = Math.Clamp(heavySubShare.Value, _lightAnchor + 0.08f, 0.90f);
            }
            else
            {
                _lightAnchor = DefaultLightSubShare;
                _heavyAnchor = DefaultHeavySubShare;
            }
        }

        public void Reset()
        {
            _weight = 0.35f;
        }

        /// <summary>
        /// Updates the rolling weapon weight estimate when a combat transient occurs
        /// near a trigger pull. Adapts within 2-3 swings when switching weapons.
        /// </summary>
        public void ObserveTransient(in AudioHapticDspFrame dsp, bool attackTriggerActiveRecently)
        {
            if (!attackTriggerActiveRecently || dsp.GateGain < 0.25f) return;
            float totalBand = dsp.SubBassEnergy + dsp.MidBassEnergy;
            if (totalBand < 0.004f) return;

            float subShare = dsp.SubBassEnergy / totalBand;
            float span = MathF.Max(0.08f, _heavyAnchor - _lightAnchor);
            float normSub = Math.Clamp((subShare - _lightAnchor) / span, 0f, 1f);
            float loudnessCue = Math.Clamp((dsp.FastEnvelope - 0.022f) / 0.085f, 0f, 1f);

            float instantWeight = Math.Clamp(0.68f * normSub + 0.32f * loudnessCue, 0f, 1f);
            _weight += (instantWeight - _weight) * WeightEmaAlpha;
        }
    }

    /// <summary>
    /// Helper that maps trigger roles, pull hold duration, and continuous weapon weight
    /// into deterministic, non-flipping <see cref="FlydigiTriggerCommand"/> outputs.
    /// </summary>
    public static class ApexFluxCombatTriggerModel
    {
        public const float ChargeHoldThresholdMs = 380f;
        public const float ChargeAudioConfirmMinHoldMs = 360f;
        public const float ChargeDeepPullThreshold = 0.45f;
        public const float ChargedRecoilWindowMs = 240f;

        public static ApexFluxSingleTriggerRole ResolveRole(
            ApexFluxTriggerScheme scheme,
            FlydigiTriggerSide side,
            ApexFluxSingleTriggerRole customLeft,
            ApexFluxSingleTriggerRole customRight)
        {
            return scheme switch
            {
                ApexFluxTriggerScheme.MeleeL2LightR2Heavy =>
                    side == FlydigiTriggerSide.Left ? ApexFluxSingleTriggerRole.LightAttack : ApexFluxSingleTriggerRole.HeavyAttack,
                ApexFluxTriggerScheme.MeleeL2HeavyR2Light =>
                    side == FlydigiTriggerSide.Left ? ApexFluxSingleTriggerRole.HeavyAttack : ApexFluxSingleTriggerRole.LightAttack,
                ApexFluxTriggerScheme.ShooterL2AimR2Fire =>
                    side == FlydigiTriggerSide.Left ? ApexFluxSingleTriggerRole.AimDraw : ApexFluxSingleTriggerRole.FireRanged,
                ApexFluxTriggerScheme.Custom =>
                    side == FlydigiTriggerSide.Left ? customLeft : customRight,
                _ => ApexFluxSingleTriggerRole.AutoAudio,
            };
        }

        /// <summary>
        /// Computes the desired trigger command and normalized force (0..maxForce) for one
        /// trigger in Combat-Aware mode. Returns false when the trigger should be Off.
        /// </summary>
        public static bool ComputeCombatCommand(
            FlydigiTriggerSide side,
            ApexFluxTriggerEngineMode engineMode,
            ApexFluxSingleTriggerRole role,
            in AudioHapticDspFrame dsp,
            float pullNorm,
            float pullDeadzone,
            float pullHoldMs,
            float deepHoldMs,
            bool audioSeenThisPull,
            bool wasCharged,
            float chargedRecoilRemainingMs,
            float weaponWeight,
            float maxForce,
            float dutyMultiplier,
            out FlydigiTriggerCommand command,
            out float desiredForce,
            out float rawForce)
        {
            command = FlydigiTriggerCommand.Off(side);
            desiredForce = 0f;
            rawForce = 0f;

            if (role == ApexFluxSingleTriggerRole.Off)
                return false;

            float w = Math.Clamp(weaponWeight, 0f, 1f);
            float impact = Math.Clamp(MathF.Max(dsp.TriggerTensionTarget, dsp.TriggerRattleTarget), 0f, 1f);
            bool pulled = pullNorm >= pullDeadzone;
            bool audioActive = dsp.GateGain > 0.01f && impact > 0.03f;

            if (!pulled)
                return false;

            if (role == ApexFluxSingleTriggerRole.AimDraw)
            {
                // Smooth ADS / aim tension: gentle ramp that never rattles while aiming.
                float holdRamp = Math.Clamp(pullHoldMs / 350f, 0.35f, 1.0f);
                rawForce = Math.Clamp(maxForce * (0.24f + 0.18f * holdRamp), 0f, maxForce);
                desiredForce = Math.Clamp(rawForce * dutyMultiplier, 0f, maxForce);
                byte forceByte = ForceToByte(desiredForce);
                byte startByte = PullToByte(MathF.Max(pullDeadzone, 0.12f));
                command = new FlydigiTriggerCommand(side, FlydigiTriggerMode.Race, startByte, forceByte);
                return true;
            }

            if (role == ApexFluxSingleTriggerRole.FireRanged)
            {
                // Crisp ranged weapon recoil on audio transients; quiet when not firing.
                if (!audioActive) return false;
                rawForce = Math.Clamp(maxForce * Math.Clamp(0.35f + impact * 0.65f, 0.25f, 1.0f), 0f, maxForce);
                desiredForce = Math.Clamp(rawForce * dutyMultiplier, 0f, maxForce);
                byte forceByte = ForceToByte(desiredForce);
                byte startByte = PullToByte(pullDeadzone);
                byte freqByte = (byte)Math.Clamp(22 + (int)(impact * 26f), 18, 48);
                command = new FlydigiTriggerCommand(
                    side,
                    FlydigiTriggerMode.Rattle,
                    startByte,
                    Math.Max((byte)1, (byte)(forceByte / 2)),
                    forceByte,
                    freqByte,
                    0);
                return true;
            }

            if (role == ApexFluxSingleTriggerRole.AutoAudio)
            {
                // Symmetric audio-driven mode: smooth Race ramp on audio, Rattle only on strong mid-bass punch.
                if (!audioActive) return false;
                rawForce = Math.Clamp(impact * maxForce, 0f, maxForce);
                desiredForce = Math.Clamp(rawForce * dutyMultiplier, 0f, maxForce);
                byte forceByte = ForceToByte(desiredForce);
                byte startByte = PullToByte(pullDeadzone);
                if (dsp.TriggerRattleTarget > dsp.TriggerTensionTarget * 1.45f && impact >= 0.45f)
                {
                    byte freqByte = (byte)Math.Clamp(20 + (int)(impact * 26f), 16, 48);
                    command = new FlydigiTriggerCommand(
                        side, FlydigiTriggerMode.Rattle, startByte,
                        Math.Max((byte)1, (byte)(forceByte / 2)), forceByte, freqByte, 0);
                }
                else
                {
                    command = new FlydigiTriggerCommand(side, FlydigiTriggerMode.Race, startByte, forceByte);
                }
                return true;
            }

            // ── Melee roles: LightAttack or HeavyAttack ─────────────────────────
            bool isHeavyRole = role == ApexFluxSingleTriggerRole.HeavyAttack;
            // Only enter Charged state if the game actually produced audio during this pull,
            // so holding a trigger on a weapon with no charged attack never triggers phantom rattle.
            bool isCharging = audioSeenThisPull && deepHoldMs >= ChargeHoldThresholdMs;

            // Impact amplification: air swings stay at a noticeable crisp baseline; connecting hits
            // jump noticeably higher via a punchy curve (x^0.72) across regular and charged attacks.
            float impactBoost = audioActive ? Math.Clamp(impact, 0f, 1f) : 0f;
            float impactCurve = impactBoost > 0f ? MathF.Pow(impactBoost, 0.72f) : 0f;

            // 1. Charged attack: only engages when audio is confirmed during the charge window
            //    (>= 220 ms deep hold), preventing single-attack holds on non-charge weapons from
            //    triggering phantom rattle. Stays in progressive Rattle across the full pull depth.
            if (isCharging || (wasCharged && audioSeenThisPull && chargedRecoilRemainingMs > 0f))
            {
                float holdSinceChargeMs = MathF.Max(0f, deepHoldMs - ChargeHoldThresholdMs);
                float chargeProgress = 1f - MathF.Exp(-holdSinceChargeMs / 650f);

                float startFrac = isHeavyRole
                    ? (0.32f + 0.08f * w) // gentle start: 0.32 (LW) .. 0.40 (HW)
                    : (0.24f + 0.06f * w); // gentle start: 0.24 (LW) .. 0.30 (HW)
                float holdGainFrac = isHeavyRole
                    ? (0.28f + 0.08f * w) // air charge ramps up to ~0.60..0.76 with hold time
                    : (0.24f + 0.06f * w); // air charge ramps up to ~0.48..0.60 with hold time
                float impactAmp = 0.30f * impactCurve;

                float sustainedFrac = Math.Clamp(startFrac + holdGainFrac * chargeProgress + impactAmp, 0.24f, 0.98f);

                rawForce = Math.Clamp(sustainedFrac * maxForce, 0f, maxForce);
                desiredForce = Math.Clamp(rawForce * dutyMultiplier, 0f, maxForce);
                byte forceByte = ForceToByte(desiredForce);
                byte startByte = PullToByte(MathF.Max(pullDeadzone, 0.08f));
                byte pressureByte = (byte)Math.Clamp((int)MathF.Round(forceByte * 0.62f), 1, 255);
                byte freqByte = (byte)Math.Clamp(18 + (int)((0.25f + 0.50f * chargeProgress + 0.25f * impactCurve) * 20f), 16, 40);

                command = new FlydigiTriggerCommand(
                    side,
                    FlydigiTriggerMode.Rattle,
                    startByte,
                    pressureByte,
                    forceByte,
                    freqByte,
                    0);
                return true;
            }

            // 2. Regular attack combo (non-charged tap):
            //    Strict hierarchy at both air-swing baseline and connected impact, with a wide
            //    air-vs-hit gap (~1.7x-1.9x stronger on contact):
            //    - Light Attack: air 0.21..0.29 -> connected hit up to 0.40..0.52.
            //    - Heavy Attack: air 0.35..0.58 -> connected hit up to 0.64..0.96.
            float airBase;
            float hitCeil;
            if (!isHeavyRole)
            {
                airBase = 0.21f + 0.08f * w;  // 0.21 (LW) -> 0.250 (MW) -> 0.29 (HW)
                hitCeil = 0.40f + 0.12f * w;  // 0.40 (LW) -> 0.460 (MW) -> 0.52 (HW)
            }
            else
            {
                airBase = 0.35f + 0.23f * w;  // 0.35 (LW) -> 0.465 (MW) -> 0.58 (HW)
                hitCeil = 0.64f + 0.32f * w;  // 0.64 (LW) -> 0.800 (MW) -> 0.96 (HW)
            }

            // Air swings stay at noticeable airBase; connecting hits bite noticeably toward hitCeil.
            float frac = airBase + (hitCeil - airBase) * impactCurve;
            rawForce = Math.Clamp(frac * maxForce, 0f, maxForce);
            desiredForce = Math.Clamp(rawForce * dutyMultiplier, 0f, maxForce);
            byte regularForceByte = ForceToByte(desiredForce);

            if (isHeavyRole && engineMode == ApexFluxTriggerEngineMode.CombatAwareBreak)
            {
                byte breakStart = PullToByte(MathF.Max(pullDeadzone, 0.14f));
                byte breakLength = (byte)Math.Clamp((int)MathF.Round((0.22f + 0.10f * w) * 255f), 40, 100);
                command = new FlydigiTriggerCommand(
                    side,
                    FlydigiTriggerMode.Break,
                    P0: breakStart,
                    P1: breakLength,
                    P2: regularForceByte,
                    P3: 0,
                    P4: 0);
            }
            else
            {
                byte rampStart = isHeavyRole
                    ? PullToByte(MathF.Max(pullDeadzone, 0.11f))
                    : PullToByte(MathF.Max(pullDeadzone, 0.13f));
                command = new FlydigiTriggerCommand(side, FlydigiTriggerMode.Race, rampStart, regularForceByte);
            }
            return true;
        }

        private static byte ForceToByte(float force)
            => (byte)Math.Clamp((int)MathF.Round(force * 255f), 1, 255);

        private static byte PullToByte(float pullNorm)
            => (byte)Math.Clamp((int)MathF.Round(pullNorm * 255f), 0, 180);
    }
}
