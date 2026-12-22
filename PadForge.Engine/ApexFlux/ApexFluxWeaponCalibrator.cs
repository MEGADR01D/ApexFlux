using System;
using System.Collections.Generic;
using System.Linq;

namespace PadForge.Engine.ApexFlux
{
    public readonly record struct ApexFluxWeaponCalibratorStatus(
        bool IsActive,
        bool IsWizardMode,
        ApexFluxWeaponClass WeaponClass,
        ApexFluxWeaponMoveKind CurrentMove,
        int StepIndex,
        int TotalSteps,
        int CapturedSwings,
        int TargetSwings,
        string Headline,
        string Instruction);

    /// <summary>
    /// Guided per-game weapon trigger calibrator.
    /// Supports both a hands-free auto-transition wizard (zero alt-tabbing) and single-move
    /// out-of-order recording for Light / Medium / Heavy weapons.
    /// </summary>
    public sealed class ApexFluxWeaponCalibrator
    {
        private readonly object _gate = new();

        private bool _isActive;
        private bool _isWizard;
        private ApexFluxGameWeaponProfile _workingProfile;
        private ApexFluxWeaponClass _weaponClass;
        private string _targetWeaponId;
        private string _lastWarning = string.Empty;
        private readonly List<ApexFluxWeaponMoveKind> _queue = new();
        private int _queueIndex;

        private long _stepStartMs;
        private byte _lastLeftTrigger;
        private byte _lastRightTrigger;
        private bool _triggerPulled;
        private long _pullStartMs;
        private long _pullReleaseMs;
        private bool _inPostReleaseWindow;

        // Per-step sample accumulators
        private readonly List<float> _ambientBassSamples = new();
        private readonly List<float> _ambientAirSamples = new();

        private readonly List<(float subShare, float airRatio, float peakFast, float peakAir, float durMs)> _swingSamples = new();
        private float _curSwingPeakFast;
        private float _curSwingPeakAir;
        private float _curSwingSubSum;
        private float _curSwingMidSum;
        private int _curSwingEnergyFrames;
        private long _curSwingLastLoudMs;
        private long _lastCompletedSwingMs;

        // Charged attack accumulators (supports 1 or more charge holds before user presses Save)
        private readonly List<(long holdDurMs, long peakDuringHoldMs, bool decayedBeforeRelease, float peakDuringHold, float peakPostRelease, float preReleaseEnv, bool usesAir, float avgBass, float avgAir)> _chargedSamples = new();
        private bool _chargeHoldQualified;
        private float _chargePeakDuringHold;
        private float _chargePeakPostRelease;
        private float _chargeLastPreReleaseEnv;
        private long _chargePeakDuringHoldMs;
        private float _chargeSustainedBassSum;
        private float _chargeSustainedAirSum;
        private int _chargeSustainedFrames;
        private long _chargeHoldDurationMs;
        private bool _chargeDecayedBeforeRelease;
        private long _chargeSilenceBeforeReleaseMs;
        private long _lastFrameMs;

        public bool IsActive
        {
            get { lock (_gate) return _isActive; }
        }

        public string LastWarning
        {
            get { lock (_gate) return _lastWarning; }
        }

        public void StartWizard(
            ApexFluxGameWeaponProfile existingProfile,
            ApexFluxWeaponClass weaponClass,
            bool includeAmbientStep,
            long nowMs,
            string targetWeaponId = null)
        {
            lock (_gate)
            {
                _workingProfile = existingProfile?.Clone() ?? new ApexFluxGameWeaponProfile();
                _workingProfile.EnsureLibraryInitialized();
                _weaponClass = weaponClass;
                _targetWeaponId = targetWeaponId;
                _lastWarning = string.Empty;
                _isWizard = true;
                _queue.Clear();
                if (includeAmbientStep) _queue.Add(ApexFluxWeaponMoveKind.Ambient);
                _queue.Add(ApexFluxWeaponMoveKind.LightAttack);
                _queue.Add(ApexFluxWeaponMoveKind.HeavyAttack);
                _queue.Add(ApexFluxWeaponMoveKind.LightCharged);
                _queue.Add(ApexFluxWeaponMoveKind.HeavyCharged);
                _queue.Add(ApexFluxWeaponMoveKind.PlungeAttack);
                _queueIndex = 0;
                _isActive = true;
                ResetStepStateLocked(nowMs);
            }
        }

