using System;
using System.Collections.Generic;
using System.Linq;

namespace PadForge.Engine.ApexFlux
{
    /// <summary>
    /// A RAM-only temporary weapon detected during gameplay when the user swaps gear
    /// mid-game outside their saved Loadout. Never overwrites saved weapons or Base
    /// profiles unless the user explicitly clicks Save (or presses the Save Temp shortcut).
    /// </summary>
    public sealed class ApexFluxTempWeaponEntry
    {
        public string Id { get; init; } = "temp:" + Guid.NewGuid().ToString("N")[..8];
        public ApexFluxWeaponClass Category { get; set; }
        public string SourceName { get; set; } = string.Empty;
        public string SourceWeaponId { get; set; } = string.Empty;
        public int MatchScorePercent { get; set; }
        public DateTime CreatedAt { get; init; } = DateTime.Now;
        public ApexFluxWeaponClassProfile Data { get; set; } = new();
        public int RefinedLightSwings { get; set; }
        public int RefinedHeavySwings { get; set; }
        public int RefinedChargeHolds { get; set; }

        public string DisplayName => $"{SourceName} | {MatchScorePercent}% | {CreatedAt:yyyy-MM-dd HH:mm}";

        public ApexFluxTempWeaponEntry Clone() => new()
        {
            Id = Id,
            Category = Category,
            SourceName = SourceName,
            SourceWeaponId = SourceWeaponId,
            MatchScorePercent = MatchScorePercent,
            CreatedAt = CreatedAt,
            Data = Data?.Clone() ?? new(),
            RefinedLightSwings = RefinedLightSwings,
            RefinedHeavySwings = RefinedHeavySwings,
            RefinedChargeHolds = RefinedChargeHolds,
        };
    }

    /// <summary>
    /// Tracks RAM-only Session Loadout overrides when the user equips an out-of-loadout
    /// weapon mid-game, and applies strictly bounded silent refinement (LA/HA timbre and
    /// LCA/HCA Auto-Exec vs Hold-Release hints) without ever mutating saved profiles.
    /// </summary>
    public sealed class ApexFluxSessionLoadoutTracker
    {
        private readonly object _gate = new();
        private readonly Dictionary<ApexFluxWeaponClass, ApexFluxTempWeaponEntry> _slotOverrides = new();
        private readonly List<ApexFluxTempWeaponEntry> _history = new();

        private string _pendingCandidateId;
        private int _pendingStreak;
        private long _lastObserveMs;
        private ApexFluxTempWeaponEntry _lastActiveEntry;

        // Per-slot silent charge-hold vote counters (never auto-disables to None).
        private int _lcaAutoExecVotes;
        private int _lcaHoldRelVotes;
        private int _hcaAutoExecVotes;
        private int _hcaHoldRelVotes;

        public ApexFluxTempWeaponEntry GetActiveOverride(ApexFluxWeaponClass slotClass)
        {
            lock (_gate)
            {
                return _slotOverrides.TryGetValue(slotClass, out var entry) ? entry : null;
            }
        }

        public ApexFluxTempWeaponEntry GetActiveTempWeapon(ApexFluxWeaponClass currentClass)
        {
            lock (_gate)
            {
                if (_slotOverrides.TryGetValue(currentClass, out var entry))
                    return entry.Clone();
                return _lastActiveEntry?.Clone();
            }
        }

        public IReadOnlyList<ApexFluxTempWeaponEntry> GetAllTempWeapons()
        {
            lock (_gate)
            {
                return _history.Select(h => h.Clone()).ToList();
            }
        }

        public bool DiscardTempWeapon(string tempId)
        {
            if (string.IsNullOrWhiteSpace(tempId)) return false;
            lock (_gate)
            {
                int removed = _history.RemoveAll(h => string.Equals(h.Id, tempId, StringComparison.OrdinalIgnoreCase));
                foreach (var kv in _slotOverrides.Where(kv => string.Equals(kv.Value.Id, tempId, StringComparison.OrdinalIgnoreCase)).ToList())
                    _slotOverrides.Remove(kv.Key);
                if (_lastActiveEntry != null && string.Equals(_lastActiveEntry.Id, tempId, StringComparison.OrdinalIgnoreCase))
                    _lastActiveEntry = _history.LastOrDefault();
                return removed > 0;
            }
        }

        public void ClearSlotOverridesOnly()
        {
            lock (_gate)
            {
                _slotOverrides.Clear();
                _pendingCandidateId = null;
                _pendingStreak = 0;
                ResetChargeVotesLocked();
            }
        }

