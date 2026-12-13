using System;
using System.IO;
using PadForge.Common.Input.ApexFlux;
using PadForge.Engine.ApexFlux;
using Xunit;

namespace PadForge.Tests
{
    public sealed class ApexFluxAudioDspTests
    {
        private const int SampleRate = 48000;
        private const int Channels = 2;
        private const int BlockFrames = 480; // 10 ms blocks at 48 kHz

        private static float[] GenerateSineBlock(float freqHz, float amplitude, int blockIndex)
        {
            var buf = new float[BlockFrames * Channels];
            double phaseStep = 2.0 * Math.PI * freqHz / SampleRate;
            long startSample = (long)blockIndex * BlockFrames;
            for (int f = 0; f < BlockFrames; f++)
            {
                float s = (float)(Math.Sin((startSample + f) * phaseStep) * amplitude);
                buf[f * 2] = s;
                buf[f * 2 + 1] = s;
            }
            return buf;
        }

        [Fact]
        public void ContinuousBackgroundMusicAdaptsSlowFloorAndClosesGate()
        {
            var dsp = new AudioHapticDspEngine(new AudioHapticDspConfig(), SampleRate);
            AudioHapticDspFrame last = default;

            // Feed 2.5 seconds of steady 80 Hz continuous bass bed (music/ambience).
            for (int i = 0; i < 250; i++)
            {
                var block = GenerateSineBlock(80f, 0.25f, i);
                last = dsp.ProcessInterleavedFloat(block, Channels, SampleRate, i * 10L);
            }

            // Slow adaptive floor has caught up to fast envelope -> ratio ~1.0 -> gate closed.
            Assert.False(last.GateOpen);
            Assert.True(last.SlowFloor > 0.10f);
            Assert.True(last.TransientRatio < 1.25f);
            Assert.True(last.LeftGripTarget < 0.05f);
        }

        [Fact]
        public void VoiceDialogueAndUiChimesAreAttenuatedAndNeverOpenGate()
        {
            var dsp = new AudioHapticDspEngine(new AudioHapticDspConfig(), SampleRate);

            // 1 kHz dialogue burst (350 Hz - 3.5 kHz band) and 6 kHz UI chime (>4 kHz).
            for (int i = 0; i < 40; i++)
            {
                var voice = GenerateSineBlock(1000f, 0.6f, i);
                var frame = dsp.ProcessInterleavedFloat(voice, Channels, SampleRate, i * 10L);
                Assert.False(frame.GateOpen);
                Assert.Equal(0f, frame.LeftGripTarget);
                Assert.Equal(0f, frame.RightGripTarget);
            }

            for (int i = 40; i < 80; i++)
            {
                var chime = GenerateSineBlock(6000f, 0.6f, i);
                var frame = dsp.ProcessInterleavedFloat(chime, Channels, SampleRate, i * 10L);
                Assert.False(frame.GateOpen);
                Assert.Equal(0f, frame.LeftGripTarget);
                Assert.Equal(0f, frame.RightGripTarget);
            }
        }

        [Fact]
        public void SubBassExplosionOpensGateAndDrivesHeavyLeftGripMoreThanRight()
        {
            var dsp = new AudioHapticDspEngine(new AudioHapticDspConfig(), SampleRate);

            // 1 second of quiet ambience to settle slow floor.
            for (int i = 0; i < 100; i++)
                dsp.ProcessInterleavedFloat(GenerateSineBlock(90f, 0.02f, i), Channels, SampleRate, i * 10L);

            // Sudden 60 Hz explosion transient (50 ms burst).
            AudioHapticDspFrame peak = default;
            for (int i = 100; i < 105; i++)
                peak = dsp.ProcessInterleavedFloat(GenerateSineBlock(60f, 0.8f, i), Channels, SampleRate, i * 10L);

            Assert.True(peak.GateOpen);
            Assert.True(peak.SubBassEnergy > peak.MidBassEnergy * 2f);
            Assert.True(peak.LeftGripTarget > peak.RightGripTarget);
            Assert.True(peak.TriggerTensionTarget > 0.2f);
        }

        [Fact]
        public void MidBassGunshotOpensGateAndDrivesRightGripAndRattleMoreThanSubBass()
        {
            var dsp = new AudioHapticDspEngine(new AudioHapticDspConfig(), SampleRate);

            for (int i = 0; i < 100; i++)
                dsp.ProcessInterleavedFloat(GenerateSineBlock(90f, 0.02f, i), Channels, SampleRate, i * 10L);

            // Sudden 230 Hz gunshot/parry transient.
            AudioHapticDspFrame peak = default;
            for (int i = 100; i < 105; i++)
                peak = dsp.ProcessInterleavedFloat(GenerateSineBlock(230f, 0.8f, i), Channels, SampleRate, i * 10L);

            Assert.True(peak.GateOpen);
            Assert.True(peak.MidBassEnergy > peak.SubBassEnergy * 2f);
            Assert.True(peak.RightGripTarget > peak.LeftGripTarget);
            Assert.True(peak.TriggerRattleTarget > 0.2f);
        }

