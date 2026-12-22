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
        public const string DefaultHotkeyText = "Ctrl+Shift+F10";
        public static readonly ApexFluxHotkey Default = new(true, true, false, 0x79, DefaultHotkeyText);

        public const string DefaultWeaponSkipHotkeyText = "Ctrl+Shift+F11";
        public static readonly ApexFluxHotkey DefaultWeaponSkip = new(true, true, false, 0x7A, DefaultWeaponSkipHotkeyText);

        public const string DefaultWeaponHotkeyText = "Ctrl+Shift+F12";
        public static readonly ApexFluxHotkey DefaultWeapon = new(true, true, false, 0x7B, DefaultWeaponHotkeyText);

        public static ApexFluxHotkey ParseOrDefault(string text)
            => ParseOrDefault(text, Default);

        public static ApexFluxHotkey ParseOrDefault(string text, ApexFluxHotkey fallback)
        {
            return TryParse(text, out var hk) ? hk : fallback;
        }

        public static bool TryParse(string text, out ApexFluxHotkey hotkey)
        {
            hotkey = default;
            if (string.IsNullOrWhiteSpace(text)) return false;

            var parts = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length == 0) return false;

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

            if (vk == 0 || keyLabel == null) return false;

            var normalized = new List<string>(4);
            if (ctrl) normalized.Add("Ctrl");
            if (shift) normalized.Add("Shift");
            if (alt) normalized.Add("Alt");
            normalized.Add(keyLabel);

            hotkey = new ApexFluxHotkey(ctrl, shift, alt, vk, string.Join("+", normalized));
            return true;
        }

        public static bool TryFormatVirtualKey(bool ctrl, bool shift, bool alt, int vk, out string displayText)
        {
            displayText = null;
            string keyLabel = null;
            if (vk >= 0x70 && vk <= 0x87)
                keyLabel = "F" + (vk - 0x70 + 1);
            else if (vk >= 'A' && vk <= 'Z')
                keyLabel = ((char)vk).ToString();
            else if (vk >= '0' && vk <= '9')
                keyLabel = ((char)vk).ToString();
            else
            {
                keyLabel = vk switch
                {
                    0x2D => "Insert",
                    0x2E => "Delete",
                    0x24 => "Home",
                    0x23 => "End",
                    0x21 => "PageUp",
                    0x22 => "PageDown",
                    0x13 => "Pause",
                    0x91 => "ScrollLock",
                    0xBA => ";",
                    0xBB => "=",
                    0xBC => ",",
                    0xBD => "-",
                    0xBE => ".",
                    0xBF => "/",
                    0xC0 => "`",
                    0xDB => "[",
                    0xDC => "\\",
                    0xDD => "]",
                    0xDE => "'",
                    >= 0x60 and <= 0x69 => "Num" + (vk - 0x60),
                    _ => null,
                };
            }

            if (keyLabel == null) return false;
            var parts = new List<string>(4);
            if (ctrl) parts.Add("Ctrl");
            if (shift) parts.Add("Shift");
            if (alt) parts.Add("Alt");
            parts.Add(keyLabel);
            displayText = string.Join("+", parts);
            return true;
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
                "PAGEUP" or "PGUP" => Set(0x21, "PageUp", out vk, out label),
                "PAGEDOWN" or "PGDN" => Set(0x22, "PageDown", out vk, out label),
                "PAUSE" => Set(0x13, "Pause", out vk, out label),
                "SCROLLLOCK" => Set(0x91, "ScrollLock", out vk, out label),
                ";" or "SEMICOLON" => Set(0xBA, ";", out vk, out label),
                "=" or "EQUALS" => Set(0xBB, "=", out vk, out label),
                "," or "COMMA" => Set(0xBC, ",", out vk, out label),
                "-" or "MINUS" => Set(0xBD, "-", out vk, out label),
                "." or "PERIOD" => Set(0xBE, ".", out vk, out label),
                "/" or "SLASH" => Set(0xBF, "/", out vk, out label),
                "`" or "TILDE" => Set(0xC0, "`", out vk, out label),
                "[" or "LBRACKET" => Set(0xDB, "[", out vk, out label),
                "\\" or "BACKSLASH" => Set(0xDC, "\\", out vk, out label),
                "]" or "RBRACKET" => Set(0xDD, "]", out vk, out label),
                "'" or "QUOTE" or "APOSTROPHE" => Set(0xDE, "'", out vk, out label),
                "NUM0" => Set(0x60, "Num0", out vk, out label),
                "NUM1" => Set(0x61, "Num1", out vk, out label),
                "NUM2" => Set(0x62, "Num2", out vk, out label),
                "NUM3" => Set(0x63, "Num3", out vk, out label),
                "NUM4" => Set(0x64, "Num4", out vk, out label),
                "NUM5" => Set(0x65, "Num5", out vk, out label),
                "NUM6" => Set(0x66, "Num6", out vk, out label),
                "NUM7" => Set(0x67, "Num7", out vk, out label),
                "NUM8" => Set(0x68, "Num8", out vk, out label),
                "NUM9" => Set(0x69, "Num9", out vk, out label),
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
