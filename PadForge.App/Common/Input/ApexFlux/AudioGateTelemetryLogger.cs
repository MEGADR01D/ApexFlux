using System;
using System.Globalization;
using System.IO;
using System.Text;
using PadForge.Engine.ApexFlux;

namespace PadForge.Common.Input.ApexFlux
{
    /// <summary>
    /// Toggleable dry-run diagnostic CSV logger for Phase 2 audio-gating telemetry.
    /// Outputs timestamp, target PID, fast/slow envelopes, band energies, gate open/close
    /// state, menu attenuation, and normalized grip/trigger targets.
    /// </summary>
    public sealed class AudioGateTelemetryLogger : IDisposable
    {
        public const string CsvHeader =
            "timestamp_ms,pid,sub_bass,mid_bass,fast_env,slow_floor,transient_ratio,gate_open,gate_gain,menu_atten,grip_l,grip_r,trig_tension,trig_rattle";

        private readonly object _gate = new();
        private readonly string _filePath;
        private StreamWriter _writer;
        private volatile bool _enabled;
        private int _rowsSinceFlush;

        public AudioGateTelemetryLogger(string filePath = null)
        {
            _filePath = string.IsNullOrWhiteSpace(filePath)
                ? Path.Combine(AppContext.BaseDirectory, "apexflux_audio_telemetry.csv")
                : filePath;
        }

        public string FilePath => _filePath;
        public bool Enabled => _enabled;

        public void SetEnabled(bool enabled)
        {
            lock (_gate)
            {
                if (_enabled == enabled) return;
                _enabled = enabled;
                if (enabled)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(_filePath) ?? AppContext.BaseDirectory);
                    bool writeHeader = !File.Exists(_filePath) || new FileInfo(_filePath).Length == 0;
                    _writer = new StreamWriter(_filePath, append: true, Encoding.UTF8, bufferSize: 16384);
                    if (writeHeader)
                    {
                        _writer.WriteLine(CsvHeader);
                        _writer.Flush();
                    }
                    _rowsSinceFlush = 0;
                }
                else
                {
                    CloseWriterLocked();
                }
            }
        }

        public void Record(uint pid, in AudioHapticDspFrame frame)
        {
            if (!_enabled) return;
            lock (_gate)
            {
                if (!_enabled || _writer == null) return;
                var inv = CultureInfo.InvariantCulture;
                _writer.Write(frame.TimestampMs.ToString(inv));
                _writer.Write(',');
                _writer.Write(pid.ToString(inv));
                _writer.Write(',');
                _writer.Write(frame.SubBassEnergy.ToString("F5", inv));
                _writer.Write(',');
                _writer.Write(frame.MidBassEnergy.ToString("F5", inv));
                _writer.Write(',');
                _writer.Write(frame.FastEnvelope.ToString("F5", inv));
                _writer.Write(',');
                _writer.Write(frame.SlowFloor.ToString("F5", inv));
                _writer.Write(',');
                _writer.Write(frame.TransientRatio.ToString("F3", inv));
                _writer.Write(',');
                _writer.Write(frame.GateOpen ? '1' : '0');
                _writer.Write(',');
                _writer.Write(frame.GateGain.ToString("F3", inv));
                _writer.Write(',');
                _writer.Write(frame.MenuAttenuation.ToString("F3", inv));
                _writer.Write(',');
                _writer.Write(frame.LeftGripTarget.ToString("F4", inv));
                _writer.Write(',');
                _writer.Write(frame.RightGripTarget.ToString("F4", inv));
                _writer.Write(',');
                _writer.Write(frame.TriggerTensionTarget.ToString("F4", inv));
                _writer.Write(',');
                _writer.WriteLine(frame.TriggerRattleTarget.ToString("F4", inv));

                if (++_rowsSinceFlush >= 25)
                {
                    _writer.Flush();
                    _rowsSinceFlush = 0;
                }
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _enabled = false;
                CloseWriterLocked();
            }
        }

        private void CloseWriterLocked()
        {
            if (_writer == null) return;
            try { _writer.Flush(); } catch { }
            try { _writer.Dispose(); } catch { }
            _writer = null;
        }
    }
}