        public void ClearAll()
        {
            lock (_gate)
            {
                _slotOverrides.Clear();
                _history.Clear();
                _pendingCandidateId = null;
                _pendingStreak = 0;
                _lastActiveEntry = null;
                _lastObserveMs = 0;
                ResetChargeVotesLocked();
            }
        }

        private void ResetChargeVotesLocked()
        {
            _lcaAutoExecVotes = 0;
            _lcaHoldRelVotes = 0;
            _hcaAutoExecVotes = 0;
            _hcaHoldRelVotes = 0;
        }

        /// <summary>
        /// Evaluates one non-charged swing against the active Loadout vs. all other weapons
        /// in the library (saved custom weapons first + genre-weighted Base categories).
        /// Promotes a RAM-only Session Temp Weapon after 3 decisive (>= 1.85x) or 4 moderate
        /// (>= 1.40x) consecutive swings, and silently refines LA/HA timbre on active temp weapons.
        /// </summary>
        public bool ObserveSwing(
            ApexFluxGameWeaponProfile profile,
            ApexFluxWeaponClass currentSlotClass,
            ApexFluxTriggerScheme scheme,
            in AudioHapticDspFrame dsp,
            bool isLightAttack,
            out ApexFluxTempWeaponEntry newlyPromoted)
        {
            newlyPromoted = null;
            if (profile == null || dsp.GateGain < 0.25f || dsp.FastEnvelope < 0.012f) return false;

            float totalBand = dsp.SubBassEnergy + dsp.MidBassEnergy;
            if (totalBand < 0.004f) return false;

            lock (_gate)
            {
                if (dsp.TimestampMs > 0 && _lastObserveMs > 0 && (dsp.TimestampMs - _lastObserveMs) < 180)
                    return false;
                _lastObserveMs = dsp.TimestampMs;

                float subShare = dsp.SubBassEnergy / totalBand;
                float fastEnv = dsp.FastEnvelope;
                float airRatio = (fastEnv + dsp.ChargeAirFastEnv) > 1e-5f
                    ? dsp.ChargeAirFastEnv / (fastEnv + dsp.ChargeAirFastEnv)
                    : 0.35f;

                // 1. If current slot already has an active Session Temp Weapon, apply bounded silent LA/HA refinement.
                if (_slotOverrides.TryGetValue(currentSlotClass, out var activeTemp))
                {
                    RefineTempSwingLocked(activeTemp, isLightAttack, subShare, airRatio, fastEnv);
                }

                // 2. Score against active Loadout weapons.
                var activeLoadout = profile.GetActiveLoadout();
                var loadoutIds = new HashSet<string>(activeLoadout.WeaponIds ?? new List<string>(), StringComparer.OrdinalIgnoreCase);

                float bestLoadoutSim = 0f;
                float bestLoadoutDist = float.MaxValue;
                foreach (string wid in loadoutIds)
                {
                    var w = profile.FindNamedWeapon(wid);
                    if (w?.Data == null || !w.Data.HasTimbreAnchor) continue;
                    float sim = ComputeSimilarity(w.Data, subShare, airRatio, fastEnv, out float dist);
                    if (sim > bestLoadoutSim)
                    {
                        bestLoadoutSim = sim;
                        bestLoadoutDist = dist;
                    }
                }

                // If active slot already has a temp override, include it in current baseline so we don't oscillate.
                if (activeTemp?.Data != null && activeTemp.Data.HasTimbreAnchor)
                {
                    float tempSim = ComputeSimilarity(activeTemp.Data, subShare, airRatio, fastEnv, out float tempDist);
                    if (tempSim > bestLoadoutSim)
                    {
                        bestLoadoutSim = tempSim;
                        bestLoadoutDist = tempDist;
                    }
                }

                if (bestLoadoutSim <= 0f) return false;

                // Hard-gate #1: if the swing already matches ANY weapon in the active Loadout reasonably well
                // (dist <= 0.045, ~+-21% sub-bass), NEVER hijack the user's calibrated weapon with a Temp override!
                if (bestLoadoutDist <= 0.045f)
                {
                    _pendingStreak = 0;
                    _pendingCandidateId = null;
                    return false;
                }

                // 3. Score against all OTHER weapons in library (user-calibrated + Base, with soft 1.15x genre prior).
                ApexFluxNamedWeaponProfile bestOut = null;
                float bestOutSim = 0f;
                float bestOutDist = 1f;

                foreach (var cand in profile.NamedWeapons)
                {
                    if (cand?.Data == null || !cand.Data.HasTimbreAnchor) continue;
                    if (loadoutIds.Contains(cand.Id)) continue;
                    if (activeTemp != null && string.Equals(activeTemp.SourceWeaponId, cand.Id, StringComparison.OrdinalIgnoreCase))
                        continue;

                    float rawSim = ComputeSimilarity(cand.Data, subShare, airRatio, fastEnv, out float dist);
                    // Mild 1.15x soft prior for genre-typical categories (never hard-blocks hybrid games like Crimson Desert!).
                    float prior = GetSoftGenrePrior(cand.Category, scheme);
                    // Slight preference (1.06x) for user-calibrated custom weapons over generic Base profiles.
                    float customBonus = cand.IsBuiltInBase ? 1.0f : 1.06f;
                    float weightedSim = rawSim * prior * customBonus;
                    if (weightedSim > bestOutSim)
                    {
                        bestOutSim = weightedSim;
                        bestOut = cand;
                        bestOutDist = dist;
                    }
                }

                if (bestOut == null)
                {
                    _pendingStreak = 0;
                    _pendingCandidateId = null;
                    return false;
                }

                float ratio = bestOutSim / MathF.Max(0.01f, bestLoadoutSim);
                // Hard-gate #2: built-in Base profiles require a massive mismatch (dist >= 0.06 & ratio >= 2.2x)
                // so a generic Base profile can never override a calibrated loadout weapon!
                float minRatio = bestOut.IsBuiltInBase ? 2.20f : 1.60f;
                if (ratio < minRatio || (bestOut.IsBuiltInBase && bestLoadoutDist < 0.06f))
                {
                    _pendingStreak = 0;
                    _pendingCandidateId = null;
                    return false;
                }

                if (string.Equals(_pendingCandidateId, bestOut.Id, StringComparison.OrdinalIgnoreCase))
                    _pendingStreak++;
                else
                {
                    _pendingCandidateId = bestOut.Id;
                    _pendingStreak = 1;
                }

                // Hard-gate #3: never promote a low-confidence guess (< 70%, e.g. 53% Shotgun in a melee game!).
                int scorePct = Math.Clamp((int)MathF.Round(100f / (1f + bestOutDist * 25f)), 25, 99);
                if (scorePct < 70)
                {
                    _pendingStreak = 0;
                    _pendingCandidateId = null;
                    return false;
                }

                // Confidence-adaptive: 3 consecutive swings on decisive (>= 1.85x) mismatch, 4 on moderate.
                int required = ratio >= 1.85f ? 3 : 4;
                if (_pendingStreak < required)
                    return false;

                // Promote into RAM-only Session Loadout for the active slot!
                var existing = _history.FirstOrDefault(h =>
                    string.Equals(h.SourceWeaponId, bestOut.Id, StringComparison.OrdinalIgnoreCase));
                if (existing != null)
                {
                    existing.MatchScorePercent = scorePct;
                    _slotOverrides[currentSlotClass] = existing;
                    _lastActiveEntry = existing;
                    newlyPromoted = existing.Clone();
                }
                else
                {
                    var created = new ApexFluxTempWeaponEntry
                    {
                        Category = bestOut.Category,
                        SourceName = bestOut.Name,
                        SourceWeaponId = bestOut.Id,
                        MatchScorePercent = scorePct,
                        CreatedAt = DateTime.Now,
                        Data = bestOut.Data.Clone(),
                    };
                    _history.Insert(0, created);
                    if (_history.Count > 12) _history.RemoveAt(_history.Count - 1);
                    _slotOverrides[currentSlotClass] = created;
                    _lastActiveEntry = created;
                    newlyPromoted = created.Clone();
                }

                _pendingStreak = 0;
                _pendingCandidateId = null;
                ResetChargeVotesLocked();
                return true;
            }
        }

