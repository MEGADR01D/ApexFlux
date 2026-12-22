using System;

namespace PadForge.Engine.ApexFlux
{
    /// <summary>
    /// Real-time audio-haptic DSP engine.
    ///
    /// <para>Pipeline per audio block:</para>
    /// <list type="number">
    /// <item>Mono sum of incoming interleaved float32 PCM.</item>
    /// <item>Two cascaded 4th-order Butterworth band-pass chains:
    /// Sub-bass (30-140 Hz -> heavy left grip + trigger tension) and
    /// Mid-bass punch (140-350 Hz -> fast right grip + trigger rattle),
    /// rejecting 350 Hz-3.5 kHz dialogue and &gt;4 kHz UI chimes.</item>
    /// <item>Dual-envelope transient detector: fast attack/release envelope vs.
    /// slow adaptive background floor (tracks continuous music/ambience).</item>
    /// <item>Schmitt-trigger hysteresis gate + minimum hold window + smooth
    /// release decay to eliminate borderline chatter.</item>
    /// <item>Menu-inactivity soft attenuation when only menu/button/mouse inputs
    /// occur without stick or trigger movement for 3-5 seconds.</item>
    /// </list>
    /// </summary>
    public sealed class AudioHapticDspEngine
    {
        private readonly object _gate = new();
        private AudioHapticDspConfig _config;
        private int _sampleRate;

        // 4th-order band-pass = 2 cascaded 2nd-order HPF + 2 cascaded 2nd-order LPF per band.
        private Biquad _subHp1, _subHp2, _subLp1, _subLp2;
        private Biquad _midHp1, _midHp2, _midLp1, _midLp2;
        private Biquad _airHp1, _airHp2, _airLp1, _airLp2;

        private float _fastEnv;
        private float _slowFloor;
        private float _airFastEnv;
        private float _airSlowFloor;
        private bool _gateOpen;
        private float _gateHoldRemainingMs;
        private float _gateGain;

        private long _lastActiveGameplayInputMs;
        private float _menuAttenuation = 1.0f;
        private AudioHapticDspFrame _latest;

        public AudioHapticDspEngine(AudioHapticDspConfig config = null, int initialSampleRate = 48000)
        {
            _config = config ?? new AudioHapticDspConfig();
            _sampleRate = Math.Max(8000, initialSampleRate);
            RebuildFiltersLocked();
        }

        public AudioHapticDspFrame Latest
        {
            get { lock (_gate) return _latest; }
        }

        public void UpdateConfig(AudioHapticDspConfig config)
        {
            if (config == null) return;
            lock (_gate)
            {
                bool filterChanged = _config.SubBassLowHz != config.SubBassLowHz
                    || _config.SubBassHighHz != config.SubBassHighHz
                    || _config.MidBassLowHz != config.MidBassLowHz
                    || _config.MidBassHighHz != config.MidBassHighHz
                    || _config.ChargeAirLowHz != config.ChargeAirLowHz
                    || _config.ChargeAirHighHz != config.ChargeAirHighHz;
                _config = config;
                if (filterChanged) RebuildFiltersLocked();
            }
        }

        public void Reset()
        {
            lock (_gate)
            {
                _subHp1.Reset(); _subHp2.Reset(); _subLp1.Reset(); _subLp2.Reset();
                _midHp1.Reset(); _midHp2.Reset(); _midLp1.Reset(); _midLp2.Reset();
                _airHp1.Reset(); _airHp2.Reset(); _airLp1.Reset(); _airLp2.Reset();
                _fastEnv = 0f;
                _slowFloor = 0f;
                _airFastEnv = 0f;
                _airSlowFloor = 0f;
                _gateOpen = false;
                _gateHoldRemainingMs = 0f;
                _gateGain = 0f;
                _menuAttenuation = 1.0f;
                _lastActiveGameplayInputMs = 0;
                _latest = default;
            }
        }

