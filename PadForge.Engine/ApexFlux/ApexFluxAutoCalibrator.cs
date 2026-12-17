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
        string Summary,
        float? LightSubShareAnchor = null,
        float? HeavySubShareAnchor = null);

    /// <summary>
    /// Accumulates energy and transient-ratio histograms across multiple recording passes
    /// and suggests sensitivity and grip gain values.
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
        private readonly long[] _peakEnergyHist = new long[EnergyBins];
        private readonly long[] _passPeakHist = new long[EnergyBins];
        private readonly long[] _ratioHist = new long[RatioBins];

        private bool _recording;
        private int _passCount;
        private long _totalFrames;
        private long _peakCount;
        private long _passPeakCount;
        private float _quietestPassTargetEnergy = float.PositiveInfinity;
        private double _passSubShareSum;
        private long _passSubShareCount;
        private float _minPassSubShare = float.PositiveInfinity;
        private float _maxPassSubShare = float.NegativeInfinity;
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
                _passPeakCount = 0;
                _passSubShareSum = 0;
                _passSubShareCount = 0;
                Array.Clear(_passPeakHist, 0, _passPeakHist.Length);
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

                    if (_passPeakCount >= 5)
                    {
                        float passP25 = BinToEnergy(PercentileBin(_passPeakHist, _passPeakCount, 0.25));
                        if (passP25 < _quietestPassTargetEnergy)
                            _quietestPassTargetEnergy = passP25;
                    }
                    if (_passSubShareCount >= 5)
                    {
                        float avgSubShare = (float)(_passSubShareSum / _passSubShareCount);
                        if (avgSubShare < _minPassSubShare) _minPassSubShare = avgSubShare;
                        if (avgSubShare > _maxPassSubShare) _maxPassSubShare = avgSubShare;
                    }
                }
                return ComputeLocked();
            }
        }

        /// <summary>
        /// Aligns the calibrator's pass counter with the latest non-deleted saved run for
        /// the active preset. When <paramref name="savedPassCount"/> is 0, clears all accumulated
        /// histograms so the next pass starts completely fresh at Pass 1.
        /// </summary>
        public void SyncPassCount(int savedPassCount)
        {
            lock (_gate)
            {
                if (_recording) return;
                int clamped = Math.Max(0, savedPassCount);
                if (clamped == 0)
                {
                    _passCount = 0;
                    _totalFrames = 0;
                    _peakCount = 0;
                    _passPeakCount = 0;
                    _quietestPassTargetEnergy = float.PositiveInfinity;
                    _passSubShareSum = 0;
                    _passSubShareCount = 0;
                    _minPassSubShare = float.PositiveInfinity;
                    _maxPassSubShare = float.NegativeInfinity;
                    _accumulatedDurationMs = 0;
                    Array.Clear(_energyHist, 0, _energyHist.Length);
                    Array.Clear(_peakEnergyHist, 0, _peakEnergyHist.Length);
                    Array.Clear(_passPeakHist, 0, _passPeakHist.Length);
                    Array.Clear(_ratioHist, 0, _ratioHist.Length);
                }
                else
                {
                    _passCount = clamped;
                }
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
                _passPeakCount = 0;
                _quietestPassTargetEnergy = float.PositiveInfinity;
                _passSubShareSum = 0;
                _passSubShareCount = 0;
                _minPassSubShare = float.PositiveInfinity;
                _maxPassSubShare = float.NegativeInfinity;
                _currentPassStartMs = 0;
                _accumulatedDurationMs = 0;
                Array.Clear(_energyHist, 0, _energyHist.Length);
                Array.Clear(_peakEnergyHist, 0, _peakEnergyHist.Length);
                Array.Clear(_passPeakHist, 0, _passPeakHist.Length);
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

                // Compute a sensitivity-independent transient ratio from raw SlowFloor so a low
                // sensitivity applied by an earlier pass cannot suppress quiet peaks in later passes.
                float rawRatio = frame.SlowFloor > 0.0001f
                    ? energy / MathF.Max(frame.SlowFloor, 0.002f)
                    : frame.TransientRatio;
                float ratio = Math.Clamp(rawRatio, 0f, MaxRatio);
                int rBin = Math.Clamp((int)(ratio / MaxRatio * (RatioBins - 1)), 0, RatioBins - 1);
                _ratioHist[rBin]++;

                if (rawRatio >= 1.25f && energy >= 0.002f)
                {
                    _peakCount++;
                    _peakEnergyHist[eBin]++;
                    _passPeakCount++;
                    _passPeakHist[eBin]++;

                    float bandTotal = frame.SubBassEnergy + frame.MidBassEnergy;
                    if (bandTotal > 0.004f)
                    {
                        _passSubShareSum += frame.SubBassEnergy / bandTotal;
                        _passSubShareCount++;
                    }
                }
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
            float p70Energy = BinToEnergy(PercentileBin(_energyHist, _totalFrames, 0.70));
            float p92Energy = BinToEnergy(PercentileBin(_energyHist, _totalFrames, 0.92));
            float p90Ratio = BinToRatio(PercentileBin(_ratioHist, _totalFrames, 0.90));

            // Target the lower quartile (p25) of detected transient peaks, and let a quieter
            // follow-up pass override loud earlier passes so light weapons are always detected.
            float targetHitEnergy = _peakCount >= 10
                ? BinToEnergy(PercentileBin(_peakEnergyHist, _peakCount, 0.25))
                : p70Energy;

            if (_passPeakCount >= 5)
            {
                float livePassP25 = BinToEnergy(PercentileBin(_passPeakHist, _passPeakCount, 0.25));
                targetHitEnergy = MathF.Min(targetHitEnergy, livePassP25);
            }
            if (float.IsFinite(_quietestPassTargetEnergy))
                targetHitEnergy = MathF.Min(targetHitEnergy, _quietestPassTargetEnergy);

            // Aim for ~0.145 normalized output on typical light hits (e.g. 0.032 energy -> ~4.5 sens).
            double sensFromTypical = targetHitEnergy <= 0.0005f
                ? 6.0
                : 0.145 / targetHitEnergy;

            if (p90Ratio < 1.6f)
                sensFromTypical *= 1.10;
            else if (p90Ratio > 4.5f)
                sensFromTypical *= 0.94;

            double recSens = Math.Round(Math.Clamp(sensFromTypical, 2.0, 6.0), 1);

            // Recommend grip gain inversely with peak loudness so quiet games feel punchy without clipping loud ones.
            int recGrip = p92Energy < 0.025f ? 85 : (p92Energy < 0.07f ? 75 : 65);

            float? lightAnchor = null;
            float? heavyAnchor = null;
            if (float.IsFinite(_minPassSubShare) && float.IsFinite(_maxPassSubShare)
                && (_maxPassSubShare - _minPassSubShare) >= 0.08f)
            {
                lightAnchor = MathF.Round(_minPassSubShare, 3);
                heavyAnchor = MathF.Round(_maxPassSubShare, 3);
            }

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
                Summary: summary,
                LightSubShareAnchor: lightAnchor,
                HeavySubShareAnchor: heavyAnchor);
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
