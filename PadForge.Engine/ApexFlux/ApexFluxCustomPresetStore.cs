using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace PadForge.Engine.ApexFlux
{
    public sealed record ApexFluxCustomPreset(
        string Id,
        string DisplayName,
        string ExecutableHint,
        double TransientSensitivity,
        int PullDeadzonePercent,
        int MaxTriggerForcePercent,
        int GripGainPercent,
        int HoldoverMs,
        bool AudioAssist,
        ApexFluxTriggerScheme TriggerScheme,
        ApexFluxSingleTriggerRole CustomLeftRole,
        ApexFluxSingleTriggerRole CustomRightRole,
        bool YieldToSpaceStation,
        bool HybridEnabled = true,
        bool Lighting12ZoneEnabled = true,
        bool LightingControlEnabled = true,
        ApexFluxChargeRampSpeed ChargeRampSpeed = ApexFluxChargeRampSpeed.Medium);

    /// <summary>
    /// Persists user-created custom presets (and the built-in editable "user:custom" slot)
    /// in JSON so manual tuning and per-game custom profiles survive restarts and can be
    /// overwritten with a single Save click.
    /// </summary>
    public sealed class ApexFluxCustomPresetStore
    {
        public const string DefaultCustomId = "user:custom";

        private static readonly JsonSerializerOptions s_jsonOptions = new()
        {
            WriteIndented = true,
        };

        private readonly object _gate = new();
        private readonly string _filePath;
        private List<ApexFluxCustomPreset> _presets;

        public static ApexFluxCustomPresetStore Default { get; } = new(
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PadForge",
                "apexflux_custom_presets.json"));

        public ApexFluxCustomPresetStore(string filePath)
        {
            _filePath = filePath;
        }

        public static bool IsCustomPresetId(string id)
            => !string.IsNullOrWhiteSpace(id) && id.StartsWith("user:", StringComparison.OrdinalIgnoreCase);

        public IReadOnlyList<ApexFluxCustomPreset> GetAll()
        {
            lock (_gate)
            {
                EnsureLoadedLocked();
                return _presets.ToList();
            }
        }

        public ApexFluxCustomPreset FindById(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            lock (_gate)
            {
                EnsureLoadedLocked();
                return _presets.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
            }
        }

        public ApexFluxCustomPreset FindByExecutable(string exePathOrName)
        {
            if (string.IsNullOrWhiteSpace(exePathOrName)) return null;
            string name = Path.GetFileName(exePathOrName);
            if (string.IsNullOrEmpty(name)) return null;

            lock (_gate)
            {
                EnsureLoadedLocked();
                return _presets.FirstOrDefault(p =>
                    !string.IsNullOrWhiteSpace(p.ExecutableHint)
                    && string.Equals(Path.GetFileName(p.ExecutableHint.Trim()), name, StringComparison.OrdinalIgnoreCase));
            }
        }

        public bool HasAnyDisabledProfile()
        {
            lock (_gate)
            {
                EnsureLoadedLocked();
                return _presets.Any(p => !p.HybridEnabled);
            }
        }

        public ApexFluxCustomPreset CreateNew(
            string displayName,
            string executableHint,
            double sensitivity,
            int pullDeadzonePercent,
            int maxTriggerForcePercent,
            int gripGainPercent,
            int holdoverMs,
            bool audioAssist,
            ApexFluxTriggerScheme triggerScheme,
            ApexFluxSingleTriggerRole customLeftRole,
            ApexFluxSingleTriggerRole customRightRole,
            bool yieldToSpaceStation,
            bool hybridEnabled = true,
            bool lighting12ZoneEnabled = true,
            bool lightingControlEnabled = true,
            ApexFluxChargeRampSpeed chargeRampSpeed = ApexFluxChargeRampSpeed.Medium)
        {
            string cleanName = string.IsNullOrWhiteSpace(displayName)
                ? $"Custom Profile ({DateTime.Now:yyyy-MM-dd HH:mm:ss})"
                : displayName.Trim();
            string cleanExe = string.IsNullOrWhiteSpace(executableHint) ? string.Empty : executableHint.Trim();
            var preset = new ApexFluxCustomPreset(
                Id: "user:" + Guid.NewGuid().ToString("N")[..10],
                DisplayName: cleanName,
                ExecutableHint: cleanExe,
                TransientSensitivity: Math.Round(Math.Clamp(sensitivity, 0.5, 8.0), 1),
                PullDeadzonePercent: Math.Clamp(pullDeadzonePercent, 0, 30),
                MaxTriggerForcePercent: Math.Clamp(maxTriggerForcePercent, 10, 100),
                GripGainPercent: Math.Clamp(gripGainPercent, 0, 100),
                HoldoverMs: Math.Clamp(holdoverMs, 1500, 3000),
                AudioAssist: audioAssist,
                TriggerScheme: triggerScheme,
                CustomLeftRole: customLeftRole,
                CustomRightRole: customRightRole,
                YieldToSpaceStation: yieldToSpaceStation,
                HybridEnabled: hybridEnabled,
                Lighting12ZoneEnabled: lighting12ZoneEnabled,
                LightingControlEnabled: lightingControlEnabled,
                ChargeRampSpeed: chargeRampSpeed);

            lock (_gate)
            {
                EnsureLoadedLocked();
                _presets.Add(preset);
                SaveLocked();
            }
            return preset;
        }

        public ApexFluxCustomPreset SaveOverwrite(
            string id,
            double sensitivity,
            int pullDeadzonePercent,
            int maxTriggerForcePercent,
            int gripGainPercent,
            int holdoverMs,
            bool audioAssist,
            ApexFluxTriggerScheme triggerScheme,
            ApexFluxSingleTriggerRole customLeftRole,
            ApexFluxSingleTriggerRole customRightRole,
            bool yieldToSpaceStation,
            bool hybridEnabled = true,
            bool lighting12ZoneEnabled = true,
            bool lightingControlEnabled = true,
            ApexFluxChargeRampSpeed chargeRampSpeed = ApexFluxChargeRampSpeed.Medium)
        {
            if (!IsCustomPresetId(id)) return null;

            lock (_gate)
            {
                EnsureLoadedLocked();
                int idx = _presets.FindIndex(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
                string displayName = idx >= 0
                    ? _presets[idx].DisplayName
                    : (string.Equals(id, DefaultCustomId, StringComparison.OrdinalIgnoreCase) ? "Custom / Manual Tuning" : "Custom Profile");
                string exeHint = idx >= 0 ? _presets[idx].ExecutableHint : string.Empty;

                var updated = new ApexFluxCustomPreset(
                    Id: id,
                    DisplayName: displayName,
                    ExecutableHint: exeHint,
                    TransientSensitivity: Math.Round(Math.Clamp(sensitivity, 0.5, 8.0), 1),
                    PullDeadzonePercent: Math.Clamp(pullDeadzonePercent, 0, 30),
                    MaxTriggerForcePercent: Math.Clamp(maxTriggerForcePercent, 10, 100),
                    GripGainPercent: Math.Clamp(gripGainPercent, 0, 100),
                    HoldoverMs: Math.Clamp(holdoverMs, 1500, 3000),
                    AudioAssist: audioAssist,
                    TriggerScheme: triggerScheme,
                    CustomLeftRole: customLeftRole,
                    CustomRightRole: customRightRole,
                    YieldToSpaceStation: yieldToSpaceStation,
                    HybridEnabled: hybridEnabled,
                    Lighting12ZoneEnabled: lighting12ZoneEnabled,
                    LightingControlEnabled: lightingControlEnabled,
                    ChargeRampSpeed: chargeRampSpeed);

                if (idx >= 0)
                    _presets[idx] = updated;
                else
                    _presets.Insert(0, updated);

                SaveLocked();
                return updated;
            }
        }

        public bool Delete(string id)
        {
            if (!IsCustomPresetId(id) || string.Equals(id, DefaultCustomId, StringComparison.OrdinalIgnoreCase))
                return false;

            lock (_gate)
            {
                EnsureLoadedLocked();
                int removed = _presets.RemoveAll(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
                if (removed > 0)
                {
                    SaveLocked();
                    return true;
                }
                return false;
            }
        }

        public void Reload()
        {
            lock (_gate)
            {
                _presets = null;
                EnsureLoadedLocked();
            }
        }

        private void EnsureLoadedLocked()
        {
            if (_presets != null) return;
            try
            {
                if (File.Exists(_filePath))
                {
                    string json = File.ReadAllText(_filePath);
                    _presets = JsonSerializer.Deserialize<List<ApexFluxCustomPreset>>(json) ?? new();
                }
                else
                {
                    _presets = new();
                }
            }
            catch
            {
                _presets = new();
            }
        }

        private void SaveLocked()
        {
            try
            {
                string dir = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);
                File.WriteAllText(_filePath, JsonSerializer.Serialize(_presets, s_jsonOptions));
            }
            catch { }
        }
    }
}
