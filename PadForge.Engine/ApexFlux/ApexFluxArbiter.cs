using System;

namespace PadForge.Engine.ApexFlux
{
    /// <summary>
    /// Thread-safe, deterministic hybrid trigger/haptic state machine for the
    /// Flydigi Apex 5. Enforces strict priority ordering:
    /// PausedSuspended > StaticPreset > NativeDualSense > DsHoldover > AudioFallback > IdlePassthrough.
    ///
    /// <para>Critical invariants:</para>
    /// <list type="bullet">
    /// <item>Stream presence vs zero force: once <see cref="ApexFluxArbiterState.NativeDualSense"/>
    /// is latched for a tracked game session, DualSense Off/Normal frames keep the session
    /// locked in NativeDualSense and never cause a fallback to audio.</item>
    /// <item>Holdover anti-flap: if DualSense packets stop arriving completely (or the bridge
    /// reconnects), the arbiter enters <see cref="ApexFluxArbiterState.DsHoldover"/> for
    /// 1.5–3.0 s before transitioning to <see cref="ApexFluxArbiterState.AudioFallback"/>.</item>
    /// <item>Clean teardown: every transition into PausedSuspended, IdlePassthrough, or
    /// AudioFallback sets <see cref="ApexFluxArbiterDecision.RequiresCleanTeardown"/> so the
    /// single HID writer flushes one explicit General (zero-force) trigger frame and zero rumble.</item>
    /// </list>
    /// </summary>
    public sealed class ApexFluxArbiter
    {
        private readonly object _gate = new();
        private ApexFluxArbiterConfig _config;

        private ApexFluxArbiterState _state = ApexFluxArbiterState.IdlePassthrough;
        private ApexFluxPauseReason _pauseReason = ApexFluxPauseReason.None;

        private string _activeGameSessionKey;
        private bool _dualSenseLatchedForSession;
        private long _lastDualSenseReportMs;
        private bool _holdoverActive;
        private long _holdoverStartedMs;

        public ApexFluxArbiter(ApexFluxArbiterConfig? config = null)
        {
            _config = config ?? new ApexFluxArbiterConfig();
        }

        public ApexFluxArbiterState CurrentState
        {
            get { lock (_gate) return _state; }
        }

        public ApexFluxPauseReason CurrentPauseReason
        {
            get { lock (_gate) return _pauseReason; }
        }

        public bool IsDualSenseLatched
        {
            get { lock (_gate) return _dualSenseLatchedForSession; }
        }

        public void UpdateConfig(ApexFluxArbiterConfig config)
        {
            lock (_gate) _config = config;
        }

        /// <summary>
        /// Resets session latches (e.g. on profile switch or controller reconnect).
        /// </summary>
        public void Reset()
        {
            lock (_gate)
            {
                _state = ApexFluxArbiterState.IdlePassthrough;
                _pauseReason = ApexFluxPauseReason.None;
                _activeGameSessionKey = null;
                _dualSenseLatchedForSession = false;
                _lastDualSenseReportMs = 0;
                _holdoverActive = false;
                _holdoverStartedMs = 0;
            }
        }