        public void StartSingleMove(
            ApexFluxGameWeaponProfile existingProfile,
            ApexFluxWeaponClass weaponClass,
            ApexFluxWeaponMoveKind move,
            long nowMs,
            string targetWeaponId = null)
        {
            lock (_gate)
            {
                _workingProfile = existingProfile?.Clone() ?? new ApexFluxGameWeaponProfile();
                _workingProfile.EnsureLibraryInitialized();
                _weaponClass = weaponClass;
                _targetWeaponId = targetWeaponId;
                _lastWarning = string.Empty;
                _isWizard = false;
                _queue.Clear();
                _queue.Add(move);
                _queueIndex = 0;
                _isActive = true;
                ResetStepStateLocked(nowMs);
            }
        }

        /// <summary>
        /// Saves all captured samples for the current step and advances to the next step
        /// (or finishes the session if this was the last step / single-move recording).
        /// </summary>
        public bool SaveCurrentStepAndAdvance(
            long nowMs,
            out ApexFluxGameWeaponProfile completedProfile,
            out bool hadData)
        {
            lock (_gate)
            {
                completedProfile = null;
                hadData = false;
                if (!_isActive) return false;

                var move = CurrentMoveLocked();
                if (move == ApexFluxWeaponMoveKind.Ambient)
                {
                    if (_ambientBassSamples.Count >= 5)
                    {
                        _workingProfile.AmbientBassFloor = Math.Clamp(Percentile(_ambientBassSamples, 0.70f), 0.002f, 0.15f);
                        _workingProfile.AmbientAirFloor = Math.Clamp(Percentile(_ambientAirSamples, 0.70f), 0.002f, 0.20f);
                        _workingProfile.HasAmbientBaseline = true;
                        hadData = true;
                    }
                }
                else if (move == ApexFluxWeaponMoveKind.LightAttack
                    || move == ApexFluxWeaponMoveKind.HeavyAttack
                    || move == ApexFluxWeaponMoveKind.PlungeAttack)
                {
                    // Finalize any in-progress swing before committing.
                    TryFinalizePendingSwingLocked(nowMs, force: true);
                    if (_swingSamples.Count > 0)
                    {
                        CommitSwingMoveLocked(move);
                        hadData = true;
                    }
                }
                else if (move == ApexFluxWeaponMoveKind.LightCharged
                    || move == ApexFluxWeaponMoveKind.HeavyCharged)
                {
                    // Finalize any active/post-release charge hold before committing.
                    TryFinalizePendingChargeLocked(nowMs, force: true);
                    if (_chargedSamples.Count > 0)
                    {
                        CommitChargedMoveLocked(move);
                        hadData = true;
                    }
                }

                return AdvanceOrFinishLocked(nowMs, out completedProfile);
            }
        }

        /// <summary>
        /// Skips the current step (leaving its existing Auto/None/Calibrated state unchanged)
        /// and advances to the next step. Returns true if the entire session finished.
        /// </summary>
        public bool SkipCurrentStep(long nowMs, out ApexFluxGameWeaponProfile completedProfile)
        {
            lock (_gate)
            {
                completedProfile = null;
                if (!_isActive) return false;
                return AdvanceOrFinishLocked(nowMs, out completedProfile);
            }
        }

        public ApexFluxGameWeaponProfile StopAndCancel()
        {
            lock (_gate)
            {
                var p = _workingProfile?.Clone();
                _isActive = false;
                _queue.Clear();
                return p;
            }
        }