        /// <summary>
        /// Records active gameplay input (analog stick movement or trigger pull).
        /// Menu-only navigation (D-pad, face buttons, mouse cursor) should NOT call this,
        /// allowing menu-inactivity attenuation to engage softly after 3-5 seconds.
        /// </summary>
        public void NotifyActiveGameplayInput(long nowMs)
        {
            lock (_gate)
            {
                _lastActiveGameplayInputMs = nowMs;
            }
        }

        /// <summary>
        /// Processes one interleaved float32 PCM buffer and returns the updated DSP frame.
        /// </summary>
        public AudioHapticDspFrame ProcessInterleavedFloat(
            ReadOnlySpan<float> interleavedSamples,
            int channels,
            int sampleRate,
            long nowMs)
        {
            if (channels <= 0 || interleavedSamples.Length < channels)
                return Latest;

            int frameCount = interleavedSamples.Length / channels;
            float blockMs = (frameCount * 1000f) / Math.Max(8000, sampleRate);

            lock (_gate)
            {
                if (sampleRate > 0 && sampleRate != _sampleRate)
                {
                    _sampleRate = sampleRate;
                    RebuildFiltersLocked();
                }

                double subSqSum = 0.0;
                double midSqSum = 0.0;
                double airSqSum = 0.0;
                float invCh = 1f / channels;

                for (int f = 0; f < frameCount; f++)
                {
                    float mono = 0f;
                    int offset = f * channels;
                    for (int c = 0; c < channels; c++)
                        mono += interleavedSamples[offset + c];
                    mono *= invCh;

                    float sub = _subLp2.Process(_subLp1.Process(_subHp2.Process(_subHp1.Process(mono))));
                    float mid = _midLp2.Process(_midLp1.Process(_midHp2.Process(_midHp1.Process(mono))));
                    float air = _airLp2.Process(_airLp1.Process(_airHp2.Process(_airHp1.Process(mono))));

                    subSqSum += sub * sub;
                    midSqSum += mid * mid;
                    airSqSum += air * air;
                }

                float subRms = (float)Math.Sqrt(subSqSum / frameCount);
                float midRms = (float)Math.Sqrt(midSqSum / frameCount);
                float airRms = (float)Math.Sqrt(airSqSum / frameCount);

                // Dedicated 380-2500 Hz charge/wind envelope (used only for charge-hold sensing,
                // never mixed into grip rumble or non-charged swing triggers).
                float airFastCoeff = airRms > _airFastEnv
                    ? ExpCoeff(blockMs, Math.Max(1f, _config.FastAttackMs * 1.5f))
                    : ExpCoeff(blockMs, Math.Max(10f, _config.FastReleaseMs * 1.6f));
                _airFastEnv += (airRms - _airFastEnv) * airFastCoeff;
                float airSlowCoeff = ExpCoeff(blockMs, Math.Max(100f, _config.SlowFloorMs * 1.5f));
                _airSlowFloor += (airRms - _airSlowFloor) * airSlowCoeff;

                // Combined low-frequency impact energy (sub + mid punch).
                float combinedRms = MathF.Sqrt(subRms * subRms + midRms * midRms);

                // Dual-envelope follower (block-stepped exponential smoothing).
                float fastCoeff = combinedRms > _fastEnv
                    ? ExpCoeff(blockMs, Math.Max(1f, _config.FastAttackMs))
                    : ExpCoeff(blockMs, Math.Max(5f, _config.FastReleaseMs));
                _fastEnv += (combinedRms - _fastEnv) * fastCoeff;

                // Slow adaptive floor tracks continuous background music/ambience, using a
                // gentler upward rate while the gate is open so short combo hits don't pump
                // up the floor, while continuous music/ambience still adapts and closes cleanly.
                float slowCoeff = ExpCoeff(blockMs, Math.Max(50f, _config.SlowFloorMs));
                if (_gateOpen && combinedRms > _slowFloor)
                    slowCoeff *= 0.65f;
                _slowFloor += (combinedRms - _slowFloor) * slowCoeff;

                // Sensitivity scales effective noise floor inversely so raising Transient Sensitivity
                // in the UI allows quieter weapon hits to cross the gate (at default 2.5 => exact NoiseFloor).
                float effectiveNoiseFloor = Math.Clamp(
                    _config.NoiseFloor * (2.5f / _config.ClampedSensitivity),
                    0.002f,
                    0.05f);

                float floor = MathF.Max(_slowFloor, effectiveNoiseFloor);
                float ratio = _fastEnv / MathF.Max(floor, 1e-6f);

                float openRatio = _config.ClampedOpenRatio;
                float closeRatio = openRatio * _config.ClampedCloseFraction;

                // Schmitt-trigger hysteresis + minimum hold window.
                if (!_gateOpen)
                {
                    if (_fastEnv >= effectiveNoiseFloor && ratio >= openRatio)
                    {
                        _gateOpen = true;
                        _gateHoldRemainingMs = _config.ClampedMinHoldMs;
                    }
                }
                else
                {
                    if (_fastEnv >= effectiveNoiseFloor && ratio >= openRatio)
                    {
                        // Refresh hold while transient remains clearly above open threshold.
                        _gateHoldRemainingMs = _config.ClampedMinHoldMs;
                    }
                    else
                    {
                        _gateHoldRemainingMs = MathF.Max(0f, _gateHoldRemainingMs - blockMs);
                        if (_gateHoldRemainingMs <= 0f && (ratio < closeRatio || _fastEnv < effectiveNoiseFloor * 0.7f))
                        {
                            _gateOpen = false;
                        }
                    }
                }

                // Smooth gate gain envelope (instant open, smooth release decay).
                if (_gateOpen)
                {
                    _gateGain = 1.0f;
                }
                else
                {
                    float decay = ExpCoeff(blockMs, Math.Max(10f, _config.GateReleaseDecayMs));
                    _gateGain += (0f - _gateGain) * decay;
                    if (_gateGain < 0.005f) _gateGain = 0f;
                }

                // Menu-inactivity soft attenuation.
                bool menuIdle = _lastActiveGameplayInputMs > 0
                    && _config.MenuInactivityWindowMs > 0
                    && (nowMs - _lastActiveGameplayInputMs) >= _config.MenuInactivityWindowMs;
                float targetMenuGain = menuIdle ? _config.ClampedMenuAttenuatedGain : 1.0f;
                float menuRamp = ExpCoeff(blockMs, Math.Max(20f, _config.MenuRampMs));
                _menuAttenuation += (targetMenuGain - _menuAttenuation) * menuRamp;

                // Normalize band outputs (0..1) scaled by sensitivity, gate gain, and menu attenuation.
                float scale = _config.ClampedSensitivity * _gateGain * _menuAttenuation;
                float leftGrip = Math.Clamp(subRms * scale, 0f, 1f);
                float rightGrip = Math.Clamp(midRms * scale, 0f, 1f);
                float trigTension = Math.Clamp(subRms * scale * 0.90f, 0f, 1f);
                float trigRattle = Math.Clamp(midRms * scale * 0.95f, 0f, 1f);

                _latest = new AudioHapticDspFrame(
                    TimestampMs: nowMs,
                    SubBassEnergy: subRms,
                    MidBassEnergy: midRms,
                    FastEnvelope: _fastEnv,
                    SlowFloor: _slowFloor,
                    TransientRatio: ratio,
                    GateOpen: _gateOpen,
                    GateGain: _gateGain,
                    MenuAttenuation: _menuAttenuation,
                    LeftGripTarget: leftGrip,
                    RightGripTarget: rightGrip,
                    TriggerTensionTarget: trigTension,
                    TriggerRattleTarget: trigRattle,
                    ChargeAirEnergy: airRms,
                    ChargeAirFastEnv: _airFastEnv,
                    ChargeAirSlowFloor: _airSlowFloor);

                return _latest;
            }
        }

