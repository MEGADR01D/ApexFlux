using PadForge.Engine.ApexFlux;
using PadForge.Engine.Flydigi;
using Xunit;

namespace PadForge.Tests
{
    public sealed class ApexFluxServoGuardTests
    {
        private static AudioHapticDspFrame MakeDsp(
            float leftGrip = 0.6f,
            float rightGrip = 0.4f,
            float trigTension = 0.5f,
            float trigRattle = 0.2f,
            float gateGain = 1.0f)
            => new(
                TimestampMs: 1000,
                SubBassEnergy: leftGrip * 0.4f,
                MidBassEnergy: rightGrip * 0.4f,
                FastEnvelope: 0.5f,
                SlowFloor: 0.1f,
                TransientRatio: 5.0f,
                GateOpen: gateGain > 0.5f,
                GateGain: gateGain,
                MenuAttenuation: 1.0f,
                LeftGripTarget: leftGrip,
                RightGripTarget: rightGrip,
                TriggerTensionTarget: trigTension,
                TriggerRattleTarget: trigRattle);

        [Fact]
        public void DecoupledGripsFireWhileUnpulledTriggersStaySilent()
        {
            var guard = new ApexFluxServoGuard(new ApexFluxServoGuardConfig
            {
                PullDeadzone = 0.10f,
                IdleSpikeThreshold = 0.80f,
                GripGain = 1.0f,
            });

            var dsp = MakeDsp(leftGrip: 0.6f, rightGrip: 0.4f, trigTension: 0.5f, trigRattle: 0.2f);
            // Triggers unpulled (pos = 0), below IdleSpikeThreshold (0.5 < 0.8).
            var res = guard.Evaluate(in dsp, leftTriggerPos: 0, rightTriggerPos: 0, gameRumbleLow: 0, gameRumbleHigh: 0, nowMs: 1000);

            Assert.True(res.GripLow > 120);
            Assert.True(res.GripHigh > 80);
            // Triggers emit Off (Normal) on first pass and never engage resistance while idle.
            Assert.True(res.LeftTriggerToEmit.HasValue && res.LeftTriggerToEmit.Value.IsOff);
            Assert.True(res.RightTriggerToEmit.HasValue && res.RightTriggerToEmit.Value.IsOff);
        }

        [Fact]
        public void PulledTriggerEngagesRaceOrRattleAndIdleSpikeOverridesDeadzone()
        {
            var guard = new ApexFluxServoGuard(new ApexFluxServoGuardConfig
            {
                PullDeadzone = 0.08f,
                IdleSpikeThreshold = 0.78f,
            });

            // Pulled left trigger (pos = 100 > 8%): sub-bass dominant -> Race.
            var subDsp = MakeDsp(trigTension: 0.5f, trigRattle: 0.1f);
            var r1 = guard.Evaluate(in subDsp, leftTriggerPos: 100, rightTriggerPos: 0, 0, 0, nowMs: 1000);
            Assert.True(r1.LeftTriggerToEmit.HasValue);
            Assert.Equal(FlydigiTriggerMode.Race, r1.LeftTriggerToEmit.Value.Mode);
            Assert.True(r1.RightTriggerToEmit.HasValue && r1.RightTriggerToEmit.Value.IsOff);

            // Unpulled right trigger with huge spike (0.90 >= 0.78, rattle dominant) -> Rattle overrides deadzone.
            var spikeDsp = MakeDsp(trigTension: 0.2f, trigRattle: 0.90f);
            var r2 = guard.Evaluate(in spikeDsp, leftTriggerPos: 0, rightTriggerPos: 0, 0, 0, nowMs: 1100);
            Assert.True(r2.RightTriggerToEmit.HasValue);
            Assert.Equal(FlydigiTriggerMode.Rattle, r2.RightTriggerToEmit.Value.Mode);
        }

        [Fact]
        public void DeltaDeadbandAndTokenBucketThrottleWritesTo25To50Hz()
        {
            var guard = new ApexFluxServoGuard(new ApexFluxServoGuardConfig
            {
                PullDeadzone = 0.05f,
                DeltaDeadband = 0.06f,
                MaxRateHz = 33.333f, // ~30 ms minimum interval
                MaxTriggerForce = 1.0f,
            });

            // Initial write at t = 1000 ms.
            var d1 = MakeDsp(trigTension: 0.50f, trigRattle: 0.0f);
            var o1 = guard.Evaluate(in d1, 128, 0, 0, 0, nowMs: 1000);
            Assert.True(o1.LeftTriggerToEmit.HasValue);

            // Small 2% delta (< 6% deadband) even 50 ms later -> suppressed!
            var dSmall = MakeDsp(trigTension: 0.52f, trigRattle: 0.0f);
            var oSmall = guard.Evaluate(in dSmall, 128, 0, 0, 0, nowMs: 1050);
            Assert.Null(oSmall.LeftTriggerToEmit);

            // Large 20% delta only 10 ms after write (< 30 ms token bucket) -> suppressed!
            var dFast = MakeDsp(trigTension: 0.72f, trigRattle: 0.0f);
            var oFast = guard.Evaluate(in dFast, 128, 0, 0, 0, nowMs: 1010);
            Assert.Null(oFast.LeftTriggerToEmit);

            // Large 20% delta 40 ms after write (> 30 ms token bucket) -> emitted!
            var oAllowed = guard.Evaluate(in dFast, 128, 0, 0, 0, nowMs: 1090);
            Assert.True(oAllowed.LeftTriggerToEmit.HasValue);
        }

        [Fact]
        public void SustainedLoadDutyGuardDecaysContinuousNearMaxForce()
        {
            var guard = new ApexFluxServoGuard(new ApexFluxServoGuardConfig
            {
                PullDeadzone = 0.05f,
                MaxTriggerForce = 1.0f,
                SustainedHighFraction = 0.80f,
                SustainedMaxSeconds = 2.0f,
                SustainedDutyCeiling = 0.45f,
                SustainedDecayTauMs = 500f,
            });

            var loud = MakeDsp(trigTension: 0.95f, trigRattle: 0.0f);
            ApexFluxServoOutput last = default;
            for (long t = 1000; t <= 5500; t += 50)
                last = guard.Evaluate(in loud, 200, 0, 0, 0, nowMs: t);

            // After >2 s of continuous near-max force, duty multiplier decayed toward 0.45.
            Assert.True(last.DutyMultiplier < 0.60f);
        }

        [Fact]
        public void PreferGameRumblePreservesLiveGameRumbleOverAudio()
        {
            var guard = new ApexFluxServoGuard(new ApexFluxServoGuardConfig { PreferGameRumble = true, GripGain = 1.0f });
            var dsp = MakeDsp(leftGrip: 0.9f, rightGrip: 0.9f);

            var res = guard.Evaluate(in dsp, 0, 0, gameRumbleLow: 60, gameRumbleHigh: 30, nowMs: 1000);
            Assert.Equal((byte)60, res.GripLow);
            Assert.Equal((byte)30, res.GripHigh);
        }
    }
}