        public void RecordTriggerState(byte leftTrigger, byte rightTrigger, long nowMs)
        {
            lock (_gate)
            {
                if (!_isActive) return;
                _lastLeftTrigger = leftTrigger;
                _lastRightTrigger = rightTrigger;

                bool pulledNow = leftTrigger >= 38 || rightTrigger >= 38; // ~15%
                bool deepNow = leftTrigger >= 115 || rightTrigger >= 115; // ~45%

                var move = CurrentMoveLocked();
                if (move == ApexFluxWeaponMoveKind.LightCharged || move == ApexFluxWeaponMoveKind.HeavyCharged)
                {
                    if (deepNow && !_triggerPulled)
                    {
                        _triggerPulled = true;
                        _pullStartMs = nowMs;
                        _inPostReleaseWindow = false;
                        _chargeHoldQualified = false;
                        _chargePeakDuringHold = 0f;
                        _chargePeakPostRelease = 0f;
                        _chargePeakDuringHoldMs = 0;
                        _chargeSustainedBassSum = 0f;
                        _chargeSustainedAirSum = 0f;
                        _chargeSustainedFrames = 0;
                        _chargeDecayedBeforeRelease = false;
                        _chargeSilenceBeforeReleaseMs = 0;
                    }
                    else if (!deepNow && _triggerPulled)
                    {
                        _triggerPulled = false;
                        _chargeHoldDurationMs = Math.Max(0, nowMs - _pullStartMs);
                        if (_chargeHoldDurationMs >= 450)
                        {
                            _chargeHoldQualified = true;
                            _pullReleaseMs = nowMs;
                            _inPostReleaseWindow = true;
                        }
                    }
                }
                else if (move != ApexFluxWeaponMoveKind.Ambient)
                {
                    if (pulledNow && !_triggerPulled)
                    {
                        _triggerPulled = true;
                        _pullStartMs = nowMs;
                        _curSwingPeakFast = 0f;
                        _curSwingPeakAir = 0f;
                        _curSwingSubSum = 0f;
                        _curSwingMidSum = 0f;
                        _curSwingEnergyFrames = 0;
                        _curSwingLastLoudMs = nowMs;
                    }
                    else if (!pulledNow && _triggerPulled)
                    {
                        _triggerPulled = false;
                        _pullReleaseMs = nowMs;
                    }
                }
            }
        }

        /// <summary>
        /// Feeds one DSP audio frame. Returns <c>stepCompleted</c> when a step auto-advances
        /// and <c>sessionFinished</c> + <c>savedProfile</c> when all queued steps are done.
        /// </summary>
        public void RecordFrame(
            in AudioHapticDspFrame frame,
            out bool stepCompleted,
            out bool sessionFinished,
            out ApexFluxGameWeaponProfile savedProfile)
        {
            stepCompleted = false;
            sessionFinished = false;
            savedProfile = null;

            lock (_gate)
            {
                if (!_isActive) return;

                long nowMs = frame.TimestampMs > 0 ? frame.TimestampMs : Environment.TickCount64;
                long dtMs = _lastFrameMs > 0 ? Math.Clamp(nowMs - _lastFrameMs, 1, 100) : 10;
                _lastFrameMs = nowMs;

                var move = CurrentMoveLocked();
                if (move == ApexFluxWeaponMoveKind.Ambient)
                {
                    _ambientBassSamples.Add(frame.FastEnvelope);
                    _ambientAirSamples.Add(frame.ChargeAirFastEnv);
                    if (nowMs - _stepStartMs >= 2000 && _ambientBassSamples.Count >= 10)
                    {
                        _workingProfile.AmbientBassFloor = Math.Clamp(Percentile(_ambientBassSamples, 0.70f), 0.002f, 0.15f);
                        _workingProfile.AmbientAirFloor = Math.Clamp(Percentile(_ambientAirSamples, 0.70f), 0.002f, 0.20f);
                        _workingProfile.HasAmbientBaseline = true;
                        stepCompleted = true;
                        sessionFinished = AdvanceOrFinishLocked(nowMs, out savedProfile);
                    }
                    return;
                }

                if (move == ApexFluxWeaponMoveKind.LightAttack
                    || move == ApexFluxWeaponMoveKind.HeavyAttack
                    || move == ApexFluxWeaponMoveKind.PlungeAttack)
                {
                    float bassFloor = _workingProfile.HasAmbientBaseline
                        ? MathF.Max(_workingProfile.AmbientBassFloor, frame.SlowFloor * 0.6f)
                        : MathF.Max(frame.SlowFloor, 0.003f);

                    bool swingActive = _triggerPulled || (nowMs - _pullReleaseMs <= 450 && _pullReleaseMs > 0);
                    if (swingActive && frame.FastEnvelope >= MathF.Max(0.015f, bassFloor * 1.35f))
                    {
                        if (frame.FastEnvelope > _curSwingPeakFast) _curSwingPeakFast = frame.FastEnvelope;
                        if (frame.ChargeAirFastEnv > _curSwingPeakAir) _curSwingPeakAir = frame.ChargeAirFastEnv;
                        _curSwingSubSum += frame.SubBassEnergy;
                        _curSwingMidSum += frame.MidBassEnergy;
                        _curSwingEnergyFrames++;
                        _curSwingLastLoudMs = nowMs;
                    }

                    // Keep accumulating every swing cleanly until user presses Save & Next shortcut!
                    TryFinalizePendingSwingLocked(nowMs, force: false);
                    return;
                }

                // Charged moves: LightCharged / HeavyCharged (keep accumulating until user presses Save & Next!)
                if (_triggerPulled)
                {
                    _chargeLastPreReleaseEnv = frame.FastEnvelope;
                    long holdMs = nowMs - _pullStartMs;
                    if (holdMs >= 250)
                    {
                        _chargeSustainedBassSum += frame.FastEnvelope;
                        _chargeSustainedAirSum += frame.ChargeAirFastEnv;
                        _chargeSustainedFrames++;

                        if (frame.FastEnvelope > _chargePeakDuringHold)
                        {
                            _chargePeakDuringHold = frame.FastEnvelope;
                            _chargePeakDuringHoldMs = holdMs;
                            _chargeSilenceBeforeReleaseMs = 0;
                        }
                        else if (_chargePeakDuringHold >= 0.045f
                            && holdMs - _chargePeakDuringHoldMs >= 250
                            && frame.FastEnvelope < _chargePeakDuringHold * 0.42f)
                        {
                            _chargeSilenceBeforeReleaseMs += dtMs;
                            if (_chargeSilenceBeforeReleaseMs >= 300)
                                _chargeDecayedBeforeRelease = true;
                        }
                    }
                }
                else if (_inPostReleaseWindow && _chargeHoldQualified)
                {
                    if (frame.FastEnvelope > _chargePeakPostRelease)
                        _chargePeakPostRelease = frame.FastEnvelope;

                    if (nowMs - _pullReleaseMs >= 500)
                    {
                        TryFinalizePendingChargeLocked(nowMs, force: true);
                    }
                }
            }
        }