        /// <summary>
        /// Silently refines LCA / HCA release type (AutoExecute vs HoldToRelease) on an active
        /// Session Temp Weapon after >= 3 consistent charge holds. Never auto-disables to None.
        /// </summary>
        public void ObserveChargeHoldOutcome(
            ApexFluxWeaponClass currentSlotClass,
            bool isLightCharge,
            bool decayedBeforeRelease,
            bool hadPostReleaseBurst)
        {
            if (!decayedBeforeRelease && !hadPostReleaseBurst) return;

            lock (_gate)
            {
                if (!_slotOverrides.TryGetValue(currentSlotClass, out var activeTemp) || activeTemp.Data == null)
                    return;

                bool looksAutoExec = decayedBeforeRelease && !hadPostReleaseBurst;
                if (isLightCharge)
                {
                    if (looksAutoExec) _lcaAutoExecVotes++;
                    else _lcaHoldRelVotes++;

                    if (_lcaAutoExecVotes >= 3 && _lcaAutoExecVotes >= _lcaHoldRelVotes * 2)
                    {
                        activeTemp.Data.LightCharged.Mode = ApexFluxChargeMoveMode.Calibrated;
                        activeTemp.Data.LightCharged.ReleaseType = ApexFluxChargeReleaseType.AutoExecute;
                        activeTemp.RefinedChargeHolds++;
                    }
                    else if (_lcaHoldRelVotes >= 3 && _lcaHoldRelVotes >= _lcaAutoExecVotes * 2)
                    {
                        activeTemp.Data.LightCharged.Mode = ApexFluxChargeMoveMode.Calibrated;
                        activeTemp.Data.LightCharged.ReleaseType = ApexFluxChargeReleaseType.HoldToRelease;
                        activeTemp.RefinedChargeHolds++;
                    }
                }
                else
                {
                    if (looksAutoExec) _hcaAutoExecVotes++;
                    else _hcaHoldRelVotes++;

                    if (_hcaAutoExecVotes >= 3 && _hcaAutoExecVotes >= _hcaHoldRelVotes * 2)
                    {
                        activeTemp.Data.HeavyCharged.Mode = ApexFluxChargeMoveMode.Calibrated;
                        activeTemp.Data.HeavyCharged.ReleaseType = ApexFluxChargeReleaseType.AutoExecute;
                        activeTemp.RefinedChargeHolds++;
                    }
                    else if (_hcaHoldRelVotes >= 3 && _hcaHoldRelVotes >= _hcaAutoExecVotes * 2)
                    {
                        activeTemp.Data.HeavyCharged.Mode = ApexFluxChargeMoveMode.Calibrated;
                        activeTemp.Data.HeavyCharged.ReleaseType = ApexFluxChargeReleaseType.HoldToRelease;
                        activeTemp.RefinedChargeHolds++;
                    }
                }
            }
        }

