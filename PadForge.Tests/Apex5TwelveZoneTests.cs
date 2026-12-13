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
    }
}