        public ApexFluxWeaponCalibratorStatus GetStatus(string saveHotkeyDisplay, string skipHotkeyDisplay)
        {
            lock (_gate)
            {
                if (!_isActive || _queue.Count == 0)
                    return new ApexFluxWeaponCalibratorStatus(false, false, _weaponClass, ApexFluxWeaponMoveKind.Ambient, 0, 0, 0, 0, string.Empty, string.Empty);

                var move = CurrentMoveLocked();
                string wName = _weaponClass.ToString();
                bool isCharge = move == ApexFluxWeaponMoveKind.LightCharged || move == ApexFluxWeaponMoveKind.HeavyCharged;
                int captured = move == ApexFluxWeaponMoveKind.Ambient
                    ? 0
                    : (isCharge ? _chargedSamples.Count : _swingSamples.Count);

                string moveLabel = move switch
                {
                    ApexFluxWeaponMoveKind.Ambient => "Quiet Ambient Baseline (2s)",
                    ApexFluxWeaponMoveKind.LightAttack => $"{wName} Weapon: Light Attack (LA)",
                    ApexFluxWeaponMoveKind.HeavyAttack => $"{wName} Weapon: Heavy Attack (HA)",
                    ApexFluxWeaponMoveKind.LightCharged => $"{wName} Weapon: Light Charged (LCA)",
                    ApexFluxWeaponMoveKind.HeavyCharged => $"{wName} Weapon: Heavy Charged (HCA)",
                    ApexFluxWeaponMoveKind.PlungeAttack => $"{wName} Weapon: Plunge / Heavy Hit",
                    _ => move.ToString(),
                };
                string saveWord = _isWizard ? "Save & Next" : "Save & Done";
                string skipWord = _isWizard ? "Skip" : "Cancel";
                string action = move switch
                {
                    ApexFluxWeaponMoveKind.Ambient => $"Stand still 2s... | {saveHotkeyDisplay} {saveWord} | {skipHotkeyDisplay} {skipWord}",
                    ApexFluxWeaponMoveKind.LightAttack => $"Do Light Attacks (captured: {captured}) | {saveHotkeyDisplay} {saveWord} | {skipHotkeyDisplay} {skipWord}",
                    ApexFluxWeaponMoveKind.HeavyAttack => $"Do Heavy Attacks (captured: {captured}) | {saveHotkeyDisplay} {saveWord} | {skipHotkeyDisplay} {skipWord}",
                    ApexFluxWeaponMoveKind.LightCharged => $"Hold Light Charged (captured: {captured}) | {saveHotkeyDisplay} {saveWord} | {skipHotkeyDisplay} {skipWord}",
                    ApexFluxWeaponMoveKind.HeavyCharged => $"Hold Heavy Charged (captured: {captured}) | {saveHotkeyDisplay} {saveWord} | {skipHotkeyDisplay} {skipWord}",
                    ApexFluxWeaponMoveKind.PlungeAttack => $"Do Plunge / Heavy Hit (captured: {captured}) | {saveHotkeyDisplay} {saveWord} | {skipHotkeyDisplay} {skipWord}",
                    _ => string.Empty,
                };
                string prefix = _isWizard
                    ? $"● WEAPON WIZARD [{_queueIndex + 1}/{_queue.Count}] {moveLabel}"
                    : $"● WEAPON CAL: {moveLabel}";

                return new ApexFluxWeaponCalibratorStatus(
                    true, _isWizard, _weaponClass, move, _queueIndex + 1, _queue.Count, captured, 0, prefix, action);
            }
        }