        private static void RefineTempSwingLocked(
            ApexFluxTempWeaponEntry entry,
            bool isLightAttack,
            float subShare,
            float airRatio,
            float fastEnv)
        {
            if (entry.Data == null) return;
            var move = isLightAttack ? entry.Data.LightAttack : entry.Data.HeavyAttack;
            if (move == null || move.IsDisabled) return;

            if (isLightAttack) entry.RefinedLightSwings++;
            else entry.RefinedHeavySwings++;

            int count = isLightAttack ? entry.RefinedLightSwings : entry.RefinedHeavySwings;
            if (count < 5) return; // Require >= 5 clean swings before gently nudging Base anchor.

            const float alpha = 0.15f;
            move.SubBassShare = Math.Clamp(move.SubBassShare + (subShare - move.SubBassShare) * alpha, 0.05f, 0.90f);
            move.AirBandRatio = Math.Clamp(move.AirBandRatio + (airRatio - move.AirBandRatio) * alpha, 0.05f, 0.90f);
            move.PeakFastEnv = Math.Clamp(move.PeakFastEnv + (fastEnv - move.PeakFastEnv) * alpha, 0.015f, 0.50f);
            move.IsCalibrated = true;
            move.SampleCount = count;
        }

        private static float ComputeSimilarity(
            ApexFluxWeaponClassProfile wp,
            float subShare,
            float airRatio,
            float fastEnv,
            out float dist)
        {
            float dSub = subShare - wp.GetAverageSubBassShare();
            float dAir = (airRatio - wp.GetAverageAirBandRatio()) * 0.45f;
            float dEnv = (fastEnv - wp.GetAveragePeakFastEnv()) * 0.25f;
            dist = dSub * dSub + dAir * dAir + dEnv * dEnv;
            return 1f / (0.02f + dist);
        }

        private static float GetSoftGenrePrior(ApexFluxWeaponClass category, ApexFluxTriggerScheme scheme)
        {
            bool isMeleeScheme = scheme == ApexFluxTriggerScheme.MeleeL2LightR2Heavy
                || scheme == ApexFluxTriggerScheme.MeleeL2HeavyR2Light;
            bool isShooterScheme = scheme == ApexFluxTriggerScheme.ShooterL2AimR2Fire;

            if (isMeleeScheme)
            {
                if (category == ApexFluxWeaponClass.Light
                    || category == ApexFluxWeaponClass.Medium
                    || category == ApexFluxWeaponClass.Heavy)
                    return 1.15f;
                return 1.0f;
            }
            if (isShooterScheme)
            {
                if (category == ApexFluxWeaponClass.Firearms)
                    return 1.15f;
                return 1.0f;
            }
            return 1.0f;
        }
    }
}
