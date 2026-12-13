using System;
using System.Collections.Generic;
using PadForge.Engine.ApexFlux;
using PadForge.Engine.Flydigi;
using Xunit;

namespace PadForge.Tests
{
    public sealed class ApexFluxArbiterTests
    {
        private static ApexFluxArbiterInput BaseGameInput(
            bool trackedRunning = true,
            bool trackedForeground = true,
            string sessionKey = "game-profile-1",
            bool connected = true,
            bool manualMute = false,
            bool vendorConflict = false,
            bool staticPreset = false,
            bool dsReport = false,
            bool dsReconnected = false)
            => new(
                TrackedGameRunning: trackedRunning,
                TrackedGameForeground: trackedForeground,
                GameSessionKey: sessionKey,
                ControllerConnected: connected,
                ManualMute: manualMute,
                VendorConflictDetected: vendorConflict,
                HasStaticPreset: staticPreset,
                DualSenseReportReceivedThisTick: dsReport,
                DualSenseBridgeReconnected: dsReconnected);

        [Fact]
        public void IdleWhenNoTrackedGameRunning()
        {
            var arbiter = new ApexFluxArbiter();
            var d = arbiter.Evaluate(BaseGameInput(trackedRunning: false, trackedForeground: false), 1000);
            Assert.Equal(ApexFluxArbiterState.IdlePassthrough, d.State);
            Assert.True(d.ShouldHoldSilent);
        }

        [Fact]
        public void PriorityOrder_PausedOverridesStaticPresetAndDualSense()
        {
            var arbiter = new ApexFluxArbiter();
            // Latch DualSense first.
            var d1 = arbiter.Evaluate(BaseGameInput(dsReport: true), 1000);
            Assert.Equal(ApexFluxArbiterState.NativeDualSense, d1.State);

            // Static preset overrides NativeDualSense.
            var d2 = arbiter.Evaluate(BaseGameInput(staticPreset: true, dsReport: true), 1010);
            Assert.Equal(ApexFluxArbiterState.StaticPreset, d2.State);
            Assert.True(d2.ShouldRouteStaticPreset);

            // Alt-Tab (foreground lost) overrides StaticPreset and requires clean teardown.
            var d3 = arbiter.Evaluate(BaseGameInput(trackedForeground: false, staticPreset: true, dsReport: true), 1020);
            Assert.Equal(ApexFluxArbiterState.PausedSuspended, d3.State);
            Assert.Equal(ApexFluxPauseReason.ForegroundLost, d3.PauseReason);
            Assert.True(d3.RequiresCleanTeardown);

            // Staying paused does not re-emit teardown.
            var d4 = arbiter.Evaluate(BaseGameInput(trackedForeground: false, staticPreset: true), 1030);
            Assert.Equal(ApexFluxArbiterState.PausedSuspended, d4.State);
            Assert.False(d4.RequiresCleanTeardown);
        }

        [Fact]
        public void ManualMuteAndVendorConflictFailClosedWithTeardown()
        {
            var arbiter = new ApexFluxArbiter();
            arbiter.Evaluate(BaseGameInput(dsReport: true), 1000);

            var muted = arbiter.Evaluate(BaseGameInput(manualMute: true, dsReport: true), 1050);
            Assert.Equal(ApexFluxArbiterState.PausedSuspended, muted.State);
            Assert.Equal(ApexFluxPauseReason.ManualMute, muted.PauseReason);
            Assert.True(muted.RequiresCleanTeardown);

            var conflict = arbiter.Evaluate(BaseGameInput(vendorConflict: true, dsReport: true), 1100);
            Assert.Equal(ApexFluxArbiterState.PausedSuspended, conflict.State);
            Assert.Equal(ApexFluxPauseReason.VendorInterfaceConflict, conflict.PauseReason);
        }

        [Fact]
        public void NativeDualSenseStaysLockedWhileStreamReportsContinue()
        {
            var arbiter = new ApexFluxArbiter(new ApexFluxArbiterConfig(HoldoverGraceMs: 2000, StreamDropTimeoutMs: 500));

            // First valid DualSense report latches NativeDualSense for the session.
            var d1 = arbiter.Evaluate(BaseGameInput(dsReport: true), 1000);
            Assert.Equal(ApexFluxArbiterState.NativeDualSense, d1.State);
            Assert.True(arbiter.IsDualSenseLatched);

            // Game sends Off/Normal trigger reports (stream still present, force == 0):
            // must remain locked in NativeDualSense and never fall back to audio.
            for (long t = 1100; t <= 5000; t += 100)
            {
                var d = arbiter.Evaluate(BaseGameInput(dsReport: true), t);
                Assert.Equal(ApexFluxArbiterState.NativeDualSense, d.State);
                Assert.False(d.ShouldRouteAudioFallback);
            }
        }

