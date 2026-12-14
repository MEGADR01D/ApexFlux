using System;
using System.Collections.Generic;

namespace PadForge.Engine.ApexFlux
{
    public readonly record struct ApexFluxHotkey(
        bool Ctrl,
        bool Shift,
        bool Alt,
        int VirtualKey,
        string DisplayText);

    /// <summary>
    /// Parses user-customisable calibration hotkey strings (default <c>Ctrl+Shift+F12</c>)
    /// into Win32 virtual key codes and modifier flags.
    /// </summary>
    public static class ApexFluxHotkeyParser
    {
        public const string DefaultHotkeyText = "Ctrl+Shift+F12";
        public static readonly ApexFluxHotkey Default = new(true, true, false, 0x7B, DefaultHotkeyText);

        public static ApexFluxHotkey ParseOrDefault(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return Default;

            var parts = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length == 0) return Default;

            bool ctrl = false, shift = false, alt = false;
            int vk = 0;
            string keyLabel = null;

            foreach (string raw in parts)
            {
                string token = raw.ToUpperInvariant();
                if (token is "CTRL" or "CONTROL") { ctrl = true; continue; }
                if (token is "SHIFT") { shift = true; continue; }
                if (token is "ALT") { alt = true; continue; }

                if (TryParseKeyToken(token, out int parsedVk, out string label))
                {
                    vk = parsedVk;
                    keyLabel = label;
                }
            }

            if (vk == 0 || keyLabel == null) return Default;

            var normalized = new List<string>(4);
            if (ctrl) normalized.Add("Ctrl");
            if (shift) normalized.Add("Shift");
            if (alt) normalized.Add("Alt");
            normalized.Add(keyLabel);

            return new ApexFluxHotkey(ctrl, shift, alt, vk, string.Join("+", normalized));
        }

        private static bool TryParseKeyToken(string token, out int vk, out string label)
        {
            vk = 0;
            label = null;
            if (string.IsNullOrEmpty(token)) return false;

            // F1..F24
            if (token.Length >= 2 && token[0] == 'F' && int.TryParse(token.AsSpan(1), out int fNum) && fNum >= 1 && fNum <= 24)
            {
                vk = 0x70 + (fNum - 1);
                label = "F" + fNum;
                return true;
            }

            // A..Z
            if (token.Length == 1 && token[0] >= 'A' && token[0] <= 'Z')
            {
                vk = token[0];
                label = token;
                return true;
            }

            // 0..9
            if (token.Length == 1 && token[0] >= '0' && token[0] <= '9')
            {
                vk = token[0];
                label = token;
                return true;
            }

            return token switch
            {
                "INSERT" or "INS" => Set(0x2D, "Insert", out vk, out label),
                "DELETE" or "DEL" => Set(0x2E, "Delete", out vk, out label),
                "HOME" => Set(0x24, "Home", out vk, out label),
                "END" => Set(0x23, "End", out vk, out label),
                "PAUSE" => Set(0x13, "Pause", out vk, out label),
                "SCROLLLOCK" => Set(0x91, "ScrollLock", out vk, out label),
                _ => false,
            };
        }

        private static bool Set(int code, string name, out int vk, out string label)
        {
            vk = code;
            label = name;
            return true;
        }
    }
}