        [Fact]
        public void SchmittMinimumHoldPreventsImmediateChatterAfterImpact()
        {
            var dsp = new AudioHapticDspEngine(new AudioHapticDspConfig { MinHoldMs = 60f }, SampleRate);
            var silence = new float[BlockFrames * Channels];

            // Trigger an impact at t = 0..20 ms.
            AudioHapticDspFrame hit = default;
            for (int i = 0; i < 3; i++)
                hit = dsp.ProcessInterleavedFloat(GenerateSineBlock(70f, 0.8f, i), Channels, SampleRate, i * 10L);
            Assert.True(hit.GateOpen);

            // 30 ms of silence after impact: still within 60 ms MinHoldMs -> stays open (no chatter).
            AudioHapticDspFrame held = default;
            for (int i = 3; i < 6; i++)
                held = dsp.ProcessInterleavedFloat(silence, Channels, SampleRate, i * 10L);
            Assert.True(held.GateOpen);

            // After hold expires and envelope decays -> gate closes cleanly.
            AudioHapticDspFrame after = default;
            for (int i = 6; i < 30; i++)
                after = dsp.ProcessInterleavedFloat(silence, Channels, SampleRate, i * 10L);
            Assert.False(after.GateOpen);
        }

        [Fact]
        public void MenuInactivityAttenuatesGainAndRestoresOnGameplayInput()
        {
            var dsp = new AudioHapticDspEngine(
                new AudioHapticDspConfig { MenuInactivityWindowMs = 3000, MenuAttenuatedGain = 0.15f, MenuRampMs = 100f },
                SampleRate);

            dsp.NotifyActiveGameplayInput(1000);
            var silence = new float[BlockFrames * Channels];

            // Active gameplay at t = 2000 ms (1 s since stick/trigger input) -> full gain (1.0).
            var active = dsp.ProcessInterleavedFloat(silence, Channels, SampleRate, 2000);
            Assert.True(active.MenuAttenuation > 0.95f);

            // Menu inactivity at t = 5000..5500 ms (>3 s without stick/trigger) -> softly attenuated.
            AudioHapticDspFrame menu = default;
            for (int i = 0; i < 50; i++)
                menu = dsp.ProcessInterleavedFloat(silence, Channels, SampleRate, 5000 + i * 10L);
            Assert.True(menu.MenuAttenuation < 0.25f);

            // Stick/trigger resumes at t = 6000 ms -> gain ramps back toward 1.0.
            dsp.NotifyActiveGameplayInput(6000);
            AudioHapticDspFrame resumed = default;
            for (int i = 0; i < 50; i++)
                resumed = dsp.ProcessInterleavedFloat(silence, Channels, SampleRate, 6000 + i * 10L);
            Assert.True(resumed.MenuAttenuation > 0.90f);
        }

        [Fact]
        public void TelemetryLoggerWritesValidCsvHeaderAndRows()
        {
            string tempCsv = Path.Combine(Path.GetTempPath(), $"apexflux_test_{Guid.NewGuid():N}.csv");
            try
            {
                using (var logger = new AudioGateTelemetryLogger(tempCsv))
                {
                    logger.SetEnabled(true);
                    var frame = new AudioHapticDspFrame(
                        TimestampMs: 1234,
                        SubBassEnergy: 0.25f,
                        MidBassEnergy: 0.12f,
                        FastEnvelope: 0.28f,
                        SlowFloor: 0.05f,
                        TransientRatio: 5.6f,
                        GateOpen: true,
                        GateGain: 1.0f,
                        MenuAttenuation: 1.0f,
                        LeftGripTarget: 0.62f,
                        RightGripTarget: 0.30f,
                        TriggerTensionTarget: 0.56f,
                        TriggerRattleTarget: 0.28f);
                    logger.Record(4242, in frame);
                }

                var lines = File.ReadAllLines(tempCsv);
                Assert.Equal(2, lines.Length);
                Assert.Equal(AudioGateTelemetryLogger.CsvHeader, lines[0]);
                Assert.StartsWith("1234,4242,", lines[1]);
                Assert.Contains(",1,", lines[1]); // gate_open == 1
            }
            finally
            {
                if (File.Exists(tempCsv)) File.Delete(tempCsv);
            }
        }
    }
}