        private void TryFinalizePendingSwingLocked(long nowMs, bool force)
        {
            if (_curSwingPeakFast < 0.018f || _curSwingEnergyFrames < 2) return;
            if (!force && (_triggerPulled || nowMs - _curSwingLastLoudMs < 220 || nowMs - _lastCompletedSwingMs < 280))
                return;

            float totalBand = _curSwingSubSum + _curSwingMidSum;
            float subShare = totalBand > 1e-5f ? _curSwingSubSum / totalBand : 0.45f;
            float airRatio = (_curSwingPeakFast + _curSwingPeakAir) > 1e-5f
                ? _curSwingPeakAir / (_curSwingPeakFast + _curSwingPeakAir)
                : 0.35f;
            float durMs = Math.Clamp(_curSwingLastLoudMs - _pullStartMs, 80f, 1500f);

            _swingSamples.Add((subShare, airRatio, _curSwingPeakFast, _curSwingPeakAir, durMs));
            _lastCompletedSwingMs = nowMs;
            _curSwingPeakFast = 0f;
            _curSwingPeakAir = 0f;
            _curSwingSubSum = 0f;
            _curSwingMidSum = 0f;
            _curSwingEnergyFrames = 0;
        }

        private void TryFinalizePendingChargeLocked(long nowMs, bool force)
        {
            bool activeLongEnough = _triggerPulled && (nowMs - _pullStartMs) >= 450;
            if (!_chargeHoldQualified && !(force && activeLongEnough)) return;

            if (activeLongEnough && !_chargeHoldQualified)
                _chargeHoldDurationMs = Math.Max(450, nowMs - _pullStartMs);

            int frames = Math.Max(1, _chargeSustainedFrames);
            float avgBass = _chargeSustainedBassSum / frames;
            float avgAir = _chargeSustainedAirSum / frames;
            float ambAir = _workingProfile.HasAmbientBaseline ? MathF.Max(_workingProfile.AmbientAirFloor, 0.002f) : 0.006f;
            bool usesAir = avgAir >= MathF.Max(0.010f, ambAir * 1.35f) && avgAir >= avgBass * 0.65f;

            _chargedSamples.Add((
                _chargeHoldDurationMs,
                _chargePeakDuringHoldMs,
                _chargeDecayedBeforeRelease,
                _chargePeakDuringHold,
                _chargePeakPostRelease,
                _chargeLastPreReleaseEnv,
                usesAir,
                avgBass,
                avgAir));
            _inPostReleaseWindow = false;
            _chargeHoldQualified = false;
            _chargePeakDuringHold = 0f;
            _chargePeakPostRelease = 0f;
            _chargePeakDuringHoldMs = 0;
            _chargeSustainedBassSum = 0f;
            _chargeSustainedAirSum = 0f;
            _chargeSustainedFrames = 0;
            _chargeDecayedBeforeRelease = false;
            _chargeSilenceBeforeReleaseMs = 0;
        }

