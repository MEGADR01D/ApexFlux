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
        public ApexFluxMoveSignature LightAttack { get; set; } = new();
        public ApexFluxMoveSignature HeavyAttack { get; set; } = new();
        public ApexFluxChargedMoveSignature LightCharged { get; set; } = new();
        public ApexFluxChargedMoveSignature HeavyCharged { get; set; } = new();
        public ApexFluxMoveSignature PlungeAttack { get; set; } = new();

        [JsonIgnore]
        public bool HasAnyData =>
            (LightAttack?.IsCalibrated ?? false) || (LightAttack?.IsDisabled ?? false)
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
            LightAttack = LightAttack?.Clone() ?? new(),
            HeavyAttack = HeavyAttack?.Clone() ?? new(),
            LightCharged = LightCharged?.Clone() ?? new(),
            HeavyCharged = HeavyCharged?.Clone() ?? new(),
            PlungeAttack = PlungeAttack?.Clone() ?? new(),
        };
    }

    public sealed class ApexFluxNamedWeaponProfile
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
        public string Name { get; set; } = string.Empty;
        public ApexFluxWeaponClass Category { get; set; } = ApexFluxWeaponClass.Light;
        public ApexFluxWeaponClassProfile Data { get; set; } = new();

        public ApexFluxNamedWeaponProfile Clone() => new()
        {
            Id = Id,
            Name = Name ?? string.Empty,
            Category = Category,
            Data = Data?.Clone() ?? new() { WeaponClass = Category },
        };
    }

    public sealed class ApexFluxWeaponLoadout
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
        public string CustomName { get; set; } = string.Empty;
        public string LightWeaponId { get; set; } = string.Empty;
        public string MediumWeaponId { get; set; } = string.Empty;
        public string HeavyWeaponId { get; set; } = string.Empty;
        public string RangedWeaponId { get; set; } = string.Empty;
        public string SpecialWeaponId { get; set; } = string.Empty;
        public string FirearmsWeaponId { get; set; } = string.Empty;
        /// <summary>0 = not favorite, 1 = Fav 1, 2 = Fav 2, 3 = Fav 3.</summary>
        public int FavoriteSlot { get; set; }

        public ApexFluxWeaponLoadout Clone() => new()
        {
            Id = Id,
            CustomName = CustomName ?? string.Empty,
            LightWeaponId = LightWeaponId ?? string.Empty,
            MediumWeaponId = MediumWeaponId ?? string.Empty,
            HeavyWeaponId = HeavyWeaponId ?? string.Empty,
            RangedWeaponId = RangedWeaponId ?? string.Empty,
            SpecialWeaponId = SpecialWeaponId ?? string.Empty,
            FirearmsWeaponId = FirearmsWeaponId ?? string.Empty,
            FavoriteSlot = FavoriteSlot,
        };
    }

    public sealed class ApexFluxGameWeaponProfile
    {
        public string PresetId { get; set; } = string.Empty;
        public bool HasAmbientBaseline { get; set; }
        public float AmbientBassFloor { get; set; }
        public float AmbientAirFloor { get; set; }
        public string WeaponSwapCombo { get; set; } = string.Empty;
        public string WeaponSwapCombo2 { get; set; } = string.Empty;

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

        /// <summary>
        /// Ensures at least one named weapon exists for any migrated data and a default loadout exists,
        /// keeping legacy <see cref="Light"/>/<see cref="Medium"/>/<see cref="Heavy"/> slots synchronized.
        /// </summary>
        public void EnsureLibraryInitialized()
        {
            NamedWeapons ??= new();
            Loadouts ??= new();

            if (NamedWeapons.Count == 0)
            {
                var lw = new ApexFluxNamedWeaponProfile { Id = "default-lw", Name = "Light Weapon", Category = ApexFluxWeaponClass.Light, Data = GetWeapon(ApexFluxWeaponClass.Light).Clone() };
                var mw = new ApexFluxNamedWeaponProfile { Id = "default-mw", Name = "Medium Weapon", Category = ApexFluxWeaponClass.Medium, Data = GetWeapon(ApexFluxWeaponClass.Medium).Clone() };
                var hw = new ApexFluxNamedWeaponProfile { Id = "default-hw", Name = "Heavy Weapon", Category = ApexFluxWeaponClass.Heavy, Data = GetWeapon(ApexFluxWeaponClass.Heavy).Clone() };
                NamedWeapons.Add(lw);
                NamedWeapons.Add(mw);
                NamedWeapons.Add(hw);
            }

            if (Loadouts.Count == 0)
            {
                var defLw = NamedWeapons.FirstOrDefault(w => w.Category == ApexFluxWeaponClass.Light);
                var defHw = NamedWeapons.FirstOrDefault(w => w.Category == ApexFluxWeaponClass.Heavy);
                var defLoadout = new ApexFluxWeaponLoadout
                {
                    Id = "default-loadout",
                    LightWeaponId = defLw?.Id ?? string.Empty,
                    HeavyWeaponId = defHw?.Id ?? string.Empty,
                };
                Loadouts.Add(defLoadout);
                ActiveLoadoutId = defLoadout.Id;
            }

            if (string.IsNullOrWhiteSpace(ActiveLoadoutId) || !Loadouts.Any(l => string.Equals(l.Id, ActiveLoadoutId, StringComparison.OrdinalIgnoreCase)))
                ActiveLoadoutId = Loadouts[0].Id;

            SyncActiveLoadoutToSlots();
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
            string star = loadout.FavoriteSlot is >= 1 and <= 3 ? $"★{loadout.FavoriteSlot} " : string.Empty;
            if (!string.IsNullOrWhiteSpace(loadout.CustomName))
                return star + loadout.CustomName.Trim();

            var parts = new List<string>(3);
            var lw = FindNamedWeapon(loadout.LightWeaponId);
            var mw = FindNamedWeapon(loadout.MediumWeaponId);
            var hw = FindNamedWeapon(loadout.HeavyWeaponId);
            if (lw != null && !string.IsNullOrWhiteSpace(lw.Name)) parts.Add(lw.Name);
            if (mw != null && !string.IsNullOrWhiteSpace(mw.Name)) parts.Add(mw.Name);
            if (hw != null && !string.IsNullOrWhiteSpace(hw.Name)) parts.Add(hw.Name);
            if (parts.Count == 0)
            {
                var rw = FindNamedWeapon(loadout.RangedWeaponId);
                var sw = FindNamedWeapon(loadout.SpecialWeaponId);
                var fw = FindNamedWeapon(loadout.FirearmsWeaponId);
                if (rw != null) parts.Add(rw.Name);
                if (sw != null) parts.Add(sw.Name);
                if (fw != null) parts.Add(fw.Name);
            }
            return star + (parts.Count > 0 ? string.Join(" + ", parts) : "Empty Loadout");
        }

        /// <summary>
        /// Copies the active loadout's chosen named weapons into the fast runtime slots
        /// (<see cref="Light"/>, <see cref="Medium"/>, <see cref="Heavy"/>, etc.).
        /// </summary>
        public void SyncActiveLoadoutToSlots()
        {
            var active = Loadouts?.FirstOrDefault(l => string.Equals(l.Id, ActiveLoadoutId, StringComparison.OrdinalIgnoreCase));
            if (active == null) return;

            void Apply(ApexFluxWeaponClass cls, string weaponId)
            {
                var w = FindNamedWeapon(weaponId);
                if (w?.Data != null)
                    SetWeapon(cls, w.Data);
                else
                    SetWeapon(cls, new ApexFluxWeaponClassProfile { WeaponClass = cls });
            }

            Apply(ApexFluxWeaponClass.Light, active.LightWeaponId);
            Apply(ApexFluxWeaponClass.Medium, active.MediumWeaponId);
            Apply(ApexFluxWeaponClass.Heavy, active.HeavyWeaponId);
            Apply(ApexFluxWeaponClass.BowCrossbow, active.RangedWeaponId);
            Apply(ApexFluxWeaponClass.MagicSkills, active.SpecialWeaponId);
            Apply(ApexFluxWeaponClass.Firearms, active.FirearmsWeaponId);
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

        private void LoadLocked()
        {
            try
            {
                if (string.IsNullOrWhiteSpace(_filePath) || !File.Exists(_filePath)) return;
                string json = File.ReadAllText(_filePath);
                var list = JsonSerializer.Deserialize<List<ApexFluxGameWeaponProfile>>(json, s_jsonOptions);
                if (list == null) return;
                _profiles.Clear();
                foreach (var p in list)
                {
                    if (!string.IsNullOrWhiteSpace(p?.PresetId))
                    {
                        p.EnsureLibraryInitialized();
                        _profiles[p.PresetId] = p;
                    }
                }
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
                var ordered = _profiles.Values.OrderBy(p => p.PresetId, StringComparer.OrdinalIgnoreCase).ToList();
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
