using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PadForge.Engine.ApexFlux
{
    public enum ApexFluxWeaponClass
    {
        Light = 0,
        Medium = 1,
        Heavy = 2,
        BowCrossbow = 3,
        MagicSkills = 4,
        Firearms = 5,
    }

    public enum ApexFluxWeaponTriggerSchemeMode
    {
        AutoByCategoryAndGame = 0,
        Symmetric = 1,
        MeleeL2LightR2Heavy = 2,
        MeleeL2HeavyR2Light = 3,
        ShooterL2AimR2Fire = 4,
        ShooterL2FireR2Aim = 5,
        Custom = 6,
    }

    public enum ApexFluxWeaponMoveKind
    {
        Ambient = 0,
        LightAttack = 1,
        HeavyAttack = 2,
        LightCharged = 3,
        HeavyCharged = 4,
        PlungeAttack = 5,
    }

    /// <summary>
    /// Controls how a charged move (LCA / HCA) is handled for a weapon.
    /// Defaults to <see cref="Auto"/> so uncalibrated moves always fall back to auto-detection;
    /// <see cref="None"/> only applies when explicitly selected by the user.
    /// </summary>
    public enum ApexFluxChargeMoveMode
    {
        Auto = 0,
        None = 1,
        Calibrated = 2,
    }

    public enum ApexFluxChargeReleaseType
    {
        Unknown = 0,
        AutoExecute = 1,
        HoldToRelease = 2,
    }

    public sealed class ApexFluxMoveSignature
    {
        public bool IsCalibrated { get; set; }
        public bool IsDisabled { get; set; }
        public float SubBassShare { get; set; }
        public float AirBandRatio { get; set; }
        public float PeakFastEnv { get; set; }
        public float PeakAirEnv { get; set; }
        public float DurationMs { get; set; }
        public int SampleCount { get; set; }
        public int PassCount { get; set; }

        public ApexFluxMoveSignature Clone() => new()
        {
            IsCalibrated = IsCalibrated,
            IsDisabled = IsDisabled,
            SubBassShare = SubBassShare,
            AirBandRatio = AirBandRatio,
            PeakFastEnv = PeakFastEnv,
            PeakAirEnv = PeakAirEnv,
            DurationMs = DurationMs,
            SampleCount = SampleCount,
            PassCount = PassCount,
        };
    }

    public sealed class ApexFluxChargedMoveSignature
    {
        public ApexFluxChargeMoveMode Mode { get; set; } = ApexFluxChargeMoveMode.Auto;
        public ApexFluxChargeReleaseType ReleaseType { get; set; } = ApexFluxChargeReleaseType.Unknown;
        public bool UsesAirBand { get; set; }
        public float TypicalDurationMs { get; set; }
        public float ChargeSustainedEnv { get; set; }
        public float ChargeSustainedAirEnv { get; set; }
        public float ExecutionPeakEnv { get; set; }
        public int SampleCount { get; set; }
        public int PassCount { get; set; }

        public ApexFluxChargedMoveSignature Clone() => new()
        {
            Mode = Mode,
            ReleaseType = ReleaseType,
            UsesAirBand = UsesAirBand,
            TypicalDurationMs = TypicalDurationMs,
            ChargeSustainedEnv = ChargeSustainedEnv,
            ChargeSustainedAirEnv = ChargeSustainedAirEnv,
            ExecutionPeakEnv = ExecutionPeakEnv,
            SampleCount = SampleCount,
            PassCount = PassCount,
        };
    }

    public sealed class ApexFluxWeaponClassProfile
    {
        public ApexFluxWeaponClass WeaponClass { get; set; }
        public ApexFluxWeaponTriggerSchemeMode TriggerSchemeMode { get; set; } = ApexFluxWeaponTriggerSchemeMode.AutoByCategoryAndGame;
        public ApexFluxSingleTriggerRole CustomLeftRole { get; set; } = ApexFluxSingleTriggerRole.LightAttack;
        public ApexFluxSingleTriggerRole CustomRightRole { get; set; } = ApexFluxSingleTriggerRole.HeavyAttack;
        public ApexFluxMoveSignature LightAttack { get; set; } = new();
        public ApexFluxMoveSignature HeavyAttack { get; set; } = new();
        public ApexFluxChargedMoveSignature LightCharged { get; set; } = new();
        public ApexFluxChargedMoveSignature HeavyCharged { get; set; } = new();
        public ApexFluxMoveSignature PlungeAttack { get; set; } = new();

        [JsonIgnore]
        public bool HasAnyData =>
            TriggerSchemeMode != ApexFluxWeaponTriggerSchemeMode.AutoByCategoryAndGame
            || (LightAttack?.IsCalibrated ?? false) || (LightAttack?.IsDisabled ?? false)
            || (HeavyAttack?.IsCalibrated ?? false) || (HeavyAttack?.IsDisabled ?? false)
            || (PlungeAttack?.IsCalibrated ?? false) || (PlungeAttack?.IsDisabled ?? false)
            || (LightCharged?.Mode != ApexFluxChargeMoveMode.Auto)
            || (HeavyCharged?.Mode != ApexFluxChargeMoveMode.Auto);

        [JsonIgnore]
        public bool HasTimbreAnchor =>
            ((LightAttack?.IsCalibrated ?? false) && !(LightAttack?.IsDisabled ?? false))
            || ((HeavyAttack?.IsCalibrated ?? false) && !(HeavyAttack?.IsDisabled ?? false));

        public float GetAverageSubBassShare()
        {
            float sum = 0f;
            int n = 0;
            if (LightAttack?.IsCalibrated == true && !LightAttack.IsDisabled) { sum += LightAttack.SubBassShare; n++; }
            if (HeavyAttack?.IsCalibrated == true && !HeavyAttack.IsDisabled) { sum += HeavyAttack.SubBassShare; n++; }
            return n > 0 ? sum / n : WeaponClass switch
            {
                ApexFluxWeaponClass.Light => 0.34f,
                ApexFluxWeaponClass.Medium => 0.49f,
                ApexFluxWeaponClass.Heavy => 0.64f,
                _ => 0.45f,
            };
        }

        public float GetAverageAirBandRatio()
        {
            float sum = 0f;
            int n = 0;
            if (LightAttack?.IsCalibrated == true && !LightAttack.IsDisabled) { sum += LightAttack.AirBandRatio; n++; }
            if (HeavyAttack?.IsCalibrated == true && !HeavyAttack.IsDisabled) { sum += HeavyAttack.AirBandRatio; n++; }
            return n > 0 ? sum / n : 0.35f;
        }

        public float GetAveragePeakFastEnv()
        {
            float sum = 0f;
            int n = 0;
            if (LightAttack?.IsCalibrated == true && !LightAttack.IsDisabled) { sum += LightAttack.PeakFastEnv; n++; }
            if (HeavyAttack?.IsCalibrated == true && !HeavyAttack.IsDisabled) { sum += HeavyAttack.PeakFastEnv; n++; }
            return n > 0 ? sum / n : 0.06f;
        }

        public ApexFluxWeaponClassProfile Clone() => new()
        {
            WeaponClass = WeaponClass,
            TriggerSchemeMode = TriggerSchemeMode,
            CustomLeftRole = CustomLeftRole,
            CustomRightRole = CustomRightRole,
            LightAttack = LightAttack?.Clone() ?? new(),
            HeavyAttack = HeavyAttack?.Clone() ?? new(),
            LightCharged = LightCharged?.Clone() ?? new(),
            HeavyCharged = HeavyCharged?.Clone() ?? new(),
            PlungeAttack = PlungeAttack?.Clone() ?? new(),
        };

        /// <summary>
        /// Resolves the active trigger scheme for this weapon, combining its per-weapon override
        /// with the parent game profile's trigger scheme.
        /// </summary>
        public static void ResolveEffectiveScheme(
            ApexFluxWeaponClassProfile weapon,
            ApexFluxTriggerScheme gameScheme,
            ApexFluxSingleTriggerRole gameCustomLeft,
            ApexFluxSingleTriggerRole gameCustomRight,
            out ApexFluxTriggerScheme resolvedScheme,
            out ApexFluxSingleTriggerRole resolvedLeft,
            out ApexFluxSingleTriggerRole resolvedRight)
        {
            resolvedLeft = gameCustomLeft;
            resolvedRight = gameCustomRight;

            var mode = weapon?.TriggerSchemeMode ?? ApexFluxWeaponTriggerSchemeMode.AutoByCategoryAndGame;
            if (mode == ApexFluxWeaponTriggerSchemeMode.AutoByCategoryAndGame)
            {
                if (weapon != null
                    && (weapon.WeaponClass == ApexFluxWeaponClass.BowCrossbow || weapon.WeaponClass == ApexFluxWeaponClass.Firearms)
                    && (gameScheme == ApexFluxTriggerScheme.MeleeL2LightR2Heavy
                        || gameScheme == ApexFluxTriggerScheme.MeleeL2HeavyR2Light
                        || gameScheme == ApexFluxTriggerScheme.Symmetric))
                {
                    resolvedScheme = ApexFluxTriggerScheme.ShooterL2AimR2Fire;
                }
                else
                {
                    resolvedScheme = gameScheme;
                }
                return;
            }

            switch (mode)
            {
                case ApexFluxWeaponTriggerSchemeMode.Symmetric:
                    resolvedScheme = ApexFluxTriggerScheme.Symmetric;
                    break;
                case ApexFluxWeaponTriggerSchemeMode.MeleeL2LightR2Heavy:
                    resolvedScheme = ApexFluxTriggerScheme.MeleeL2LightR2Heavy;
                    break;
                case ApexFluxWeaponTriggerSchemeMode.MeleeL2HeavyR2Light:
                    resolvedScheme = ApexFluxTriggerScheme.MeleeL2HeavyR2Light;
                    break;
                case ApexFluxWeaponTriggerSchemeMode.ShooterL2AimR2Fire:
                    resolvedScheme = ApexFluxTriggerScheme.ShooterL2AimR2Fire;
                    break;
                case ApexFluxWeaponTriggerSchemeMode.ShooterL2FireR2Aim:
                    resolvedScheme = ApexFluxTriggerScheme.ShooterL2FireR2Aim;
                    break;
                case ApexFluxWeaponTriggerSchemeMode.Custom:
                    resolvedScheme = ApexFluxTriggerScheme.Custom;
                    resolvedLeft = weapon.CustomLeftRole;
                    resolvedRight = weapon.CustomRightRole;
                    break;
                default:
                    resolvedScheme = gameScheme;
                    break;
            }
        }
    }

    public sealed class ApexFluxNamedWeaponProfile
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
        public string Name { get; set; } = string.Empty;
        public ApexFluxWeaponClass Category { get; set; } = ApexFluxWeaponClass.Light;
        public bool IsBuiltInBase { get; set; }
        public bool IsTemporary { get; set; }
        public DateTime? TempCreatedUtc { get; set; }
        public string BaseTemplateId { get; set; } = string.Empty;
        public string BuiltInIconKey { get; set; } = string.Empty;
        public string CustomIconPath { get; set; } = string.Empty;
        public ApexFluxWeaponClassProfile Data { get; set; } = new();
        public ApexFluxWeaponClassProfile PreviousData { get; set; }

        /// <summary>Replaces <see cref="Data"/> while storing a single-step persistent undo snapshot.</summary>
        public void CommitCalibrationWithUndo(ApexFluxWeaponClassProfile newData)
        {
            PreviousData = Data?.Clone() ?? new ApexFluxWeaponClassProfile { WeaponClass = Category };
            Data = newData?.Clone() ?? new ApexFluxWeaponClassProfile { WeaponClass = Category };
            Data.WeaponClass = Category;
        }

        /// <summary>Reverts <see cref="Data"/> to the stored <see cref="PreviousData"/> snapshot.</summary>
        public bool TryUndoLastCalibration()
        {
            if (PreviousData == null) return false;
            Data = PreviousData.Clone();
            Data.WeaponClass = Category;
            PreviousData = null;
            return true;
        }

        public ApexFluxNamedWeaponProfile Clone() => new()
        {
            Id = Id,
            Name = Name ?? string.Empty,
            Category = Category,
            IsBuiltInBase = IsBuiltInBase,
            IsTemporary = IsTemporary,
            TempCreatedUtc = TempCreatedUtc,
            BaseTemplateId = BaseTemplateId ?? string.Empty,
            BuiltInIconKey = BuiltInIconKey ?? string.Empty,
            CustomIconPath = CustomIconPath ?? string.Empty,
            Data = Data?.Clone() ?? new() { WeaponClass = Category },
            PreviousData = PreviousData?.Clone(),
        };
    }

    public sealed class ApexFluxWeaponLoadout
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
        public string CustomName { get; set; } = string.Empty;
        public bool IsTemporary { get; set; }
        public DateTime? TempCreatedUtc { get; set; }
        public List<string> WeaponIds { get; set; } = new();
        // Legacy slot properties retained for backward-compatible JSON migration
        public string LightWeaponId { get; set; } = string.Empty;
        public string MediumWeaponId { get; set; } = string.Empty;
        public string HeavyWeaponId { get; set; } = string.Empty;
        public string RangedWeaponId { get; set; } = string.Empty;
        public string SpecialWeaponId { get; set; } = string.Empty;
        public string FirearmsWeaponId { get; set; } = string.Empty;
        /// <summary>0 = not favorite, 1 = Fav 1, 2 = Fav 2, 3 = Fav 3.</summary>
        public int FavoriteSlot { get; set; }

        public void EnsureWeaponIdsMigrated()
        {
            WeaponIds ??= new();
            if (WeaponIds.Count == 0)
            {
                void AddIf(string id)
                {
                    if (!string.IsNullOrWhiteSpace(id) && !WeaponIds.Contains(id, StringComparer.OrdinalIgnoreCase))
                        WeaponIds.Add(id);
                }
                AddIf(LightWeaponId);
                AddIf(MediumWeaponId);
                AddIf(HeavyWeaponId);
                AddIf(RangedWeaponId);
                AddIf(SpecialWeaponId);
                AddIf(FirearmsWeaponId);
            }
        }

        public ApexFluxWeaponLoadout Clone() => new()
        {
            Id = Id,
            CustomName = CustomName ?? string.Empty,
            IsTemporary = IsTemporary,
            TempCreatedUtc = TempCreatedUtc,
            WeaponIds = WeaponIds != null ? new List<string>(WeaponIds) : new(),
            LightWeaponId = LightWeaponId ?? string.Empty,
            MediumWeaponId = MediumWeaponId ?? string.Empty,
            HeavyWeaponId = HeavyWeaponId ?? string.Empty,
            RangedWeaponId = RangedWeaponId ?? string.Empty,
            SpecialWeaponId = SpecialWeaponId ?? string.Empty,
            FirearmsWeaponId = FirearmsWeaponId ?? string.Empty,
            FavoriteSlot = FavoriteSlot,
        };
    }

    public enum ApexFluxSwapRuleMode
    {
        CycleLoadout = 0,
        HoldReleaseTarget = 1,
        ToggleTarget = 2,
    }

    public sealed class ApexFluxWeaponSwapRule
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
        public string Combo { get; set; } = string.Empty;
        public ApexFluxSwapRuleMode Mode { get; set; } = ApexFluxSwapRuleMode.CycleLoadout;
        public ApexFluxWeaponClass TargetCategory { get; set; } = ApexFluxWeaponClass.BowCrossbow;

        public ApexFluxWeaponSwapRule Clone() => new()
        {
            Id = Id,
            Combo = Combo ?? string.Empty,
            Mode = Mode,
            TargetCategory = TargetCategory,
        };
    }

    public sealed class ApexFluxGameWeaponProfile
    {
        public string PresetId { get; set; } = string.Empty;
        public bool HasAmbientBaseline { get; set; }
        public float AmbientBassFloor { get; set; }
        public float AmbientAirFloor { get; set; }
        // Legacy swap fields migrated automatically into SwapRules
        public string WeaponSwapCombo { get; set; } = string.Empty;
        public string WeaponSwapCombo2 { get; set; } = string.Empty;
        public List<ApexFluxWeaponSwapRule> SwapRules { get; set; } = new();

        public ApexFluxWeaponClassProfile Light { get; set; } = new() { WeaponClass = ApexFluxWeaponClass.Light };
        public ApexFluxWeaponClassProfile Medium { get; set; } = new() { WeaponClass = ApexFluxWeaponClass.Medium };
        public ApexFluxWeaponClassProfile Heavy { get; set; } = new() { WeaponClass = ApexFluxWeaponClass.Heavy };
        public ApexFluxWeaponClassProfile BowCrossbow { get; set; } = new() { WeaponClass = ApexFluxWeaponClass.BowCrossbow };
        public ApexFluxWeaponClassProfile MagicSkills { get; set; } = new() { WeaponClass = ApexFluxWeaponClass.MagicSkills };
        public ApexFluxWeaponClassProfile Firearms { get; set; } = new() { WeaponClass = ApexFluxWeaponClass.Firearms };

        public List<ApexFluxNamedWeaponProfile> NamedWeapons { get; set; } = new();
        public List<ApexFluxWeaponLoadout> Loadouts { get; set; } = new();
        public string ActiveLoadoutId { get; set; } = string.Empty;

        public ApexFluxWeaponClassProfile GetWeapon(ApexFluxWeaponClass cls) => cls switch
        {
            ApexFluxWeaponClass.Light => Light ??= new() { WeaponClass = ApexFluxWeaponClass.Light },
            ApexFluxWeaponClass.Medium => Medium ??= new() { WeaponClass = ApexFluxWeaponClass.Medium },
            ApexFluxWeaponClass.Heavy => Heavy ??= new() { WeaponClass = ApexFluxWeaponClass.Heavy },
            ApexFluxWeaponClass.BowCrossbow => BowCrossbow ??= new() { WeaponClass = ApexFluxWeaponClass.BowCrossbow },
            ApexFluxWeaponClass.MagicSkills => MagicSkills ??= new() { WeaponClass = ApexFluxWeaponClass.MagicSkills },
            _ => Firearms ??= new() { WeaponClass = ApexFluxWeaponClass.Firearms },
        };

        public void SetWeapon(ApexFluxWeaponClass cls, ApexFluxWeaponClassProfile data)
        {
            var copy = data?.Clone() ?? new() { WeaponClass = cls };
            copy.WeaponClass = cls;
            switch (cls)
            {
                case ApexFluxWeaponClass.Light: Light = copy; break;
                case ApexFluxWeaponClass.Medium: Medium = copy; break;
                case ApexFluxWeaponClass.Heavy: Heavy = copy; break;
                case ApexFluxWeaponClass.BowCrossbow: BowCrossbow = copy; break;
                case ApexFluxWeaponClass.MagicSkills: MagicSkills = copy; break;
                default: Firearms = copy; break;
            }
        }

        public static string DefaultWeaponName(ApexFluxWeaponClass cls) => cls switch
        {
            ApexFluxWeaponClass.Light => "Light Weapon",
            ApexFluxWeaponClass.Medium => "Medium Weapon",
            ApexFluxWeaponClass.Heavy => "Heavy Weapon",
            ApexFluxWeaponClass.BowCrossbow => "Bow / Crossbow",
            ApexFluxWeaponClass.MagicSkills => "Magic / Skills",
            _ => "Firearm",
        };

        public static List<ApexFluxNamedWeaponProfile> CreateBuiltInBaseWeapons() => new()
        {
            // Melee bases (LCA/HCA stay Auto so game-specific movesets are never forced)
            MakeBase("base-lw", "Light Weapon (Base)", ApexFluxWeaponClass.Light, sub: 0.25f, air: 0.45f, durMs: 250f,
                lcaMode: ApexFluxChargeMoveMode.Auto, hcaMode: ApexFluxChargeMoveMode.Auto),
            MakeBase("base-mw", "Medium Weapon (Base)", ApexFluxWeaponClass.Medium, sub: 0.42f, air: 0.35f, durMs: 380f,
                lcaMode: ApexFluxChargeMoveMode.Auto, hcaMode: ApexFluxChargeMoveMode.Auto),
            MakeBase("base-hw", "Heavy Weapon (Base)", ApexFluxWeaponClass.Heavy, sub: 0.60f, air: 0.22f, durMs: 550f,
                lcaMode: ApexFluxChargeMoveMode.Auto, hcaMode: ApexFluxChargeMoveMode.Auto),

            // Ranged bases (both Bow and Crossbow default to Hold-Release)
            MakeBase("base-bow", "Bow (Base)", ApexFluxWeaponClass.BowCrossbow, sub: 0.30f, air: 0.55f, durMs: 400f,
                lcaMode: ApexFluxChargeMoveMode.Auto, hcaMode: ApexFluxChargeMoveMode.Calibrated,
                hcaRelease: ApexFluxChargeReleaseType.HoldToRelease, hcaAir: true, hcaDurMs: 2500f),
            MakeBase("base-crossbow", "Crossbow (Base)", ApexFluxWeaponClass.BowCrossbow, sub: 0.38f, air: 0.30f, durMs: 180f,
                lcaMode: ApexFluxChargeMoveMode.Auto, hcaMode: ApexFluxChargeMoveMode.Calibrated,
                hcaRelease: ApexFluxChargeReleaseType.HoldToRelease, hcaAir: false, hcaDurMs: 1800f),

            // Special base
            MakeBase("base-skills", "Magic / Skills (Base)", ApexFluxWeaponClass.MagicSkills, sub: 0.36f, air: 0.58f, durMs: 450f,
                lcaMode: ApexFluxChargeMoveMode.Calibrated, hcaMode: ApexFluxChargeMoveMode.Calibrated,
                lcaRelease: ApexFluxChargeReleaseType.HoldToRelease, lcaAir: true, lcaDurMs: 2200f,
                hcaRelease: ApexFluxChargeReleaseType.HoldToRelease, hcaAir: true, hcaDurMs: 2500f),

            // Firearms bases
            MakeBase("base-pistol", "Pistol (Base)", ApexFluxWeaponClass.Firearms, sub: 0.35f, air: 0.28f, durMs: 120f,
                lcaMode: ApexFluxChargeMoveMode.None, hcaMode: ApexFluxChargeMoveMode.None),
            MakeBase("base-shotgun", "Shotgun (Base)", ApexFluxWeaponClass.Firearms, sub: 0.68f, air: 0.20f, durMs: 280f,
                lcaMode: ApexFluxChargeMoveMode.None, hcaMode: ApexFluxChargeMoveMode.None),
            MakeBase("base-smg", "SMG (Base)", ApexFluxWeaponClass.Firearms, sub: 0.30f, air: 0.35f, durMs: 90f,
                lcaMode: ApexFluxChargeMoveMode.None, hcaMode: ApexFluxChargeMoveMode.Calibrated,
                hcaRelease: ApexFluxChargeReleaseType.HoldToRelease, hcaAir: false, hcaDurMs: 2000f),
            MakeBase("base-rifle", "Auto-Rifle (Base)", ApexFluxWeaponClass.Firearms, sub: 0.48f, air: 0.28f, durMs: 140f,
                lcaMode: ApexFluxChargeMoveMode.None, hcaMode: ApexFluxChargeMoveMode.Calibrated,
                hcaRelease: ApexFluxChargeReleaseType.HoldToRelease, hcaAir: false, hcaDurMs: 2500f),
        };

        public static ApexFluxNamedWeaponProfile FindBuiltInTemplate(string templateId, ApexFluxWeaponClass fallbackCategory)
        {
            var all = CreateBuiltInBaseWeapons();
            if (!string.IsNullOrWhiteSpace(templateId))
            {
                var exact = all.FirstOrDefault(b => string.Equals(b.Id, templateId, StringComparison.OrdinalIgnoreCase));
                if (exact != null) return exact;
            }
            return all.FirstOrDefault(b => b.Category == fallbackCategory) ?? all[0];
        }

        private static ApexFluxNamedWeaponProfile MakeBase(
            string id,
            string name,
            ApexFluxWeaponClass cls,
            float sub,
            float air,
            float durMs,
            ApexFluxChargeMoveMode lcaMode,
            ApexFluxChargeMoveMode hcaMode,
            ApexFluxChargeReleaseType lcaRelease = ApexFluxChargeReleaseType.Unknown,
            bool lcaAir = false,
            float lcaDurMs = 0f,
            ApexFluxChargeReleaseType hcaRelease = ApexFluxChargeReleaseType.Unknown,
            bool hcaAir = false,
            float hcaDurMs = 0f)
        {
            return new ApexFluxNamedWeaponProfile
            {
                Id = id,
                Name = name,
                Category = cls,
                IsBuiltInBase = true,
                BaseTemplateId = id,
                BuiltInIconKey = id,
                Data = new ApexFluxWeaponClassProfile
                {
                    WeaponClass = cls,
                    LightAttack = new ApexFluxMoveSignature
                    {
                        IsCalibrated = true,
                        SubBassShare = sub,
                        AirBandRatio = air,
                        PeakFastEnv = 0.05f,
                        PeakAirEnv = 0.03f,
                        DurationMs = durMs,
                        SampleCount = 1,
                        PassCount = 0,
                    },
                    HeavyAttack = new ApexFluxMoveSignature
                    {
                        IsCalibrated = true,
                        SubBassShare = Math.Clamp(sub + 0.04f, 0.15f, 0.85f),
                        AirBandRatio = air,
                        PeakFastEnv = 0.065f,
                        PeakAirEnv = 0.035f,
                        DurationMs = durMs * 1.15f,
                        SampleCount = 1,
                        PassCount = 0,
                    },
                    LightCharged = new ApexFluxChargedMoveSignature
                    {
                        Mode = lcaMode,
                        ReleaseType = lcaRelease,
                        UsesAirBand = lcaAir,
                        TypicalDurationMs = lcaDurMs,
                        ChargeSustainedEnv = 0.020f,
                        ChargeSustainedAirEnv = lcaAir ? 0.035f : 0.012f,
                        ExecutionPeakEnv = 0.08f,
                    },
                    HeavyCharged = new ApexFluxChargedMoveSignature
                    {
                        Mode = hcaMode,
                        ReleaseType = hcaRelease,
                        UsesAirBand = hcaAir,
                        TypicalDurationMs = hcaDurMs,
                        ChargeSustainedEnv = 0.022f,
                        ChargeSustainedAirEnv = hcaAir ? 0.038f : 0.014f,
                        ExecutionPeakEnv = 0.09f,
                    },
                },
            };
        }

        /// <summary>
        /// Ensures all non-deletable built-in base weapon profiles exist (preserving any existing
        /// calibrated user data) and a default loadout exists, keeping runtime slots synchronized.
        /// </summary>
        public void EnsureLibraryInitialized()
        {
            NamedWeapons ??= new();
            Loadouts ??= new();
            SwapRules ??= new();

            // Migrate legacy WeaponSwapCombo / WeaponSwapCombo2 into SwapRules once
            if (SwapRules.Count == 0)
            {
                if (!string.IsNullOrWhiteSpace(WeaponSwapCombo))
                    SwapRules.Add(new ApexFluxWeaponSwapRule { Combo = WeaponSwapCombo.Trim(), Mode = ApexFluxSwapRuleMode.CycleLoadout });
                if (!string.IsNullOrWhiteSpace(WeaponSwapCombo2))
                    SwapRules.Add(new ApexFluxWeaponSwapRule { Combo = WeaponSwapCombo2.Trim(), Mode = ApexFluxSwapRuleMode.CycleLoadout });
            }

            bool hadLegacyOnly = NamedWeapons.Count == 0;
            var bases = CreateBuiltInBaseWeapons();

            // Promote any legacy default-lw/mw/hw that was renamed to a normal user weapon.
            foreach (var w in NamedWeapons)
            {
                bool isLegacyDefault = string.Equals(w.Id, "default-lw", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(w.Id, "default-mw", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(w.Id, "default-hw", StringComparison.OrdinalIgnoreCase);
                bool matchesBaseName = bases.Any(b => string.Equals(b.Name, w.Name, StringComparison.OrdinalIgnoreCase));
                if (isLegacyDefault && !matchesBaseName)
                {
                    w.IsBuiltInBase = false;
                    if (string.IsNullOrWhiteSpace(w.BaseTemplateId))
                        w.BaseTemplateId = FindBuiltInTemplate(null, w.Category).Id;
                    if (string.IsNullOrWhiteSpace(w.BuiltInIconKey))
                        w.BuiltInIconKey = w.BaseTemplateId;
                }
            }

            foreach (var baseDef in bases)
            {
                var existing = NamedWeapons.FirstOrDefault(w =>
                    string.Equals(w.Id, baseDef.Id, StringComparison.OrdinalIgnoreCase));

                if (existing != null)
                {
                    // If user previously calibrated directly onto a base-* profile before bases became read-only,
                    // extract their calibrated data safely into a new user weapon and restore the clean Base!
                    bool hadUserCalibration = HasUserModifications(existing.Data, baseDef.Data);
                    if (hadUserCalibration)
                    {
                        string extractedId = "user-" + baseDef.Id;
                        if (!NamedWeapons.Any(w => string.Equals(w.Id, extractedId, StringComparison.OrdinalIgnoreCase)))
                        {
                            string cleanName = baseDef.Name.Replace(" (Base)", string.Empty) + " (My Calibrated)";
                            NamedWeapons.Add(new ApexFluxNamedWeaponProfile
                            {
                                Id = extractedId,
                                Name = cleanName,
                                Category = baseDef.Category,
                                IsBuiltInBase = false,
                                BaseTemplateId = baseDef.Id,
                                BuiltInIconKey = baseDef.Id,
                                Data = existing.Data.Clone(),
                            });
                            foreach (var l in Loadouts)
                            {
                                l.EnsureWeaponIdsMigrated();
                                for (int i = 0; i < l.WeaponIds.Count; i++)
                                {
                                    if (string.Equals(l.WeaponIds[i], existing.Id, StringComparison.OrdinalIgnoreCase))
                                        l.WeaponIds[i] = extractedId;
                                }
                            }
                        }
                    }

                    // Enforce clean read-only built-in Base defaults!
                    existing.IsBuiltInBase = true;
                    existing.Name = baseDef.Name;
                    existing.BaseTemplateId = baseDef.Id;
                    existing.BuiltInIconKey = baseDef.Id;
                    existing.CustomIconPath = string.Empty;
                    existing.Data = baseDef.Data.Clone();
                }
                else
                {
                    NamedWeapons.Add(baseDef);
                    if (hadLegacyOnly && GetWeapon(baseDef.Category).HasAnyData)
                    {
                        string extractedId = "user-" + baseDef.Id;
                        string cleanName = baseDef.Name.Replace(" (Base)", string.Empty) + " (My Calibrated)";
                        NamedWeapons.Add(new ApexFluxNamedWeaponProfile
                        {
                            Id = extractedId,
                            Name = cleanName,
                            Category = baseDef.Category,
                            IsBuiltInBase = false,
                            BaseTemplateId = baseDef.Id,
                            BuiltInIconKey = baseDef.Id,
                            Data = GetWeapon(baseDef.Category).Clone(),
                        });
                    }
                }
            }

            // Ensure every weapon has a BuiltInIconKey fallback.
            foreach (var w in NamedWeapons)
            {
                if (string.IsNullOrWhiteSpace(w.BuiltInIconKey))
                    w.BuiltInIconKey = FindBuiltInTemplate(w.BaseTemplateId, w.Category).Id;
            }

            if (Loadouts.Count == 0)
            {
                var defLw = NamedWeapons.FirstOrDefault(w => w.Category == ApexFluxWeaponClass.Light && !w.IsBuiltInBase)
                    ?? NamedWeapons.FirstOrDefault(w => w.Category == ApexFluxWeaponClass.Light);
                var defHw = NamedWeapons.FirstOrDefault(w => w.Category == ApexFluxWeaponClass.Heavy && !w.IsBuiltInBase)
                    ?? NamedWeapons.FirstOrDefault(w => w.Category == ApexFluxWeaponClass.Heavy);
                var defLoadout = new ApexFluxWeaponLoadout
                {
                    Id = "default-loadout",
                    WeaponIds = new List<string>(),
                };
                if (defLw != null) defLoadout.WeaponIds.Add(defLw.Id);
                if (defHw != null) defLoadout.WeaponIds.Add(defHw.Id);
                Loadouts.Add(defLoadout);
                ActiveLoadoutId = defLoadout.Id;
            }

            foreach (var l in Loadouts)
            {
                l.EnsureWeaponIdsMigrated();
                l.WeaponIds?.RemoveAll(id => string.IsNullOrWhiteSpace(id) || FindNamedWeapon(id) == null);
            }

            if (string.IsNullOrWhiteSpace(ActiveLoadoutId) || !Loadouts.Any(l => string.Equals(l.Id, ActiveLoadoutId, StringComparison.OrdinalIgnoreCase)))
                ActiveLoadoutId = Loadouts[0].Id;

            SyncActiveLoadoutToSlots();
        }

        private static bool HasUserModifications(ApexFluxWeaponClassProfile current, ApexFluxWeaponClassProfile template)
        {
            if (current == null || template == null) return false;
            if ((current.LightAttack?.PassCount ?? 0) > 0 || (current.HeavyAttack?.PassCount ?? 0) > 0 || (current.PlungeAttack?.PassCount ?? 0) > 0)
                return true;
            if ((current.LightCharged?.PassCount ?? 0) > 0 || (current.HeavyCharged?.PassCount ?? 0) > 0)
                return true;
            if ((current.LightCharged?.Mode ?? ApexFluxChargeMoveMode.Auto) != (template.LightCharged?.Mode ?? ApexFluxChargeMoveMode.Auto))
                return true;
            if ((current.HeavyCharged?.Mode ?? ApexFluxChargeMoveMode.Auto) != (template.HeavyCharged?.Mode ?? ApexFluxChargeMoveMode.Auto))
                return true;
            if (current.TriggerSchemeMode != template.TriggerSchemeMode)
                return true;
            if (current.LightAttack?.IsCalibrated == true && MathF.Abs(current.LightAttack.DurationMs - template.LightAttack.DurationMs) > 5f)
                return true;
            return false;
        }

        public static string FormatTempWeaponName(string baseName, DateTime localNow, IEnumerable<string> existingNames = null)
        {
            string clean = (baseName ?? "Weapon").Replace(" (Base)", string.Empty, StringComparison.OrdinalIgnoreCase).Trim();
            if (string.IsNullOrEmpty(clean)) clean = "Weapon";
            string candidate = $"{clean} (Temp {localNow:MM-dd HH:mm})";
            return EnsureUniqueName(candidate, existingNames);
        }

        public static string FormatTempLoadoutName(DateTime localNow, IEnumerable<string> existingNames = null)
        {
            string candidate = $"Loadout (Temp {localNow:MM-dd HH:mm})";
            return EnsureUniqueName(candidate, existingNames);
        }

        public static string FormatCopyName(string sourceName, IEnumerable<string> existingNames = null)
        {
            string clean = (sourceName ?? "Profile").Replace(" (Base)", string.Empty, StringComparison.OrdinalIgnoreCase).Trim();
            if (string.IsNullOrEmpty(clean)) clean = "Profile";
            string candidate = $"{clean} (Copy)";
            if (existingNames == null) return candidate;

            var taken = new HashSet<string>(existingNames, StringComparer.OrdinalIgnoreCase);
            if (!taken.Contains(candidate)) return candidate;
            int n = 2;
            while (taken.Contains($"{clean} (Copy {n})")) n++;
            return $"{clean} (Copy {n})";
        }

        private static string EnsureUniqueName(string candidate, IEnumerable<string> existingNames)
        {
            if (existingNames == null) return candidate;
            var taken = new HashSet<string>(existingNames, StringComparer.OrdinalIgnoreCase);
            if (!taken.Contains(candidate)) return candidate;
            int n = 2;
            while (taken.Contains($"{candidate} #{n}")) n++;
            return $"{candidate} #{n}";
        }

        public static readonly TimeSpan DefaultTempRetention = TimeSpan.FromDays(3);

        /// <summary>
        /// Prunes temporary weapons and loadouts whose creation timestamp is older than <paramref name="retention"/> (default 3 days).
        /// </summary>
        public bool PruneExpiredTempItems(DateTime utcNow, TimeSpan? retention = null)
        {
            var maxAge = retention ?? DefaultTempRetention;
            bool changed = false;

            if (NamedWeapons != null)
            {
                var expiredWeaponIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = NamedWeapons.Count - 1; i >= 0; i--)
                {
                    var w = NamedWeapons[i];
                    if (w != null && w.IsTemporary)
                    {
                        if (!w.TempCreatedUtc.HasValue)
                        {
                            w.TempCreatedUtc = utcNow;
                            changed = true;
                        }
                        else if (utcNow - w.TempCreatedUtc.Value >= maxAge)
                        {
                            expiredWeaponIds.Add(w.Id);
                            NamedWeapons.RemoveAt(i);
                            changed = true;
                        }
                    }
                }
                if (expiredWeaponIds.Count > 0 && Loadouts != null)
                {
                    foreach (var l in Loadouts)
                    {
                        l.EnsureWeaponIdsMigrated();
                        l.WeaponIds.RemoveAll(id => expiredWeaponIds.Contains(id) || string.IsNullOrWhiteSpace(id) || FindNamedWeapon(id) == null);
                    }
                }
            }

            if (Loadouts != null)
            {
                for (int i = Loadouts.Count - 1; i >= 0; i--)
                {
                    var l = Loadouts[i];
                    if (l != null && l.IsTemporary)
                    {
                        if (!l.TempCreatedUtc.HasValue)
                        {
                            l.TempCreatedUtc = utcNow;
                            changed = true;
                        }
                        else if (utcNow - l.TempCreatedUtc.Value >= maxAge)
                        {
                            Loadouts.RemoveAt(i);
                            changed = true;
                        }
                    }
                }
            }

            if (changed)
            {
                EnsureLibraryInitialized();
                if (Loadouts != null && Loadouts.Count > 0 && !Loadouts.Any(l => string.Equals(l.Id, ActiveLoadoutId, StringComparison.OrdinalIgnoreCase)))
                    ActiveLoadoutId = Loadouts[0].Id;
                SyncActiveLoadoutToSlots();
            }

            return changed;
        }

        public static string FormatTempExpiryCountdown(DateTime? createdUtc, DateTime utcNow, TimeSpan? retention = null)
        {
            var maxAge = retention ?? DefaultTempRetention;
            if (!createdUtc.HasValue) return "3 days";
            var remaining = maxAge - (utcNow - createdUtc.Value);
            if (remaining <= TimeSpan.Zero) return "0 seconds";
            if (remaining.TotalDays >= 1.0)
            {
                int d = (int)Math.Ceiling(remaining.TotalDays);
                return d == 1 ? "1 day" : $"{d} days";
            }
            if (remaining.TotalHours >= 1.0)
            {
                int h = (int)Math.Ceiling(remaining.TotalHours);
                return h == 1 ? "1 hour" : $"{h} hours";
            }
            if (remaining.TotalMinutes >= 1.0)
            {
                int m = (int)Math.Ceiling(remaining.TotalMinutes);
                return m == 1 ? "1 minute" : $"{m} minutes";
            }
            int s = Math.Max(1, (int)Math.Ceiling(remaining.TotalSeconds));
            return s == 1 ? "1 second" : $"{s} seconds";
        }

        /// <summary>
        /// Returns a disk-safe clone preserving temporary items (up to 3-day retention) so crash/restart
        /// recovery works seamlessly while pruning anything older than the retention window.
        /// </summary>
        public static ApexFluxGameWeaponProfile CreateDiskSnapshot(ApexFluxGameWeaponProfile src)
        {
            var snap = src?.Clone() ?? new ApexFluxGameWeaponProfile();
            DateTime utcNow = DateTime.UtcNow;
            if (snap.NamedWeapons != null)
            {
                foreach (var w in snap.NamedWeapons)
                    if (w.IsTemporary && !w.TempCreatedUtc.HasValue) w.TempCreatedUtc = utcNow;
            }
            if (snap.Loadouts != null)
            {
                foreach (var l in snap.Loadouts)
                    if (l.IsTemporary && !l.TempCreatedUtc.HasValue) l.TempCreatedUtc = utcNow;
            }
            snap.PruneExpiredTempItems(utcNow);
            snap.EnsureLibraryInitialized();
            snap.SyncActiveLoadoutToSlots();
            return snap;
        }

        public ApexFluxWeaponLoadout GetActiveLoadout()
        {
            EnsureLibraryInitialized();
            return Loadouts.FirstOrDefault(l => string.Equals(l.Id, ActiveLoadoutId, StringComparison.OrdinalIgnoreCase)) ?? Loadouts[0];
        }

        public ApexFluxNamedWeaponProfile FindNamedWeapon(string id)
            => string.IsNullOrWhiteSpace(id)
                ? null
                : NamedWeapons?.FirstOrDefault(w => string.Equals(w.Id, id, StringComparison.OrdinalIgnoreCase));

        public string GetLoadoutDisplayName(ApexFluxWeaponLoadout loadout)
        {
            if (loadout == null) return "Default Loadout";
            loadout.EnsureWeaponIdsMigrated();
            string star = loadout.FavoriteSlot is >= 1 and <= 3 ? $"★{loadout.FavoriteSlot} " : string.Empty;
            if (!string.IsNullOrWhiteSpace(loadout.CustomName))
                return star + loadout.CustomName.Trim();

            var weapons = new List<ApexFluxNamedWeaponProfile>();
            foreach (string wid in loadout.WeaponIds)
            {
                var w = FindNamedWeapon(wid);
                if (w != null && !string.IsNullOrWhiteSpace(w.Name))
                    weapons.Add(w);
            }
            if (weapons.Count == 0) return star + "Empty Loadout";

            // Use full names for 1-2 weapons, and compact acronyms for 3+ weapons so names stay short.
            bool useAcronyms = weapons.Count >= 3;
            var parts = weapons.Select(w => useAcronyms ? MakeAcronym(w.Name) : w.Name).ToList();
            return star + string.Join(" + ", parts);
        }

        public static string MakeAcronym(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "?";
            string clean = name.Replace("(Base)", string.Empty, StringComparison.OrdinalIgnoreCase).Trim();
            var words = clean.Split(new[] { ' ', '/', '-', '_' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 1)
                return words[0].Length <= 4 ? words[0] : words[0][..3].ToUpperInvariant();
            return string.Concat(words.Take(4).Select(w => char.ToUpperInvariant(w[0])));
        }

        /// <summary>
        /// Copies the active loadout's chosen named weapons into the fast runtime slots
        /// (<see cref="Light"/>, <see cref="Medium"/>, <see cref="Heavy"/>, etc.).
        /// Unequipped categories are cleared so 3-swing matching only considers weapons in the active loadout.
        /// </summary>
        public void SyncActiveLoadoutToSlots()
        {
            var active = Loadouts?.FirstOrDefault(l => string.Equals(l.Id, ActiveLoadoutId, StringComparison.OrdinalIgnoreCase));
            if (active == null) return;
            active.EnsureWeaponIdsMigrated();
            active.WeaponIds?.RemoveAll(id => string.IsNullOrWhiteSpace(id) || FindNamedWeapon(id) == null);

            // Clear all slots first so only weapons in the active loadout participate in runtime matching.
            SetWeapon(ApexFluxWeaponClass.Light, new ApexFluxWeaponClassProfile { WeaponClass = ApexFluxWeaponClass.Light });
            SetWeapon(ApexFluxWeaponClass.Medium, new ApexFluxWeaponClassProfile { WeaponClass = ApexFluxWeaponClass.Medium });
            SetWeapon(ApexFluxWeaponClass.Heavy, new ApexFluxWeaponClassProfile { WeaponClass = ApexFluxWeaponClass.Heavy });
            SetWeapon(ApexFluxWeaponClass.BowCrossbow, new ApexFluxWeaponClassProfile { WeaponClass = ApexFluxWeaponClass.BowCrossbow });
            SetWeapon(ApexFluxWeaponClass.MagicSkills, new ApexFluxWeaponClassProfile { WeaponClass = ApexFluxWeaponClass.MagicSkills });
            SetWeapon(ApexFluxWeaponClass.Firearms, new ApexFluxWeaponClassProfile { WeaponClass = ApexFluxWeaponClass.Firearms });

            active.LightWeaponId = string.Empty;
            active.MediumWeaponId = string.Empty;
            active.HeavyWeaponId = string.Empty;
            active.RangedWeaponId = string.Empty;
            active.SpecialWeaponId = string.Empty;
            active.FirearmsWeaponId = string.Empty;

            foreach (string wid in active.WeaponIds)
            {
                var w = FindNamedWeapon(wid);
                if (w?.Data == null) continue;
                SetWeapon(w.Category, w.Data);
                switch (w.Category)
                {
                    case ApexFluxWeaponClass.Light: active.LightWeaponId = w.Id; break;
                    case ApexFluxWeaponClass.Medium: active.MediumWeaponId = w.Id; break;
                    case ApexFluxWeaponClass.Heavy: active.HeavyWeaponId = w.Id; break;
                    case ApexFluxWeaponClass.BowCrossbow: active.RangedWeaponId = w.Id; break;
                    case ApexFluxWeaponClass.MagicSkills: active.SpecialWeaponId = w.Id; break;
                    case ApexFluxWeaponClass.Firearms: active.FirearmsWeaponId = w.Id; break;
                }
            }
        }

        [JsonIgnore]
        public bool HasAnyCalibratedWeapon =>
            (Light?.HasAnyData ?? false)
            || (Medium?.HasAnyData ?? false)
            || (Heavy?.HasAnyData ?? false)
            || (BowCrossbow?.HasAnyData ?? false)
            || (MagicSkills?.HasAnyData ?? false)
            || (Firearms?.HasAnyData ?? false);

        public ApexFluxGameWeaponProfile Clone() => new()
        {
            PresetId = PresetId,
            HasAmbientBaseline = HasAmbientBaseline,
            AmbientBassFloor = AmbientBassFloor,
            AmbientAirFloor = AmbientAirFloor,
            WeaponSwapCombo = WeaponSwapCombo ?? string.Empty,
            WeaponSwapCombo2 = WeaponSwapCombo2 ?? string.Empty,
            SwapRules = SwapRules?.Select(r => r.Clone()).ToList() ?? new(),
            Light = Light?.Clone() ?? new() { WeaponClass = ApexFluxWeaponClass.Light },
            Medium = Medium?.Clone() ?? new() { WeaponClass = ApexFluxWeaponClass.Medium },
            Heavy = Heavy?.Clone() ?? new() { WeaponClass = ApexFluxWeaponClass.Heavy },
            BowCrossbow = BowCrossbow?.Clone() ?? new() { WeaponClass = ApexFluxWeaponClass.BowCrossbow },
            MagicSkills = MagicSkills?.Clone() ?? new() { WeaponClass = ApexFluxWeaponClass.MagicSkills },
            Firearms = Firearms?.Clone() ?? new() { WeaponClass = ApexFluxWeaponClass.Firearms },
            NamedWeapons = NamedWeapons?.Select(w => w.Clone()).ToList() ?? new(),
            Loadouts = Loadouts?.Select(l => l.Clone()).ToList() ?? new(),
            ActiveLoadoutId = ActiveLoadoutId ?? string.Empty,
        };
    }

    /// <summary>
    /// Persists per-preset weapon trigger calibration profiles, named weapon libraries,
    /// and loadout combo sets to <c>%LOCALAPPDATA%\PadForge\apexflux_weapon_profiles.json</c>.
    /// </summary>
    public sealed class ApexFluxWeaponProfileStore
    {
        private static readonly JsonSerializerOptions s_jsonOptions = new()
        {
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() },
        };

        private readonly string _filePath;
        private readonly object _gate = new();
        private Dictionary<string, ApexFluxGameWeaponProfile> _profiles = new(StringComparer.OrdinalIgnoreCase);
        private long _version;

        public long Version => System.Threading.Volatile.Read(ref _version);

        public static ApexFluxWeaponProfileStore Default { get; } = new(DefaultFilePath());

        public ApexFluxWeaponProfileStore(string filePath)
        {
            _filePath = filePath;
            LoadLocked();
        }

        public static string DefaultFilePath()
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(local, "PadForge", "apexflux_weapon_profiles.json");
        }

        public ApexFluxGameWeaponProfile Get(string presetId)
        {
            if (string.IsNullOrWhiteSpace(presetId)) return null;
            lock (_gate)
            {
                return _profiles.TryGetValue(presetId, out var p) ? p.Clone() : null;
            }
        }

        public ApexFluxGameWeaponProfile GetOrCreate(string presetId)
        {
            string key = string.IsNullOrWhiteSpace(presetId) ? "genre:balanced" : presetId.Trim();
            lock (_gate)
            {
                if (_profiles.TryGetValue(key, out var existing))
                {
                    var clone = existing.Clone();
                    clone.EnsureLibraryInitialized();
                    return clone;
                }
                var fresh = new ApexFluxGameWeaponProfile { PresetId = key };
                fresh.EnsureLibraryInitialized();
                return fresh;
            }
        }

        public void Save(ApexFluxGameWeaponProfile profile)
        {
            if (profile == null || string.IsNullOrWhiteSpace(profile.PresetId)) return;
            lock (_gate)
            {
                var copy = profile.Clone();
                copy.EnsureLibraryInitialized();
                _profiles[copy.PresetId] = copy;
                System.Threading.Interlocked.Increment(ref _version);
                PersistLocked();
            }
        }

        public void Clear(string presetId)
        {
            if (string.IsNullOrWhiteSpace(presetId)) return;
            lock (_gate)
            {
                if (_profiles.Remove(presetId))
                {
                    System.Threading.Interlocked.Increment(ref _version);
                    PersistLocked();
                }
            }
        }

        public void Reload()
        {
            lock (_gate)
            {
                _profiles.Clear();
                LoadLocked();
                System.Threading.Interlocked.Increment(ref _version);
            }
        }

        private void LoadLocked()
        {
            try
            {
                if (string.IsNullOrWhiteSpace(_filePath) || !File.Exists(_filePath)) return;
                string json = File.ReadAllText(_filePath);
                var list = JsonSerializer.Deserialize<List<ApexFluxGameWeaponProfile>>(json, s_jsonOptions);
                if (list == null) return;
                _profiles.Clear();
                bool anyPruned = false;
                DateTime utcNow = DateTime.UtcNow;
                foreach (var p in list)
                {
                    if (!string.IsNullOrWhiteSpace(p?.PresetId))
                    {
                        p.EnsureLibraryInitialized();
                        if (p.PruneExpiredTempItems(utcNow))
                            anyPruned = true;
                        _profiles[p.PresetId] = p;
                    }
                }
                if (anyPruned)
                    PersistLocked();
            }
            catch
            {
                // Corrupt/unreadable file starts fresh safely.
            }
        }

        private void PersistLocked()
        {
            try
            {
                if (string.IsNullOrWhiteSpace(_filePath)) return;
                string dir = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string tmp = _filePath + ".tmp";
                var ordered = _profiles.Values
                    .Select(ApexFluxGameWeaponProfile.CreateDiskSnapshot)
                    .OrderBy(p => p.PresetId, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                File.WriteAllText(tmp, JsonSerializer.Serialize(ordered, s_jsonOptions));
                File.Move(tmp, _filePath, overwrite: true);
            }
            catch
            {
                // Ignore transient disk write errors.
            }
        }
    }
}