        private ApexFluxWeaponClassProfile ResolveTargetWeaponLocked()
        {
            var named = _workingProfile.FindNamedWeapon(_targetWeaponId);
            if (named?.Data != null) return named.Data;

            var active = _workingProfile.GetActiveLoadout();
            string activeSlotId = _weaponClass switch
            {
                ApexFluxWeaponClass.Light => active.LightWeaponId,
                ApexFluxWeaponClass.Medium => active.MediumWeaponId,
                ApexFluxWeaponClass.Heavy => active.HeavyWeaponId,
                ApexFluxWeaponClass.BowCrossbow => active.RangedWeaponId,
                ApexFluxWeaponClass.MagicSkills => active.SpecialWeaponId,
                _ => active.FirearmsWeaponId,
            };
            var slotNamed = _workingProfile.FindNamedWeapon(activeSlotId)
                ?? _workingProfile.NamedWeapons.FirstOrDefault(w => w.Category == _weaponClass);
            if (slotNamed?.Data != null) return slotNamed.Data;
            return _workingProfile.GetWeapon(_weaponClass);
        }

        private void CommitSwingMoveLocked(ApexFluxWeaponMoveKind move)
        {
            if (_swingSamples.Count == 0) return;

            // Median inside the pass rejects any single accidental wrong swing.
            float medSub = Median(_swingSamples.Select(s => s.subShare).ToList());
            float medAir = Median(_swingSamples.Select(s => s.airRatio).ToList());
            float medDur = Median(_swingSamples.Select(s => s.durMs).ToList());
            float peakFast = _swingSamples.Max(s => s.peakFast);
            float peakAir = _swingSamples.Max(s => s.peakAir);

            var wp = ResolveTargetWeaponLocked();
            var existing = move switch
            {
                ApexFluxWeaponMoveKind.LightAttack => wp.LightAttack,
                ApexFluxWeaponMoveKind.HeavyAttack => wp.HeavyAttack,
                _ => wp.PlungeAttack,
            };

            ApexFluxMoveSignature sig;
            if (existing != null && existing.IsCalibrated && !existing.IsDisabled)
            {
                // Outlier guard: reject pass if SubBassShare differs by > 22% from existing signature.
                if (MathF.Abs(medSub - existing.SubBassShare) > 0.22f)
                {
                    _lastWarning = $"Pass ignored: Sub {medSub * 100f:F0}% didn't match existing {existing.SubBassShare * 100f:F0}% (click Clear to re-record fresh).";
                    return;
                }

                int prevPasses = Math.Max(1, existing.PassCount);
                float oldW = prevPasses / (float)(prevPasses + 1);
                float newW = 1f - oldW;
                sig = new ApexFluxMoveSignature
                {
                    IsCalibrated = true,
                    IsDisabled = false,
                    SubBassShare = existing.SubBassShare * oldW + medSub * newW,
                    AirBandRatio = existing.AirBandRatio * oldW + medAir * newW,
                    PeakFastEnv = existing.PeakFastEnv * oldW + peakFast * newW,
                    PeakAirEnv = existing.PeakAirEnv * oldW + peakAir * newW,
                    DurationMs = existing.DurationMs * oldW + medDur * newW,
                    SampleCount = existing.SampleCount + _swingSamples.Count,
                    PassCount = prevPasses + 1,
                };
            }
            else
            {
                sig = new ApexFluxMoveSignature
                {
                    IsCalibrated = true,
                    IsDisabled = false,
                    SubBassShare = medSub,
                    AirBandRatio = medAir,
                    PeakFastEnv = peakFast,
                    PeakAirEnv = peakAir,
                    DurationMs = medDur,
                    SampleCount = _swingSamples.Count,
                    PassCount = 1,
                };
            }

            if (move == ApexFluxWeaponMoveKind.LightAttack) wp.LightAttack = sig;
            else if (move == ApexFluxWeaponMoveKind.HeavyAttack) wp.HeavyAttack = sig;
            else if (move == ApexFluxWeaponMoveKind.PlungeAttack) wp.PlungeAttack = sig;
            _workingProfile.SyncActiveLoadoutToSlots();
        }

