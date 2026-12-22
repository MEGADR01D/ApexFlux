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
    /// Controls how a charged move (LCA / HCA) is handled for a weapon class.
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
            if (LightAttack?.IsCalibrated == true) { sum += LightAttack.SubBassShare; n++; }
            if (HeavyAttack?.IsCalibrated == true) { sum += HeavyAttack.SubBassShare; n++; }
            return n > 0 ? sum / n : WeaponClass switch
            {
                ApexFluxWeaponClass.Light => 0.34f,
                ApexFluxWeaponClass.Medium => 0.49f,
                _ => 0.64f,
            };
        }

        public float GetAverageAirBandRatio()
        {
            float sum = 0f;
            int n = 0;
            if (LightAttack?.IsCalibrated == true) { sum += LightAttack.AirBandRatio; n++; }
            if (HeavyAttack?.IsCalibrated == true) { sum += HeavyAttack.AirBandRatio; n++; }
            return n > 0 ? sum / n : 0.35f;
        }

        public float GetAveragePeakFastEnv()
        {
            float sum = 0f;
            int n = 0;
            if (LightAttack?.IsCalibrated == true) { sum += LightAttack.PeakFastEnv; n++; }
            if (HeavyAttack?.IsCalibrated == true) { sum += HeavyAttack.PeakFastEnv; n++; }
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

    public sealed class ApexFluxGameWeaponProfile
    {
        public string PresetId { get; set; } = string.Empty;
        public bool HasAmbientBaseline { get; set; }
        public float AmbientBassFloor { get; set; }
        public float AmbientAirFloor { get; set; }
        public string WeaponSwapCombo { get; set; } = string.Empty;

        public ApexFluxWeaponClassProfile Light { get; set; } = new() { WeaponClass = ApexFluxWeaponClass.Light };
        public ApexFluxWeaponClassProfile Medium { get; set; } = new() { WeaponClass = ApexFluxWeaponClass.Medium };
        public ApexFluxWeaponClassProfile Heavy { get; set; } = new() { WeaponClass = ApexFluxWeaponClass.Heavy };

        public ApexFluxWeaponClassProfile GetWeapon(ApexFluxWeaponClass cls) => cls switch
        {
            ApexFluxWeaponClass.Light => Light ??= new() { WeaponClass = ApexFluxWeaponClass.Light },
            ApexFluxWeaponClass.Medium => Medium ??= new() { WeaponClass = ApexFluxWeaponClass.Medium },
            _ => Heavy ??= new() { WeaponClass = ApexFluxWeaponClass.Heavy },
        };

        [JsonIgnore]
        public bool HasAnyCalibratedWeapon =>
            (Light?.HasAnyData ?? false)
            || (Medium?.HasAnyData ?? false)
            || (Heavy?.HasAnyData ?? false);

        public ApexFluxGameWeaponProfile Clone() => new()
        {
            PresetId = PresetId,
            HasAmbientBaseline = HasAmbientBaseline,
            AmbientBassFloor = AmbientBassFloor,
            AmbientAirFloor = AmbientAirFloor,
            WeaponSwapCombo = WeaponSwapCombo ?? string.Empty,
            Light = Light?.Clone() ?? new() { WeaponClass = ApexFluxWeaponClass.Light },
            Medium = Medium?.Clone() ?? new() { WeaponClass = ApexFluxWeaponClass.Medium },
            Heavy = Heavy?.Clone() ?? new() { WeaponClass = ApexFluxWeaponClass.Heavy },
        };
    }

    /// <summary>
    /// Persists per-preset weapon trigger calibration profiles to
    /// <c>%LOCALAPPDATA%\PadForge\apexflux_weapon_profiles.json</c>.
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
                    return existing.Clone();
                return new ApexFluxGameWeaponProfile { PresetId = key };
            }
        }

        public void Save(ApexFluxGameWeaponProfile profile)
        {
            if (profile == null || string.IsNullOrWhiteSpace(profile.PresetId)) return;
            lock (_gate)
            {
                _profiles[profile.PresetId] = profile.Clone();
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
                        _profiles[p.PresetId] = p;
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
