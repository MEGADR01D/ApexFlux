using System;

namespace PadForge.Engine.ApexFlux
{
    public readonly record struct ApexFluxCalibrationResult(
        bool HasEnoughData,
        int PassCount,
        long TotalFrames,
        long PeakCount,
        float AmbientEnergy,
        float PeakEnergy,
        double RecommendedSensitivity,
        int RecommendedGripGainPercent,
        string Summary);

    /// <summary>
    /// Multi-pass incremental audio auto-calibrator (Phase 5).
    /// Accumulates energy and transient-ratio histograms across multiple user-controlled
    /// recording passes (e.g., sword combat in Pass 1, heavy weapon/bow in Pass 2) and
    /// computes a balanced <c>TransientSensitivity</c> and <c>GripGainPercent</c>.
    /// </summary>
    public sealed class ApexFluxAutoCalibrator
    {
        private const int EnergyBins = 64;
        private const int RatioBins = 64;
        private const float MinLogEnergy = -4.0f; // 10^-4 = 0.0001
        private const float MaxLogEnergy = 0.0f;  // 10^0  = 1.0
        private const float MaxRatio = 10.0f;

        private readonly object _gate = new();
        private readonly long[] _energyHist = new long[EnergyBins];
        private readonly long[] _ratioHist = new long[RatioBins];

        private bool _recording;
        private int _passCount;
        private long _totalFrames;
        private long _peakCount;
        private long _currentPassStartMs;
        private long _accumulatedDurationMs;

        public bool IsRecording
        {
            get { lock (_gate) return _recording; }
        }

        public int PassCount
        {
            get { lock (_gate) return _passCount; }
        }

        public long TotalFrames
        {
            get { lock (_gate) return _totalFrames; }
        }

        public void StartPass(long nowMs)
        {
            lock (_gate)
            {
                if (_recording) return;
                _recording = true;
                _passCount++;
                _currentPassStartMs = nowMs;
            }
        }

        public ApexFluxCalibrationResult StopPass(long nowMs)
        {
            lock (_gate)
            {
                if (_recording)
                {
                    _recording = false;
                    if (_currentPassStartMs > 0 && nowMs > _currentPassStartMs)
                        _accumulatedDurationMs += nowMs - _currentPassStartMs;
                    _currentPassStartMs = 0;
                }
                return ComputeLocked();
            }
        }

        public void Reset()
        {
            lock (_gate)
            {
                _recording = false;
                _passCount = 0;
                _totalFrames = 0;
                _peakCount = 0;
                _currentPassStartMs = 0;
                _accumulatedDurationMs = 0;
                Array.Clear(_energyHist, 0, _energyHist.Length);
                Array.Clear(_ratioHist, 0, _ratioHist.Length);
            }
        }

        public long ElapsedRecordingMs(long nowMs)
        {
            lock (_gate)
            {
                long live = _recording && _currentPassStartMs > 0 && nowMs > _currentPassStartMs
                    ? nowMs - _currentPassStartMs
                    : 0;
                return _accumulatedDurationMs + live;
            }
        }

        public void RecordFrame(in AudioHapticDspFrame frame)
        {
            lock (_gate)
            {
                if (!_recording) return;
                float energy = MathF.Max(frame.FastEnvelope, 0f);
                if (energy < 0.0001f) return; // Skip pure digital silence

                _totalFrames++;
                int eBin = EnergyToBin(energy);
                _energyHist[eBin]++;

                float ratio = Math.Clamp(frame.TransientRatio, 0f, MaxRatio);
                int rBin = Math.Clamp((int)(ratio / MaxRatio * (RatioBins - 1)), 0, RatioBins - 1);
                _ratioHist[rBin]++;

                if (frame.TransientRatio >= 1.25f && energy >= 0.003f)
                    _peakCount++;
            }
        }

        public ApexFluxCalibrationResult ComputeRecommendation()
        {
            lock (_gate)
                return ComputeLocked();
        }

        private ApexFluxCalibrationResult ComputeLocked()
        {
            if (_totalFrames < 25)
            {
                return new ApexFluxCalibrationResult(
                    HasEnoughData: false,
                    PassCount: _passCount,
                    TotalFrames: _totalFrames,
                    PeakCount: _peakCount,
                    AmbientEnergy: 0f,
                    PeakEnergy: 0f,
                    RecommendedSensitivity: 3.0,
                    RecommendedGripGainPercent: 75,
                    Summary: _passCount == 0
                        ? "Not calibrated yet — start a pass while playing combat/action."
                        : $"Pass {_passCount}: collecting audio ({_totalFrames} active frames)...");
            }

            float p50Energy = BinToEnergy(PercentileBin(_energyHist, _totalFrames, 0.50));
            float p92Energy = BinToEnergy(PercentileBin(_energyHist, _totalFrames, 0.92));
            float p90Ratio = BinToRatio(PercentileBin(_ratioHist, _totalFrames, 0.90));

            // Quieter combat peaks (e.g. crisp sword slashes around 0.008-0.025) need higher sensitivity (4.2-6.0);
            // booming bassy peaks (e.g. 0.08-0.25 explosions/gunshots) need lower sensitivity (2.2-3.4).
            double sensFromPeak = p92Energy <= 0.0005f
                ? 6.0
                : 2.5 * Math.Clamp(0.032 / p92Energy, 0.65, 2.8);

            // If transient ratio spikes are modest (compressed game mix), nudge sensitivity up slightly.
            if (p90Ratio < 1.6f)
                sensFromPeak *= 1.15;
            else if (p90Ratio > 3.2f)
                sensFromPeak *= 0.90;

            double recSens = Math.Round(Math.Clamp(sensFromPeak, 1.5, 7.5), 1);

            // Recommend grip gain inversely with peak loudness so quiet games feel punchy without clipping loud ones.
            int recGrip = p92Energy < 0.025f ? 85 : (p92Energy < 0.07f ? 75 : 65);

            string summary = $"{_passCount} pass{(_passCount == 1 ? "" : "es")} ({_totalFrames:N0} frames, {_peakCount:N0} peaks) → Sens {recSens:F1}, Grip {recGrip}%";
            return new ApexFluxCalibrationResult(
                HasEnoughData: true,
                PassCount: _passCount,
                TotalFrames: _totalFrames,
                PeakCount: _peakCount,
                AmbientEnergy: p50Energy,
                PeakEnergy: p92Energy,
                RecommendedSensitivity: recSens,
                RecommendedGripGainPercent: recGrip,
                Summary: summary);
        }

        private static int EnergyToBin(float energy)
        {
            float log = MathF.Log10(MathF.Max(energy, 0.0001f));
            float norm = (log - MinLogEnergy) / (MaxLogEnergy - MinLogEnergy);
            return Math.Clamp((int)MathF.Round(norm * (EnergyBins - 1)), 0, EnergyBins - 1);
        }

        private static float BinToEnergy(int bin)
        {
            float norm = bin / (float)(EnergyBins - 1);
            return MathF.Pow(10f, MinLogEnergy + norm * (MaxLogEnergy - MinLogEnergy));
        }

        private static float BinToRatio(int bin)
            => (bin / (float)(RatioBins - 1)) * MaxRatio;

        private static int PercentileBin(long[] hist, long total, double quantile)
        {
            long target = Math.Max(1, (long)Math.Ceiling(total * quantile));
            long acc = 0;
            for (int i = 0; i < hist.Length; i++)
            {
                acc += hist[i];
                if (acc >= target) return i;
            }
            return hist.Length - 1;
        }
    }
}
