using System;
using System.Collections.Generic;
using System.Linq;

namespace PadForge.Engine.ApexFlux
{
    /// <summary>
    /// Direct 1-button or 2-button controller input helper for optional weapon-swap hints.
    /// Reads standardized <see cref="CustomInputState"/> buttons and D-pad POV[0] directly,
    /// avoiding keyboard typing and supporting 2-button combos like "L1 + D-Pad Right".
    /// </summary>
    public static class ApexFluxControllerCombo
    {
        private static readonly (int Index, string Name)[] s_buttonMap =
        {
            (4, "L1"),
            (5, "R1"),
            (0, "A / Cross"),
            (1, "B / Circle"),
            (2, "X / Square"),
            (3, "Y / Triangle"),
            (6, "Back / Share"),
            (7, "Start / Options"),
            (8, "L3"),
            (9, "R3"),
            (11, "Misc1"),
            (12, "Paddle R1"),
            (13, "Paddle L1"),
            (14, "Paddle R2"),
            (15, "Paddle L2"),
            (16, "Touchpad"),
            (17, "Extra 1"),
            (18, "Extra 2"),
            (19, "Extra 3"),
            (20, "Extra 4"),
            (21, "Extra 5"),
        };

        /// <summary>Returns canonical names of all currently pressed controller buttons, D-pad directions, and deep trigger pulls (L2/R2).</summary>
        public static List<string> GetPressedTokens(CustomInputState state)
        {
            var tokens = new List<string>(4);
            if (state == null) return tokens;

            if (state.Buttons != null)
            {
                foreach (var (idx, name) in s_buttonMap)
                {
                    if (idx < state.Buttons.Length && state.Buttons[idx])
                        tokens.Add(name);
                }
            }

            if (state.Axis != null && state.Axis.Length >= 6)
            {
                if (state.Axis[2] >= 25000) tokens.Add("L2");
                if (state.Axis[5] >= 25000) tokens.Add("R2");
            }

            if (state.Povs != null && state.Povs.Length > 0)
            {
                int pov = state.Povs[0];
                if (pov >= 0 && pov <= 35900)
                {
                    if (pov == 0 || pov == 4500 || pov == 31500) tokens.Add("D-Pad Up");
                    if (pov == 9000 || pov == 4500 || pov == 13500) tokens.Add("D-Pad Right");
                    if (pov == 18000 || pov == 13500 || pov == 22500) tokens.Add("D-Pad Down");
                    if (pov == 27000 || pov == 22500 || pov == 31500) tokens.Add("D-Pad Left");
                }
            }

            return tokens;
        }

        public static string[] ParseTokens(string comboText)
        {
            if (string.IsNullOrWhiteSpace(comboText)) return Array.Empty<string>();
            return comboText
                .Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .Take(2)
                .ToArray();
        }

        public static string FormatTokens(IReadOnlyList<string> tokens)
        {
            if (tokens == null || tokens.Count == 0) return string.Empty;
            var limited = tokens.Take(2).ToArray();
            return string.Join(" + ", limited);
        }

        /// <summary>
        /// Returns true ONLY when the exact chord in <paramref name="requiredTokens"/> is pressed
        /// and no extra conflicting buttons/triggers are held (e.g. D-Pad Down while holding R2 will NOT match D-Pad Down).
        /// </summary>
        public static bool IsComboPressed(CustomInputState state, string[] requiredTokens)
        {
            if (state == null || requiredTokens == null || requiredTokens.Length == 0)
                return false;

            var pressed = GetPressedTokens(state);
            if (pressed.Count != requiredTokens.Length) return false;

            for (int i = 0; i < requiredTokens.Length; i++)
            {
                bool found = false;
                for (int j = 0; j < pressed.Count; j++)
                {
                    if (string.Equals(pressed[j], requiredTokens[i], StringComparison.OrdinalIgnoreCase))
                    {
                        found = true;
                        break;
                    }
                }
                if (!found) return false;
            }
            return true;
        }
    }

    /// <summary>
    /// Stateful direct controller combo capturer: waits for the user to press 1 or 2 buttons,
    /// tracks the peak chord held, and commits as soon as the user releases all buttons.
    /// </summary>
    public sealed class ApexFluxControllerComboCapturer
    {
        private readonly object _gate = new();
        private bool _isCapturing;
        private List<string> _peakTokens = new();
        private bool _sawPress;

        public bool IsCapturing
        {
            get { lock (_gate) return _isCapturing; }
        }

        public void BeginCapture()
        {
            lock (_gate)
            {
                _isCapturing = true;
                _peakTokens.Clear();
                _sawPress = false;
            }
        }

        public void Cancel()
        {
            lock (_gate)
            {
                _isCapturing = false;
                _peakTokens.Clear();
                _sawPress = false;
            }
        }

        /// <summary>
        /// Feeds one controller state frame. Returns true and outputs the formatted combo string
        /// (e.g. "L1 + D-Pad Right") when capture finishes.
        /// </summary>
        public bool TryFeed(CustomInputState state, out string capturedCombo, bool ignoreBackPaddles = false)
        {
            capturedCombo = null;
            lock (_gate)
            {
                if (!_isCapturing) return false;
                var pressed = ApexFluxControllerCombo.GetPressedTokens(state);
                if (ignoreBackPaddles && pressed.Count > 0)
                {
                    pressed = pressed.Where(t => !t.StartsWith("Paddle ", StringComparison.OrdinalIgnoreCase)).ToList();
                }
                if (pressed.Count > 0)
                {
                    _sawPress = true;
                    if (pressed.Count >= _peakTokens.Count)
                    {
                        _peakTokens = pressed.Take(2).ToList();
                    }
                    return false;
                }

                if (_sawPress && _peakTokens.Count > 0)
                {
                    capturedCombo = ApexFluxControllerCombo.FormatTokens(_peakTokens);
                    _isCapturing = false;
                    _peakTokens.Clear();
                    _sawPress = false;
                    return true;
                }
                return false;
            }
        }
    }
}
