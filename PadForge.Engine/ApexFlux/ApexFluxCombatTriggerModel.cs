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
    /// High-level per-game or per-weapon trigger scheme.
    /// </summary>
    public enum ApexFluxTriggerScheme
    {
        /// <summary>Both triggers follow the same audio-driven curve (Platformer, Balanced).</summary>
        Symmetric = 0,

        /// <summary>L2 = Light Attack, R2 = Heavy Attack (Action RPG / Melee default).</summary>
        MeleeL2LightR2Heavy = 1,

        /// <summary>L2 = Heavy Attack, R2 = Light Attack (swapped melee bindings).</summary>
        MeleeL2HeavyR2Light = 2,

        /// <summary>L2 = Aim / Draw tension, R2 = Fire / Ranged recoil (FPS / Shooter / Hybrid).</summary>
        ShooterL2AimR2Fire = 3,

        /// <summary>User-selected independent roles for L2 and R2.</summary>
        Custom = 4,

        /// <summary>L2 = Fire / Ranged recoil, R2 = Aim / Draw tension (swapped shooter/ranged bindings).</summary>
        ShooterL2FireR2Aim = 5,

        /// <summary>L2 = Brake pedal (hydraulic wall + skid ABS rattle), R2 = Throttle pedal (progressive ramp).</summary>
        RacingL2BrakeR2Throttle = 6,

        /// <summary>L2 = Throttle pedal (progressive ramp), R2 = Brake pedal (hydraulic wall + skid ABS rattle).</summary>
        RacingL2ThrottleR2Brake = 7,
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
        BrakePedal = 6,
        ThrottlePedal = 7,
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
        private int _swapVerifySwingsObserved;
        private int _swapVerifyMaxSwings;
        private readonly float[] _swapSimilarityAccum = new float[6];
        private long _lastSwingObserveMs;
        private bool _lockedUntilNextSwap;
        private ApexFluxWeaponClass? _preTemporaryClass;
        private bool _preTemporaryManualLock;
        private ApexFluxWeaponClass? _preToggleClass;
        private bool _preToggleManualLock;
        private bool _hasConfiguredSwapRules;
        private bool _manualOverrideLocked;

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
            _hasConfiguredSwapRules = profile?.SwapRules != null && profile.SwapRules.Exists(r => !string.IsNullOrWhiteSpace(r.Combo));
        }

        /// <summary>
        /// Computes the next weapon category in the active Loadout's ordered list, wrapping cleanly.
        /// Falls back to calibrated weapon categories or Light/Heavy alternation when needed.
        /// </summary>
        public static ApexFluxWeaponClass ComputeNextWeaponInLoadout(ApexFluxGameWeaponProfile profile, ApexFluxWeaponClass current)
        {
            if (profile != null && profile.HasAnyCalibratedWeapon)
            {
                var ordered = new System.Collections.Generic.List<ApexFluxWeaponClass>(6);
                var activeL = profile.GetActiveLoadout();
                activeL.EnsureWeaponIdsMigrated();
                foreach (string wid in activeL.WeaponIds)
                {
                    var w = profile.FindNamedWeapon(wid);
                    if (w != null && !ordered.Contains(w.Category))
                        ordered.Add(w.Category);
                }

                if (ordered.Count < 2)
                {
                    void AddIfActive(ApexFluxWeaponClass cls)
                    {
                        if (profile.GetWeapon(cls)?.HasAnyData == true && !ordered.Contains(cls))
                            ordered.Add(cls);
                    }
                    AddIfActive(ApexFluxWeaponClass.Light);
                    AddIfActive(ApexFluxWeaponClass.Medium);
                    AddIfActive(ApexFluxWeaponClass.Heavy);
                    AddIfActive(ApexFluxWeaponClass.BowCrossbow);
                    AddIfActive(ApexFluxWeaponClass.MagicSkills);
                    AddIfActive(ApexFluxWeaponClass.Firearms);
                }

                if (ordered.Count >= 2)
                {
                    int idx = ordered.IndexOf(current);
                    return ordered[(idx + 1) % ordered.Count];
                }
                if (ordered.Count == 1)
                    return ordered[0];
            }

            return current == ApexFluxWeaponClass.Light ? ApexFluxWeaponClass.Heavy : ApexFluxWeaponClass.Light;
        }

        /// <summary>
        /// Sets the active weapon class from an explicit cycle/switch action. When
        /// <paramref name="lockAgainstAutoCorrection"/> is true (manual Cycle Weapon), audio
        /// auto-correction is locked out until the next swap rule or loadout switch.
        /// </summary>
        public void SetActiveWeaponFromCycle(ApexFluxWeaponClass target, bool lockAgainstAutoCorrection = false)
        {
            _pendingSwitchVotes = 0;
            _preTemporaryClass = null;
            _preTemporaryManualLock = false;
            _preToggleClass = null;
            _preToggleManualLock = false;
            Array.Clear(_swapSimilarityAccum, 0, _swapSimilarityAccum.Length);
            _matchedClass = target;
            _weight = ClassToDefaultWeight(target);
            _swapVerifySwingsObserved = 0;
            if (lockAgainstAutoCorrection)
            {
                _manualOverrideLocked = true;
                _lockedUntilNextSwap = true;
                _swapVerifyMaxSwings = 0;
            }
            else
            {
                _manualOverrideLocked = false;
                _lockedUntilNextSwap = false;
                _swapVerifyMaxSwings = 8;
            }
        }

        /// <summary>
        /// Cycles to the next weapon strictly in the active Loadout's ordered list,
        /// and arms confidence-based post-swap verification (min 3 swings, continues silently
        /// up to 8 swings until the winner leads runner-up by >= 1.30x, then locks until next swap).
        /// </summary>
        public void NotifyWeaponSwap()
        {
            if (_weaponProfile != null && _weaponProfile.HasAnyCalibratedWeapon)
            {
                ApexFluxWeaponClass next = ComputeNextWeaponInLoadout(_weaponProfile, _matchedClass);
                SetActiveWeaponFromCycle(next);
                return;
            }

            // Fallback toggle between Light and Heavy if no weapon profile is calibrated.
            SetActiveWeaponFromCycle(_weight < 0.50f ? ApexFluxWeaponClass.Heavy : ApexFluxWeaponClass.Light);
            _weight = _matchedClass == ApexFluxWeaponClass.Heavy ? 0.85f : 0.18f;
        }

        /// <summary>Temporarily switches to <paramref name="target"/> while a Hold-Release swap combo (e.g. L1+R2 Bow) is held.</summary>
        public void EnterTemporaryWeapon(ApexFluxWeaponClass target)
        {
            if (!_preTemporaryClass.HasValue)
            {
                _preTemporaryClass = _matchedClass;
                _preTemporaryManualLock = _manualOverrideLocked;
            }
            _matchedClass = target;
            _weight = ClassToDefaultWeight(target);
            _swapVerifySwingsObserved = 0;
            _swapVerifyMaxSwings = 0;
            _manualOverrideLocked = false;
            _lockedUntilNextSwap = true;
        }

        /// <summary>Restores the weapon held before <see cref="EnterTemporaryWeapon"/> when the Hold-Release combo is released.</summary>
        public void ExitTemporaryWeapon()
        {
            if (!_preTemporaryClass.HasValue) return;
            _matchedClass = _preTemporaryClass.Value;
            _weight = ClassToDefaultWeight(_matchedClass);
            _preTemporaryClass = null;
            _manualOverrideLocked = _preTemporaryManualLock;
            _preTemporaryManualLock = false;
            _lockedUntilNextSwap = _manualOverrideLocked || _hasConfiguredSwapRules;
        }

        /// <summary>Toggles to <paramref name="target"/>, or returns to the previous weapon if already on <paramref name="target"/>.</summary>
        public void ToggleTargetWeapon(ApexFluxWeaponClass target)
        {
            _preTemporaryClass = null;
            _preTemporaryManualLock = false;
            _swapVerifySwingsObserved = 0;
            _swapVerifyMaxSwings = 0;
            if (_matchedClass == target && _preToggleClass.HasValue)
            {
                _matchedClass = _preToggleClass.Value;
                _preToggleClass = null;
                _manualOverrideLocked = _preToggleManualLock;
                _preToggleManualLock = false;
            }
            else
            {
                if (!_preToggleClass.HasValue)
                {
                    _preToggleClass = _matchedClass;
                    _preToggleManualLock = _manualOverrideLocked;
                }
                _matchedClass = target;
                _manualOverrideLocked = false;
            }
            _weight = ClassToDefaultWeight(_matchedClass);
            _lockedUntilNextSwap = _manualOverrideLocked || _hasConfiguredSwapRules;
        }

        private static float ClassToDefaultWeight(ApexFluxWeaponClass cls) => cls switch
        {
            ApexFluxWeaponClass.Light => 0.15f,
            ApexFluxWeaponClass.Medium => 0.50f,
            ApexFluxWeaponClass.Heavy => 0.90f,
            ApexFluxWeaponClass.BowCrossbow => 0.35f,
            ApexFluxWeaponClass.MagicSkills => 0.40f,
            _ => 0.55f,
        };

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

        public void Reset(bool preserveActiveWeapon = false)
        {
            _pendingSwitchVotes = 0;
            _swapVerifySwingsObserved = 0;
            _swapVerifyMaxSwings = 0;
            _preTemporaryClass = null;
            _preTemporaryManualLock = false;
            _preToggleClass = null;
            _preToggleManualLock = false;
            Array.Clear(_swapSimilarityAccum, 0, _swapSimilarityAccum.Length);
            _lastSwingObserveMs = 0;
            if (preserveActiveWeapon)
            {
                _weight = ClassToDefaultWeight(_matchedClass);
            }
            else
            {
                _weight = 0.35f;
                _matchedClass = ApexFluxWeaponClass.Light;
                _lockedUntilNextSwap = false;
                _manualOverrideLocked = false;
            }
        }

        /// <summary>
        /// Updates the rolling weapon weight estimate only on clear combat impacts
        /// using spectral timbre (or similarity matching against calibrated weapon
        /// templates, with 3-swing post-swap verification &amp; self-correction).
        /// </summary>
        public void ObserveTransient(in AudioHapticDspFrame dsp, bool attackTriggerActiveRecently)
        {
            if (!attackTriggerActiveRecently || dsp.GateGain < 0.25f || dsp.FastEnvelope < 0.012f) return;
            float totalBand = dsp.SubBassEnergy + dsp.MidBassEnergy;
            if (totalBand < 0.004f) return;

            float subShare = dsp.SubBassEnergy / totalBand;

            if (_weaponProfile != null && _weaponProfile.HasAnyCalibratedWeapon)
            {
                // Debounce per-swing verification to >= 180 ms between distinct swing observations
                // so a single swing's audio frames don't consume all 3 verification swings at once.
                bool isNewSwing = dsp.TimestampMs <= 0 || _lastSwingObserveMs == 0 || (dsp.TimestampMs - _lastSwingObserveMs) >= 180;
                float fastEnv = dsp.FastEnvelope;
                float airRatio = (fastEnv + dsp.ChargeAirFastEnv) > 1e-5f
                    ? dsp.ChargeAirFastEnv / (fastEnv + dsp.ChargeAirFastEnv)
                    : 0.35f;

                ApexFluxWeaponClass best = _matchedClass;
                float bestSim = -1f;
                float currentSim = 0f;
                int anchors = 0;
                Span<float> frameSims = stackalloc float[6];

                for (int i = 0; i < 6; i++)
                {
                    var cls = (ApexFluxWeaponClass)i;
                    var wp = _weaponProfile.GetWeapon(cls);
                    if (wp == null || !wp.HasTimbreAnchor) continue;
                    anchors++;
                    float dSub = subShare - wp.GetAverageSubBassShare();
                    float dAir = (airRatio - wp.GetAverageAirBandRatio()) * 0.45f;
                    float dEnv = (fastEnv - wp.GetAveragePeakFastEnv()) * 0.25f;
                    float dist = dSub * dSub + dAir * dAir + dEnv * dEnv;
                    float sim = 1f / (0.02f + dist);
                    frameSims[i] = sim;
                    if (cls == _matchedClass) currentSim = sim;
                    if (sim > bestSim)
                    {
                        bestSim = sim;
                        best = cls;
                    }
                }

                if (anchors >= 2)
                {
                    if (_manualOverrideLocked)
                    {
                        float lockedW = ClassToDefaultWeight(_matchedClass);
                        _weight += (lockedW - _weight) * 0.30f;
                        return;
                    }
                    if (_swapVerifyMaxSwings > 0)
                    {
                        if (isNewSwing)
                        {
                            _lastSwingObserveMs = dsp.TimestampMs;
                            for (int i = 0; i < 6; i++)
                                _swapSimilarityAccum[i] += frameSims[i];

                            _swapVerifySwingsObserved++;

                            // Find top-1 and top-2 cumulative similarity scores across all calibrated loadout weapons.
                            ApexFluxWeaponClass cumBest = _matchedClass;
                            float cumBestScore = -1f;
                            float cumRunnerUpScore = 0f;
                            float cumCurrentScore = _swapSimilarityAccum[(int)_matchedClass];
                            for (int i = 0; i < 6; i++)
                            {
                                float s = _swapSimilarityAccum[i];
                                if (s > cumBestScore)
                                {
                                    cumRunnerUpScore = MathF.Max(cumRunnerUpScore, cumBestScore);
                                    cumBestScore = s;
                                    cumBest = (ApexFluxWeaponClass)i;
                                }
                                else if (s > cumRunnerUpScore)
                                {
                                    cumRunnerUpScore = s;
                                }
                            }

                            // Swing #1: require a clear 1.35x margin to override the optimistic swap;
                            // Swings #2+: trust the cumulative winner directly (self-corrects noisy swing #1).
                            if (cumBest != _matchedClass
                                && (_swapVerifySwingsObserved >= 2 || cumBestScore >= cumCurrentScore * 1.35f))
                            {
                                _matchedClass = cumBest;
                            }

                            // Lock once we have >= 3 swings AND high confidence (>= 1.30x over runner-up),
                            // or once max 8 verification swings have elapsed.
                            bool highConfidence = _swapVerifySwingsObserved >= 3
                                && (cumRunnerUpScore <= 0f || cumBestScore >= cumRunnerUpScore * 1.30f);
                            if (highConfidence || _swapVerifySwingsObserved >= _swapVerifyMaxSwings)
                            {
                                _swapVerifyMaxSwings = 0;
                                if (_hasConfiguredSwapRules)
                                    _lockedUntilNextSwap = true;
                            }
                        }
                    }
                    else if (isNewSwing && !_preTemporaryClass.HasValue)
                    {
                        _lastSwingObserveMs = dsp.TimestampMs;
                        if (best == _matchedClass)
                        {
                            _pendingSwitchVotes = 0;
                        }
                        else if (!_lockedUntilNextSwap || (currentSim > 0f && bestSim >= currentSim * 1.45f))
                        {
                            if (best == _pendingClass) _pendingSwitchVotes++;
                            else { _pendingClass = best; _pendingSwitchVotes = 1; }

                            // Strong hysteresis when locked after a swap (4 consecutive clear swings to recover
                            // from a missed swap key), or 2-3 swings when unlocked (initial launch / loadout switch).
                            int requiredVotes = _lockedUntilNextSwap
                                ? 4
                                : ((currentSim > 0f && bestSim >= currentSim * 2.2f) ? 2 : 3);
                            if (_pendingSwitchVotes >= requiredVotes)
                            {
                                _matchedClass = best;
                                _pendingSwitchVotes = 0;
                            }
                        }
                    }

                    float targetW = ClassToDefaultWeight(_matchedClass);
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
                ApexFluxTriggerScheme.ShooterL2FireR2Aim =>
                    side == FlydigiTriggerSide.Left ? ApexFluxSingleTriggerRole.FireRanged : ApexFluxSingleTriggerRole.AimDraw,
                ApexFluxTriggerScheme.RacingL2BrakeR2Throttle =>
                    side == FlydigiTriggerSide.Left ? ApexFluxSingleTriggerRole.BrakePedal : ApexFluxSingleTriggerRole.ThrottlePedal,
                ApexFluxTriggerScheme.RacingL2ThrottleR2Brake =>
                    side == FlydigiTriggerSide.Left ? ApexFluxSingleTriggerRole.ThrottlePedal : ApexFluxSingleTriggerRole.BrakePedal,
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

            if (role == ApexFluxSingleTriggerRole.ThrottlePedal)
            {
                // Smooth progressive pedal spring + gentle engine-bass feel; never locks up or rattles harshly.
                float enginePulse = audioActive ? 0.16f * impact : 0f;
                rawForce = Math.Clamp(maxForce * Math.Clamp(0.16f + 0.40f * pullNorm + enginePulse, 0.14f, 0.72f), 0f, maxForce);
                desiredForce = Math.Clamp(rawForce * dutyMultiplier, 0f, maxForce);
                byte forceByte = ForceToByte(desiredForce);
                byte startByte = PullToByte(pullDeadzone);
                command = new FlydigiTriggerCommand(side, FlydigiTriggerMode.Race, startByte, forceByte);
                return true;
            }

            if (role == ApexFluxSingleTriggerRole.BrakePedal)
            {
                // Firm hydraulic brake wall; transitions into ABS/wheel-lock rattle only on deep braking
                // accompanied by tire-skid high-band spike or sharp bass/curb impact.
                bool skidOrAbsSpike = pullNorm >= 0.45f
                    && (dsp.ChargeAirFastEnv > MathF.Max(dsp.ChargeAirSlowFloor * 1.85f, 0.016f)
                        || (audioActive && impact >= 0.48f));
                rawForce = Math.Clamp(maxForce * Math.Clamp(0.32f + 0.44f * pullNorm + (skidOrAbsSpike ? 0.16f : 0f), 0.24f, 0.90f), 0f, maxForce);
                desiredForce = Math.Clamp(rawForce * dutyMultiplier, 0f, maxForce);
                byte forceByte = ForceToByte(desiredForce);
                byte startByte = PullToByte(MathF.Max(pullDeadzone, 0.08f));
                if (skidOrAbsSpike)
                {
                    byte freqByte = (byte)Math.Clamp(26 + (int)(impact * 18f), 24, 44);
                    command = new FlydigiTriggerCommand(
                        side,
                        FlydigiTriggerMode.Rattle,
                        startByte,
                        Math.Max((byte)1, (byte)(forceByte * 55 / 100)),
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

            if (role == ApexFluxSingleTriggerRole.AimDraw)
            {
                if (chargeDoneThisPull)
                    return false;
                if (!chargeConfirmed)
                {
                    float holdRamp = Math.Clamp(pullHoldMs / 350f, 0.35f, 1.0f);
                    rawForce = Math.Clamp(maxForce * (0.24f + 0.18f * holdRamp), 0f, maxForce);
                    desiredForce = Math.Clamp(rawForce * dutyMultiplier, 0f, maxForce);
                    byte forceByte = ForceToByte(desiredForce);
                    byte startByte = PullToByte(MathF.Max(pullDeadzone, 0.12f));
                    command = new FlydigiTriggerCommand(side, FlydigiTriggerMode.Race, startByte, forceByte);
                    return true;
                }
            }

            if (role == ApexFluxSingleTriggerRole.FireRanged)
            {
                if (chargeDoneThisPull)
                    return false;
                if (!chargeConfirmed)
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

            // ── Weapon action roles: LightAttack, HeavyAttack, AimDraw, FireRanged ─
            bool isHeavyRole = role == ApexFluxSingleTriggerRole.HeavyAttack
                || role == ApexFluxSingleTriggerRole.FireRanged;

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