        private void RebuildFiltersLocked()
        {
            float sr = _sampleRate;
            float subLo = Math.Clamp(_config.SubBassLowHz, 10f, sr * 0.4f);
            float subHi = Math.Clamp(_config.SubBassHighHz, subLo + 10f, sr * 0.45f);
            float midLo = Math.Clamp(_config.MidBassLowHz, 20f, sr * 0.4f);
            float midHi = Math.Clamp(_config.MidBassHighHz, midLo + 10f, sr * 0.45f);
            float airLo = Math.Clamp(_config.ChargeAirLowHz, 100f, sr * 0.4f);
            float airHi = Math.Clamp(_config.ChargeAirHighHz, airLo + 50f, sr * 0.45f);

            // Butterworth 2nd-order Q = 0.70710678f, cascaded twice for 24 dB/oct roll-off.
            const float Q = 0.70710678f;
            _subHp1 = Biquad.HighPass(sr, subLo, Q);
            _subHp2 = Biquad.HighPass(sr, subLo, Q);
            _subLp1 = Biquad.LowPass(sr, subHi, Q);
            _subLp2 = Biquad.LowPass(sr, subHi, Q);

            _midHp1 = Biquad.HighPass(sr, midLo, Q);
            _midHp2 = Biquad.HighPass(sr, midLo, Q);
            _midLp1 = Biquad.LowPass(sr, midHi, Q);
            _midLp2 = Biquad.LowPass(sr, midHi, Q);

            _airHp1 = Biquad.HighPass(sr, airLo, Q);
            _airHp2 = Biquad.HighPass(sr, airLo, Q);
            _airLp1 = Biquad.LowPass(sr, airHi, Q);
            _airLp2 = Biquad.LowPass(sr, airHi, Q);
        }

