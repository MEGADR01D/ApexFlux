using System;

namespace PadForge.Engine.ApexFlux
{
    /// <summary>
    /// Priority-ordered states of the ApexFlux hybrid trigger/haptic arbiter
    /// for the Flydigi Apex 5 (lowest numeric value = highest priority).
    /// </summary>
    public enum ApexFluxArbiterState
    {
        /// <summary>Priority 0: Foreground lost (Alt-Tab), pad asleep/disconnected,
        /// manual mute toggled, or vendor-interface conflict fail-closed.</summary>
        PausedSuspended = 0,

        /// <summary>Priority 1: Active per-game profile explicitly pins a static
        /// trigger curve (overrides both DualSense and audio fallback).</summary>
        StaticPreset = 1,

        /// <summary>Priority 2: Virtual DualSense has received at least one valid
        /// trigger or haptic output report for the current tracked game session.
        /// Remains locked even when the game commands Off/Normal triggers.</summary>
        NativeDualSense = 2,

        /// <summary>Priority 3: DualSense stream went silent (e.g. SIAPI packet drop
        /// or bridge reconnect). Holds safe state for HoldoverGraceMs (1.5-3.0 s),
        /// emits a clean General reset, and then transitions to AudioFallback.</summary>
        DsHoldover = 3,

        /// <summary>Priority 4: Tracked game is in foreground, no static preset is
        /// pinned, and no DualSense stream is active (or holdover expired).</summary>
        AudioFallback = 4,

        /// <summary>Priority 5: No tracked game is running. Restores onboard General
        /// mode and zero rumble.</summary>
        IdlePassthrough = 5,
    }

    /// <summary>
    /// Reason a transition into <see cref="ApexFluxArbiterState.PausedSuspended"/>
    /// occurred, used for UI status and Space Station conflict warnings.
    /// </summary>
    public enum ApexFluxPauseReason
    {
        None = 0,
        ForegroundLost = 1,
        ControllerDisconnected = 2,
        ManualMute = 3,
        VendorInterfaceConflict = 4,
    }

    /// <summary>
    /// Tuning knobs for <see cref="ApexFluxArbiter"/>.
    /// </summary>
    public readonly record struct ApexFluxArbiterConfig(
        long HoldoverGraceMs = 2000,
        long StreamDropTimeoutMs = 500,
        int WiredTriggerCapMs = 4)
    {
        public const long MinHoldoverGraceMs = 1500;
        public const long MaxHoldoverGraceMs = 3000;
        public const long DefaultHoldoverGraceMs = 2000;
        public const long DefaultStreamDropTimeoutMs = 500;
        public const int DefaultWiredTriggerCapMs = 4;

        public long ClampedHoldoverGraceMs => Math.Clamp(HoldoverGraceMs, MinHoldoverGraceMs, MaxHoldoverGraceMs);
        public long ClampedStreamDropTimeoutMs => Math.Max(100, StreamDropTimeoutMs);
        public int ClampedWiredTriggerCapMs => Math.Clamp(WiredTriggerCapMs, 1, 25);
    }

    /// <summary>
    /// Inputs observed on one evaluation tick of <see cref="ApexFluxArbiter"/>.
    /// </summary>
    public readonly record struct ApexFluxArbiterInput(
        bool TrackedGameRunning,
        bool TrackedGameForeground,
        string GameSessionKey,
        bool ControllerConnected,
        bool ManualMute,
        bool VendorConflictDetected,
        bool HasStaticPreset,
        bool DualSenseReportReceivedThisTick,
        bool DualSenseBridgeReconnected);

    /// <summary>
    /// Output decision of a single <see cref="ApexFluxArbiter.Evaluate"/> call.
    /// </summary>
    public readonly record struct ApexFluxArbiterDecision(
        ApexFluxArbiterState State,
        ApexFluxArbiterState PreviousState,
        bool StateChanged,
        bool RequiresCleanTeardown,
        ApexFluxPauseReason PauseReason,
        long HoldoverRemainingMs)
    {
        public bool ShouldRouteDualSense => State == ApexFluxArbiterState.NativeDualSense;
        public bool ShouldRouteStaticPreset => State == ApexFluxArbiterState.StaticPreset;
        public bool ShouldRouteAudioFallback => State == ApexFluxArbiterState.AudioFallback;
        public bool ShouldHoldSilent => State is ApexFluxArbiterState.PausedSuspended or ApexFluxArbiterState.IdlePassthrough;
    }
}
