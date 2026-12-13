using System;
using System.Globalization;
using System.Text;

namespace PadForge.Engine.ApexFlux
{
    /// <summary>
    /// Normalised screen rectangle in [0.0, 1.0] for one of the 12 Apex 5 RGB zones.
    /// </summary>
    public readonly record struct Apex5RgbZoneRect(float X, float Y, float Width, float Height)
    {
        public float ClampedX => Math.Clamp(X, 0f, 0.99f);
        public float ClampedY => Math.Clamp(Y, 0f, 0.99f);
        public float ClampedWidth => Math.Clamp(Width, 0.01f, 1.0f - ClampedX);
        public float ClampedHeight => Math.Clamp(Height, 0.01f, 1.0f - ClampedY);
        public float Right => Math.Clamp(ClampedX + ClampedWidth, ClampedX + 0.01f, 1.0f);
        public float Bottom => Math.Clamp(ClampedY + ClampedHeight, ClampedY + 0.01f, 1.0f);
    }

    /// <summary>
    /// Custom 12-zone screen mirroring layout and explicit <c>zoneIndex -&gt; ledIndex (0..11)</c>
    /// routing table for the Flydigi Apex 5 (Phase 4).
    /// </summary>
    public sealed class Apex5RgbZoneMapping
    {
        public const int LedCount = 12;

        public Apex5RgbZoneRect[] Zones { get; }
        public int[] ZoneToLedIndex { get; }

        public Apex5RgbZoneMapping(Apex5RgbZoneRect[] zones, int[] zoneToLedIndex)
        {
            if (zones == null || zones.Length != LedCount)
                throw new ArgumentException($"Expected {LedCount} zones.", nameof(zones));
            if (zoneToLedIndex == null || zoneToLedIndex.Length != LedCount)
                throw new ArgumentException($"Expected {LedCount} LED indices.", nameof(zoneToLedIndex));

            Zones = (Apex5RgbZoneRect[])zones.Clone();
            ZoneToLedIndex = new int[LedCount];
            for (int i = 0; i < LedCount; i++)
                ZoneToLedIndex[i] = Math.Clamp(zoneToLedIndex[i], 0, LedCount - 1);
        }

        /// <summary>
        /// Default 12-zone layout matching the verified physical Flydigi Apex 5 LED order:
        /// - Zone 0 -> LED 1: top-left banner left half (top-left screen)
        /// - Zone 1 -> LED 0: top-left banner right half (top-right screen)
        /// - Zones 2..11 -> LEDs 2..11: main lightbar left-to-right (10 horizontal screen bands)
        /// Users can verify physical LED positions with the UI Blink helper and remap freely.
        /// </summary>
        public static Apex5RgbZoneMapping CreateDefault()
        {
            var zones = new Apex5RgbZoneRect[LedCount];
            var map = new int[LedCount];

            // Top-left banner/logo: physical LED 1 is left half, LED 0 is right half.
            zones[0] = new Apex5RgbZoneRect(0.0f, 0.0f, 0.5f, 0.25f);
            map[0] = 1;
            zones[1] = new Apex5RgbZoneRect(0.5f, 0.0f, 0.5f, 0.25f);
            map[1] = 0;

            // Main lightbar: physical LEDs 2..11 sweep left-to-right across 10 horizontal screen columns.
            const float colW = 0.1f;
            for (int i = 0; i < 10; i++)
            {
                zones[2 + i] = new Apex5RgbZoneRect(i * colW, 0.25f, colW, 0.75f);
                map[2 + i] = 2 + i;
            }
            return new Apex5RgbZoneMapping(zones, map);
        }

        /// <summary>
        /// Compact semicolon-separated representation for XML attribute persistence:
        /// <c>x,y,w,h:led;...</c> (12 entries).
        /// </summary>
        public string Serialize()
        {
            var inv = CultureInfo.InvariantCulture;
            var sb = new StringBuilder(256);
            for (int i = 0; i < LedCount; i++)
            {
                if (i > 0) sb.Append(';');
                var r = Zones[i];
                sb.Append(r.ClampedX.ToString("0.###", inv)).Append(',')
                  .Append(r.ClampedY.ToString("0.###", inv)).Append(',')
                  .Append(r.ClampedWidth.ToString("0.###", inv)).Append(',')
                  .Append(r.ClampedHeight.ToString("0.###", inv)).Append(':')
                  .Append(ZoneToLedIndex[i].ToString(inv));
            }
            return sb.ToString();
        }

        /// <summary>
        /// Parses a serialized layout string, falling back to <see cref="CreateDefault"/>
        /// if null, empty, or malformed.
        /// </summary>
        public static Apex5RgbZoneMapping ParseOrDefault(string serialized)
        {
            if (string.IsNullOrWhiteSpace(serialized))
                return CreateDefault();

            var parts = serialized.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length != LedCount)
                return CreateDefault();

            var zones = new Apex5RgbZoneRect[LedCount];
            var map = new int[LedCount];
            var inv = CultureInfo.InvariantCulture;

            for (int i = 0; i < LedCount; i++)
            {
                var split = parts[i].Split(':');
                var coords = split[0].Split(',');
                if (coords.Length != 4
                    || !float.TryParse(coords[0], NumberStyles.Float, inv, out float x)
                    || !float.TryParse(coords[1], NumberStyles.Float, inv, out float y)
                    || !float.TryParse(coords[2], NumberStyles.Float, inv, out float w)
                    || !float.TryParse(coords[3], NumberStyles.Float, inv, out float h))
                {
                    return CreateDefault();
                }

                int led = i;
                if (split.Length >= 2 && int.TryParse(split[1], NumberStyles.Integer, inv, out int parsedLed))
                    led = Math.Clamp(parsedLed, 0, LedCount - 1);

                zones[i] = new Apex5RgbZoneRect(x, y, w, h);
                map[i] = led;
            }

            return new Apex5RgbZoneMapping(zones, map);
        }
    }
}