        /// <summary>
        /// Evaluates one arbiter tick at <paramref name="nowMs"/> and returns the
        /// resolved state plus whether a clean General + zero-rumble teardown must
        /// be flushed through the single HID writer.
        /// </summary>
        public ApexFluxArbiterDecision Evaluate(in ApexFluxArbiterInput input, long nowMs)
        {
            lock (_gate)
            {
                var previous = _state;

                // Track game session boundary: a new tracked game resets the
                // DualSense stream-presence latch and any pending holdover.
                if (!input.TrackedGameRunning)
                {
                    _activeGameSessionKey = null;
                    _dualSenseLatchedForSession = false;
                    _holdoverActive = false;
                    _holdoverStartedMs = 0;
                }
                else if (!string.Equals(_activeGameSessionKey, input.GameSessionKey, StringComparison.OrdinalIgnoreCase))
                {
                    _activeGameSessionKey = input.GameSessionKey;
                    _dualSenseLatchedForSession = false;
                    _holdoverActive = false;
                    _holdoverStartedMs = 0;
                    _lastDualSenseReportMs = 0;
                }

                // Record valid DualSense stream activity whenever a packet arrives
                // for an active tracked game session (even if the packet itself
                // commands Off / Normal triggers).
                if (input.TrackedGameRunning && input.DualSenseReportReceivedThisTick)
                {
                    _dualSenseLatchedForSession = true;
                    _lastDualSenseReportMs = nowMs;
                    _holdoverActive = false;
                    _holdoverStartedMs = 0;
                }

                // ── Priority 0: PAUSED_SUSPENDED ─────────────────────────────
                var pauseReason = ResolvePauseReason(in input);
                if (pauseReason != ApexFluxPauseReason.None)
                {
                    return Commit(previous, ApexFluxArbiterState.PausedSuspended, pauseReason, holdoverRemainingMs: 0);
                }

                // ── Priority 5 check: no tracked game running ────────────────
                if (!input.TrackedGameRunning)
                {
                    return Commit(previous, ApexFluxArbiterState.IdlePassthrough, ApexFluxPauseReason.None, holdoverRemainingMs: 0);
                }

                // ── Priority 1: STATIC_PRESET ────────────────────────────────
                if (input.HasStaticPreset)
                {
                    _holdoverActive = false;
                    _holdoverStartedMs = 0;
                    return Commit(previous, ApexFluxArbiterState.StaticPreset, ApexFluxPauseReason.None, holdoverRemainingMs: 0);
                }

                // ── Priority 2 & 3: NATIVE_DUALSENSE / DS_HOLDOVER ───────────
                if (_dualSenseLatchedForSession)
                {
                    bool streamDropped = input.DualSenseBridgeReconnected
                        || (nowMs - _lastDualSenseReportMs >= _config.ClampedStreamDropTimeoutMs);

                    if (!streamDropped)
                    {
                        _holdoverActive = false;
                        _holdoverStartedMs = 0;
                        return Commit(previous, ApexFluxArbiterState.NativeDualSense, ApexFluxPauseReason.None, holdoverRemainingMs: 0);
                    }

                    // Enter or continue DS_HOLDOVER grace window.
                    long graceMs = _config.ClampedHoldoverGraceMs;
                    if (!_holdoverActive)
                    {
                        _holdoverActive = true;
                        _holdoverStartedMs = nowMs;
                    }

                    long elapsedHoldover = Math.Max(0, nowMs - _holdoverStartedMs);
                    if (elapsedHoldover < graceMs)
                    {
                        return Commit(previous, ApexFluxArbiterState.DsHoldover, ApexFluxPauseReason.None,
                            holdoverRemainingMs: graceMs - elapsedHoldover);
                    }

                    // Grace window expired: release DualSense latch and fall back to audio.
                    _dualSenseLatchedForSession = false;
                    _holdoverActive = false;
                    _holdoverStartedMs = 0;
                }

                // ── Priority 4: AUDIO_FALLBACK ───────────────────────────────
                return Commit(previous, ApexFluxArbiterState.AudioFallback, ApexFluxPauseReason.None, holdoverRemainingMs: 0);
            }
        }

        private static ApexFluxPauseReason ResolvePauseReason(in ApexFluxArbiterInput input)
        {
            if (input.VendorConflictDetected) return ApexFluxPauseReason.VendorInterfaceConflict;
            if (!input.ControllerConnected) return ApexFluxPauseReason.ControllerDisconnected;
            if (input.ManualMute) return ApexFluxPauseReason.ManualMute;
            if (input.TrackedGameRunning && !input.TrackedGameForeground) return ApexFluxPauseReason.ForegroundLost;
            return ApexFluxPauseReason.None;
        }

        private ApexFluxArbiterDecision Commit(
            ApexFluxArbiterState previous,
            ApexFluxArbiterState next,
            ApexFluxPauseReason pauseReason,
            long holdoverRemainingMs)
        {
            bool changed = next != previous;
            _state = next;
            _pauseReason = pauseReason;

            // Every transition INTO PausedSuspended, IdlePassthrough, or AudioFallback
            // must flush one explicit General (zero-force) trigger packet + zero rumble
            // so stale resistance never sticks.
            bool requiresTeardown = changed && next is
                ApexFluxArbiterState.PausedSuspended
                or ApexFluxArbiterState.IdlePassthrough
                or ApexFluxArbiterState.AudioFallback;

            return new ApexFluxArbiterDecision(
                State: next,
                PreviousState: previous,
                StateChanged: changed,
                RequiresCleanTeardown: requiresTeardown,
                PauseReason: pauseReason,
                HoldoverRemainingMs: holdoverRemainingMs);
        }
    }
}