        private void CommitChargedMoveLocked(ApexFluxWeaponMoveKind move)
        {
            if (_chargedSamples.Count == 0) return;

            // Tight +-220 ms fixed-duration epsilon + hold-duration variance + post-release burst check:
            // - Bows / Crossbows always default to HoldToRelease.
            // - If the user intentionally held for varying durations (>= 450 ms spread) OR any hold
            //   had a post-release audio burst (>= 0.015 and >= 1.35x pre-release level), classify as HoldToRelease!
            // - AutoExecute ONLY applies if peak timing was fixed within +-220 ms AND holds didn't vary
            //   with post-release bursts AND all holds decayed cleanly while still held.
            int postReleaseBurstCount = _chargedSamples.Count(s =>
                s.peakPostRelease >= 0.015f
                && (s.peakPostRelease >= s.preReleaseEnv * 1.35f || s.peakPostRelease >= s.peakDuringHold * 0.35f));
            int decayedPreReleaseCount = _chargedSamples.Count(s => s.decayedBeforeRelease);

            ApexFluxChargeReleaseType releaseType;
            if (_weaponClass == ApexFluxWeaponClass.BowCrossbow)
            {
                releaseType = ApexFluxChargeReleaseType.HoldToRelease;
            }
            else if (_chargedSamples.Count >= 2)
            {
                long minPeakMs = _chargedSamples.Min(s => s.peakDuringHoldMs);
                long maxPeakMs = _chargedSamples.Max(s => s.peakDuringHoldMs);
                long peakSpanMs = maxPeakMs - minPeakMs;

                long minHoldMs = _chargedSamples.Min(s => s.holdDurMs);
                long maxHoldMs = _chargedSamples.Max(s => s.holdDurMs);
                long holdSpanMs = maxHoldMs - minHoldMs;

                bool varyingHoldDurations = holdSpanMs >= 450;
                bool fixedTiming = peakSpanMs <= 440; // +-220 ms epsilon
                bool noPostReleaseBursts = postReleaseBurstCount == 0;
                bool mostlyDecayedWhileHeld = decayedPreReleaseCount * 2 >= _chargedSamples.Count;

                // If user varied hold durations AND there was any post-release burst, it's definitively HoldToRelease.
                // Even without a loud post-release burst, varying holds where the user released before silence -> HoldToRelease.
                bool allHeldPastPeakAndSilent = _chargedSamples.All(s => s.decayedBeforeRelease && s.holdDurMs >= s.peakDuringHoldMs + 350);
                releaseType = (fixedTiming && noPostReleaseBursts && mostlyDecayedWhileHeld && (!varyingHoldDurations || allHeldPastPeakAndSilent))
                    ? ApexFluxChargeReleaseType.AutoExecute
                    : ApexFluxChargeReleaseType.HoldToRelease;
            }
            else
            {
                var s = _chargedSamples[0];
                bool clearAutoExec = s.decayedBeforeRelease
                    && s.peakPostRelease < 0.015f
                    && s.peakDuringHold > s.peakPostRelease * 1.6f;
                releaseType = clearAutoExec
                    ? ApexFluxChargeReleaseType.AutoExecute
                    : ApexFluxChargeReleaseType.HoldToRelease;
            }

            float avgBass = Median(_chargedSamples.Select(s => s.avgBass).ToList());
            float avgAir = Median(_chargedSamples.Select(s => s.avgAir).ToList());
            float execPeak = _chargedSamples.Max(s => MathF.Max(s.peakDuringHold, s.peakPostRelease));
            float typicalDurMs = releaseType == ApexFluxChargeReleaseType.AutoExecute
                ? Math.Clamp(Median(_chargedSamples.Select(s => (float)s.peakDuringHoldMs + 350f).ToList()), 600f, 8000f)
                : Math.Clamp(Median(_chargedSamples.Select(s => (float)s.holdDurMs).ToList()), 600f, 8000f);
            bool usesAir = _chargedSamples.Any(s => s.usesAir);

            var wp = ResolveTargetWeaponLocked();
            var existing = move == ApexFluxWeaponMoveKind.LightCharged ? wp.LightCharged : wp.HeavyCharged;
            int prevPasses = (existing?.Mode == ApexFluxChargeMoveMode.Calibrated) ? Math.Max(1, existing.PassCount) : 0;

            ApexFluxChargedMoveSignature sig;
            if (prevPasses > 0)
            {
                float oldW = prevPasses / (float)(prevPasses + 1);
                float newW = 1f - oldW;
                sig = new ApexFluxChargedMoveSignature
                {
                    Mode = ApexFluxChargeMoveMode.Calibrated,
                    ReleaseType = releaseType,
                    UsesAirBand = existing.UsesAirBand || usesAir,
                    TypicalDurationMs = existing.TypicalDurationMs * oldW + typicalDurMs * newW,
                    ChargeSustainedEnv = existing.ChargeSustainedEnv * oldW + avgBass * newW,
                    ChargeSustainedAirEnv = existing.ChargeSustainedAirEnv * oldW + avgAir * newW,
                    ExecutionPeakEnv = MathF.Max(existing.ExecutionPeakEnv, execPeak),
                    SampleCount = existing.SampleCount + _chargedSamples.Count,
                    PassCount = prevPasses + 1,
                };
            }
            else
            {
                sig = new ApexFluxChargedMoveSignature
                {
                    Mode = ApexFluxChargeMoveMode.Calibrated,
                    ReleaseType = releaseType,
                    UsesAirBand = usesAir,
                    TypicalDurationMs = typicalDurMs,
                    ChargeSustainedEnv = avgBass,
                    ChargeSustainedAirEnv = avgAir,
                    ExecutionPeakEnv = execPeak,
                    SampleCount = _chargedSamples.Count,
                    PassCount = 1,
                };
            }

            if (move == ApexFluxWeaponMoveKind.LightCharged) wp.LightCharged = sig;
            else if (move == ApexFluxWeaponMoveKind.HeavyCharged) wp.HeavyCharged = sig;
            _workingProfile.SyncActiveLoadoutToSlots();
        }