        [Fact]
        public void DsHoldoverPreventsFlappingAndTransitionsCleanlyToAudioFallback()
        {
            var arbiter = new ApexFluxArbiter(new ApexFluxArbiterConfig(HoldoverGraceMs: 2000, StreamDropTimeoutMs: 500));

            // Latch NativeDualSense at t = 1000.
            var d0 = arbiter.Evaluate(BaseGameInput(dsReport: true), 1000);
            Assert.Equal(ApexFluxArbiterState.NativeDualSense, d0.State);

            // Still within StreamDropTimeoutMs (499 ms later): stays NativeDualSense.
            var d1 = arbiter.Evaluate(BaseGameInput(dsReport: false), 1499);
            Assert.Equal(ApexFluxArbiterState.NativeDualSense, d1.State);

            // Stream drops at t = 1500: enters DsHoldover for 2000 ms (no audio fallback yet).
            var d2 = arbiter.Evaluate(BaseGameInput(dsReport: false), 1500);
            Assert.Equal(ApexFluxArbiterState.DsHoldover, d2.State);
            Assert.Equal(2000, d2.HoldoverRemainingMs);
            Assert.False(d2.ShouldRouteAudioFallback);

            // Mid-holdover (t = 3400, 1900 ms elapsed): still DsHoldover.
            var d3 = arbiter.Evaluate(BaseGameInput(dsReport: false), 3400);
            Assert.Equal(ApexFluxArbiterState.DsHoldover, d3.State);
            Assert.Equal(100, d3.HoldoverRemainingMs);

            // Grace window expires at t = 3500: transitions to AudioFallback WITH clean teardown.
            var d4 = arbiter.Evaluate(BaseGameInput(dsReport: false), 3500);
            Assert.Equal(ApexFluxArbiterState.AudioFallback, d4.State);
            Assert.True(d4.ShouldRouteAudioFallback);
            Assert.True(d4.RequiresCleanTeardown);
            Assert.False(arbiter.IsDualSenseLatched);
        }

        [Fact]
        public void DsHoldoverRecoversToNativeDualSenseIfPacketsResumeBeforeExpiry()
        {
            var arbiter = new ApexFluxArbiter(new ApexFluxArbiterConfig(HoldoverGraceMs: 2000, StreamDropTimeoutMs: 500));

            arbiter.Evaluate(BaseGameInput(dsReport: true), 1000);
            var holdover = arbiter.Evaluate(BaseGameInput(dsReport: false, dsReconnected: true), 1100);
            Assert.Equal(ApexFluxArbiterState.DsHoldover, holdover.State);

            var recovered = arbiter.Evaluate(BaseGameInput(dsReport: true), 2000);
            Assert.Equal(ApexFluxArbiterState.NativeDualSense, recovered.State);
            Assert.False(recovered.RequiresCleanTeardown);
        }

        [Fact]
        public void HoldoverConfigIsClampedToSpecBounds()
        {
            var low = new ApexFluxArbiterConfig(HoldoverGraceMs: 250);
            var high = new ApexFluxArbiterConfig(HoldoverGraceMs: 10_000);
            Assert.Equal(ApexFluxArbiterConfig.MinHoldoverGraceMs, low.ClampedHoldoverGraceMs);
            Assert.Equal(ApexFluxArbiterConfig.MaxHoldoverGraceMs, high.ClampedHoldoverGraceMs);
        }

        [Fact]
        public void ForceClearAlwaysEmitsExplicitGeneralResetFrame()
        {
            var sent = new List<FlydigiTriggerCommand>();
            var engine = new FlydigiTriggerEngine(emulate: true, sent.Add);

            // Regular Clear deduplicates repeated Off commands.
            engine.Clear(FlydigiTriggerSide.Left);
            engine.Clear(FlydigiTriggerSide.Left);
            Assert.Single(sent);
            Assert.True(sent[0].IsOff);

            // ForceClear guarantees a fresh General/Normal teardown packet even if already Off.
            engine.ForceClear(FlydigiTriggerSide.Left);
            Assert.Equal(2, sent.Count);
            Assert.Equal(FlydigiTriggerMode.Normal, sent[1].Mode);
            Assert.Equal(FlydigiTriggerSide.Left, sent[1].Side);
        }
    }
}
