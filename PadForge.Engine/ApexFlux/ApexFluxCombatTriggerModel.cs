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
    /// Controls how quickly charged-attack Rattle strength ramps up while held.
    /// </summary>
    public enum ApexFluxChargeRampSpeed
    {
        Fast = 0,   // tau = 900 ms
        Medium = 1, // tau = 1500 ms (default)
        Slow = 2,   // tau = 2300 ms
    }

    /// <summary>
    /// Resolves effective per-trigger roles and estimates continuous weapon weight
    /// (0.0 = Light weapon, 0.5 = Medium weapon, 1.0 = Heavy weapon) from dual-band audio.
    /// </summary>
    public sealed class ApexFluxWeaponWeightEstimator
    {
        private const float DefaultLightSubShare = 0.34f;
        private const float DefaultHeavySubShare = 0.64f;
        private const float WeightEmaAlpha = 0.22f;

        private float _weight = 0.35f; // Start slightly below medium so light weapons feel swift immediately.
        private float _lightAnchor = DefaultLightSubShare;
        private float _heavyAnchor = DefaultHeavySubShare;
        private ApexFluxGameWeaponProfile _weaponProfile;
        private ApexFluxWeaponClass _matchedClass = ApexFluxWeaponClass.Light;
        private int _pendingSwitchVotes;
        private ApexFluxWeaponClass _pendingClass = ApexFluxWeaponClass.Light;

        public float CurrentWeight => _weight;

        public ApexFluxWeaponClass CurrentWeaponClass
        {
            get
            {
                if (_weaponProfile != null && _weaponProfile.HasAnyCalibratedWeapon)
                    return _matchedClass;
                if (_weight < 0.36f) return ApexFluxWeaponClass.Light;
                if (_weight < 0.68f) return ApexFluxWeaponClass.Medium;
                return ApexFluxWeaponClass.Heavy;
            }
        }

        public void SetWeaponProfile(ApexFluxGameWeaponProfile profile)
        {
            _weaponProfile = profile;
        }

        /// <summary>
        /// Called when the user presses their optional controller weapon-swap combo.
        /// Cycles to the next calibrated weapon class immediately and clears hysteresis
        /// so the next swing locks onto the newly equipped weapon without delay.
        /// </summary>
        public void NotifyWeaponSwap()
        {
            _pendingSwitchVotes = 0;
            if (_weaponProfile != null && _weaponProfile.HasAnyCalibratedWeapon)
            {
                var available = new System.Collections.Generic.List<ApexFluxWeaponClass>(3);
                if (_weaponProfile.Light?.HasAnyData == true) available.Add(ApexFluxWeaponClass.Light);
                if (_weaponProfile.Medium?.HasAnyData == true) available.Add(ApexFluxWeaponClass.Medium);
                if (_weaponProfile.Heavy?.HasAnyData == true) available.Add(ApexFluxWeaponClass.Heavy);

                if (available.Count >= 2)
                {
                    int idx = available.IndexOf(_matchedClass);
                    _matchedClass = available[(idx + 1) % available.Count];
                    _weight = _matchedClass switch
                    {
                        ApexFluxWeaponClass.Light => 0.15f,
                        ApexFluxWeaponClass.Medium => 0.50f,
                        _ => 0.88f,
                    };
                    return;
                }
            }

            // Fallback toggle between Light and Heavy if no weapon profile is calibrated.
            if (_weight < 0.50f)
            {
                _matchedClass = ApexFluxWeaponClass.Heavy;
                _weight = 0.85f;
            }
            else
            {
                _matchedClass = ApexFluxWeaponClass.Light;
                _weight = 0.18f;
            }
        }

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
            _matchedClass = ApexFluxWeaponClass.Light;
            _pendingSwitchVotes = 0;
        }

        /// <summary>
        /// Updates the rolling weapon weight estimate only on clear combat impacts
        /// using spectral timbre (or nearest-neighbor matching against calibrated weapon
        /// templates when available) so quiet air swings never drag a heavy weapon's
        /// weight down or make light weapons drift heavy.
        /// </summary>
        public void ObserveTransient(in AudioHapticDspFrame dsp, bool attackTriggerActiveRecently)
        {
            if (!attackTriggerActiveRecently || dsp.GateGain < 0.45f || dsp.FastEnvelope < 0.025f) return;
            float totalBand = dsp.SubBassEnergy + dsp.MidBassEnergy;
            if (totalBand < 0.008f) return;

            float subShare = dsp.SubBassEnergy / totalBand;

            if (_weaponProfile != null && _weaponProfile.HasAnyCalibratedWeapon)
            {
                float fastEnv = dsp.FastEnvelope;
                float airRatio = (fastEnv + dsp.ChargeAirFastEnv) > 1e-5f
                    ? dsp.ChargeAirFastEnv / (fastEnv + dsp.ChargeAirFastEnv)
                    : 0.35f;

                ApexFluxWeaponClass best = _matchedClass;
                float bestDist = float.MaxValue;
                int anchors = 0;

                void Consider(ApexFluxWeaponClassProfile wp)
                {
                    if (wp == null || !wp.HasTimbreAnchor) return;
                    anchors++;
                    float dSub = subShare - wp.GetAverageSubBassShare();
                    float dAir = (airRatio - wp.GetAverageAirBandRatio()) * 0.45f;
                    float dEnv = (fastEnv - wp.GetAveragePeakFastEnv()) * 0.25f;
                    float dist = dSub * dSub + dAir * dAir + dEnv * dEnv;
                    if (dist < bestDist)
                    {
                        bestDist = dist;
                        best = wp.WeaponClass;
                    }
                }

                Consider(_weaponProfile.Light);
                Consider(_weaponProfile.Medium);
                Consider(_weaponProfile.Heavy);

                if (anchors >= 2)
                {
                    if (best == _matchedClass)
                    {
                        _pendingSwitchVotes = 0;
                    }
                    else
                    {
                        if (best == _pendingClass) _pendingSwitchVotes++;
                        else { _pendingClass = best; _pendingSwitchVotes = 1; }

                        if (_pendingSwitchVotes >= 3)
                        {
                            _matchedClass = best;
                            _pendingSwitchVotes = 0;
                        }
                    }

                    float targetW = _matchedClass switch
                    {
                        ApexFluxWeaponClass.Light => 0.15f,
                        ApexFluxWeaponClass.Medium => 0.50f,
                        _ => 0.90f,
                    };
                    _weight += (targetW - _weight) * 0.30f;
                    return;
                }
            }

            float span = MathF.Max(0.08f, _heavyAnchor - _lightAnchor);
            float normSub = Math.Clamp((subShare - _lightAnchor) / span, 0f, 1f);
            float loudnessCue = Math.Clamp((dsp.FastEnvelope - 0.025f) / 0.095f, 0f, 1f);

            float instantWeight = Math.Clamp(0.90f * normSub + 0.10f * loudnessCue, 0f, 1f);
            _weight += (instantWeight - _weight) * WeightEmaAlpha;
        }
    }

    /// <summary>
    /// Helper that maps trigger roles, pull hold duration, and continuous weapon weight
    /// into deterministic, non-flipping <see cref="FlydigiTriggerCommand"/> outputs.
    /// </summary>
    public static class ApexFluxCombatTriggerModel
    {
        public const float ChargeAudioConfirmMinHoldLightWeaponMs = 320f;
        public const float ChargeAudioConfirmMinHoldHeavyWeaponMs = 420f;
        public const float ChargeAudioRequiredAccumMs = 160f;
        public const float ChargeDeepPullThreshold = 0.45f;
        public const float ChargeExecPeakMinElapsedMs = 250f;
        public const float ChargeExecPeakImpactThreshold = 0.38f;
        public const float ChargePostExecSilenceMs = 350f;
        public const float ChargePostExecQuietImpact = 0.18f;
        public const float ChargeMaxDurationMs = 8000f;
        public const float ChargedRecoilWindowMs = 200f;
        public const float ContactImpactFloor = 0.26f;

        public static float ChargeRampTauMs(ApexFluxChargeRampSpeed speed) => speed switch
        {
            ApexFluxChargeRampSpeed.Fast => 900f,
            ApexFluxChargeRampSpeed.Slow => 2300f,
            _ => 1500f,
        };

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
            float chargeElapsedMs,
            bool chargeConfirmed,
            bool chargeDoneThisPull,
            float freshImpact,
            ApexFluxChargeRampSpeed chargeRampSpeed,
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

            // If an auto-executed charged attack finished while the trigger is still held,
            // drop cleanly to Off (zero resistance) until the user releases and pulls again.
            if (chargeDoneThisPull)
                return false;

            // Clean contact separation: ignore low-level whoosh/tail below ContactImpactFloor (0.26)
            // so air swings stay deterministic at airBase while connecting hits jump noticeably.
            float contactNorm = Math.Clamp((freshImpact - ContactImpactFloor) / (1f - ContactImpactFloor), 0f, 1f);
            float contactCurve = contactNorm > 0f ? MathF.Pow(contactNorm, 0.78f) : 0f;

            // 1. Charged attack: armed only after >= 360 ms unbroken deep hold AND >= 140 ms of
            //    sustained charge audio. Starts gentle and builds smoothly with ChargeRampSpeed.
            if (chargeConfirmed)
            {
                float tauMs = ChargeRampTauMs(chargeRampSpeed);
                float chargeProgress = 1f - MathF.Exp(-MathF.Max(0f, chargeElapsedMs) / tauMs);

                float startFrac = isHeavyRole
                    ? (0.22f + 0.08f * w) // gentle start: 0.22 (LW) .. 0.30 (HW)
                    : (0.16f + 0.06f * w); // gentle start: 0.16 (LW) .. 0.22 (HW)
                float holdGainFrac = isHeavyRole
                    ? (0.48f + 0.12f * w) // builds smoothly up to ~0.70..0.90
                    : (0.40f + 0.10f * w); // builds smoothly up to ~0.56..0.72
                float impactAmp = 0.18f * contactCurve;

                float sustainedFrac = Math.Clamp(startFrac + holdGainFrac * chargeProgress + impactAmp, 0.16f, 0.96f);

                rawForce = Math.Clamp(sustainedFrac * maxForce, 0f, maxForce);
                desiredForce = Math.Clamp(rawForce * dutyMultiplier, 0f, maxForce);
                byte forceByte = ForceToByte(desiredForce);
                byte startByte = PullToByte(MathF.Max(pullDeadzone, 0.08f));
                byte pressureByte = (byte)Math.Clamp((int)MathF.Round(forceByte * 0.58f), 1, 255);
                byte freqByte = (byte)Math.Clamp(16 + (int)((0.20f + 0.55f * chargeProgress + 0.25f * contactCurve) * 22f), 16, 40);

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
            //    Air swings stay consistent at airBase; connecting hits jump cleanly toward hitCeil.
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

            float frac = airBase + (hitCeil - airBase) * contactCurve;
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