        private bool AdvanceOrFinishLocked(long nowMs, out ApexFluxGameWeaponProfile savedProfile)
        {
            _queueIndex++;
            if (_queueIndex >= _queue.Count)
            {
                _isActive = false;
                savedProfile = _workingProfile?.Clone();
                return true;
            }
            ResetStepStateLocked(nowMs);
            savedProfile = null;
            return false;
        }

        private void ResetStepStateLocked(long nowMs)
        {
            _stepStartMs = nowMs;
            _triggerPulled = false;
            _pullStartMs = 0;
            _pullReleaseMs = 0;
            _inPostReleaseWindow = false;
            _ambientBassSamples.Clear();
            _ambientAirSamples.Clear();
            _swingSamples.Clear();
            _chargedSamples.Clear();
            _curSwingPeakFast = 0f;
            _curSwingPeakAir = 0f;
            _curSwingSubSum = 0f;
            _curSwingMidSum = 0f;
            _curSwingEnergyFrames = 0;
            _curSwingLastLoudMs = 0;
            _lastCompletedSwingMs = 0;
            _chargeHoldQualified = false;
            _chargePeakDuringHold = 0f;
            _chargePeakPostRelease = 0f;
            _chargePeakDuringHoldMs = 0;
            _chargeSustainedBassSum = 0f;
            _chargeSustainedAirSum = 0f;
            _chargeSustainedFrames = 0;
            _chargeHoldDurationMs = 0;
            _chargeDecayedBeforeRelease = false;
            _chargeSilenceBeforeReleaseMs = 0;
            _lastFrameMs = nowMs;
        }

        private ApexFluxWeaponMoveKind CurrentMoveLocked()
            => _queueIndex < _queue.Count ? _queue[_queueIndex] : ApexFluxWeaponMoveKind.Ambient;

        private static float Median(List<float> values) => Percentile(values, 0.50f);

        private static float Percentile(List<float> values, float p)
        {
            if (values == null || values.Count == 0) return 0f;
            var sorted = values.OrderBy(v => v).ToArray();
            int idx = Math.Clamp((int)MathF.Floor(p * (sorted.Length - 1)), 0, sorted.Length - 1);
            return sorted[idx];
        }
    }
}
