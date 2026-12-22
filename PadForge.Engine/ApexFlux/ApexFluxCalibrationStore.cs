using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace PadForge.Engine.ApexFlux
{
    public sealed record CalibratedPresetEntry(
        string Id,
        string PresetId,
        string TimestampDisplay,
        int PassCount,
        double Sensitivity,
        int GripGainPercent,
        int PullDeadzonePercent,
        int MaxTriggerForcePercent,
        bool AudioAssist,
        float? LightSubShareAnchor = null,
        float? HeavySubShareAnchor = null,
        ApexFluxTriggerScheme? TriggerScheme = null,
        ApexFluxChargeRampSpeed ChargeRampSpeed = ApexFluxChargeRampSpeed.Medium)
    {
        public string SummaryLine =>
            $"{TimestampDisplay}  —  {PassCount} pass{(PassCount == 1 ? "" : "es")} (Sens {Sensitivity:F1}, Grip {GripGainPercent}%)";
    }

    /// <summary>
    /// Persists timestamped calibrated snapshots per game/genre preset in JSON so
    /// switching presets never loses a calibration run and the main preset dropdown stays clean.
    /// </summary>
    public sealed class ApexFluxCalibrationStore
    {
        private static readonly JsonSerializerOptions s_jsonOptions = new()
        {
            WriteIndented = true,
        };

        private readonly object _gate = new();
        private readonly string _filePath;
        private List<CalibratedPresetEntry> _entries;

        public static ApexFluxCalibrationStore Default { get; } = new(
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PadForge",
                "apexflux_calibrations.json"));

        public ApexFluxCalibrationStore(string filePath)
        {
            _filePath = filePath;
        }

        public IReadOnlyList<CalibratedPresetEntry> GetForPreset(string presetId)
        {
            if (string.IsNullOrWhiteSpace(presetId)) return Array.Empty<CalibratedPresetEntry>();
            lock (_gate)
            {
                EnsureLoadedLocked();
                return _entries
                    .Where(e => string.Equals(e.PresetId, presetId, StringComparison.OrdinalIgnoreCase))
                    .ToList();
            }
        }

        public CalibratedPresetEntry GetLatestForPreset(string presetId)
        {
            if (string.IsNullOrWhiteSpace(presetId)) return null;
            lock (_gate)
            {
                EnsureLoadedLocked();
                return _entries.FirstOrDefault(e =>
                    string.Equals(e.PresetId, presetId, StringComparison.OrdinalIgnoreCase));
            }
        }

        public CalibratedPresetEntry AddSnapshot(
            string presetId,
            int passCount,
            double sensitivity,
            int gripGainPercent,
            int pullDeadzonePercent,
            int maxTriggerForcePercent,
            bool audioAssist,
            DateTime? nowLocal = null,
            float? lightSubShareAnchor = null,
            float? heavySubShareAnchor = null,
            ApexFluxTriggerScheme? triggerScheme = null,
            ApexFluxChargeRampSpeed chargeRampSpeed = ApexFluxChargeRampSpeed.Medium)
        {
            string key = string.IsNullOrWhiteSpace(presetId) ? "genre:balanced" : presetId;
            var ts = nowLocal ?? DateTime.Now;
            var entry = new CalibratedPresetEntry(
                Id: Guid.NewGuid().ToString("N"),
                PresetId: key,
                TimestampDisplay: ts.ToString("yyyy-MM-dd HH:mm"),
                PassCount: Math.Max(1, passCount),
                Sensitivity: Math.Round(Math.Clamp(sensitivity, 0.5, 8.0), 1),
                GripGainPercent: Math.Clamp(gripGainPercent, 0, 100),
                PullDeadzonePercent: Math.Clamp(pullDeadzonePercent, 0, 30),
                MaxTriggerForcePercent: Math.Clamp(maxTriggerForcePercent, 10, 100),
                AudioAssist: audioAssist,
                LightSubShareAnchor: lightSubShareAnchor,
                HeavySubShareAnchor: heavySubShareAnchor,
                TriggerScheme: triggerScheme,
                ChargeRampSpeed: chargeRampSpeed);

            lock (_gate)
            {
                EnsureLoadedLocked();
                _entries.Insert(0, entry); // Newest first
                // Keep at most 20 snapshots per preset to prevent unbounded growth.
                int countForKey = 0;
                for (int i = 0; i < _entries.Count; i++)
                {
                    if (!string.Equals(_entries[i].PresetId, key, StringComparison.OrdinalIgnoreCase)) continue;
                    countForKey++;
                    if (countForKey > 20)
                    {
                        _entries.RemoveAt(i);
                        i--;
                    }
                }
                SaveLocked();
            }
            return entry;
        }

        public bool DeleteSnapshot(string entryId)
        {
            if (string.IsNullOrWhiteSpace(entryId)) return false;
            lock (_gate)
            {
                EnsureLoadedLocked();
                int removed = _entries.RemoveAll(e => string.Equals(e.Id, entryId, StringComparison.OrdinalIgnoreCase));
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
                _entries = null;
                EnsureLoadedLocked();
            }
        }

        private void EnsureLoadedLocked()
        {
            if (_entries != null) return;
            _entries = new List<CalibratedPresetEntry>();
            if (string.IsNullOrWhiteSpace(_filePath) || !File.Exists(_filePath)) return;
            try
            {
                string json = File.ReadAllText(_filePath);
                var parsed = JsonSerializer.Deserialize<List<CalibratedPresetEntry>>(json, s_jsonOptions);
                if (parsed != null) _entries = parsed;
            }
            catch { }
        }

        private void SaveLocked()
        {
            if (string.IsNullOrWhiteSpace(_filePath)) return;
            try
            {
                string dir = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(_filePath, JsonSerializer.Serialize(_entries, s_jsonOptions));
            }
            catch { }
        }
    }
}
