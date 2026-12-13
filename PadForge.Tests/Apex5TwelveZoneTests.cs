using System;
using PadForge.Common.Input.ScreenColor;
using PadForge.Engine.ApexFlux;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    public sealed class Apex5TwelveZoneTests
    {
        [Fact]
        public void MappingRoundTripsThroughSerializeAndParse()
        {
            var zones = new Apex5RgbZoneRect[Apex5RgbZoneMapping.LedCount];
            var map = new int[Apex5RgbZoneMapping.LedCount];
            for (int i = 0; i < Apex5RgbZoneMapping.LedCount; i++)
            {
                zones[i] = new Apex5RgbZoneRect(i * 0.08f, 0.1f, 0.08f, 0.2f);
                map[i] = 11 - i; // reversed physical LED routing
            }

            var original = new Apex5RgbZoneMapping(zones, map);
            string serialized = original.Serialize();
            var parsed = Apex5RgbZoneMapping.ParseOrDefault(serialized);

            for (int i = 0; i < Apex5RgbZoneMapping.LedCount; i++)
            {
                Assert.Equal(original.ZoneToLedIndex[i], parsed.ZoneToLedIndex[i]);
                Assert.InRange(MathF.Abs(original.Zones[i].ClampedX - parsed.Zones[i].ClampedX), 0f, 0.002f);
                Assert.InRange(MathF.Abs(original.Zones[i].ClampedWidth - parsed.Zones[i].ClampedWidth), 0f, 0.002f);
            }
        }

        [Fact]
        public void SingleFrameSamples12IndependentZonesAndAppliesLedRoutingPermutation()
        {
            // Build a 12x1 ScreenFrame where each column x (0..11) has a unique colour.
            var cells = new int[12];
            for (int x = 0; x < 12; x++)
                cells[x] = ((x + 1) * 20 << 16) | ((12 - x) * 15 << 8) | (x * 10);
            var frame = new ScreenFrame(12, 1, cells);

            var zones = new Apex5RgbZoneRect[12];
            var route = new int[12];
            for (int z = 0; z < 12; z++)
            {
                zones[z] = new Apex5RgbZoneRect(z / 12f, 0f, 1f / 12f, 1f);
                route[z] = (z + 5) % 12; // non-trivial zone -> LED permutation
            }

            var mapping = new Apex5RgbZoneMapping(zones, route);
            var ledTargets = new int[12];

            Apex5TwelveZoneSampler.SampleFrameIntoTargets(
                frame, mapping, ScreenColorMethod.Average, saturation: 100, brightness: 100, ledTargets);

            for (int z = 0; z < 12; z++)
            {
                int physicalLed = route[z];
                Assert.Equal(cells[z], ledTargets[physicalLed]);
            }
        }

        [Fact]
        public void IdentifyLedBlinkLightsOnlyTargetLedWhiteThenExpires()
        {
            var cfg = new DeviceSlotConfig();
            try
            {
                Apex5TwelveZoneSampler.TriggerIdentifyLed(ledIndex: 7, nowMs: 1000, durationMs: 600);
                var frame = Apex5TwelveZoneSampler.FrameFor(cfg, nowMs: 1200);
                Assert.NotNull(frame);
                Assert.Equal(12, frame.Lights.Count);
                for (int i = 0; i < 12; i++)
                    Assert.Equal(i == 7 ? 0xFFFFFF : 0x000000, frame.Lights[i]);
            }
            finally
            {
                Apex5TwelveZoneSampler.ClearIdentifyLed();
            }
        }

        [Fact]
        public void HdrScRgbWhiteLevelConvertsAccuratelyForZoneSampling()
        {
            // At 240 nits SDR white level, scRGB (3.0, 0, 0) = 240 nits red -> pure sRGB 0xFF0000.
            int sdrRed = ScreenColorMath.ScRgbToRgb(3.0f, 0f, 0f, sdrWhiteNits: 240f);
            Assert.Equal(0xFF0000, sdrRed);
        }

        [Fact]
        public void TryGetIdentifyFrameReturnsUnconditionalBlinkFrameAndExpires()
        {
            try
            {
                Apex5TwelveZoneSampler.TriggerIdentifyLed(ledIndex: 3, nowMs: 5000, durationMs: 700);
                var active = Apex5TwelveZoneSampler.TryGetIdentifyFrame(nowMs: 5200);
                Assert.NotNull(active);
                Assert.Equal(12, active.Lights.Count);
                Assert.Equal(0xFFFFFF, active.Lights[3]);
                Assert.Equal(0x000000, active.Lights[0]);

                var expired = Apex5TwelveZoneSampler.TryGetIdentifyFrame(nowMs: 5800);
                Assert.Null(expired);
            }
            finally
            {
                Apex5TwelveZoneSampler.ClearIdentifyLed();
            }
        }

        [Fact]
        public void StuckTriggerWatchdogNeverTripsWhileHeldAndAutoClearsAfterRelease()
        {
            var sides = new PadForge.Common.Input.UserEffectsDispatcher.FlydigiSides();
            byte[] bowBlock = new byte[11];
            bowBlock[0] = 0x22; // Bow resistance
            bowBlock[1] = 0x40;
            bowBlock[2] = 0x80;

            // Held for 10 seconds -> must NEVER trip.
            for (long t = 1000; t <= 11000; t += 500)
            {
                bool cleared = PadForge.Common.Input.UserEffectsDispatcher.EvaluateStuckTriggerWatchdog(
                    sides, index: 0, bowBlock, have: true, triggerPos: 180, nowMs: t, out bool tripped);
                Assert.False(cleared);
                Assert.False(tripped);
            }

            // Released at t=11500 -> starts release timer; minor parameter jitter at +1000 ms must NOT reset it.
            Assert.False(PadForge.Common.Input.UserEffectsDispatcher.EvaluateStuckTriggerWatchdog(
                sides, index: 0, bowBlock, have: true, triggerPos: 0, nowMs: 11500, out bool t1));
            Assert.False(t1);
            byte[] jitterBlock = (byte[])bowBlock.Clone();
            jitterBlock[2] = 0x81;
            Assert.False(PadForge.Common.Input.UserEffectsDispatcher.EvaluateStuckTriggerWatchdog(
                sides, index: 0, jitterBlock, have: true, triggerPos: 0, nowMs: 12500, out bool t2));
            Assert.False(t2);

            // At +1500 ms (t=13000), watchdog trips once and ForceClears.
            Assert.True(PadForge.Common.Input.UserEffectsDispatcher.EvaluateStuckTriggerWatchdog(
                sides, index: 0, jitterBlock, have: true, triggerPos: 0, nowMs: 13000, out bool t3));
            Assert.True(t3);

            // Subsequent ticks with the same stale mode remain cleared without re-tripping.
            Assert.True(PadForge.Common.Input.UserEffectsDispatcher.EvaluateStuckTriggerWatchdog(
                sides, index: 0, bowBlock, have: true, triggerPos: 0, nowMs: 13500, out bool t4));
            Assert.False(t4);

            // A new effect mode from the game immediately re-engages.
            byte[] newModeBlock = (byte[])bowBlock.Clone();
            newModeBlock[0] = 0x26;
            Assert.False(PadForge.Common.Input.UserEffectsDispatcher.EvaluateStuckTriggerWatchdog(
                sides, index: 0, newModeBlock, have: true, triggerPos: 0, nowMs: 14000, out bool t5));
            Assert.False(t5);
        }

        [Fact]
        public void DefaultLayoutMatchesVerifiedApex5PhysicalLedOrder()
        {
            var def = Apex5RgbZoneMapping.CreateDefault();
            Assert.Equal(1, def.ZoneToLedIndex[0]); // banner left -> LED 1
            Assert.Equal(0, def.ZoneToLedIndex[1]); // banner right -> LED 0
            for (int i = 2; i < 12; i++)
                Assert.Equal(i, def.ZoneToLedIndex[i]); // lightbar left-to-right -> LEDs 2..11
        }

        [Fact]
        public void SingleFrameRgbBlockSetsLoopEndZeroAndFitsInThreePackets()
        {
            var read = new byte[PadForge.Engine.Flydigi.FlydigiApexProtocol.Apex5RgbSize];
            var colors = new int[12];
            for (int i = 0; i < 12; i++)
                colors[i] = ((i + 1) * 16 << 16) | (i * 8 << 8) | (255 - i * 10);

            var block = PadForge.Engine.Flydigi.FlydigiApexProtocol.Apex5RgbBlock(
                read, colors, brightness: 85, latched: true, singleFrame: true);

            Assert.Equal(0, block[3]); // loop_start = 0
            Assert.Equal(0, block[4]); // loop_end = 0 (single frame)
            Assert.Equal(85, block[6]);
            // Last byte of LED 11 is at offset 20 + 11*3 + 2 = 55 < 3*20 = 60 bytes.
            Assert.Equal(56, PadForge.Engine.Flydigi.FlydigiApexProtocol.RgbHeader + 12 * 3);
            Assert.True(PadForge.Engine.Flydigi.FlydigiApexProtocol.Apex5SingleFramePackets * PadForge.Engine.Flydigi.FlydigiApexProtocol.Apex5RgbPacket >= 56);
            Assert.Equal((byte)(colors[11] >> 16), block[20 + 11 * 3]);
            Assert.Equal((byte)(colors[11] >> 8), block[20 + 11 * 3 + 1]);
            Assert.Equal((byte)colors[11], block[20 + 11 * 3 + 2]);
        }

        [Fact]
        public void Apex5ZonesMapsBannerLeftToZone1AndRightToZone2()
        {
            var zones = PadForge.Common.Input.Peripherals.FlydigiApexLighting.Apex5Zones();
            Assert.Equal(12, zones.Count);
            Assert.Equal(1, zones[0].Zone);
            Assert.Equal(1, zones[0].Address); // banner left -> raw LED 1
            Assert.Equal(2, zones[1].Zone);
            Assert.Equal(0, zones[1].Address); // banner right -> raw LED 0
            for (int i = 2; i < 12; i++)
            {
                Assert.Equal(i + 1, zones[i].Zone);
                Assert.Equal(i, zones[i].Address); // lightbar left-to-right
            }
        }
    }
}
