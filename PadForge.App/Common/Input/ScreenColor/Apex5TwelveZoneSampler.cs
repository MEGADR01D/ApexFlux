using System;
using System.Collections.Generic;
using PadForge.Common.Input.Peripherals;
using PadForge.Engine.ApexFlux;
using PadForge.ViewModels;

namespace PadForge.Common.Input.ScreenColor
{
    /// <summary>
    /// Single-frame 12-zone screen mirroring sampler for the Flydigi Apex 5.
    /// Samples 12 normalised rectangles from one captured <see cref="ScreenFrame"/>,
    /// applies saturation/brightness/smoothing per zone, routes through
    /// <see cref="Apex5RgbZoneMapping.ZoneToLedIndex"/>, and handles the LED blink helper.
    /// </summary>
    internal static class Apex5TwelveZoneSampler
    {
        private sealed class SamplerState
        {
            public ScreenFrame LastFrame;
            public string LastLayout;
            public Apex5RgbZoneMapping Mapping = Apex5RgbZoneMapping.CreateDefault();
            public readonly int[] Targets = new int[Apex5RgbZoneMapping.LedCount];
            public readonly float[] SmoothRgb = new float[Apex5RgbZoneMapping.LedCount * 3];
            public bool Seeded;
            public long LastMs;
        }

        private static readonly object s_gate = new();
        private static readonly Dictionary<string, SamplerState> s_states = new(StringComparer.OrdinalIgnoreCase);

        private static int s_identifyLed = -1;
        private static long s_identifyUntilMs;

        /// <summary>
        /// Briefly lights ONLY physical LED <paramref name="ledIndex"/> (0..11) pure white
        /// for <paramref name="durationMs"/> so the user can visually verify physical LED order.
        /// </summary>
        internal static void TriggerIdentifyLed(int ledIndex, long nowMs, long durationMs = 700)
        {
            if (ledIndex < 0 || ledIndex >= Apex5RgbZoneMapping.LedCount) return;
            lock (s_gate)
            {
                s_identifyLed = ledIndex;
                s_identifyUntilMs = nowMs + Math.Clamp(durationMs, 200, 3000);
            }
        }

        internal static void ClearIdentifyLed()
        {
            lock (s_gate)
            {
                s_identifyLed = -1;
                s_identifyUntilMs = 0;
            }
        }

        /// <summary>
        /// Returns an unconditional LED-identification blink frame when the user clicked
        /// an Identify Physical LED button (0..11), bypassing game lightbar / mode gates.
        /// </summary>
        internal static KeyFrame TryGetIdentifyFrame(long nowMs)
        {
            lock (s_gate)
            {
                if (s_identifyLed >= 0 && nowMs < s_identifyUntilMs)
                {
                    var blink = new Dictionary<int, int>(Apex5RgbZoneMapping.LedCount);
                    for (int led = 0; led < Apex5RgbZoneMapping.LedCount; led++)
                        blink[led] = led == s_identifyLed ? 0xFFFFFF : 0x000000;
                    return new KeyFrame(null, null, blink, 0x000000);
                }
                s_identifyLed = -1;
                return null;
            }
        }

        /// <summary>
        /// Copies the latest 12 physical LED colours (0..11, 0xRRGGBB) into <paramref name="destRgb12"/>
        /// for subtle live UI tinting in <see cref="PadForge.Controls.Apex5ZoneMapEditor"/>.
        /// </summary>
        internal static bool TryCopyLatestColors(string displayKey, int[] destRgb12)
        {
            if (destRgb12 == null || destRgb12.Length < Apex5RgbZoneMapping.LedCount)
                return false;

            lock (s_gate)
            {
                if (s_identifyLed >= 0 && Environment.TickCount64 < s_identifyUntilMs)
                {
                    for (int led = 0; led < Apex5RgbZoneMapping.LedCount; led++)
                        destRgb12[led] = led == s_identifyLed ? 0xFFFFFF : 0x181820;
                    return true;
                }

                SamplerState state = null;
                string key = displayKey ?? string.Empty;
                if (!s_states.TryGetValue(key, out state) || !state.Seeded)
                {
                    state = null;
                    foreach (var s in s_states.Values)
                    {
                        if (s.Seeded) { state = s; break; }
                    }
                }

                if (state == null) return false;

                for (int led = 0; led < Apex5RgbZoneMapping.LedCount; led++)
                {
                    int r = Math.Clamp((int)MathF.Round(state.SmoothRgb[led * 3]), 0, 255);
                    int g = Math.Clamp((int)MathF.Round(state.SmoothRgb[led * 3 + 1]), 0, 255);
                    int b = Math.Clamp((int)MathF.Round(state.SmoothRgb[led * 3 + 2]), 0, 255);
                    destRgb12[led] = (r << 16) | (g << 8) | b;
                }
                return true;
            }
        }

