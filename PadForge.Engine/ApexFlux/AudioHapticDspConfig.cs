using System;

namespace PadForge.Engine.ApexFlux
{
    /// <summary>Tuning parameters for the dual-band transient audio-haptic gate.</summary>
    public sealed record AudioHapticDspConfig
    {
        /// <summary>Sub-bass / low-mid band lower cutoff in Hz (heavy left grip + trigger tension).</summary>
        public float SubBassLowHz { get; init; } = 30f;

        /// <summary>Sub-bass / low-mid band upper cutoff in Hz.</summary>
        public float SubBassHighHz { get; init; } = 140f;

        /// <summary>Mid-bass / punch band lower cutoff in Hz (fast right grip + crisp trigger rattle).</summary>
        public float MidBassLowHz { get; init; } = 140f;

        /// <summary>Mid-bass / punch band upper cutoff in Hz (balanced across genres while rejecting dialogue/UI).</summary>
        public float MidBassHighHz { get; init; } = 380f;

        /// <summary>Charge-air / wind-swirl band lower cutoff in Hz (charge-hold sensor only; never drives grip rumble).</summary>
        public float ChargeAirLowHz { get; init; } = 380f;

        /// <summary>Charge-air / wind-swirl band upper cutoff in Hz (charge-hold sensor only; never drives grip rumble).</summary>
        public float ChargeAirHighHz { get; init; } = 2500f;

        /// <summary>Fast envelope attack time constant in ms (5-10 ms captures sudden impacts).</summary>
        public float FastAttackMs { get; init; } = 7f;

        /// <summary>Fast envelope release time constant in ms (40-80 ms).</summary>
        public float FastReleaseMs { get; init; } = 55f;

        /// <summary>Slow adaptive background floor time constant in ms (300-800 ms tracks music/ambience).</summary>
        public float SlowFloorMs { get; init; } = 500f;

        /// <summary>Required ratio of fast envelope over slow floor to open the transient gate.</summary>
        public float OpenTransientRatio { get; init; } = 1.55f;

        /// <summary>Schmitt trigger close threshold as a fraction of OpenTransientRatio (0.60-0.70).</summary>
        public float CloseHysteresisFraction { get; init; } = 0.70f;

        /// <summary>Minimum fast-envelope RMS floor before the gate may open (suppresses silence/hiss).</summary>
        public float NoiseFloor { get; init; } = 0.012f;

        /// <summary>Minimum gate hold duration in ms after opening (40-80 ms prevents chatter).</summary>
        public float MinHoldMs { get; init; } = 60f;

        /// <summary>Smooth output release decay time constant in ms once the gate closes.</summary>
        public float GateReleaseDecayMs { get; init; } = 80f;

        /// <summary>Overall input sensitivity multiplier applied to band energies before normalization.</summary>
        public float Sensitivity { get; init; } = 2.5f;

        /// <summary>Duration (ms) of menu-only input (no stick/trigger motion) before soft attenuation engages.</summary>
        public long MenuInactivityWindowMs { get; init; } = 4000;

        /// <summary>Minimum gain multiplier applied during menu-inactivity attenuation (0.0-1.0).</summary>
        public float MenuAttenuatedGain { get; init; } = 0.15f;

        /// <summary>Time constant (ms) for ramping into/out of menu attenuation.</summary>
        public float MenuRampMs { get; init; } = 350f;

        public float ClampedOpenRatio => Math.Clamp(OpenTransientRatio, 1.1f, 6.0f);
        public float ClampedCloseFraction => Math.Clamp(CloseHysteresisFraction, 0.50f, 0.85f);
        public float ClampedMinHoldMs => Math.Clamp(MinHoldMs, 20f, 200f);
        public float ClampedSensitivity => Math.Clamp(Sensitivity, 0.2f, 20.0f);
        public float ClampedMenuAttenuatedGain => Math.Clamp(MenuAttenuatedGain, 0.0f, 1.0f);
    }

    /// <summary>
    /// Immutable output snapshot emitted by <see cref="AudioHapticDspEngine"/>
    /// after processing an audio buffer.
    /// </summary>
    public readonly record struct AudioHapticDspFrame(
        long TimestampMs,
        float SubBassEnergy,
        float MidBassEnergy,
        float FastEnvelope,
        float SlowFloor,
        float TransientRatio,
        bool GateOpen,
        float GateGain,
        float MenuAttenuation,
        float LeftGripTarget,
        float RightGripTarget,
        float TriggerTensionTarget,
        float TriggerRattleTarget,
        float ChargeAirEnergy = 0f,
        float ChargeAirFastEnv = 0f,
        float ChargeAirSlowFloor = 0f);
}
