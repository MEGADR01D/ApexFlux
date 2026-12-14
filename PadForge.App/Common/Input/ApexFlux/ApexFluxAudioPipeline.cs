using System;
using PadForge.Engine.ApexFlux;

namespace PadForge.Common.Input.ApexFlux
{
    /// <summary>
    /// Coordinates per-PID WASAPI Process Loopback capture, <see cref="AudioHapticDspEngine"/>,
    /// and the dry-run <see cref="AudioGateTelemetryLogger"/> (Phase 2).
    /// Phase 3 consumes <see cref="LatestFrame"/> through <c>ApexFluxServoGuard</c>.
    /// </summary>
    internal sealed class ApexFluxAudioPipeline : IDisposable
    {
        private readonly AudioHapticDspEngine _dsp;
        private readonly WasapiProcessLoopbackCapture _capture;
        private readonly AudioGateTelemetryLogger _telemetry;
        private readonly Func<long> _clock;

        public ApexFluxAudioPipeline(
            AudioHapticDspConfig config = null,
            string telemetryPath = null,
            Func<long> clock = null)
        {
            _clock = clock ?? (() => Environment.TickCount64);
            _dsp = new AudioHapticDspEngine(config);
            _telemetry = new AudioGateTelemetryLogger(telemetryPath);
            _capture = new WasapiProcessLoopbackCapture(OnAudioBuffer);
        }

        public AudioHapticDspFrame LatestFrame => _dsp.Latest;
        public uint ActivePid => _capture.TargetPid;
        public string TelemetryFilePath => _telemetry.FilePath;

        public void UpdateConfig(AudioHapticDspConfig config) => _dsp.UpdateConfig(config);

        public void SetTelemetryEnabled(bool enabled) => _telemetry.SetEnabled(enabled);

        /// <summary>
        /// Switches loopback capture to the foreground tracked game PID, or 0 to pause
        /// immediately on Alt-Tab / idle.
        /// </summary>
        public void SetTargetProcess(uint pid)
        {
            if (pid == 0 && _capture.TargetPid != 0)
                _dsp.Reset();
            _capture.SwitchTargetProcess(pid);
        }

        /// <summary>Records active stick/trigger gameplay input to keep menu attenuation open.</summary>
        public void NotifyActiveGameplayInput(long nowMs) => _dsp.NotifyActiveGameplayInput(nowMs);

        private void OnAudioBuffer(ReadOnlySpan<float> samples, int channels, int sampleRate, uint pid)
        {
            long nowMs = _clock();
            var frame = _dsp.ProcessInterleavedFloat(samples, channels, sampleRate, nowMs);
            _telemetry.Record(pid, in frame);
            ApexFluxCalibrationService.RecordFrame(in frame);
        }

        public void Dispose()
        {
            _capture.Dispose();
            _telemetry.Dispose();
        }
    }
}
