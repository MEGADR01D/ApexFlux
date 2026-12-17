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
                EngineMode = ApexFluxTriggerEngineMode.ClassicNoLatch,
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

        [Fact]
        public void EvaluateGripOnlyNeverSwallowsTriggerReleaseOffPacket()
        {
            var guard = new ApexFluxServoGuard(new ApexFluxServoGuardConfig
            {
                EngineMode = ApexFluxTriggerEngineMode.ClassicNoLatch,
                PullDeadzone = 0.08f,
                MaxTriggerForce = 0.9f,
            });

            var loud = MakeDsp(leftGrip: 0.6f, rightGrip: 0.6f, trigTension: 0.7f, trigRattle: 0.0f);
            var engaged = guard.Evaluate(in loud, leftTriggerPos: 200, rightTriggerPos: 0, 0, 0, nowMs: 1000);
            Assert.True(engaged.LeftTriggerToEmit.HasValue && !engaged.LeftTriggerToEmit.Value.IsOff);

            // Simulate 1000 Hz rumble thread calling EvaluateGripOnly after finger leaves trigger.
            var silent = MakeDsp(gateGain: 0f, trigTension: 0f, trigRattle: 0f);
            for (int i = 0; i < 10; i++)
                _ = guard.EvaluateGripOnly(in silent, 0, 0);

            // Next 60 Hz arbiter tick must still receive the Off release command!
            var released = guard.Evaluate(in silent, leftTriggerPos: 0, rightTriggerPos: 0, 0, 0, nowMs: 1020);
            Assert.True(released.LeftTriggerToEmit.HasValue);
            Assert.True(released.LeftTriggerToEmit.Value.IsOff);
        }

        [Fact]
        public void CombatAwareEnforcesStrictSixPointWeaponAndAttackForceHierarchy()
        {
            var dsp = new AudioHapticDspFrame(
                TimestampMs: 1000, SubBassEnergy: 0.02f, MidBassEnergy: 0.03f,
                FastEnvelope: 0.04f, SlowFloor: 0.01f, TransientRatio: 2.5f,
                GateOpen: true, GateGain: 1f, MenuAttenuation: 1f,
                LeftGripTarget: 0.4f, RightGripTarget: 0.4f,
                TriggerTensionTarget: 0.5f, TriggerRattleTarget: 0.5f);

            float EvalForce(ApexFluxSingleTriggerRole role, float weight, bool hit)
            {
                var frame = hit ? dsp : dsp with { GateGain = 0f, TriggerTensionTarget = 0f, TriggerRattleTarget = 0f };
                bool ok = ApexFluxCombatTriggerModel.ComputeCombatCommand(
                    FlydigiTriggerSide.Left, ApexFluxTriggerEngineMode.CombatAwareRamp, role, in frame,
                    pullNorm: 0.6f, pullDeadzone: 0.08f, pullHoldMs: 60f,
                    chargeElapsedMs: 0f, chargeConfirmed: false, chargeDoneThisPull: false,
                    freshImpact: hit ? 0.85f : 0.10f, chargeRampSpeed: ApexFluxChargeRampSpeed.Medium,
                    weaponWeight: weight, maxForce: 1.0f, dutyMultiplier: 1.0f,
                    out var cmd, out float desiredForce, out _);
                Assert.True(ok);
                Assert.Equal(FlydigiTriggerMode.Race, cmd.Mode);
                return desiredForce;
            }

            float lightW_lightA_air = EvalForce(ApexFluxSingleTriggerRole.LightAttack, 0.0f, hit: false);
            float lightW_lightA_hit = EvalForce(ApexFluxSingleTriggerRole.LightAttack, 0.0f, hit: true);
            float medW_lightA_hit   = EvalForce(ApexFluxSingleTriggerRole.LightAttack, 0.5f, hit: true);
            float heavyW_lightA_hit = EvalForce(ApexFluxSingleTriggerRole.LightAttack, 1.0f, hit: true);
            float lightW_heavyA_hit = EvalForce(ApexFluxSingleTriggerRole.HeavyAttack, 0.0f, hit: true);
            float medW_heavyA_hit   = EvalForce(ApexFluxSingleTriggerRole.HeavyAttack, 0.5f, hit: true);
            float heavyW_heavyA_hit = EvalForce(ApexFluxSingleTriggerRole.HeavyAttack, 1.0f, hit: true);

            Assert.True(lightW_lightA_hit > lightW_lightA_air + 0.10f, "Connecting hit should noticeably amplify force over air swing");
            Assert.InRange(lightW_lightA_air, 0.19f, 0.23f);
            Assert.True(lightW_lightA_hit < medW_lightA_hit);
            Assert.True(medW_lightA_hit < heavyW_lightA_hit);
            Assert.True(heavyW_lightA_hit < lightW_heavyA_hit);
            Assert.True(lightW_heavyA_hit < medW_heavyA_hit);
            Assert.True(medW_heavyA_hit < heavyW_heavyA_hit);
        }

        [Fact]
        public void CombatAwareChargeHandlesAutoExecuteCaseQuietStageCaseAndRejectsComboMiniRattle()
        {
            var guard = new ApexFluxServoGuard(new ApexFluxServoGuardConfig
            {
                EngineMode = ApexFluxTriggerEngineMode.CombatAwareBreak,
                TriggerScheme = ApexFluxTriggerScheme.MeleeL2LightR2Heavy,
                ChargeRampSpeed = ApexFluxChargeRampSpeed.Medium,
                PullDeadzone = 0.08f,
                MaxTriggerForce = 0.9f,
            });

            var chargeAudio = MakeDsp(trigTension: 0.35f, trigRattle: 0.35f);
            // Sustained charge hum where dsp.GateGain has ALREADY closed to 0 (SlowFloor adapted up),
            // but raw FastEnvelope (0.030) stays elevated above PullStartFloor (0.010)!
            var chargeHumGateClosed = MakeDsp(gateGain: 0f, trigTension: 0f, trigRattle: 0f) with
            {
                FastEnvelope = 0.030f,
                SlowFloor = 0.028f,
                GateOpen = false,
            };
            var execPeak = MakeDsp(trigTension: 0.85f, trigRattle: 0.85f) with { FastEnvelope = 0.09f, SlowFloor = 0.010f };
            var silent = MakeDsp(gateGain: 0f, trigTension: 0f, trigRattle: 0f) with { FastEnvelope = 0.005f, SlowFloor = 0.010f };

            // Regular heavy attack tap (R2) -> tactile Break mode, freezes PullStartFloor = 0.010.
            var initialPull = chargeAudio with { FastEnvelope = 0.035f, SlowFloor = 0.010f };
            var heavyTap = guard.Evaluate(in initialPull, 0, rightTriggerPos: 160, 0, 0, nowMs: 1000);
            Assert.True(heavyTap.RightTriggerToEmit.HasValue);
            Assert.Equal(FlydigiTriggerMode.Break, heavyTap.RightTriggerToEmit.Value.Mode);

            // Case 1 + Case 2: even with GateGain == 0 during the sustained charge hum, FastEnvelope
            // stays above PullStartFloor * 1.35 -> arms Rattle, survives 1900 ms quiet/windy stage,
            // then auto-executes at t=3700 ms and drops cleanly to Off after 350 ms post-exec quiet!
            FlydigiTriggerCommand? earlyCharge = null;
            FlydigiTriggerCommand? quietStage = null;
            FlydigiTriggerCommand? postExec = null;
            for (long t = 1050; t <= 4300; t += 50)
            {
                AudioHapticDspFrame frame;
                if (t <= 1750) frame = chargeHumGateClosed; // Sustained charge hum (GateGain = 0!)
                else if (t <= 3650) frame = silent;         // 1900 ms quiet/windy stage (must NOT end early!)
                else if (t <= 3800) frame = execPeak;       // Auto-execute burst!
                else frame = silent;                        // Post-execution quiet (> 350 ms -> Off!)

                var step = guard.Evaluate(in frame, 0, rightTriggerPos: 230, 0, 0, nowMs: t);
                if (step.RightTriggerToEmit.HasValue)
                {
                    if (t >= 1400 && t <= 1750) earlyCharge = step.RightTriggerToEmit;
                    if (t >= 1800 && t <= 3650) quietStage = step.RightTriggerToEmit;
                    if (t >= 4100) postExec = step.RightTriggerToEmit;
                }
            }
            Assert.True(earlyCharge.HasValue && earlyCharge.Value.Mode == FlydigiTriggerMode.Rattle);
            Assert.True(quietStage == null || quietStage.Value.Mode == FlydigiTriggerMode.Rattle);
            Assert.True(postExec.HasValue && postExec.Value.IsOff, "Auto-executed charge must drop to Off after post-exec silence while held");

            // Release R2.
            _ = guard.Evaluate(in silent, 0, rightTriggerPos: 0, 0, 0, nowMs: 4350);

            // Rapid consecutive combo spamming (90% -> 25% -> 90% without dropping below 8% deadzone)
            // must NEVER accumulate DeepHoldMs or trigger mini-rattle!
            for (int hit = 0; hit < 6; hit++)
            {
                long baseT = 4500 + hit * 200;
                for (long dt = 0; dt < 150; dt += 50)
                {
                    var s = guard.Evaluate(in chargeAudio, leftTriggerPos: 220, rightTriggerPos: 0, 0, 0, nowMs: baseT + dt);
                    if (s.LeftTriggerToEmit.HasValue)
                        Assert.NotEqual(FlydigiTriggerMode.Rattle, s.LeftTriggerToEmit.Value.Mode);
                }
                // Lift to 25% (64/255) — still above 8% deadzone, below 45% deep hold threshold!
                _ = guard.Evaluate(in chargeAudio, leftTriggerPos: 64, rightTriggerPos: 0, 0, 0, nowMs: baseT + 150);
            }

            // Holding R2 on a heavy single slam whose audio finishes by 400 ms (< 320 + 160 ms)
            // must NEVER arm Rattle!
            _ = guard.Evaluate(in silent, 0, rightTriggerPos: 0, 0, 0, nowMs: 5950);
            for (long t = 6000; t <= 7000; t += 50)
            {
                var frame = t <= 6380 ? chargeAudio : silent;
                var s = guard.Evaluate(in frame, 0, rightTriggerPos: 220, 0, 0, nowMs: t);
                if (s.RightTriggerToEmit.HasValue)
                    Assert.NotEqual(FlydigiTriggerMode.Rattle, s.RightTriggerToEmit.Value.Mode);
            }
        }

        [Fact]
        public void WeaponWeightEstimatorAdaptsFromLightToHeavyWeapons()
        {
            var est = new ApexFluxWeaponWeightEstimator();

            // 5 light-sword transients (mid-bass dominant).
            var lightHit = new AudioHapticDspFrame(
                1000, SubBassEnergy: 0.010f, MidBassEnergy: 0.025f,
                FastEnvelope: 0.028f, SlowFloor: 0.008f, TransientRatio: 3.0f,
                GateOpen: true, GateGain: 1f, MenuAttenuation: 1f, 0f, 0f, 0f, 0f);
            for (int i = 0; i < 5; i++)
                est.ObserveTransient(in lightHit, attackTriggerActiveRecently: true);
            Assert.True(est.CurrentWeight < 0.30f, $"Expected light weight < 0.30, got {est.CurrentWeight}");

            // 5 heavy-weapon transients (sub-bass dominant & louder).
            var heavyHit = new AudioHapticDspFrame(
                2000, SubBassEnergy: 0.075f, MidBassEnergy: 0.030f,
                FastEnvelope: 0.095f, SlowFloor: 0.015f, TransientRatio: 4.0f,
                GateOpen: true, GateGain: 1f, MenuAttenuation: 1f, 0f, 0f, 0f, 0f);
            for (int i = 0; i < 5; i++)
                est.ObserveTransient(in heavyHit, attackTriggerActiveRecently: true);
            Assert.True(est.CurrentWeight > 0.70f, $"Expected heavy weight > 0.70, got {est.CurrentWeight}");
        }

        [Fact]
        public void SteamGenreMapperMapsRacingActionRpgAndShootersCleanly()
        {
            Assert.Equal(ApexFluxGenre.RacingSim, ApexFluxGenreLookupService.MapSteamGenres(new[] { "Racing", "Sports" }, "Forza Horizon 5"));
            Assert.Equal(ApexFluxGenre.ActionRpgMelee, ApexFluxGenreLookupService.MapSteamGenres(new[] { "Action", "RPG", "Adventure" }, "Where Winds Meet"));
            Assert.Equal(ApexFluxGenre.FpsShooter, ApexFluxGenreLookupService.MapSteamGenres(new[] { "Action", "RPG" }, "Cyberpunk 2077"));
        }
    }
}
