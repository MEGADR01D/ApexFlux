using System;
using PadForge.Engine;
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

        [Fact]
        public void SingleSwingDecayTailIsRejectedWhileWindChargeArmsRattle()
        {
            var guard = new ApexFluxServoGuard(new ApexFluxServoGuardConfig
            {
                EngineMode = ApexFluxTriggerEngineMode.CombatAwareRamp,
                TriggerScheme = ApexFluxTriggerScheme.MeleeL2LightR2Heavy,
                PullDeadzone = 0.08f,
                MaxTriggerForce = 0.9f,
            });

            // 1. Single loud swing at t=0..200ms followed by a long decaying reverb tail (still > 0.010 at 650ms):
            //    Macro single-peak decay rejection must NOT arm Rattle!
            for (long t = 1000; t <= 1800; t += 50)
            {
                float elapsed = t - 1000;
                float env = elapsed <= 150 ? 0.14f : MathF.Max(0.015f, 0.14f * MathF.Exp(-(elapsed - 150f) / 260f));
                var frame = MakeDsp(gateGain: elapsed <= 150 ? 1f : 0f, trigTension: elapsed <= 150 ? 0.4f : 0f, trigRattle: 0f) with
                {
                    FastEnvelope = env,
                    SlowFloor = 0.005f,
                    ChargeAirFastEnv = 0.003f,
                    ChargeAirSlowFloor = 0.003f,
                };
                var res = guard.Evaluate(in frame, leftTriggerPos: 220, rightTriggerPos: 0, 0, 0, nowMs: t);
                if (res.LeftTriggerToEmit.HasValue)
                    Assert.NotEqual(FlydigiTriggerMode.Rattle, res.LeftTriggerToEmit.Value.Mode);
            }

            // Release L2.
            var quiet = MakeDsp(gateGain: 0f, trigTension: 0f, trigRattle: 0f) with
            {
                FastEnvelope = 0.004f, SlowFloor = 0.004f, ChargeAirFastEnv = 0.003f, ChargeAirSlowFloor = 0.003f,
            };
            _ = guard.Evaluate(in quiet, 0, 0, 0, 0, nowMs: 1900);

            // 2. Wind/air-band charge on R2 (quiet bass, sustained 380-2500 Hz wind swirl) -> MUST arm Rattle!
            bool sawWindRattle = false;
            for (long t = 2000; t <= 2800; t += 50)
            {
                var windFrame = quiet with
                {
                    FastEnvelope = 0.006f,
                    SlowFloor = 0.004f,
                    ChargeAirFastEnv = t >= 2100 ? 0.045f : 0.004f,
                    ChargeAirSlowFloor = 0.004f,
                };
                var res = guard.Evaluate(in windFrame, 0, rightTriggerPos: 230, 0, 0, nowMs: t);
                if (res.RightTriggerToEmit.HasValue && res.RightTriggerToEmit.Value.Mode == FlydigiTriggerMode.Rattle)
                    sawWindRattle = true;
            }
            Assert.True(sawWindRattle, "380-2500 Hz wind/air charge should arm Rattle");
        }

        [Fact]
        public void CalibratedWeaponNoneModeDisablesRattleAndHoldToReleaseCapsAtEightSeconds()
        {
            var profile = new ApexFluxGameWeaponProfile { PresetId = "test:wwm" };
            profile.Heavy.LightAttack = new ApexFluxMoveSignature { IsCalibrated = true, SubBassShare = 0.72f, AirBandRatio = 0.25f, PeakFastEnv = 0.09f };
            profile.Heavy.LightCharged = new ApexFluxChargedMoveSignature { Mode = ApexFluxChargeMoveMode.None };
            profile.Heavy.HeavyCharged = new ApexFluxChargedMoveSignature
            {
                Mode = ApexFluxChargeMoveMode.Calibrated,
                ReleaseType = ApexFluxChargeReleaseType.HoldToRelease,
                UsesAirBand = true,
                TypicalDurationMs = 3000f,
                ChargeSustainedEnv = 0.012f,
                ChargeSustainedAirEnv = 0.040f,
                ExecutionPeakEnv = 0.11f,
            };
            profile.Light.LightAttack = new ApexFluxMoveSignature { IsCalibrated = true, SubBassShare = 0.30f, AirBandRatio = 0.45f, PeakFastEnv = 0.04f };

            var guard = new ApexFluxServoGuard(new ApexFluxServoGuardConfig
            {
                EngineMode = ApexFluxTriggerEngineMode.CombatAwareRamp,
                TriggerScheme = ApexFluxTriggerScheme.MeleeL2LightR2Heavy,
                PullDeadzone = 0.08f,
                MaxTriggerForce = 0.9f,
                WeaponProfile = profile,
            });

            // Swap immediately to Heavy weapon.
            guard.NotifyWeaponSwap();
            Assert.Equal(ApexFluxWeaponClass.Heavy, guard.CurrentWeaponClass);

            // Hold L2 with loud sustained audio -> Mode == None guarantees 0% Rattle misfire!
            var loud = MakeDsp(trigTension: 0.7f, trigRattle: 0.7f) with { FastEnvelope = 0.10f, SlowFloor = 0.005f };
            for (long t = 1000; t <= 2200; t += 50)
            {
                var res = guard.Evaluate(in loud, leftTriggerPos: 230, rightTriggerPos: 0, 0, 0, nowMs: t);
                if (res.LeftTriggerToEmit.HasValue)
                    Assert.NotEqual(FlydigiTriggerMode.Rattle, res.LeftTriggerToEmit.Value.Mode);
            }

            // Hold R2 (Calibrated HoldToRelease + UsesAirBand): must survive mid-charge stage thud at t=4s
            // and only drop to Off at the 8 s servo safety cap!
            var wind = MakeDsp(gateGain: 0f, trigTension: 0f, trigRattle: 0f) with
            {
                FastEnvelope = 0.008f, SlowFloor = 0.005f, ChargeAirFastEnv = 0.045f, ChargeAirSlowFloor = 0.005f,
            };
            var midStageThud = loud with { ChargeAirFastEnv = 0.045f, ChargeAirSlowFloor = 0.005f };
            bool sawRattle = false;
            bool droppedBefore7500 = false;
            bool droppedAfter8000 = false;
            for (long t = 3000; t <= 12000; t += 50)
            {
                var f = (t >= 5000 && t <= 5150) ? midStageThud : wind;
                var res = guard.Evaluate(in f, 0, rightTriggerPos: 230, 0, 0, nowMs: t);
                if (res.RightTriggerToEmit.HasValue)
                {
                    if (res.RightTriggerToEmit.Value.Mode == FlydigiTriggerMode.Rattle) sawRattle = true;
                    if (sawRattle && res.RightTriggerToEmit.Value.IsOff && t < 11000) droppedBefore7500 = true;
                    if (sawRattle && res.RightTriggerToEmit.Value.IsOff && t >= 11000) droppedAfter8000 = true;
                }
            }
            Assert.True(sawRattle);
            Assert.False(droppedBefore7500, "Calibrated HoldToRelease must not prematurely exit on mid-charge thud");
            Assert.True(droppedAfter8000, "HoldToRelease must cap cleanly at 8 s fallback");
        }

        [Fact]
        public void DspChargeAirBandDetects1kHzWindWithoutLeakingIntoGripRumble()
        {
            var dsp = new AudioHapticDspEngine(new AudioHapticDspConfig(), initialSampleRate: 48000);
            float[] buf = new float[480 * 2]; // 10 ms stereo at 48 kHz
            AudioHapticDspFrame last = default;

            for (int block = 0; block < 30; block++)
            {
                for (int i = 0; i < 480; i++)
                {
                    float sample = 0.25f * MathF.Sin(2f * MathF.PI * 1000f * (block * 480 + i) / 48000f);
                    buf[i * 2] = sample;
                    buf[i * 2 + 1] = sample;
                }
                last = dsp.ProcessInterleavedFloat(buf, channels: 2, sampleRate: 48000, nowMs: 1000 + block * 10);
            }

            Assert.True(last.ChargeAirFastEnv > 0.08f, $"Expected strong 1kHz air envelope, got {last.ChargeAirFastEnv}");
            Assert.True(last.LeftGripTarget < 0.02f, "1kHz charge/wind band must not leak into left grip rumble");
            Assert.True(last.RightGripTarget < 0.02f, "1kHz charge/wind band must not leak into right grip rumble");
        }

        [Fact]
        public void ControllerComboCapturerCapturesTwoButtonCombo()
        {
            var capturer = new ApexFluxControllerComboCapturer();
            capturer.BeginCapture();

            var s1 = new CustomInputState { Buttons = new bool[32], Povs = new[] { -1 } };
            s1.Buttons[4] = true; // L1
            Assert.False(capturer.TryFeed(s1, out _));

            var s2 = new CustomInputState { Buttons = new bool[32], Povs = new[] { 9000 } };
            s2.Buttons[4] = true; // L1 + D-Pad Right
            Assert.False(capturer.TryFeed(s2, out _));

            var sRelease = new CustomInputState { Buttons = new bool[32], Povs = new[] { -1 } };
            Assert.True(capturer.TryFeed(sRelease, out string combo));
            Assert.Equal("L1 + D-Pad Right", combo);

            var parsed = ApexFluxControllerCombo.ParseTokens(combo);
            Assert.True(ApexFluxControllerCombo.IsComboPressed(s2, parsed));
            Assert.False(ApexFluxControllerCombo.IsComboPressed(s1, parsed));

            // Exact chord match: pressing D-Pad Down while holding R2 must NOT match D-Pad Down!
            var dpadDownOnly = new CustomInputState { Buttons = new bool[32], Povs = new[] { 18000 }, Axis = new int[6] };
            var dpadDownPlusR2 = new CustomInputState { Buttons = new bool[32], Povs = new[] { 18000 }, Axis = new[] { 32768, 32768, 0, 32768, 32768, 60000 } };
            var parsedDown = ApexFluxControllerCombo.ParseTokens("D-Pad Down");
            Assert.True(ApexFluxControllerCombo.IsComboPressed(dpadDownOnly, parsedDown));
            Assert.False(ApexFluxControllerCombo.IsComboPressed(dpadDownPlusR2, parsedDown));
        }

        [Fact]
        public void WeaponCalibratorAutoTransitionsAndDetectsChargeType()
        {
            var cal = new ApexFluxWeaponCalibrator();
            var baseProfile = new ApexFluxGameWeaponProfile { PresetId = "test:wwm" };
            cal.StartSingleMove(baseProfile, ApexFluxWeaponClass.Heavy, ApexFluxWeaponMoveKind.HeavyCharged, nowMs: 1000);

            // Simulate Case 2 (HoldToRelease) with 380-2500 Hz wind sound held for 1.5s, then released -> burst after release.
            cal.RecordTriggerState(0, 230, nowMs: 1000);
            for (long t = 1050; t <= 2500; t += 50)
            {
                var f = MakeDsp(gateGain: 0f, trigTension: 0f, trigRattle: 0f) with
                {
                    TimestampMs = t, FastEnvelope = 0.012f, SlowFloor = 0.005f, ChargeAirFastEnv = 0.045f, ChargeAirSlowFloor = 0.005f,
                };
                cal.RecordFrame(in f, out _, out _, out _);
            }
            cal.RecordTriggerState(0, 0, nowMs: 2550);
            for (long t = 2600; t <= 3200; t += 50)
            {
                var f = MakeDsp(trigTension: 0.8f, trigRattle: 0.8f) with
                {
                    TimestampMs = t, FastEnvelope = t <= 2750 ? 0.12f : 0.006f, SlowFloor = 0.005f, ChargeAirFastEnv = 0.010f,
                };
                cal.RecordFrame(in f, out _, out _, out _);
            }

            // User presses Save (enters post-CA 3.5s review pause), then confirms immediately with Save.
            bool reviewPauseFinished = cal.SaveCurrentStepAndAdvance(nowMs: 3250, out _, out bool hadData);
            Assert.False(reviewPauseFinished);
            Assert.True(hadData);
            Assert.Equal(ApexFluxWeaponCalPhase.ReviewChargedType, cal.CurrentPhase);

            bool finished = cal.SaveCurrentStepAndAdvance(nowMs: 3300, out var saved, out _);
            Assert.True(finished);
            Assert.NotNull(saved);
            Assert.Equal(ApexFluxChargeMoveMode.Calibrated, saved.Heavy.HeavyCharged.Mode);
            Assert.Equal(ApexFluxChargeReleaseType.HoldToRelease, saved.Heavy.HeavyCharged.ReleaseType);
            Assert.True(saved.Heavy.HeavyCharged.UsesAirBand);
        }

        [Fact]
        public void ThreeSwingPostSwapCheckSelfCorrectsAfterNoisyFirstSwing()
        {
            var profile = new ApexFluxGameWeaponProfile { PresetId = "test:swap3" };
            profile.Light.LightAttack = new ApexFluxMoveSignature { IsCalibrated = true, SubBassShare = 0.20f, AirBandRatio = 0.45f, PeakFastEnv = 0.04f };
            profile.Heavy.LightAttack = new ApexFluxMoveSignature { IsCalibrated = true, SubBassShare = 0.58f, AirBandRatio = 0.22f, PeakFastEnv = 0.09f };

            var est = new ApexFluxWeaponWeightEstimator();
            est.SetWeaponProfile(profile);

            // Optimistically swap Light -> Heavy.
            est.NotifyWeaponSwap();
            Assert.Equal(ApexFluxWeaponClass.Heavy, est.CurrentWeaponClass);

            // Suppose swap failed (player still actually on Light), OR swing #1 had noisy heavy boss audio,
            // followed by 2 clean Light swings -> cumulative 3-swing check must self-correct to Light!
            var noisyHeavySwing = new AudioHapticDspFrame(
                1000, SubBassEnergy: 0.055f, MidBassEnergy: 0.040f,
                FastEnvelope: 0.085f, SlowFloor: 0.005f, TransientRatio: 4f,
                GateOpen: true, GateGain: 1f, MenuAttenuation: 1f, 0f, 0f, 0f, 0f, ChargeAirFastEnv: 0.02f);
            var cleanLightSwing1 = new AudioHapticDspFrame(
                1400, SubBassEnergy: 0.008f, MidBassEnergy: 0.032f,
                FastEnvelope: 0.040f, SlowFloor: 0.005f, TransientRatio: 4f,
                GateOpen: true, GateGain: 1f, MenuAttenuation: 1f, 0f, 0f, 0f, 0f, ChargeAirFastEnv: 0.032f);
            var cleanLightSwing2 = cleanLightSwing1 with { TimestampMs = 1800 };

            est.ObserveTransient(in noisyHeavySwing, attackTriggerActiveRecently: true);
            est.ObserveTransient(in cleanLightSwing1, attackTriggerActiveRecently: true);
            est.ObserveTransient(in cleanLightSwing2, attackTriggerActiveRecently: true);

            Assert.Equal(ApexFluxWeaponClass.Light, est.CurrentWeaponClass);
        }

        [Fact]
        public void IterativeCalibratorRejectsWrongWeaponOutlierAndAutoNamesLoadouts()
        {
            var profile = new ApexFluxGameWeaponProfile { PresetId = "test:lib" };
            profile.EnsureLibraryInitialized();
            var lw = new ApexFluxNamedWeaponProfile
            {
                Id = "user-lw",
                Name = "Nameless Sword",
                Category = ApexFluxWeaponClass.Light,
                IsBuiltInBase = false,
            };
            lw.Data.LightAttack = new ApexFluxMoveSignature
            {
                IsCalibrated = true, SubBassShare = 0.20f, AirBandRatio = 0.45f,
                PeakFastEnv = 0.04f, DurationMs = 260f, SampleCount = 4, PassCount = 1,
            };
            var hw = new ApexFluxNamedWeaponProfile
            {
                Id = "user-hw",
                Name = "Mo Blade",
                Category = ApexFluxWeaponClass.Heavy,
                IsBuiltInBase = false,
            };
            profile.NamedWeapons.Add(lw);
            profile.NamedWeapons.Add(hw);
            var activeL = profile.GetActiveLoadout();
            activeL.WeaponIds.Clear();
            activeL.WeaponIds.Add(lw.Id);
            activeL.WeaponIds.Add(hw.Id);
            Assert.Equal("Nameless Sword + Mo Blade", profile.GetLoadoutDisplayName(activeL));

            // Clean single-pass Record replaces the move cleanly (no stale multi-pass carryover).
            var cal = new ApexFluxWeaponCalibrator();
            cal.StartSingleMove(profile, ApexFluxWeaponClass.Light, ApexFluxWeaponMoveKind.LightAttack, nowMs: 1000, targetWeaponId: lw.Id);
            cal.RecordTriggerState(200, 0, nowMs: 1000);
            for (long t = 1020; t <= 1200; t += 40)
            {
                var f = new AudioHapticDspFrame(
                    t, SubBassEnergy: 0.018f, MidBassEnergy: 0.062f,
                    FastEnvelope: 0.06f, SlowFloor: 0.005f, TransientRatio: 5f,
                    GateOpen: true, GateGain: 1f, MenuAttenuation: 1f, 0f, 0f, 0f, 0f);
                cal.RecordFrame(in f, out _, out _, out _);
            }
            cal.RecordTriggerState(0, 0, nowMs: 1220);
            cal.SaveCurrentStepAndAdvance(nowMs: 1500, out var saved, out bool hadData);

            Assert.True(hadData);
            Assert.Equal(1, saved.FindNamedWeapon(lw.Id).Data.LightAttack.PassCount);
        }

        [Fact]
        public void LoudChargedLcaNeverAutoSwitchesToHeavyAndHoldReleaseBowReturnsOnRelease()
        {
            var profile = new ApexFluxGameWeaponProfile { PresetId = "test:lca-lock" };
            profile.EnsureLibraryInitialized();
            profile.SwapRules.Add(new ApexFluxWeaponSwapRule { Combo = "L1 + A / Cross", Mode = ApexFluxSwapRuleMode.CycleLoadout });
            profile.SwapRules.Add(new ApexFluxWeaponSwapRule { Combo = "L1 + R2", Mode = ApexFluxSwapRuleMode.HoldReleaseTarget, TargetCategory = ApexFluxWeaponClass.BowCrossbow });

            var lw = new ApexFluxNamedWeaponProfile { Id = "u-lw", Name = "Snowparting", Category = ApexFluxWeaponClass.Light };
            lw.Data.LightAttack = new ApexFluxMoveSignature { IsCalibrated = true, SubBassShare = 0.20f, PeakFastEnv = 0.04f, PassCount = 1 };
            lw.Data.LightCharged = new ApexFluxChargedMoveSignature
            {
                Mode = ApexFluxChargeMoveMode.Calibrated,
                ReleaseType = ApexFluxChargeReleaseType.AutoExecute,
                UsesAirBand = true,
                ChargeSustainedEnv = 0.015f,
                ChargeSustainedAirEnv = 0.025f,
                ExecutionPeakEnv = 0.09f,
                PassCount = 1,
            };

            var hw = new ApexFluxNamedWeaponProfile { Id = "u-hw", Name = "Phalanxbane", Category = ApexFluxWeaponClass.Heavy };
            hw.Data.LightAttack = new ApexFluxMoveSignature { IsCalibrated = true, SubBassShare = 0.60f, PeakFastEnv = 0.09f, PassCount = 1 };
            hw.Data.LightCharged = new ApexFluxChargedMoveSignature { Mode = ApexFluxChargeMoveMode.None };

            profile.NamedWeapons.Add(lw);
            profile.NamedWeapons.Add(hw);
            var activeL = profile.GetActiveLoadout();
            activeL.WeaponIds.Clear();
            activeL.WeaponIds.Add(lw.Id);
            activeL.WeaponIds.Add(hw.Id);
            profile.SyncActiveLoadoutToSlots();

            var guard = new ApexFluxServoGuard(new ApexFluxServoGuardConfig
            {
                EngineMode = ApexFluxTriggerEngineMode.CombatAwareRamp,
                TriggerScheme = ApexFluxTriggerScheme.MeleeL2LightR2Heavy,
                PullDeadzone = 0.08f,
                MaxTriggerForce = 0.9f,
                WeaponProfile = profile,
            });

            // Hold L2 deeply with loud heavy-sounding LCA charge audio -> MUST stay on Light and arm Rattle!
            bool sawLcaRattle = false;
            var loudLca = new AudioHapticDspFrame(
                1000, SubBassEnergy: 0.065f, MidBassEnergy: 0.035f,
                FastEnvelope: 0.085f, SlowFloor: 0.005f, TransientRatio: 5f,
                GateOpen: true, GateGain: 1f, MenuAttenuation: 1f, 0.5f, 0.5f, 0.5f, 0.5f,
                ChargeAirFastEnv: 0.040f, ChargeAirSlowFloor: 0.004f);

            for (long t = 1000; t <= 1800; t += 50)
            {
                var f = loudLca with { TimestampMs = t };
                var res = guard.Evaluate(in f, leftTriggerPos: 230, rightTriggerPos: 0, 0, 0, nowMs: t);
                if (res.LeftTriggerToEmit.HasValue && res.LeftTriggerToEmit.Value.Mode == FlydigiTriggerMode.Rattle)
                    sawLcaRattle = true;
            }
            Assert.Equal(ApexFluxWeaponClass.Light, guard.CurrentWeaponClass);
            Assert.True(sawLcaRattle, "Loud LCA must stay on Light Weapon and trigger Rattle");

            // L1 + R2 Hold-Release Bow switches to BowCrossbow while held and returns to Light on release!
            guard.EnterTemporaryWeapon(ApexFluxWeaponClass.BowCrossbow);
            Assert.Equal(ApexFluxWeaponClass.BowCrossbow, guard.CurrentWeaponClass);
            guard.ExitTemporaryWeapon();
            Assert.Equal(ApexFluxWeaponClass.Light, guard.CurrentWeaponClass);
        }

        [Fact]
        public void BaseMigrationPreservesRenamedUserWeaponsAndAcronymLoadoutNaming()
        {
            var profile = new ApexFluxGameWeaponProfile { PresetId = "test:migrate" };
            profile.NamedWeapons.Add(new ApexFluxNamedWeaponProfile
            {
                Id = "default-lw",
                Name = "Snowparting Blade",
                Category = ApexFluxWeaponClass.Light,
                IsBuiltInBase = true,
            });
            profile.NamedWeapons.Add(new ApexFluxNamedWeaponProfile
            {
                Id = "default-hw",
                Name = "Phalanxbane Blade",
                Category = ApexFluxWeaponClass.Heavy,
                IsBuiltInBase = true,
            });

            profile.EnsureLibraryInitialized();

            // User-renamed weapons must be promoted to non-base user weapons, while clean Base profiles exist!
            var sb = profile.FindNamedWeapon("default-lw");
            Assert.NotNull(sb);
            Assert.False(sb.IsBuiltInBase);
            var baseLw = profile.FindNamedWeapon("base-lw");
            Assert.NotNull(baseLw);
            Assert.True(baseLw.IsBuiltInBase);

            // 3+ weapons in a loadout must auto-name with compact acronyms.
            var l = profile.GetActiveLoadout();
            l.WeaponIds.Clear();
            l.WeaponIds.Add("default-lw");
            l.WeaponIds.Add("default-hw");
            Assert.Equal("Snowparting Blade + Phalanxbane Blade", profile.GetLoadoutDisplayName(l));

            l.WeaponIds.Add("base-bow");
            Assert.Equal("SB + PB + Bow", profile.GetLoadoutDisplayName(l));
        }

        [Fact]
        public void CycleWeaponInLoadoutCyclesOrderedSlotsAndWrapsCleanly()
        {
            var profile = new ApexFluxGameWeaponProfile { PresetId = "test:cycle-loadout" };
            profile.EnsureLibraryInitialized();

            var lw = new ApexFluxNamedWeaponProfile { Id = "u-lw", Name = "Snowparting", Category = ApexFluxWeaponClass.Light };
            lw.Data.LightAttack = new ApexFluxMoveSignature { IsCalibrated = true, PassCount = 1 };
            var hw = new ApexFluxNamedWeaponProfile { Id = "u-hw", Name = "Phalanxbane", Category = ApexFluxWeaponClass.Heavy };
            hw.Data.LightAttack = new ApexFluxMoveSignature { IsCalibrated = true, PassCount = 1 };
            var bow = new ApexFluxNamedWeaponProfile { Id = "u-bow", Name = "Moonshot Bow", Category = ApexFluxWeaponClass.BowCrossbow };
            bow.Data.LightAttack = new ApexFluxMoveSignature { IsCalibrated = true, PassCount = 1 };
            profile.NamedWeapons.Add(lw);
            profile.NamedWeapons.Add(hw);
            profile.NamedWeapons.Add(bow);

            var l = profile.GetActiveLoadout();
            l.WeaponIds.Clear();
            l.WeaponIds.Add(hw.Id);
            l.WeaponIds.Add(lw.Id);
            l.WeaponIds.Add(bow.Id);
            profile.SyncActiveLoadoutToSlots();

            var guard = new ApexFluxServoGuard(new ApexFluxServoGuardConfig
            {
                EngineMode = ApexFluxTriggerEngineMode.CombatAwareRamp,
                WeaponProfile = profile,
            });

            ApexFluxWeaponClass cur = ApexFluxWeaponClass.Heavy;
            cur = ApexFluxWeaponWeightEstimator.ComputeNextWeaponInLoadout(profile, cur);
            guard.SetActiveWeaponFromCycle(cur);
            Assert.Equal(ApexFluxWeaponClass.Light, guard.CurrentWeaponClass);

            cur = ApexFluxWeaponWeightEstimator.ComputeNextWeaponInLoadout(profile, cur);
            guard.SetActiveWeaponFromCycle(cur);
            Assert.Equal(ApexFluxWeaponClass.BowCrossbow, guard.CurrentWeaponClass);

            cur = ApexFluxWeaponWeightEstimator.ComputeNextWeaponInLoadout(profile, cur);
            guard.SetActiveWeaponFromCycle(cur);
            Assert.Equal(ApexFluxWeaponClass.Heavy, guard.CurrentWeaponClass);
        }

        [Fact]
        public void ManualWeaponCycleHardLocksAgainstAudioAutoCorrectionUntilNextSwapOrLoadoutReset()
        {
            var profile = new ApexFluxGameWeaponProfile { PresetId = "test:manual-lock" };
            profile.EnsureLibraryInitialized();

            var lw = new ApexFluxNamedWeaponProfile { Id = "u-lw", Name = "Snowparting", Category = ApexFluxWeaponClass.Light };
            lw.Data.LightAttack = new ApexFluxMoveSignature { IsCalibrated = true, SubBassShare = 0.20f, AirBandRatio = 0.45f, PeakFastEnv = 0.05f, PassCount = 1 };
            var hw = new ApexFluxNamedWeaponProfile { Id = "u-hw", Name = "Phalanxbane", Category = ApexFluxWeaponClass.Heavy };
            hw.Data.LightAttack = new ApexFluxMoveSignature { IsCalibrated = true, SubBassShare = 0.65f, AirBandRatio = 0.20f, PeakFastEnv = 0.08f, PassCount = 1 };
            profile.NamedWeapons.Add(lw);
            profile.NamedWeapons.Add(hw);

            var l = profile.GetActiveLoadout();
            l.WeaponIds.Clear();
            l.WeaponIds.Add(lw.Id);
            l.WeaponIds.Add(hw.Id);
            profile.SyncActiveLoadoutToSlots();

            var guard = new ApexFluxServoGuard(new ApexFluxServoGuardConfig
            {
                EngineMode = ApexFluxTriggerEngineMode.CombatAwareRamp,
                TriggerScheme = ApexFluxTriggerScheme.MeleeL2LightR2Heavy,
                WeaponProfile = profile,
            });

            // Manual Cycle Weapon selects Heavy and locks out audio auto-correction.
            guard.SetActiveWeaponFromCycle(ApexFluxWeaponClass.Heavy, lockAgainstAutoCorrection: true);
            Assert.Equal(ApexFluxWeaponClass.Heavy, guard.CurrentWeaponClass);

            // Feed 10 loud Light-sounding swings spaced >= 250 ms apart -> must stay on Heavy.
            for (int i = 0; i < 10; i++)
            {
                long t = 1000 + i * 250L;
                var lightSwing = new AudioHapticDspFrame(
                    t, SubBassEnergy: 0.01f, MidBassEnergy: 0.04f,
                    FastEnvelope: 0.05f, SlowFloor: 0.005f, TransientRatio: 5f,
                    GateOpen: true, GateGain: 1f, MenuAttenuation: 1f, 0.5f, 0.5f, 0.5f, 0.5f);
                guard.Evaluate(in lightSwing, leftTriggerPos: 180, rightTriggerPos: 0, 0, 0, nowMs: t);
            }
            Assert.Equal(ApexFluxWeaponClass.Heavy, guard.CurrentWeaponClass);

            // Alt-Tab / pause teardown preserves the manually selected Heavy weapon and lock.
            guard.Reset(preserveActiveWeapon: true);
            Assert.Equal(ApexFluxWeaponClass.Heavy, guard.CurrentWeaponClass);

            // Next in-game Weapon Swap Rule advances cleanly from Heavy -> Light and unlocks auto-verification.
            guard.NotifyWeaponSwap();
            Assert.Equal(ApexFluxWeaponClass.Light, guard.CurrentWeaponClass);
        }

        [Fact]
        public void RevisionTagParsingAndVersionTextSupportDashRevisionAndRejectRc()
        {
            Assert.Equal("6.1.4-r1", PadForge.Services.BuildIdentity.VersionText(new Version(6, 1, 4, 1)));
            Assert.Equal("6.1.4", PadForge.Services.BuildIdentity.VersionText(new Version(6, 1, 4, 0)));

            var r1 = PadForge.Services.UpdateService.ParseTag("v6.1.4-r1");
            var r2 = PadForge.Services.UpdateService.ParseTag("v6.1.4-r2");
            var dotBridge = PadForge.Services.UpdateService.ParseTag("v6.1.4.1");
            Assert.NotNull(r1);
            Assert.NotNull(r2);
            Assert.NotNull(dotBridge);
            Assert.True(PadForge.Services.UpdateService.CompareVersions(r2, r1) > 0);
            Assert.True(PadForge.Services.UpdateService.CompareVersions(r1, new Version(6, 1, 4, 0)) > 0);
            Assert.Equal(0, PadForge.Services.UpdateService.CompareVersions(r1, dotBridge));
            Assert.Null(PadForge.Services.UpdateService.ParseTag("v6.1.4-rc1"));
        }

        [Fact]
        public void RacingPedalSchemeProvidesProgressiveThrottleAndSkidAbsBrake()
        {
            var guard = new ApexFluxServoGuard(new ApexFluxServoGuardConfig
            {
                EngineMode = ApexFluxTriggerEngineMode.CombatAwareRamp,
                TriggerScheme = ApexFluxTriggerScheme.RacingL2BrakeR2Throttle,
                PullDeadzone = 0.08f,
                MaxTriggerForce = 1.0f,
                MaxRateHz = 50f,
            });

            var calmBrake = new AudioHapticDspFrame(
                1000, SubBassEnergy: 0.01f, MidBassEnergy: 0.01f,
                FastEnvelope: 0.01f, SlowFloor: 0.008f, TransientRatio: 1.0f,
                GateOpen: false, GateGain: 0f, MenuAttenuation: 1f, 0.05f, 0.05f, 0.05f, 0.05f,
                ChargeAirFastEnv: 0.004f, ChargeAirSlowFloor: 0.004f);

            var out1 = guard.Evaluate(in calmBrake, leftTriggerPos: 200, rightTriggerPos: 180, 0, 0, nowMs: 1000);
            Assert.NotNull(out1.LeftTriggerToEmit);
            Assert.Equal(FlydigiTriggerMode.Race, out1.LeftTriggerToEmit.Value.Mode);
            Assert.NotNull(out1.RightTriggerToEmit);
            Assert.Equal(FlydigiTriggerMode.Race, out1.RightTriggerToEmit.Value.Mode);

            // Deep brake with tire-skid high-band spike engages ABS Rattle on L2 while R2 throttle stays Race.
            var skidBrake = new AudioHapticDspFrame(
                1100, SubBassEnergy: 0.1f, MidBassEnergy: 0.1f,
                FastEnvelope: 0.05f, SlowFloor: 0.008f, TransientRatio: 5.0f,
                GateOpen: true, GateGain: 1f, MenuAttenuation: 1f, 0.3f, 0.3f, 0.6f, 0.6f,
                ChargeAirFastEnv: 0.050f, ChargeAirSlowFloor: 0.005f);

            var out2 = guard.Evaluate(in skidBrake, leftTriggerPos: 210, rightTriggerPos: 180, 0, 0, nowMs: 1100);
            Assert.NotNull(out2.LeftTriggerToEmit);
            Assert.Equal(FlydigiTriggerMode.Rattle, out2.LeftTriggerToEmit.Value.Mode);
        }

        [Fact]
        public void BowInMeleeLoadoutResolvesShooterSchemeAndPreservesManualLockAcrossHoldRelease()
        {
            var profile = new ApexFluxGameWeaponProfile { PresetId = "test:bow-override" };
            profile.EnsureLibraryInitialized();

            var hw = new ApexFluxNamedWeaponProfile { Id = "u-hw", Name = "Greatsword", Category = ApexFluxWeaponClass.Heavy };
            hw.Data.LightAttack = new ApexFluxMoveSignature { IsCalibrated = true, PassCount = 1, SubBassShare = 0.6f };
            var bow = new ApexFluxNamedWeaponProfile { Id = "u-bow", Name = "Longbow", Category = ApexFluxWeaponClass.BowCrossbow };
            bow.Data.TriggerSchemeMode = ApexFluxWeaponTriggerSchemeMode.AutoByCategoryAndGame;
            bow.Data.LightAttack = new ApexFluxMoveSignature { IsCalibrated = true, PassCount = 1, SubBassShare = 0.3f };
            profile.NamedWeapons.Add(hw);
            profile.NamedWeapons.Add(bow);

            var l = profile.GetActiveLoadout();
            l.WeaponIds.Clear();
            l.WeaponIds.Add(hw.Id);
            l.WeaponIds.Add(bow.Id);
            profile.SyncActiveLoadoutToSlots();

            ApexFluxWeaponClassProfile.ResolveEffectiveScheme(
                profile.GetWeapon(ApexFluxWeaponClass.BowCrossbow),
                ApexFluxTriggerScheme.MeleeL2LightR2Heavy,
                ApexFluxSingleTriggerRole.LightAttack,
                ApexFluxSingleTriggerRole.HeavyAttack,
                out var resolvedBowScheme, out _, out _);
            Assert.Equal(ApexFluxTriggerScheme.ShooterL2AimR2Fire, resolvedBowScheme);

            var guard = new ApexFluxServoGuard(new ApexFluxServoGuardConfig
            {
                EngineMode = ApexFluxTriggerEngineMode.CombatAwareRamp,
                TriggerScheme = ApexFluxTriggerScheme.MeleeL2LightR2Heavy,
                WeaponProfile = profile,
            });

            // Manually cycle to Heavy -> locks out auto-correction
            guard.SetActiveWeaponFromCycle(ApexFluxWeaponClass.Heavy, lockAgainstAutoCorrection: true);
            guard.EnterTemporaryWeapon(ApexFluxWeaponClass.BowCrossbow);
            Assert.Equal(ApexFluxWeaponClass.BowCrossbow, guard.CurrentWeaponClass);

            guard.ExitTemporaryWeapon();
            Assert.Equal(ApexFluxWeaponClass.Heavy, guard.CurrentWeaponClass);

            // Feed Light-sounding swings; manual lock must STILL hold after returning from temporary Bow shot!
            for (int i = 0; i < 8; i++)
            {
                long t = 1000 + i * 250L;
                var lightSwing = new AudioHapticDspFrame(
                    t, SubBassEnergy: 0.01f, MidBassEnergy: 0.04f,
                    FastEnvelope: 0.05f, SlowFloor: 0.005f, TransientRatio: 5f,
                    GateOpen: true, GateGain: 1f, MenuAttenuation: 1f, 0.5f, 0.5f, 0.5f, 0.5f);
                guard.Evaluate(in lightSwing, leftTriggerPos: 180, rightTriggerPos: 0, 0, 0, nowMs: t);
            }
            Assert.Equal(ApexFluxWeaponClass.Heavy, guard.CurrentWeaponClass);
        }

        [Fact]
        public void TempProfilesPersistForThreeDaysAndPruneAfterExpiry()
        {
            var profile = new ApexFluxGameWeaponProfile { PresetId = "test:temp-disk" };
            profile.EnsureLibraryInitialized();

            DateTime createdUtc = DateTime.UtcNow.AddDays(-1);
            var tempWeapon = new ApexFluxNamedWeaponProfile
            {
                Id = "temp-w1",
                Name = ApexFluxGameWeaponProfile.FormatTempWeaponName("Light Weapon (Base)", new DateTime(2026, 12, 25, 11, 30, 0)),
                Category = ApexFluxWeaponClass.Light,
                IsTemporary = true,
                TempCreatedUtc = createdUtc,
            };
            var tempLoadout = new ApexFluxWeaponLoadout
            {
                Id = "temp-l1",
                CustomName = ApexFluxGameWeaponProfile.FormatTempLoadoutName(new DateTime(2026, 12, 25, 11, 30, 0)),
                IsTemporary = true,
                TempCreatedUtc = createdUtc,
                WeaponIds = { tempWeapon.Id },
            };
            profile.NamedWeapons.Add(tempWeapon);
            profile.Loadouts.Add(tempLoadout);
            profile.ActiveLoadoutId = tempLoadout.Id;

            Assert.Equal("Light Weapon (Temp 12-25 11:30)", tempWeapon.Name);
            Assert.Equal("Snowparting (Copy)", ApexFluxGameWeaponProfile.FormatCopyName("Snowparting", new[] { "Snowparting" }));
            Assert.Equal("Snowparting (Copy 2)", ApexFluxGameWeaponProfile.FormatCopyName("Snowparting", new[] { "Snowparting", "Snowparting (Copy)" }));

            // Unexpired (< 3 days) Temp items survive CreateDiskSnapshot for crash/restart recovery!
            var disk = ApexFluxGameWeaponProfile.CreateDiskSnapshot(profile);
            Assert.Contains(disk.NamedWeapons, w => w.Id == tempWeapon.Id);
            Assert.Contains(disk.Loadouts, l => l.Id == tempLoadout.Id);

            // Granular expiry countdown formatting
            DateTime now = new(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc);
            Assert.Equal("2 days", ApexFluxGameWeaponProfile.FormatTempExpiryCountdown(now.AddHours(-30), now));
            Assert.Equal("6 hours", ApexFluxGameWeaponProfile.FormatTempExpiryCountdown(now.AddHours(-66), now));
            Assert.Equal("15 minutes", ApexFluxGameWeaponProfile.FormatTempExpiryCountdown(now.AddDays(-3).AddMinutes(15), now));
            Assert.Equal("30 seconds", ApexFluxGameWeaponProfile.FormatTempExpiryCountdown(now.AddDays(-3).AddSeconds(30), now));

            // Expired (>= 3 days) Temp items are pruned cleanly
            Assert.True(disk.PruneExpiredTempItems(createdUtc.AddDays(3).AddMinutes(1)));
            Assert.DoesNotContain(disk.NamedWeapons, w => w.Id == tempWeapon.Id);
            Assert.DoesNotContain(disk.Loadouts, l => l.Id == tempLoadout.Id);
        }

        [Fact]
        public void SequentialWeaponCalibratorWaitsForConfirmSupportsBackStepAndEarlySave()
        {
            var profile = new ApexFluxGameWeaponProfile { PresetId = "test:seq-cal" };
            profile.EnsureLibraryInitialized();

            var w1 = new ApexFluxNamedWeaponProfile
            {
                Id = "seq-lw",
                Name = "Light Temp",
                Category = ApexFluxWeaponClass.Light,
                IsTemporary = true,
                BaseTemplateId = "base-lw",
            };
            var w2 = new ApexFluxNamedWeaponProfile
            {
                Id = "seq-hw",
                Name = "Heavy Temp",
                Category = ApexFluxWeaponClass.Heavy,
                IsTemporary = true,
                BaseTemplateId = "base-hw",
            };
            profile.NamedWeapons.Add(w1);
            profile.NamedWeapons.Add(w2);

            var cal = new ApexFluxWeaponCalibrator();
            cal.StartSequentialLoadoutWizard(profile, new[] { w1.Id, w2.Id }, nowMs: 1000);
            Assert.Equal(ApexFluxWeaponCalPhase.ReadyForWeapon, cal.CurrentPhase);

            // Start Weapon 1 -> LightAttack comes first
            cal.SaveCurrentStepAndAdvance(1100, out _, out _);
            Assert.Equal(ApexFluxWeaponCalPhase.RecordingMove, cal.CurrentPhase);
            Assert.Equal(ApexFluxWeaponMoveKind.LightAttack, cal.GetStatus("R1", "L1").CurrentMove);

            // Tap Mode -> enters PendingModeOverride (None) with NO auto-countdown; wait for Confirm
            Assert.True(cal.TriggerContextModeAction(1200, out _));
            Assert.Equal(ApexFluxWeaponCalPhase.PendingModeOverride, cal.CurrentPhase);
            Assert.False(cal.TickTimers(20000, out _, out _, out _));
            Assert.Equal(ApexFluxWeaponCalPhase.PendingModeOverride, cal.CurrentPhase);

            // Explicit Save advances cleanly to LightCharged!
            cal.SaveCurrentStepAndAdvance(20100, out _, out _);
            Assert.Equal(ApexFluxWeaponMoveKind.LightCharged, cal.GetStatus("R1", "L1").CurrentMove);

            // Step Back returns to LightAttack, then Save advances back to LightCharged
            Assert.True(cal.StepBack(20200, forceDiscard: false, out _, out _));
            Assert.Equal(ApexFluxWeaponMoveKind.LightAttack, cal.GetStatus("R1", "L1").CurrentMove);
            cal.SaveCurrentStepAndAdvance(20300, out _, out _);

            // Record one charged pull on LightCharged -> Save enters ReviewChargedType -> Mode flips AutoExec/HoldRel -> explicit Save advances to HeavyAttack
            cal.RecordTriggerState(200, 0, 21000);
            cal.RecordFrame(MakeDsp(trigTension: 0.4f, gateGain: 1f) with { TimestampMs = 21400 }, out _, out _, out _);
            cal.RecordTriggerState(0, 0, 21900);
            cal.RecordFrame(MakeDsp(trigTension: 0.7f, gateGain: 1f) with { TimestampMs = 22000 }, out _, out _, out _);
            cal.SaveCurrentStepAndAdvance(23000, out _, out bool hadCharged);
            Assert.True(hadCharged);
            Assert.Equal(ApexFluxWeaponCalPhase.ReviewChargedType, cal.CurrentPhase);
            Assert.True(cal.GetStatus("R1", "L1").IsAutoDetectedChargeType);

            var initialType = cal.GetStatus("R1", "L1").DetectedChargeReleaseType;
            Assert.True(cal.TriggerContextModeAction(23500, out _));
            var flippedType = cal.GetStatus("R1", "L1").DetectedChargeReleaseType;
            Assert.NotEqual(initialType, flippedType);
            Assert.False(cal.GetStatus("R1", "L1").IsAutoDetectedChargeType);
            Assert.False(cal.TickTimers(40000, out _, out _, out _)); // No auto-expiry!

            // Confirm ReviewChargedType advances to HeavyAttack
            cal.SaveCurrentStepAndAdvance(40100, out _, out _);
            Assert.Equal(ApexFluxWeaponMoveKind.HeavyAttack, cal.GetStatus("R1", "L1").CurrentMove);

            // Save & Exit Early preserves completed W1 edits and leaves HA/HCA/Plunge/W2 untouched!
            Assert.True(cal.SaveAndExitEarly(40200, out var finalSaved));
            Assert.NotNull(finalSaved);
            var savedW1 = finalSaved.FindNamedWeapon(w1.Id);
            Assert.NotNull(savedW1);
            Assert.True(savedW1.Data.LightAttack.IsDisabled);
            Assert.Equal(flippedType, savedW1.Data.LightCharged.ReleaseType);
        }

        [Fact]
        public void ToggleTargetWeaponPreservesManualOverrideLockAndBalancedDefaultsUseHybridLoadout()
        {
            var starters = ApexFluxPresets.GetDefaultLoadoutBaseTemplateIds("genre:balanced", ApexFluxGenre.Balanced);
            Assert.Equal(new[] { "base-lw", "base-bow" }, starters);

            var profile = new ApexFluxGameWeaponProfile { PresetId = "test:toggle-lock" };
            profile.EnsureLibraryInitialized();

            var lw = new ApexFluxNamedWeaponProfile { Id = "t-lw", Name = "Light", Category = ApexFluxWeaponClass.Light };
            lw.Data.LightAttack = new ApexFluxMoveSignature { IsCalibrated = true, SubBassShare = 0.20f, AirBandRatio = 0.45f, PeakFastEnv = 0.05f, PassCount = 1 };
            var hw = new ApexFluxNamedWeaponProfile { Id = "t-hw", Name = "Heavy", Category = ApexFluxWeaponClass.Heavy };
            hw.Data.LightAttack = new ApexFluxMoveSignature { IsCalibrated = true, SubBassShare = 0.65f, AirBandRatio = 0.20f, PeakFastEnv = 0.08f, PassCount = 1 };
            profile.NamedWeapons.Add(lw);
            profile.NamedWeapons.Add(hw);

            var l = profile.GetActiveLoadout();
            l.WeaponIds.Clear();
            l.WeaponIds.Add(lw.Id);
            l.WeaponIds.Add(hw.Id);
            profile.SyncActiveLoadoutToSlots();

            var guard = new ApexFluxServoGuard(new ApexFluxServoGuardConfig
            {
                EngineMode = ApexFluxTriggerEngineMode.CombatAwareRamp,
                TriggerScheme = ApexFluxTriggerScheme.MeleeL2LightR2Heavy,
                WeaponProfile = profile,
            });

            guard.SetActiveWeaponFromCycle(ApexFluxWeaponClass.Heavy, lockAgainstAutoCorrection: true);
            guard.ToggleTargetWeapon(ApexFluxWeaponClass.BowCrossbow);
            Assert.Equal(ApexFluxWeaponClass.BowCrossbow, guard.CurrentWeaponClass);

            guard.ToggleTargetWeapon(ApexFluxWeaponClass.BowCrossbow);
            Assert.Equal(ApexFluxWeaponClass.Heavy, guard.CurrentWeaponClass);

            // Feed Light-sounding swings -> manual lock restored cleanly on toggle back!
            for (int i = 0; i < 8; i++)
            {
                long t = 1000 + i * 250L;
                var lightSwing = new AudioHapticDspFrame(
                    t, SubBassEnergy: 0.01f, MidBassEnergy: 0.04f,
                    FastEnvelope: 0.05f, SlowFloor: 0.005f, TransientRatio: 5f,
                    GateOpen: true, GateGain: 1f, MenuAttenuation: 1f, 0.5f, 0.5f, 0.5f, 0.5f);
                guard.Evaluate(in lightSwing, leftTriggerPos: 180, rightTriggerPos: 0, 0, 0, nowMs: t);
            }
            Assert.Equal(ApexFluxWeaponClass.Heavy, guard.CurrentWeaponClass);
        }

        [Fact]
        public void WeaponProfileCommitWithUndoRestoresPreviousSnapshot()
        {
            var weapon = new ApexFluxNamedWeaponProfile
            {
                Id = "undo-w",
                Name = "Test Blade",
                Category = ApexFluxWeaponClass.Light,
                Data = new ApexFluxWeaponClassProfile
                {
                    WeaponClass = ApexFluxWeaponClass.Light,
                    LightAttack = new ApexFluxMoveSignature { IsCalibrated = true, DurationMs = 150f, PassCount = 1 },
                },
            };

            // First calibration: OG (150ms) -> new1 (240ms)
            weapon.CommitCalibrationWithUndo(new ApexFluxWeaponClassProfile
            {
                LightAttack = new ApexFluxMoveSignature { IsCalibrated = true, DurationMs = 240f, PassCount = 1 },
            });
            Assert.Equal(240f, weapon.Data.LightAttack.DurationMs);
            Assert.Equal(150f, weapon.PreviousData.LightAttack.DurationMs);

            // Second calibration: new1 (240ms) becomes OG -> new2 (310ms)
            weapon.CommitCalibrationWithUndo(new ApexFluxWeaponClassProfile
            {
                LightAttack = new ApexFluxMoveSignature { IsCalibrated = true, DurationMs = 310f, PassCount = 1 },
            });
            Assert.Equal(310f, weapon.Data.LightAttack.DurationMs);
            Assert.Equal(240f, weapon.PreviousData.LightAttack.DurationMs);

            // Undo restores new1 (240ms) and clears single-step PreviousData
            Assert.True(weapon.TryUndoLastCalibration());
            Assert.Equal(240f, weapon.Data.LightAttack.DurationMs);
            Assert.Null(weapon.PreviousData);
            Assert.False(weapon.TryUndoLastCalibration());
        }

        [Fact]
        public void EnsureLibraryInitializedPrunesOrphanedWeaponIdsFromLoadouts()
        {
            var profile = new ApexFluxGameWeaponProfile { PresetId = "test:prune-phantom" };
            var l = new ApexFluxWeaponLoadout
            {
                Id = "custom-loadout",
                WeaponIds = new System.Collections.Generic.List<string> { "82f84703", "base-lw", "deadbeef" },
            };
            profile.Loadouts.Add(l);
            profile.ActiveLoadoutId = l.Id;

            profile.EnsureLibraryInitialized();

            Assert.DoesNotContain("82f84703", l.WeaponIds);
            Assert.DoesNotContain("deadbeef", l.WeaponIds);
            Assert.Single(l.WeaponIds);
            Assert.Equal("base-lw", l.WeaponIds[0]);
        }

        [Fact]
        public void DynamicThemeServiceResolvesKnownSteamAndEpicAppIdsSafely()
        {
            Assert.True(PadForge.Common.Themes.ApexFluxDynamicThemeService.TryResolveKnownSteamAppId("game:rocket-league", null, out int rlId));
            Assert.Equal(252950, rlId);
            Assert.True(PadForge.Common.Themes.ApexFluxDynamicThemeService.TryResolveKnownSteamAppId(null, "Rocket League", out int rlByName));
            Assert.Equal(252950, rlByName);
            Assert.True(PadForge.Common.Themes.ApexFluxDynamicThemeService.TryResolveKnownSteamAppId("game:cyberpunk-2077", null, out int cpId));
            Assert.Equal(1091500, cpId);

            var byQuery = PadForge.Common.Themes.ApexFluxDynamicThemeService.SearchKnownGames("rocket league");
            Assert.Contains(byQuery, g => g.AppId == 252950 && g.Name == "Rocket League");
            var byAppId = PadForge.Common.Themes.ApexFluxDynamicThemeService.SearchKnownGames("252950");
            Assert.Contains(byAppId, g => g.AppId == 252950);
        }

        [Fact]
        public void SwapComboCapturerIgnoresBackPaddlesWhenRequested()
        {
            var cap = new ApexFluxControllerComboCapturer();
            cap.BeginCapture();

            var paddleOnly = new PadForge.Engine.CustomInputState();
            paddleOnly.Buttons[12] = true; // Paddle R1
            Assert.False(cap.TryFeed(paddleOnly, out _, ignoreBackPaddles: true));
            var empty = new PadForge.Engine.CustomInputState();
            Assert.False(cap.TryFeed(empty, out _, ignoreBackPaddles: true));

            var l1PlusA = new PadForge.Engine.CustomInputState();
            l1PlusA.Buttons[4] = true; // L1
            l1PlusA.Buttons[0] = true; // A / Cross
            l1PlusA.Buttons[12] = true; // Ignored Paddle R1
            Assert.False(cap.TryFeed(l1PlusA, out _, ignoreBackPaddles: true));
            Assert.True(cap.TryFeed(empty, out string combo, ignoreBackPaddles: true));
            Assert.Equal("L1 + A / Cross", combo);
        }
    }
}