        private static float ExpCoeff(float dtMs, float tauMs)
        {
            if (dtMs <= 0f) return 0f;
            if (tauMs <= 0f) return 1f;
            return 1f - MathF.Exp(-dtMs / tauMs);
        }

        /// <summary>Direct Form II Transposed biquad filter (numerically stable for low cutoffs at 48 kHz).</summary>
        private struct Biquad
        {
            private float _b0, _b1, _b2, _a1, _a2;
            private float _z1, _z2;

            public static Biquad LowPass(float sampleRate, float cutoffHz, float q)
            {
                float w0 = 2f * MathF.PI * cutoffHz / sampleRate;
                float cos = MathF.Cos(w0);
                float sin = MathF.Sin(w0);
                float alpha = sin / (2f * q);
                float a0 = 1f + alpha;
                return new Biquad
                {
                    _b0 = ((1f - cos) * 0.5f) / a0,
                    _b1 = (1f - cos) / a0,
                    _b2 = ((1f - cos) * 0.5f) / a0,
                    _a1 = (-2f * cos) / a0,
                    _a2 = (1f - alpha) / a0,
                };
            }

            public static Biquad HighPass(float sampleRate, float cutoffHz, float q)
            {
                float w0 = 2f * MathF.PI * cutoffHz / sampleRate;
                float cos = MathF.Cos(w0);
                float sin = MathF.Sin(w0);
                float alpha = sin / (2f * q);
                float a0 = 1f + alpha;
                return new Biquad
                {
                    _b0 = ((1f + cos) * 0.5f) / a0,
                    _b1 = -(1f + cos) / a0,
                    _b2 = ((1f + cos) * 0.5f) / a0,
                    _a1 = (-2f * cos) / a0,
                    _a2 = (1f - alpha) / a0,
                };
            }

            public float Process(float x)
            {
                float y = _b0 * x + _z1;
                _z1 = _b1 * x - _a1 * y + _z2;
                _z2 = _b2 * x - _a2 * y;
                return y;
            }

            public void Reset()
            {
                _z1 = 0f;
                _z2 = 0f;
            }
        }
    }
}
