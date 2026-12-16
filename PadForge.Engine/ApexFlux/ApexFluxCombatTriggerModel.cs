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
        public const float ChargeHoldThresholdMs = 240f;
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
            bool isCharging = deepHoldMs >= ChargeHoldThresholdMs;

            // 1. Charged attack: sustained progressive tension while held (never drops when
            //    frontloaded audio fades) + crisp Rattle recoil on charged impact/release.
            if (isCharging || (wasCharged && chargedRecoilRemainingMs > 0f))
            {
                float chargeProgress = Math.Clamp((deepHoldMs - ChargeHoldThresholdMs) / 700f, 0f, 1f);
                float baseChargeFrac = isHeavyRole
                    ? (0.62f + 0.20f * w) // 0.62 (light weapon heavy charge) .. 0.82 (heavy weapon heavy charge)
                    : (0.48f + 0.18f * w); // 0.48 (light weapon light charge) .. 0.66 (heavy weapon light charge)
                float sustainedFrac = Math.Clamp(baseChargeFrac + 0.14f * chargeProgress + 0.08f * impact, 0.45f, 0.96f);

                rawForce = Math.Clamp(sustainedFrac * maxForce, 0f, maxForce);
                desiredForce = Math.Clamp(rawForce * dutyMultiplier, 0f, maxForce);
                byte forceByte = ForceToByte(desiredForce);
                byte startByte = PullToByte(MathF.Max(pullDeadzone, 0.10f));

                // Recoil burst on strong charged impact or during charged-release recoil window.
                bool recoilBurst = chargedRecoilRemainingMs > 0f
                    || (chargeProgress >= 0.35f && audioActive && impact >= 0.35f);
                if (recoilBurst)
                {
                    byte freqByte = (byte)Math.Clamp(22 + (int)((0.4f + 0.6f * (1f - w)) * 22f), 18, 44);
                    command = new FlydigiTriggerCommand(
                        side,
                        FlydigiTriggerMode.Rattle,
                        startByte,
                        Math.Max((byte)1, (byte)(forceByte * 0.55f)),
                        forceByte,
                        freqByte,
                        0);
                }
                else
                {
                    command = new FlydigiTriggerCommand(side, FlydigiTriggerMode.Race, startByte, forceByte);
                }
                return true;
            }

            // 2. Regular attack combo (non-charged tap):
            //    Strict hierarchy: Light/Light < Medium/Light < Heavy/Light < Light/Heavy < Medium/Heavy < Heavy/Heavy.
            //    - Light Attack: subtle consistent floor (~0.18..0.22 light weapon -> ~0.34..0.40 heavy weapon).
            //    - Heavy Attack: firmer resistance (~0.48..0.56 light weapon -> ~0.74..0.88 heavy weapon).
            float tierFloor;
            float tierCeil;
            if (!isHeavyRole)
            {
                tierFloor = 0.18f + 0.16f * w; // 0.18 (light) -> 0.26 (med) -> 0.34 (heavy)
                tierCeil = 0.22f + 0.18f * w;  // 0.22 (light) -> 0.31 (med) -> 0.40 (heavy)
            }
            else
            {
                tierFloor = 0.48f + 0.26f * w; // 0.48 (light) -> 0.61 (med) -> 0.74 (heavy)
                tierCeil = 0.56f + 0.32f * w;  // 0.56 (light) -> 0.72 (med) -> 0.88 (heavy)
            }

            float impactBlend = audioActive ? Math.Clamp(impact, 0f, 1f) : 0.25f;
            float frac = tierFloor + (tierCeil - tierFloor) * impactBlend;
            rawForce = Math.Clamp(frac * maxForce, 0f, maxForce);
            desiredForce = Math.Clamp(rawForce * dutyMultiplier, 0f, maxForce);
            byte regularForceByte = ForceToByte(desiredForce);

            if (isHeavyRole && engineMode == ApexFluxTriggerEngineMode.CombatAwareBreak)
            {
                // Option B: tactile Break snap-wall for regular Heavy attacks.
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
                // Option A (and all Light attacks): smooth Race ramp (deeper start for Light so fast combos stay swift).
                byte rampStart = isHeavyRole
                    ? PullToByte(MathF.Max(pullDeadzone, 0.12f))
                    : PullToByte(MathF.Max(pullDeadzone, 0.22f));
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
