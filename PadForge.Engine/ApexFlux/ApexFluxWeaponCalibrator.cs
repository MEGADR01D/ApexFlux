using System;
using System.Collections.Generic;
using System.Linq;

namespace PadForge.Engine.ApexFlux
{
    public enum ApexFluxWeaponCalPhase
    {
        Idle = 0,
        ReadyForWeapon = 1,
        RecordingMove = 2,
        PendingModeOverride = 3,
        ReviewChargedType = 4,
        LoadoutDone = 5,
    }

    public enum ApexFluxPendingMoveOverride
    {
        KeepExisting = 0,
        None = 1,
        Auto = 2,
    }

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
        string Instruction,
        ApexFluxWeaponCalPhase Phase = ApexFluxWeaponCalPhase.Idle,
        string FooterLine = "",
        int WeaponIndex = 1,
        int TotalWeapons = 1,
        string WeaponName = "",
        string GroupName = "",
        ApexFluxChargeReleaseType DetectedChargeReleaseType = ApexFluxChargeReleaseType.Unknown,
        ApexFluxPendingMoveOverride PendingOverride = ApexFluxPendingMoveOverride.Auto,
        double RemainingCountdownSeconds = 0.0,
        bool IsAutoDetectedChargeType = false,
        bool HasUnsavedWeaponEdits = false);

    /// <summary>
    /// Guided per-game weapon trigger calibrator.
    /// Supports single-move recording, single-weapon wizard, sequential multi-weapon
    /// loadout calibration, wait-for-confirm Attack Mode &amp; Hold-Rel/Auto-Exec live previewing,
    /// step-back navigation, and early Save &amp; Exit.
    /// </summary>
    public sealed class ApexFluxWeaponCalibrator
    {
        private readonly object _gate = new();

        private bool _isActive;
        private bool _isWizard;
        private bool _enterDoneScreenAtEnd;
        private ApexFluxWeaponCalPhase _phase = ApexFluxWeaponCalPhase.Idle;
        private ApexFluxGameWeaponProfile _workingProfile;
        private ApexFluxWeaponClassProfile _preWeaponDataSnapshot;
        private ApexFluxWeaponClass _weaponClass;
        private string _targetWeaponId;
        private string _currentReadyChoiceId = string.Empty;
        private readonly List<string> _weaponIdQueue = new();
        private int _weaponQueueIndex;
        private ApexFluxTriggerScheme _gameScheme = ApexFluxTriggerScheme.MeleeL2LightR2Heavy;
        private ApexFluxSingleTriggerRole _gameLeftRole = ApexFluxSingleTriggerRole.LightAttack;
        private ApexFluxSingleTriggerRole _gameRightRole = ApexFluxSingleTriggerRole.HeavyAttack;
        private string _lastWarning = string.Empty;
        private readonly List<ApexFluxWeaponMoveKind> _queue = new();
        private int _queueIndex;
        private int _currentWeaponEditedCount;
        private bool _moveHadPriorData;
        private bool _moveHasLiveRecording;
        private ApexFluxMoveSignature _backupMoveSig;
        private ApexFluxChargedMoveSignature _backupChargedSig;
        private ApexFluxPendingMoveOverride _pendingOverride = ApexFluxPendingMoveOverride.Auto;
        private ApexFluxWeaponMoveKind _reviewChargedMove = ApexFluxWeaponMoveKind.LightCharged;
        private ApexFluxChargeReleaseType _reviewDetectedType = ApexFluxChargeReleaseType.AutoExecute;
        private ApexFluxChargeReleaseType _reviewAutoDetectedType = ApexFluxChargeReleaseType.AutoExecute;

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
        private long _curSwingAudioStartMs;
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

        public ApexFluxWeaponCalPhase CurrentPhase
        {
            get { lock (_gate) return _phase; }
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
            string targetWeaponId = null,
            ApexFluxTriggerScheme gameScheme = ApexFluxTriggerScheme.MeleeL2LightR2Heavy,
            ApexFluxSingleTriggerRole gameLeftRole = ApexFluxSingleTriggerRole.LightAttack,
            ApexFluxSingleTriggerRole gameRightRole = ApexFluxSingleTriggerRole.HeavyAttack,
            bool startInReadyPhase = false)
        {
            lock (_gate)
            {
                _workingProfile = existingProfile?.Clone() ?? new ApexFluxGameWeaponProfile();
                _workingProfile.EnsureLibraryInitialized();
                _gameScheme = gameScheme;
                _gameLeftRole = gameLeftRole;
                _gameRightRole = gameRightRole;
                _weaponClass = weaponClass;
                _targetWeaponId = targetWeaponId;
                _weaponIdQueue.Clear();
                if (!string.IsNullOrWhiteSpace(targetWeaponId))
                    _weaponIdQueue.Add(targetWeaponId);
                _weaponQueueIndex = 0;
                _enterDoneScreenAtEnd = false;
                _lastWarning = string.Empty;
                _isWizard = true;
                if (_weaponIdQueue.Count > 0)
                    LoadWeaponAtQueueIndexLocked(0);
                else
                {
                    BuildMoveQueueLocked(includeAmbientStep: false);
                    _queueIndex = 0;
                }
                _isActive = true;
                _phase = startInReadyPhase ? ApexFluxWeaponCalPhase.ReadyForWeapon : ApexFluxWeaponCalPhase.RecordingMove;
                ResetStepStateLocked(nowMs);
            }
        }

        /// <summary>
        /// Starts sequential multi-weapon calibration for a loadout's weapons.
        /// Pauses in <see cref="ApexFluxWeaponCalPhase.ReadyForWeapon"/> before each weapon so the
        /// player can pick/verify Group &amp; Type or switch weapons in-game before pressing Start.
        /// </summary>
        public void StartSequentialLoadoutWizard(
            ApexFluxGameWeaponProfile existingProfile,
            IReadOnlyList<string> weaponIds,
            long nowMs,
            ApexFluxTriggerScheme gameScheme = ApexFluxTriggerScheme.MeleeL2LightR2Heavy,
            ApexFluxSingleTriggerRole gameLeftRole = ApexFluxSingleTriggerRole.LightAttack,
            ApexFluxSingleTriggerRole gameRightRole = ApexFluxSingleTriggerRole.HeavyAttack,
            bool enterDoneScreenAtEnd = false)
        {
            lock (_gate)
            {
                _workingProfile = existingProfile?.Clone() ?? new ApexFluxGameWeaponProfile();
                _workingProfile.EnsureLibraryInitialized();
                _gameScheme = gameScheme;
                _gameLeftRole = gameLeftRole;
                _gameRightRole = gameRightRole;
                _enterDoneScreenAtEnd = enterDoneScreenAtEnd;
                _weaponIdQueue.Clear();
                if (weaponIds != null)
                {
                    foreach (string wid in weaponIds)
                    {
                        if (!string.IsNullOrWhiteSpace(wid) && _workingProfile.FindNamedWeapon(wid) != null)
                            _weaponIdQueue.Add(wid);
                    }
                }
                if (_weaponIdQueue.Count == 0)
                {
                    _isActive = false;
                    _phase = ApexFluxWeaponCalPhase.Idle;
                    return;
                }

                _weaponQueueIndex = 0;
                LoadWeaponAtQueueIndexLocked(0);
                _lastWarning = string.Empty;
                _isWizard = true;
                _isActive = true;
                _phase = ApexFluxWeaponCalPhase.ReadyForWeapon;
                ResetStepStateLocked(nowMs);
            }
        }

        public ApexFluxGameWeaponProfile GetWorkingProfileSnapshot()
        {
            lock (_gate) return _workingProfile?.Clone();
        }

        public bool AppendWeaponToSequentialSession(ApexFluxGameWeaponProfile updatedProfile, string newWeaponId, long nowMs)
        {
            lock (_gate)
            {
                if (!_isActive || string.IsNullOrWhiteSpace(newWeaponId)) return false;
                if (updatedProfile != null)
                    _workingProfile = updatedProfile.Clone();
                _workingProfile.EnsureLibraryInitialized();
                if (_workingProfile.FindNamedWeapon(newWeaponId) == null) return false;
                _weaponIdQueue.Add(newWeaponId);
                LoadWeaponAtQueueIndexLocked(_weaponIdQueue.Count - 1);
                _phase = ApexFluxWeaponCalPhase.ReadyForWeapon;
                ResetStepStateLocked(nowMs);
                return true;
            }
        }

        public void StartSingleMove(
            ApexFluxGameWeaponProfile existingProfile,
            ApexFluxWeaponClass weaponClass,
            ApexFluxWeaponMoveKind move,
            long nowMs,
            string targetWeaponId = null,
            ApexFluxTriggerScheme gameScheme = ApexFluxTriggerScheme.MeleeL2LightR2Heavy,
            ApexFluxSingleTriggerRole gameLeftRole = ApexFluxSingleTriggerRole.LightAttack,
            ApexFluxSingleTriggerRole gameRightRole = ApexFluxSingleTriggerRole.HeavyAttack)
        {
            lock (_gate)
            {
                _workingProfile = existingProfile?.Clone() ?? new ApexFluxGameWeaponProfile();
                _workingProfile.EnsureLibraryInitialized();
                _gameScheme = gameScheme;
                _gameLeftRole = gameLeftRole;
                _gameRightRole = gameRightRole;
                _weaponClass = weaponClass;
                _targetWeaponId = targetWeaponId;
                _weaponIdQueue.Clear();
                if (!string.IsNullOrWhiteSpace(targetWeaponId))
                    _weaponIdQueue.Add(targetWeaponId);
                _weaponQueueIndex = 0;
                _lastWarning = string.Empty;
                _isWizard = false;
                _queue.Clear();
                _queue.Add(move);
                _queueIndex = 0;
                _isActive = true;
                _phase = ApexFluxWeaponCalPhase.RecordingMove;
                ResetStepStateLocked(nowMs);
            }
        }

        private void LoadWeaponAtQueueIndexLocked(int idx)
        {
            _weaponQueueIndex = idx;
            _targetWeaponId = _weaponIdQueue[idx];
            var w = _workingProfile.FindNamedWeapon(_targetWeaponId);
            _weaponClass = w?.Category ?? ApexFluxWeaponClass.Light;
            _currentReadyChoiceId = !string.IsNullOrWhiteSpace(w?.BaseTemplateId) ? w.BaseTemplateId : (w?.Id ?? string.Empty);
            _preWeaponDataSnapshot = w?.Data?.Clone();
            _currentWeaponEditedCount = 0;
            BuildMoveQueueLocked(includeAmbientStep: false);
            _queueIndex = 0;
        }

        private void BuildMoveQueueLocked(bool includeAmbientStep)
        {
            _queue.Clear();
            if (includeAmbientStep)
                _queue.Add(ApexFluxWeaponMoveKind.Ambient);

            var wp = ResolveTargetWeaponLocked();
            ApexFluxWeaponClassProfile.ResolveEffectiveScheme(
                wp, _gameScheme, _gameLeftRole, _gameRightRole,
                out var effScheme, out var effLeft, out var effRight);
            var roleL = ApexFluxCombatTriggerModel.ResolveRole(effScheme, Flydigi.FlydigiTriggerSide.Left, effLeft, effRight);
            var roleR = ApexFluxCombatTriggerModel.ResolveRole(effScheme, Flydigi.FlydigiTriggerSide.Right, effLeft, effRight);

            bool hasPrimary = roleL == ApexFluxSingleTriggerRole.LightAttack
                || roleR == ApexFluxSingleTriggerRole.LightAttack
                || roleL == ApexFluxSingleTriggerRole.AimDraw
                || roleR == ApexFluxSingleTriggerRole.AimDraw
                || roleL == ApexFluxSingleTriggerRole.AutoAudio;
            bool hasSecondary = roleL == ApexFluxSingleTriggerRole.HeavyAttack
                || roleR == ApexFluxSingleTriggerRole.HeavyAttack
                || roleL == ApexFluxSingleTriggerRole.FireRanged
                || roleR == ApexFluxSingleTriggerRole.FireRanged
                || roleR == ApexFluxSingleTriggerRole.AutoAudio;

            // Group Tap + Charge on the same trigger/stance together so the player switches weapons
            // at most once between primary and secondary attacks!
            if (hasPrimary)
            {
                _queue.Add(ApexFluxWeaponMoveKind.LightAttack);
                _queue.Add(ApexFluxWeaponMoveKind.LightCharged);
            }
            if (hasSecondary)
            {
                _queue.Add(ApexFluxWeaponMoveKind.HeavyAttack);
                _queue.Add(ApexFluxWeaponMoveKind.HeavyCharged);
            }
            if (!hasPrimary && !hasSecondary)
            {
                _queue.Add(ApexFluxWeaponMoveKind.LightAttack);
                _queue.Add(ApexFluxWeaponMoveKind.LightCharged);
            }
            if (_weaponClass == ApexFluxWeaponClass.Light
                || _weaponClass == ApexFluxWeaponClass.Medium
                || _weaponClass == ApexFluxWeaponClass.Heavy)
            {
                _queue.Add(ApexFluxWeaponMoveKind.PlungeAttack);
            }
        }

        /// <summary>
        /// Saves all captured samples for the current step (or confirms pending mode override / CA review /
        /// ready-for-weapon gate) and advances to the next step.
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

                if (_phase == ApexFluxWeaponCalPhase.LoadoutDone)
                {
                    _isActive = false;
                    _phase = ApexFluxWeaponCalPhase.Idle;
                    completedProfile = _workingProfile?.Clone();
                    hadData = true;
                    return true;
                }

                if (_phase == ApexFluxWeaponCalPhase.ReadyForWeapon)
                {
                    BuildMoveQueueLocked(includeAmbientStep: false);
                    _queueIndex = 0;
                    _phase = ApexFluxWeaponCalPhase.RecordingMove;
                    ResetStepStateLocked(nowMs);
                    return false;
                }

                if (_phase == ApexFluxWeaponCalPhase.PendingModeOverride)
                {
                    CommitPendingOverrideLocked();
                    _currentWeaponEditedCount++;
                    hadData = true;
                    return AdvanceOrFinishLocked(nowMs, out completedProfile);
                }

                if (_phase == ApexFluxWeaponCalPhase.ReviewChargedType)
                {
                    _currentWeaponEditedCount++;
                    hadData = true;
                    return AdvanceOrFinishLocked(nowMs, out completedProfile);
                }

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
                    TryFinalizePendingSwingLocked(nowMs, force: true);
                    if (_swingSamples.Count > 0)
                    {
                        CommitSwingMoveLocked(move);
                        _currentWeaponEditedCount++;
                        hadData = true;
                    }
                }
                else if (move == ApexFluxWeaponMoveKind.LightCharged
                    || move == ApexFluxWeaponMoveKind.HeavyCharged)
                {
                    TryFinalizePendingChargeLocked(nowMs, force: true);
                    if (_chargedSamples.Count > 0)
                    {
                        CommitChargedMoveLocked(move);
                        _currentWeaponEditedCount++;
                        hadData = true;
                        var wp = ResolveTargetWeaponLocked();
                        var sig = move == ApexFluxWeaponMoveKind.LightCharged ? wp.LightCharged : wp.HeavyCharged;
                        _reviewChargedMove = move;
                        _reviewDetectedType = sig.ReleaseType;
                        _reviewAutoDetectedType = sig.ReleaseType;
                        _phase = ApexFluxWeaponCalPhase.ReviewChargedType;
                        return false;
                    }
                }

                return AdvanceOrFinishLocked(nowMs, out completedProfile);
            }
        }

        /// <summary>
        /// Context-aware option toggle (`L1` Tap):
        /// - In ReadyForWeapon: cycles the weapon Category Group (Melee -&gt; Ranged -&gt; Magic/Skills -&gt; Firearms).
        /// - In RecordingMove / PendingModeOverride: toggles Recorded/Saved -&gt; Auto -&gt; None (or Auto &lt;-&gt; None)
        ///   and applies immediately to the working profile for live in-game testing with no timer.
        /// - In ReviewChargedType: flips Hold-to-Release &lt;-&gt; Auto-Execute immediately for live testing with no timer.
        /// </summary>
        public bool TriggerContextModeAction(long nowMs, out string statusMessage)
        {
            statusMessage = string.Empty;
            lock (_gate)
            {
                if (!_isActive) return false;

                if (_phase == ApexFluxWeaponCalPhase.ReadyForWeapon)
                {
                    CycleWeaponGroupInReadyPhaseLocked(nowMs);
                    statusMessage = "Category Group Changed";
                    return true;
                }

                if (_phase == ApexFluxWeaponCalPhase.ReviewChargedType)
                {
                    var wp = ResolveTargetWeaponLocked();
                    var sig = _reviewChargedMove == ApexFluxWeaponMoveKind.LightCharged ? wp.LightCharged : wp.HeavyCharged;
                    if (sig != null && sig.Mode == ApexFluxChargeMoveMode.Calibrated)
                    {
                        sig.ReleaseType = sig.ReleaseType == ApexFluxChargeReleaseType.HoldToRelease
                            ? ApexFluxChargeReleaseType.AutoExecute
                            : ApexFluxChargeReleaseType.HoldToRelease;
                        _reviewDetectedType = sig.ReleaseType;
                        _workingProfile.SyncActiveLoadoutToSlots();
                    }
                    statusMessage = $"{(_reviewDetectedType == ApexFluxChargeReleaseType.HoldToRelease ? "Hold-to-Release" : "Auto-Execute")}";
                    return true;
                }

                var move = CurrentMoveLocked();
                if (move == ApexFluxWeaponMoveKind.Ambient || _phase == ApexFluxWeaponCalPhase.LoadoutDone) return false;

                if (_phase != ApexFluxWeaponCalPhase.PendingModeOverride)
                {
                    // Commit any captured swings/charges first into backup so user can cycle Recorded -> Auto -> None -> Recorded cleanly!
                    if (move == ApexFluxWeaponMoveKind.LightAttack || move == ApexFluxWeaponMoveKind.HeavyAttack || move == ApexFluxWeaponMoveKind.PlungeAttack)
                    {
                        TryFinalizePendingSwingLocked(nowMs, force: true);
                        _moveHasLiveRecording = _swingSamples.Count > 0;
                        if (_moveHasLiveRecording) CommitSwingMoveLocked(move);
                    }
                    else if (move == ApexFluxWeaponMoveKind.LightCharged || move == ApexFluxWeaponMoveKind.HeavyCharged)
                    {
                        TryFinalizePendingChargeLocked(nowMs, force: true);
                        _moveHasLiveRecording = _chargedSamples.Count > 0;
                        if (_moveHasLiveRecording) CommitChargedMoveLocked(move);
                    }
                    else
                    {
                        _moveHasLiveRecording = false;
                    }

                    _moveHadPriorData = _moveHasLiveRecording || MoveHasSavedCalibrationLocked(move);
                    SnapshotCurrentMoveLocked(move);
                    _pendingOverride = _moveHasLiveRecording ? ApexFluxPendingMoveOverride.Auto : ApexFluxPendingMoveOverride.None;
                    _phase = ApexFluxWeaponCalPhase.PendingModeOverride;
                }
                else
                {
                    if (_moveHadPriorData)
                    {
                        _pendingOverride = _pendingOverride switch
                        {
                            ApexFluxPendingMoveOverride.Auto => ApexFluxPendingMoveOverride.None,
                            ApexFluxPendingMoveOverride.None => ApexFluxPendingMoveOverride.KeepExisting,
                            _ => ApexFluxPendingMoveOverride.Auto,
                        };
                    }
                    else
                    {
                        _pendingOverride = _pendingOverride == ApexFluxPendingMoveOverride.None
                            ? ApexFluxPendingMoveOverride.Auto
                            : ApexFluxPendingMoveOverride.None;
                    }
                }

                CommitPendingOverrideLocked();
                statusMessage = _pendingOverride switch
                {
                    ApexFluxPendingMoveOverride.KeepExisting => _moveHasLiveRecording ? "Recorded" : "Keep Saved",
                    ApexFluxPendingMoveOverride.None => "None",
                    _ => "Auto",
                };
                return true;
            }
        }

        /// <summary>
        /// Cycles the weapon Category Group (Melee -&gt; Ranged -&gt; Magic/Skills -&gt; Firearms) during ReadyForWeapon.
        /// </summary>
        public bool CycleWeaponGroupInReadyPhase(long nowMs)
        {
            lock (_gate)
            {
                if (!_isActive || _phase != ApexFluxWeaponCalPhase.ReadyForWeapon) return false;
                return CycleWeaponGroupInReadyPhaseLocked(nowMs);
            }
        }

        /// <summary>
        /// Cycles the target weapon Type or inherits an existing calibrated weapon profile of the same game &amp; category.
        /// </summary>
        public bool CycleWeaponTypeInReadyPhase(long nowMs, int delta = 1)
        {
            lock (_gate)
            {
                if (!_isActive || _phase != ApexFluxWeaponCalPhase.ReadyForWeapon) return false;
                CycleWeaponTypeInReadyPhaseLocked(nowMs, delta);
                return true;
            }
        }

        private bool CycleWeaponGroupInReadyPhaseLocked(long nowMs)
        {
            var w = _workingProfile.FindNamedWeapon(_targetWeaponId);
            if (w == null || w.IsBuiltInBase) return false;

            string[] firstTemplatePerGroup = { "base-lw", "base-bow", "base-skills", "base-pistol" };
            int curGroup = w.Category switch
            {
                ApexFluxWeaponClass.BowCrossbow => 1,
                ApexFluxWeaponClass.MagicSkills => 2,
                ApexFluxWeaponClass.Firearms => 3,
                _ => 0,
            };
            int nextGroup = (curGroup + 1) % 4;
            ApplyTemplateToTargetWeaponLocked(w, firstTemplatePerGroup[nextGroup], isBaseTemplate: true, nowMs);
            return true;
        }

        private void CycleWeaponTypeInReadyPhaseLocked(long nowMs, int delta = 1)
        {
            var w = _workingProfile.FindNamedWeapon(_targetWeaponId);
            if (w == null || w.IsBuiltInBase) return;

            string[] baseIds = w.Category switch
            {
                ApexFluxWeaponClass.BowCrossbow => new[] { "base-bow", "base-crossbow" },
                ApexFluxWeaponClass.MagicSkills => new[] { "base-skills" },
                ApexFluxWeaponClass.Firearms => new[] { "base-pistol", "base-shotgun", "base-smg", "base-rifle" },
                _ => new[] { "base-lw", "base-mw", "base-hw" },
            };

            var choices = new List<(string id, bool isBase)>();
            foreach (string bid in baseIds)
                choices.Add((bid, true));

            if (_workingProfile.NamedWeapons != null)
            {
                foreach (var cw in _workingProfile.NamedWeapons
                    .Where(x => x != null && !x.IsBuiltInBase && !x.IsTemporary
                        && !string.Equals(x.Id, w.Id, StringComparison.OrdinalIgnoreCase)
                        && x.Category == w.Category)
                    .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
                {
                    choices.Add((cw.Id, false));
                }
            }

            if (choices.Count == 0) return;
            int curIdx = choices.FindIndex(c => string.Equals(c.id, _currentReadyChoiceId, StringComparison.OrdinalIgnoreCase));
            if (curIdx < 0)
                curIdx = choices.FindIndex(c => c.isBase && string.Equals(c.id, w.BaseTemplateId, StringComparison.OrdinalIgnoreCase));
            int step = delta >= 0 ? 1 : -1;
            int nextIdx = ((curIdx < 0 ? 0 : curIdx) + step + choices.Count) % choices.Count;
            var picked = choices[nextIdx];
            ApplyTemplateToTargetWeaponLocked(w, picked.id, picked.isBase, nowMs);
        }

        private void ApplyTemplateToTargetWeaponLocked(ApexFluxNamedWeaponProfile w, string sourceId, bool isBaseTemplate, long nowMs)
        {
            ApexFluxNamedWeaponProfile source = isBaseTemplate
                ? ApexFluxGameWeaponProfile.FindBuiltInTemplate(sourceId, w.Category)
                : (_workingProfile.FindNamedWeapon(sourceId) ?? ApexFluxGameWeaponProfile.FindBuiltInTemplate(null, w.Category));

            var existingNames = _workingProfile.NamedWeapons
                .Where(x => !string.Equals(x.Id, w.Id, StringComparison.OrdinalIgnoreCase))
                .Select(x => x.Name);

            _currentReadyChoiceId = source.Id;
            w.Category = source.Category;
            w.BaseTemplateId = source.IsBuiltInBase ? source.Id : (source.BaseTemplateId ?? string.Empty);
            w.BuiltInIconKey = !string.IsNullOrWhiteSpace(source.BuiltInIconKey) ? source.BuiltInIconKey : source.Id;
            w.CustomIconPath = source.CustomIconPath ?? string.Empty;
            if (w.IsTemporary)
                w.Name = ApexFluxGameWeaponProfile.FormatTempWeaponName(source.Name, DateTime.Now, existingNames);
            w.Data = source.Data?.Clone() ?? new ApexFluxWeaponClassProfile { WeaponClass = source.Category };
            _preWeaponDataSnapshot = w.Data.Clone();
            _currentWeaponEditedCount = 0;
            _weaponClass = source.Category;
            _workingProfile.SyncActiveLoadoutToSlots();
            BuildMoveQueueLocked(includeAmbientStep: false);
            _queueIndex = 0;
            ResetStepStateLocked(nowMs);
        }

        /// <summary>
        /// Steps backward cleanly through calibration attacks, CA review, or Ready screens.
        /// Sets <paramref name="needsDiscardConfirm"/> when returning from Attack 1 back to Ready
        /// if edits were already saved on this weapon in the session.
        /// </summary>
        public bool StepBack(
            long nowMs,
            bool forceDiscard,
            out bool needsDiscardConfirm,
            out bool steppedBeforeFirstWeapon)
        {
            needsDiscardConfirm = false;
            steppedBeforeFirstWeapon = false;
            lock (_gate)
            {
                if (!_isActive) return false;

                if (_phase == ApexFluxWeaponCalPhase.LoadoutDone)
                {
                    if (_weaponIdQueue.Count > 0)
                        LoadWeaponAtQueueIndexLocked(_weaponIdQueue.Count - 1);
                    _phase = ApexFluxWeaponCalPhase.ReadyForWeapon;
                    ResetStepStateLocked(nowMs);
                    return true;
                }

                if (_phase == ApexFluxWeaponCalPhase.ReviewChargedType)
                {
                    _phase = ApexFluxWeaponCalPhase.RecordingMove;
                    ResetStepStateLocked(nowMs);
                    return true;
                }

                if (_phase == ApexFluxWeaponCalPhase.PendingModeOverride)
                {
                    RestoreMoveSnapshotLocked(CurrentMoveLocked());
                    _phase = ApexFluxWeaponCalPhase.RecordingMove;
                    return true;
                }

                if (_phase == ApexFluxWeaponCalPhase.RecordingMove)
                {
                    if (_queueIndex > 0)
                    {
                        _queueIndex--;
                        ResetStepStateLocked(nowMs);
                        return true;
                    }

                    if (!forceDiscard && (_currentWeaponEditedCount > 0 || _swingSamples.Count > 0 || _chargedSamples.Count > 0))
                    {
                        needsDiscardConfirm = true;
                        return false;
                    }

                    if (forceDiscard && _preWeaponDataSnapshot != null)
                    {
                        var w = _workingProfile.FindNamedWeapon(_targetWeaponId);
                        if (w != null) w.Data = _preWeaponDataSnapshot.Clone();
                        _workingProfile.SyncActiveLoadoutToSlots();
                    }
                    _currentWeaponEditedCount = 0;
                    _phase = ApexFluxWeaponCalPhase.ReadyForWeapon;
                    ResetStepStateLocked(nowMs);
                    return true;
                }

                if (_phase == ApexFluxWeaponCalPhase.ReadyForWeapon)
                {
                    if (_weaponQueueIndex > 0)
                    {
                        LoadWeaponAtQueueIndexLocked(_weaponQueueIndex - 1);
                        _phase = ApexFluxWeaponCalPhase.ReadyForWeapon;
                        ResetStepStateLocked(nowMs);
                        return true;
                    }
                    steppedBeforeFirstWeapon = true;
                    return false;
                }

                return false;
            }
        }

        /// <summary>
        /// Saves all calibrated steps completed so far without modifying remaining attacks/weapons,
        /// and ends the calibration session cleanly (`R1 Hold 1s`).
        /// </summary>
        public bool SaveAndExitEarly(long nowMs, out ApexFluxGameWeaponProfile savedProfile)
        {
            savedProfile = null;
            lock (_gate)
            {
                if (!_isActive) return false;

                if (_phase == ApexFluxWeaponCalPhase.PendingModeOverride)
                {
                    CommitPendingOverrideLocked();
                }
                else if (_phase == ApexFluxWeaponCalPhase.RecordingMove)
                {
                    var move = CurrentMoveLocked();
                    if (move == ApexFluxWeaponMoveKind.LightAttack || move == ApexFluxWeaponMoveKind.HeavyAttack || move == ApexFluxWeaponMoveKind.PlungeAttack)
                    {
                        TryFinalizePendingSwingLocked(nowMs, force: true);
                        if (_swingSamples.Count > 0) CommitSwingMoveLocked(move);
                    }
                    else if (move == ApexFluxWeaponMoveKind.LightCharged || move == ApexFluxWeaponMoveKind.HeavyCharged)
                    {
                        TryFinalizePendingChargeLocked(nowMs, force: true);
                        if (_chargedSamples.Count > 0) CommitChargedMoveLocked(move);
                    }
                }

                _isActive = false;
                _phase = ApexFluxWeaponCalPhase.Idle;
                _workingProfile?.SyncActiveLoadoutToSlots();
                savedProfile = _workingProfile?.Clone();
                return savedProfile != null;
            }
        }

        /// <summary>
        /// Advances timers (PendingModeOverride and ReviewChargedType wait indefinitely for user confirmation).
        /// </summary>
        public bool TickTimers(
            long nowMs,
            out bool stepCompleted,
            out bool sessionFinished,
            out ApexFluxGameWeaponProfile savedProfile)
        {
            stepCompleted = false;
            sessionFinished = false;
            savedProfile = null;
            return false;
        }

        /// <summary>
        /// Skips the current step immediately (leaving existing state unchanged)
        /// and advances to the next step. Returns true if the entire session finished.
        /// </summary>
        public bool SkipCurrentStep(long nowMs, out ApexFluxGameWeaponProfile completedProfile)
        {
            lock (_gate)
            {
                completedProfile = null;
                if (!_isActive) return false;
                if (_phase == ApexFluxWeaponCalPhase.LoadoutDone)
                {
                    _isActive = false;
                    _phase = ApexFluxWeaponCalPhase.Idle;
                    completedProfile = _workingProfile?.Clone();
                    return true;
                }
                if (_phase == ApexFluxWeaponCalPhase.ReadyForWeapon)
                {
                    _queueIndex = _queue.Count;
                }
                return AdvanceOrFinishLocked(nowMs, out completedProfile);
            }
        }

        public ApexFluxGameWeaponProfile StopAndCancel()
        {
            lock (_gate)
            {
                var p = _workingProfile?.Clone();
                _isActive = false;
                _phase = ApexFluxWeaponCalPhase.Idle;
                _queue.Clear();
                _weaponIdQueue.Clear();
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

                // Schmitt-trigger hysteresis prevents micro-jitter around the threshold from double-counting pulls.
                bool pulledNow = _triggerPulled
                    ? (leftTrigger >= 20 || rightTrigger >= 20)
                    : (leftTrigger >= 45 || rightTrigger >= 45);
                bool deepNow = _triggerPulled
                    ? (leftTrigger >= 90 || rightTrigger >= 90)
                    : (leftTrigger >= 115 || rightTrigger >= 115);

                var move = CurrentMoveLocked();
                if (move == ApexFluxWeaponMoveKind.LightCharged || move == ApexFluxWeaponMoveKind.HeavyCharged)
                {
                    if (deepNow && !_triggerPulled)
                    {
                        // If user started the next charge quickly before the 420 ms post-release window ended,
                        // flush & save the previous charge first so rapid consecutive LCAs are never dropped!
                        if (_inPostReleaseWindow && _chargeHoldQualified)
                            TryFinalizePendingChargeLocked(nowMs, force: true);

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
                        if (_chargeHoldDurationMs >= 320)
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
                        // Flush previous swing before starting the next tap so rapid light-sword combos never lose swings!
                        TryFinalizePendingSwingLocked(nowMs, force: true);

                        _triggerPulled = true;
                        _pullStartMs = nowMs;
                        _curSwingPeakFast = 0f;
                        _curSwingPeakAir = 0f;
                        _curSwingSubSum = 0f;
                        _curSwingMidSum = 0f;
                        _curSwingEnergyFrames = 0;
                        _curSwingAudioStartMs = 0;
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
                if (_phase != ApexFluxWeaponCalPhase.RecordingMove) return;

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
                        : MathF.Max(frame.SlowFloor, 0.002f);
                    float airFloor = _workingProfile.HasAmbientBaseline
                        ? MathF.Max(_workingProfile.AmbientAirFloor, frame.ChargeAirSlowFloor * 0.6f)
                        : MathF.Max(frame.ChargeAirSlowFloor, 0.002f);

                    // For PlungeAttack, don't hardcode a fall-height timeout and also accept clear ground
                    // impacts even if Plunge is bound to a face button instead of L2/R2.
                    bool plungeImpactFallback = move == ApexFluxWeaponMoveKind.PlungeAttack
                        && frame.FastEnvelope >= MathF.Max(0.025f, bassFloor * 2.5f);
                    bool swingActive = move == ApexFluxWeaponMoveKind.PlungeAttack
                        ? (_triggerPulled || _pullReleaseMs > 0 || plungeImpactFallback)
                        : (_triggerPulled || (nowMs - _pullReleaseMs <= 450 && _pullReleaseMs > 0));
                    bool loudEnough = move == ApexFluxWeaponMoveKind.PlungeAttack
                        ? (frame.FastEnvelope >= MathF.Max(0.014f, bassFloor * 1.8f))
                        : (frame.FastEnvelope >= MathF.Max(0.006f, bassFloor * 1.25f)
                            || frame.ChargeAirFastEnv >= MathF.Max(0.008f, airFloor * 1.35f));
                    if (swingActive && loudEnough)
                    {
                        if (_curSwingAudioStartMs == 0) _curSwingAudioStartMs = nowMs;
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
                float chargeAirFloor = _workingProfile.HasAmbientBaseline
                    ? MathF.Max(_workingProfile.AmbientAirFloor, frame.ChargeAirSlowFloor * 0.6f)
                    : MathF.Max(frame.ChargeAirSlowFloor, 0.002f);
                if (_triggerPulled)
                {
                    _chargeLastPreReleaseEnv = frame.FastEnvelope;
                    long holdMs = nowMs - _pullStartMs;
                    if (holdMs >= 160)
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
                        else if (_chargePeakDuringHold >= 0.035f
                            && holdMs - _chargePeakDuringHoldMs >= 160
                            && frame.FastEnvelope < _chargePeakDuringHold * 0.50f
                            && frame.ChargeAirFastEnv < MathF.Max(0.014f, chargeAirFloor * 2.0f))
                        {
                            _chargeSilenceBeforeReleaseMs += dtMs;
                            if (_chargeSilenceBeforeReleaseMs >= 160)
                                _chargeDecayedBeforeRelease = true;
                        }
                    }
                }
                else if (_inPostReleaseWindow && _chargeHoldQualified)
                {
                    if (frame.FastEnvelope > _chargePeakPostRelease)
                        _chargePeakPostRelease = frame.FastEnvelope;

                    // 900 ms post-release window captures slow heavy-weapon charged slam wind-ups!
                    if (nowMs - _pullReleaseMs >= 900)
                    {
                        TryFinalizePendingChargeLocked(nowMs, force: true);
                    }
                }
            }
        }

        public ApexFluxWeaponCalibratorStatus GetStatus(
            string saveHotkeyDisplay,
            string modeHotkeyDisplay,
            string cycleWeaponHotkeyDisplay = null,
            long nowMs = 0)
        {
            lock (_gate)
            {
                if (!_isActive || _queue.Count == 0)
                    return new ApexFluxWeaponCalibratorStatus(false, false, _weaponClass, ApexFluxWeaponMoveKind.Ambient, 0, 0, 0, 0, string.Empty, string.Empty);

                if (nowMs <= 0) nowMs = Environment.TickCount64;
                var wp = ResolveTargetWeaponLocked();
                var named = _workingProfile?.FindNamedWeapon(_targetWeaponId);
                string weaponTitle = named?.Name ?? ApexFluxGameWeaponProfile.DefaultWeaponName(_weaponClass);
                string groupLabel = GroupDisplayName(_weaponClass);
                int wIdx = Math.Max(1, _weaponQueueIndex + 1);
                int wTotal = Math.Max(1, _weaponIdQueue.Count);
                string saveKey = string.IsNullOrWhiteSpace(saveHotkeyDisplay) ? "Save" : saveHotkeyDisplay;
                string modeKey = string.IsNullOrWhiteSpace(modeHotkeyDisplay) ? "Mode" : modeHotkeyDisplay;
                string cycleKey = string.IsNullOrWhiteSpace(cycleWeaponHotkeyDisplay) ? "Cycle Wpn" : cycleWeaponHotkeyDisplay;

                if (_phase == ApexFluxWeaponCalPhase.LoadoutDone)
                {
                    string head = $"✓ LOADOUT READY ({wTotal} Weapons Calibrated)";
                    string inst = "All weapons calibrated. Press Finish to activate, or add another weapon slot now.";
                    return new ApexFluxWeaponCalibratorStatus(
                        true, _isWizard, _weaponClass, CurrentMoveLocked(), wTotal, wTotal, 0, 0,
                        head, inst, _phase, string.Empty, wTotal, wTotal, weaponTitle, groupLabel,
                        HasUnsavedWeaponEdits: _currentWeaponEditedCount > 0);
                }

                if (_phase == ApexFluxWeaponCalPhase.ReadyForWeapon)
                {
                    string head = wTotal > 1
                        ? $"● WEAPON {wIdx}/{wTotal}: {weaponTitle} [{groupLabel}]"
                        : $"● Selected: {weaponTitle} [{groupLabel}]";
                    string inst = "Equip this weapon in-game, pick Type or Group if needed, then press Start.";
                    return new ApexFluxWeaponCalibratorStatus(
                        true, _isWizard, _weaponClass, CurrentMoveLocked(), _queueIndex + 1, _queue.Count, 0, 0,
                        head, inst, _phase, string.Empty, wIdx, wTotal, weaponTitle, groupLabel,
                        HasUnsavedWeaponEdits: _currentWeaponEditedCount > 0);
                }

                var move = CurrentMoveLocked();
                string moveLabel = GetSchemeAwareMoveLabelLocked(wp, move);
                string stepPrefix = wTotal > 1
                    ? $"[Wpn {wIdx}/{wTotal} • Step {_queueIndex + 1}/{_queue.Count}]"
                    : (_isWizard ? $"[{_queueIndex + 1}/{_queue.Count}]" : "[Single]");

                if (_phase == ApexFluxWeaponCalPhase.PendingModeOverride)
                {
                    string modeText = _pendingOverride switch
                    {
                        ApexFluxPendingMoveOverride.None => "NONE (Disabled)",
                        ApexFluxPendingMoveOverride.KeepExisting => _moveHasLiveRecording ? "RECORDED (Live)" : "KEEP SAVED",
                        _ => "AUTO (Default)",
                    };
                    string head = $"● {stepPrefix} {moveLabel} → {modeText}";
                    string inst = "Live preview active — pull L2/R2 in-game to test, toggle Mode, or press Save & Next.";
                    return new ApexFluxWeaponCalibratorStatus(
                        true, _isWizard, _weaponClass, move, _queueIndex + 1, _queue.Count, 0, 0,
                        head, inst, _phase, string.Empty, wIdx, wTotal, weaponTitle, groupLabel,
                        PendingOverride: _pendingOverride, RemainingCountdownSeconds: 0.0,
                        HasUnsavedWeaponEdits: _currentWeaponEditedCount > 0);
                }

                if (_phase == ApexFluxWeaponCalPhase.ReviewChargedType)
                {
                    string revLabel = GetSchemeAwareMoveLabelLocked(wp, _reviewChargedMove);
                    bool isAutoDetected = _reviewDetectedType == _reviewAutoDetectedType;
                    string tag = isAutoDetected ? "(Auto-Detected)" : "(Override)";
                    string typeText = _reviewDetectedType == ApexFluxChargeReleaseType.HoldToRelease
                        ? $"Hold-to-Release {tag}"
                        : $"Auto-Execute {tag}";
                    string head = $"✓ {stepPrefix} {revLabel}: {typeText}";
                    string inst = "Live preview active — test this Charged Attack in-game, toggle if needed, then press Confirm.";
                    return new ApexFluxWeaponCalibratorStatus(
                        true, _isWizard, _weaponClass, _reviewChargedMove, _queueIndex + 1, _queue.Count, _chargedSamples.Count, 0,
                        head, inst, _phase, string.Empty, wIdx, wTotal, weaponTitle, groupLabel,
                        DetectedChargeReleaseType: _reviewDetectedType, RemainingCountdownSeconds: 0.0,
                        IsAutoDetectedChargeType: isAutoDetected, HasUnsavedWeaponEdits: _currentWeaponEditedCount > 0);
                }

                bool isCharge = move == ApexFluxWeaponMoveKind.LightCharged || move == ApexFluxWeaponMoveKind.HeavyCharged;
                int captured = move == ApexFluxWeaponMoveKind.Ambient
                    ? 0
                    : (isCharge ? _chargedSamples.Count : _swingSamples.Count);

                string action = isCharge
                    ? $"Hold {GetTriggerSideHintLocked(wp, move)} for 2-3 varied holds (captured: {captured})"
                    : (move == ApexFluxWeaponMoveKind.PlungeAttack
                        ? $"Perform 1-2 Plunge impacts (captured: {captured})"
                        : $"Perform 3+ taps/combo hits (captured: {captured})");
                string prefix = $"● {stepPrefix} {weaponTitle}: {moveLabel}";

                return new ApexFluxWeaponCalibratorStatus(
                    true, _isWizard, _weaponClass, move, _queueIndex + 1, _queue.Count, captured, 0,
                    prefix, action, _phase, string.Empty, wIdx, wTotal, weaponTitle, groupLabel,
                    HasUnsavedWeaponEdits: _currentWeaponEditedCount > 0);
            }
        }

        private static string GroupDisplayName(ApexFluxWeaponClass cls) => cls switch
        {
            ApexFluxWeaponClass.BowCrossbow => "Ranged",
            ApexFluxWeaponClass.MagicSkills => "Magic / Skills",
            ApexFluxWeaponClass.Firearms => "Firearms",
            _ => "Melee",
        };

        private string GetTriggerSideHintLocked(ApexFluxWeaponClassProfile wp, ApexFluxWeaponMoveKind move)
        {
            if (move == ApexFluxWeaponMoveKind.PlungeAttack) return "Plunge";
            ApexFluxWeaponClassProfile.ResolveEffectiveScheme(
                wp, _gameScheme, _gameLeftRole, _gameRightRole,
                out var effScheme, out var effL, out var effR);
            var roleL = ApexFluxCombatTriggerModel.ResolveRole(effScheme, Flydigi.FlydigiTriggerSide.Left, effL, effR);
            var roleR = ApexFluxCombatTriggerModel.ResolveRole(effScheme, Flydigi.FlydigiTriggerSide.Right, effL, effR);
            bool isLightSlot = move == ApexFluxWeaponMoveKind.LightAttack || move == ApexFluxWeaponMoveKind.LightCharged;
            if (isLightSlot)
            {
                if (roleR == ApexFluxSingleTriggerRole.LightAttack || roleR == ApexFluxSingleTriggerRole.AimDraw)
                    return roleL == ApexFluxSingleTriggerRole.LightAttack || roleL == ApexFluxSingleTriggerRole.AimDraw ? "L2" : "R2";
                return "L2";
            }
            if (roleL == ApexFluxSingleTriggerRole.HeavyAttack || roleL == ApexFluxSingleTriggerRole.FireRanged)
                return roleR == ApexFluxSingleTriggerRole.HeavyAttack || roleR == ApexFluxSingleTriggerRole.FireRanged ? "R2" : "L2";
            return "R2";
        }

        private string GetSchemeAwareMoveLabelLocked(ApexFluxWeaponClassProfile wp, ApexFluxWeaponMoveKind move)
        {
            if (move == ApexFluxWeaponMoveKind.Ambient) return "Quiet Ambient";
            if (move == ApexFluxWeaponMoveKind.PlungeAttack) return "Plunge / Heavy Impact";

            ApexFluxWeaponClassProfile.ResolveEffectiveScheme(
                wp, _gameScheme, _gameLeftRole, _gameRightRole,
                out var effScheme, out var effL, out var effR);
            var roleL = ApexFluxCombatTriggerModel.ResolveRole(effScheme, Flydigi.FlydigiTriggerSide.Left, effL, effR);
            var roleR = ApexFluxCombatTriggerModel.ResolveRole(effScheme, Flydigi.FlydigiTriggerSide.Right, effL, effR);
            string side = GetTriggerSideHintLocked(wp, move);
            bool isCharge = move == ApexFluxWeaponMoveKind.LightCharged || move == ApexFluxWeaponMoveKind.HeavyCharged;
            bool isLightSlot = move == ApexFluxWeaponMoveKind.LightAttack || move == ApexFluxWeaponMoveKind.LightCharged;
            var matchedRole = side == "L2" ? roleL : roleR;

            if (matchedRole == ApexFluxSingleTriggerRole.AimDraw)
                return isCharge ? $"{side} Aim / Draw (Hold)" : $"{side} Quick Draw / Snap (Tap)";
            if (matchedRole == ApexFluxSingleTriggerRole.FireRanged)
                return isCharge ? $"{side} Full-Auto / Charge Fire (Hold)" : $"{side} Fire / Shot (Tap)";

            if (_weaponClass == ApexFluxWeaponClass.BowCrossbow)
                return isLightSlot
                    ? (isCharge ? $"{side} Draw / Charge (Hold)" : $"{side} Quick Shot (Tap)")
                    : (isCharge ? $"{side} Power Draw / Charge (Hold)" : $"{side} Power Shot (Tap)");
            if (_weaponClass == ApexFluxWeaponClass.MagicSkills)
                return isLightSlot
                    ? (isCharge ? $"{side} Primary Channel (Hold)" : $"{side} Quick Cast (Tap)")
                    : (isCharge ? $"{side} Heavy Channel (Hold)" : $"{side} Heavy Cast (Tap)");

            return isLightSlot
                ? (isCharge ? $"{side} Light Charged" : $"{side} Light Attack")
                : (isCharge ? $"{side} Heavy Charged" : $"{side} Heavy Attack");
        }

        private bool MoveHasSavedCalibrationLocked(ApexFluxWeaponMoveKind move)
        {
            var wp = ResolveTargetWeaponLocked();
            if (wp == null) return false;
            return move switch
            {
                ApexFluxWeaponMoveKind.LightAttack => (wp.LightAttack?.PassCount ?? 0) > 0 || (wp.LightAttack?.IsDisabled ?? false),
                ApexFluxWeaponMoveKind.HeavyAttack => (wp.HeavyAttack?.PassCount ?? 0) > 0 || (wp.HeavyAttack?.IsDisabled ?? false),
                ApexFluxWeaponMoveKind.PlungeAttack => (wp.PlungeAttack?.PassCount ?? 0) > 0 || (wp.PlungeAttack?.IsDisabled ?? false),
                ApexFluxWeaponMoveKind.LightCharged => wp.LightCharged?.Mode != ApexFluxChargeMoveMode.Auto,
                ApexFluxWeaponMoveKind.HeavyCharged => wp.HeavyCharged?.Mode != ApexFluxChargeMoveMode.Auto,
                _ => false,
            };
        }

        private void SnapshotCurrentMoveLocked(ApexFluxWeaponMoveKind move)
        {
            var wp = ResolveTargetWeaponLocked();
            _backupMoveSig = null;
            _backupChargedSig = null;
            if (wp == null) return;
            switch (move)
            {
                case ApexFluxWeaponMoveKind.LightAttack: _backupMoveSig = wp.LightAttack?.Clone(); break;
                case ApexFluxWeaponMoveKind.HeavyAttack: _backupMoveSig = wp.HeavyAttack?.Clone(); break;
                case ApexFluxWeaponMoveKind.PlungeAttack: _backupMoveSig = wp.PlungeAttack?.Clone(); break;
                case ApexFluxWeaponMoveKind.LightCharged: _backupChargedSig = wp.LightCharged?.Clone(); break;
                case ApexFluxWeaponMoveKind.HeavyCharged: _backupChargedSig = wp.HeavyCharged?.Clone(); break;
            }
        }

        private void RestoreMoveSnapshotLocked(ApexFluxWeaponMoveKind move)
        {
            var wp = ResolveTargetWeaponLocked();
            if (wp == null) return;
            switch (move)
            {
                case ApexFluxWeaponMoveKind.LightAttack:
                    wp.LightAttack = _backupMoveSig?.Clone() ?? new ApexFluxMoveSignature();
                    break;
                case ApexFluxWeaponMoveKind.HeavyAttack:
                    wp.HeavyAttack = _backupMoveSig?.Clone() ?? new ApexFluxMoveSignature();
                    break;
                case ApexFluxWeaponMoveKind.PlungeAttack:
                    wp.PlungeAttack = _backupMoveSig?.Clone() ?? new ApexFluxMoveSignature();
                    break;
                case ApexFluxWeaponMoveKind.LightCharged:
                    wp.LightCharged = _backupChargedSig?.Clone() ?? new ApexFluxChargedMoveSignature();
                    break;
                case ApexFluxWeaponMoveKind.HeavyCharged:
                    wp.HeavyCharged = _backupChargedSig?.Clone() ?? new ApexFluxChargedMoveSignature();
                    break;
            }
            _workingProfile.SyncActiveLoadoutToSlots();
        }

        private void CommitPendingOverrideLocked()
        {
            if (_pendingOverride == ApexFluxPendingMoveOverride.KeepExisting)
            {
                RestoreMoveSnapshotLocked(CurrentMoveLocked());
                return;
            }
            var wp = ResolveTargetWeaponLocked();
            if (wp == null) return;
            bool isNone = _pendingOverride == ApexFluxPendingMoveOverride.None;
            var move = CurrentMoveLocked();
            switch (move)
            {
                case ApexFluxWeaponMoveKind.LightAttack:
                    wp.LightAttack = new ApexFluxMoveSignature { IsDisabled = isNone };
                    break;
                case ApexFluxWeaponMoveKind.HeavyAttack:
                    wp.HeavyAttack = new ApexFluxMoveSignature { IsDisabled = isNone };
                    break;
                case ApexFluxWeaponMoveKind.PlungeAttack:
                    wp.PlungeAttack = new ApexFluxMoveSignature { IsDisabled = isNone };
                    break;
                case ApexFluxWeaponMoveKind.LightCharged:
                    wp.LightCharged = new ApexFluxChargedMoveSignature
                    {
                        Mode = isNone ? ApexFluxChargeMoveMode.None : ApexFluxChargeMoveMode.Auto,
                    };
                    break;
                case ApexFluxWeaponMoveKind.HeavyCharged:
                    wp.HeavyCharged = new ApexFluxChargedMoveSignature
                    {
                        Mode = isNone ? ApexFluxChargeMoveMode.None : ApexFluxChargeMoveMode.Auto,
                    };
                    break;
            }
            _workingProfile.SyncActiveLoadoutToSlots();
        }

        private void TryFinalizePendingSwingLocked(long nowMs, bool force)
        {
            if ((_curSwingPeakFast < 0.007f && _curSwingPeakAir < 0.010f) || _curSwingEnergyFrames < 1) return;
            if (!force && (_triggerPulled || nowMs - _curSwingLastLoudMs < 180 || nowMs - _lastCompletedSwingMs < 200))
                return;

            float totalBand = _curSwingSubSum + _curSwingMidSum;
            float subShare = totalBand > 1e-5f ? _curSwingSubSum / totalBand : 0.45f;
            float airRatio = (_curSwingPeakFast + _curSwingPeakAir) > 1e-5f
                ? _curSwingPeakAir / (_curSwingPeakFast + _curSwingPeakAir)
                : 0.35f;
            long startRefMs = _curSwingAudioStartMs > 0
                ? _curSwingAudioStartMs
                : _pullStartMs;
            float durMs = Math.Clamp(_curSwingLastLoudMs - startRefMs, 80f, 1500f);

            _swingSamples.Add((subShare, airRatio, _curSwingPeakFast, _curSwingPeakAir, durMs));
            _lastCompletedSwingMs = nowMs;
            // Guarantee at most 1 captured swing per trigger pull (prevents tail/reverb re-triggering!).
            _pullReleaseMs = 0;
            _curSwingPeakFast = 0f;
            _curSwingPeakAir = 0f;
            _curSwingSubSum = 0f;
            _curSwingMidSum = 0f;
            _curSwingEnergyFrames = 0;
            _curSwingAudioStartMs = 0;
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

            // Median across all swings in this single pass rejects any accidental flub,
            // and cleanly replaces the move signature (no stale multi-pass carryover).
            float medSub = Median(_swingSamples.Select(s => s.subShare).ToList());
            float medAir = Median(_swingSamples.Select(s => s.airRatio).ToList());
            float medDur = Median(_swingSamples.Select(s => s.durMs).ToList());
            float peakFast = _swingSamples.Max(s => s.peakFast);
            float peakAir = _swingSamples.Max(s => s.peakAir);

            var wp = ResolveTargetWeaponLocked();
            var sig = new ApexFluxMoveSignature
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

            if (move == ApexFluxWeaponMoveKind.LightAttack) wp.LightAttack = sig;
            else if (move == ApexFluxWeaponMoveKind.HeavyAttack) wp.HeavyAttack = sig;
            else if (move == ApexFluxWeaponMoveKind.PlungeAttack) wp.PlungeAttack = sig;
            _workingProfile.SyncActiveLoadoutToSlots();
        }

        private void CommitChargedMoveLocked(ApexFluxWeaponMoveKind move)
        {
            if (_chargedSamples.Count == 0) return;

            // Defining physics of Case 1 (Auto-Exec) vs Case 2 (Hold-Release), immune to random voicelines:
            // - Bows / Crossbows always default to HoldToRelease.
            // - A real Case 2 post-release attack burst rises clearly after release (>= 0.030 & >= 1.6x pre-release).
            // - If there are NO post-release bursts AND the attack finished & decayed while still held
            //   (majority decayed pre-release), it is AutoExecute regardless of voicelines shifting the peak ms!
            int postReleaseBurstCount = _chargedSamples.Count(s =>
                s.peakPostRelease >= 0.030f
                && s.peakPostRelease >= s.preReleaseEnv * 1.6f
                && s.peakPostRelease >= s.peakDuringHold * 0.35f);
            int decayedPreReleaseCount = _chargedSamples.Count(s => s.decayedBeforeRelease);

            ApexFluxChargeReleaseType releaseType;
            if (_weaponClass == ApexFluxWeaponClass.BowCrossbow)
            {
                releaseType = ApexFluxChargeReleaseType.HoldToRelease;
            }
            else if (postReleaseBurstCount * 2 >= _chargedSamples.Count)
            {
                releaseType = ApexFluxChargeReleaseType.HoldToRelease;
            }
            else if (_chargedSamples.Count >= 2)
            {
                var peakTimes = _chargedSamples.Select(s => (float)s.peakDuringHoldMs).ToList();
                // IQR (p75 - p25) ignores single-attack voiceline outliers!
                float iqrPeakSpanMs = _chargedSamples.Count >= 3
                    ? Percentile(peakTimes, 0.75f) - Percentile(peakTimes, 0.25f)
                    : peakTimes.Max() - peakTimes.Min();

                long minHoldMs = _chargedSamples.Min(s => s.holdDurMs);
                long maxHoldMs = _chargedSamples.Max(s => s.holdDurMs);
                long holdSpanMs = maxHoldMs - minHoldMs;

                bool varyingHoldDurations = holdSpanMs >= 550;
                bool mostlyDecayedWhileHeld = decayedPreReleaseCount * 2 >= _chargedSamples.Count;
                bool fixedTiming = iqrPeakSpanMs <= 480f;

                releaseType = (mostlyDecayedWhileHeld || (!varyingHoldDurations && fixedTiming))
                    ? ApexFluxChargeReleaseType.AutoExecute
                    : ApexFluxChargeReleaseType.HoldToRelease;
            }
            else
            {
                var s = _chargedSamples[0];
                bool clearAutoExec = s.peakPostRelease < 0.030f
                    && (s.decayedBeforeRelease || (s.peakDuringHold >= 0.035f && s.peakDuringHold > s.peakPostRelease * 2.0f));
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
            var sig = new ApexFluxChargedMoveSignature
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

            if (move == ApexFluxWeaponMoveKind.LightCharged) wp.LightCharged = sig;
            else if (move == ApexFluxWeaponMoveKind.HeavyCharged) wp.HeavyCharged = sig;
            _workingProfile.SyncActiveLoadoutToSlots();
        }

        private bool AdvanceOrFinishLocked(long nowMs, out ApexFluxGameWeaponProfile savedProfile)
        {
            _queueIndex++;
            if (_queueIndex >= _queue.Count)
            {
                if (_isWizard && _weaponQueueIndex + 1 < _weaponIdQueue.Count)
                {
                    LoadWeaponAtQueueIndexLocked(_weaponQueueIndex + 1);
                    _phase = ApexFluxWeaponCalPhase.ReadyForWeapon;
                    ResetStepStateLocked(nowMs);
                    savedProfile = null;
                    return false;
                }

                if (_isWizard && _enterDoneScreenAtEnd)
                {
                    _phase = ApexFluxWeaponCalPhase.LoadoutDone;
                    ResetStepStateLocked(nowMs);
                    savedProfile = null;
                    return false;
                }

                _isActive = false;
                _phase = ApexFluxWeaponCalPhase.Idle;
                savedProfile = _workingProfile?.Clone();
                return true;
            }
            _phase = ApexFluxWeaponCalPhase.RecordingMove;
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
            _curSwingAudioStartMs = 0;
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