        /// <summary>
        /// Produces a <see cref="KeyFrame"/> whose <see cref="KeyFrame.Lights"/> maps each
        /// Apex 5 physical LED index (0..11) to its sampled 0xRRGGBB colour.
        /// </summary>
        internal static KeyFrame FrameFor(DeviceSlotConfig cfg, long nowMs)
        {
            var identify = TryGetIdentifyFrame(nowMs);
            if (identify != null) return identify;

            var frame = ScreenColorSource.LatestFrameFor(cfg.ScreenColorDisplay);
            if (frame == null) return null;

            string key = cfg.ScreenColorDisplay ?? string.Empty;
            lock (s_gate)
            {
                if (!s_states.TryGetValue(key, out var state))
                    s_states[key] = state = new SamplerState { LastMs = nowMs };

                string layout = cfg.Apex5Custom12ZoneLayout ?? string.Empty;
                if (!string.Equals(state.LastLayout, layout, StringComparison.Ordinal))
                {
                    state.LastLayout = layout;
                    state.Mapping = Apex5RgbZoneMapping.ParseOrDefault(layout);
                }

                if (!ReferenceEquals(frame, state.LastFrame))
                {
                    state.LastFrame = frame;
                    SampleFrameIntoTargets(
                        frame,
                        state.Mapping,
                        cfg.ScreenColorMethod,
                        cfg.ScreenColorSaturation,
                        cfg.ScreenColorBrightness,
                        state.Targets);

                    if (!state.Seeded)
                    {
                        state.Seeded = true;
                        for (int i = 0; i < Apex5RgbZoneMapping.LedCount; i++)
                        {
                            int t = state.Targets[i];
                            state.SmoothRgb[i * 3] = (t >> 16) & 0xFF;
                            state.SmoothRgb[i * 3 + 1] = (t >> 8) & 0xFF;
                            state.SmoothRgb[i * 3 + 2] = t & 0xFF;
                        }
                    }
                }

                float step = ScreenColorMath.SmoothingStep(nowMs - state.LastMs, cfg.ScreenColorSmoothing);
                state.LastMs = nowMs;

                var lights = new Dictionary<int, int>(Apex5RgbZoneMapping.LedCount);
                for (int led = 0; led < Apex5RgbZoneMapping.LedCount; led++)
                {
                    int target = state.Targets[led];
                    float r = state.SmoothRgb[led * 3] + (((target >> 16) & 0xFF) - state.SmoothRgb[led * 3]) * step;
                    float g = state.SmoothRgb[led * 3 + 1] + (((target >> 8) & 0xFF) - state.SmoothRgb[led * 3 + 1]) * step;
                    float b = state.SmoothRgb[led * 3 + 2] + ((target & 0xFF) - state.SmoothRgb[led * 3 + 2]) * step;
                    state.SmoothRgb[led * 3] = r;
                    state.SmoothRgb[led * 3 + 1] = g;
                    state.SmoothRgb[led * 3 + 2] = b;

                    int rgb = (Math.Clamp((int)MathF.Round(r), 0, 255) << 16)
                            | (Math.Clamp((int)MathF.Round(g), 0, 255) << 8)
                            | Math.Clamp((int)MathF.Round(b), 0, 255);
                    lights[led] = rgb;
                }

                return new KeyFrame(null, null, lights, null);
            }
        }

        /// <summary>
        /// Pure single-frame 12-zone sampler (exposed internally for deterministic unit tests).
        /// </summary>
        internal static void SampleFrameIntoTargets(
            ScreenFrame frame,
            Apex5RgbZoneMapping mapping,
            ScreenColorMethod method,
            int saturation,
            int brightness,
            int[] outLedTargets)
        {
            for (int z = 0; z < Apex5RgbZoneMapping.LedCount; z++)
            {
                var zr = mapping.Zones[z];
                var rect = new ScreenRect(zr.ClampedX, zr.ClampedY, zr.Right, zr.Bottom);
                int raw = method == ScreenColorMethod.Average
                    ? ScreenColorMath.Average(frame, in rect)
                    : ScreenColorMath.MostCommon(frame, in rect);
                int processed = ScreenColorMath.Dim(ScreenColorMath.Saturate(raw, saturation), brightness);
                int ledIndex = Math.Clamp(mapping.ZoneToLedIndex[z], 0, Apex5RgbZoneMapping.LedCount - 1);
                outLedTargets[ledIndex] = processed;
            }
        }
    }
}
