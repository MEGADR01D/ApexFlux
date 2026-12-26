using System;
using System.Collections.ObjectModel;
using System.Xml.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace PadForge.ViewModels
{
    /// <summary>
    /// Per-slot PlayStation output configuration. Drives the
    /// <c>Adaptive Triggers</c> and <c>Lighting</c> groups on PlayStation
    /// virtual controller slots. Lives parallel to
    /// <see cref="ExtendedSlotConfig"/> — same shape (ObservableObject,
    /// XML round-trip via a paired data record), different content.
    ///
    /// <para>The fields here are output-side: they drive Feature B
    /// (user-configured effect synthesis directly via
    /// <c>SDL_SendGamepadEffect</c>) and provide UI surfaces that
    /// Commit 3 will hook the audio-driven (#55) and macro-driven
    /// (#63) lightbar sources into. Game-driven Feature A passthrough
    /// is handled separately by the <c>DualSensePassthroughDispatcher</c>
    /// and doesn't read from this config.</para>
    /// </summary>
    public partial class DeviceSlotConfig : FiniteObservableObject
    {
        public DeviceSlotConfig()
        {
            HookPalette(_lightbarPalette);
            HookInputReactivePalette(_lightbarInputReactivePalette);
            _lightbarPaletteCopy = _lightbarPalette.ToArray();
            _lightbarInputReactivePaletteCopy = _lightbarInputReactivePalette.ToArray();
        }

        // Subscribe collection + per-item PropertyChanged so the
        // dispatcher's OnConfigChanged catches any palette edit.
        // Without this, dragging an RGB slider on a palette entry would
        // not retrigger DispatchSnapshot — the entry's PropertyChanged
        // is internal to the entry and the parent collection wouldn't
        // see it.
        // Subscribed entries tracked explicitly, the reactive twin's idiom: a
        // clear raises its notification AFTER emptying the collection, so a
        // handler that re-walks the sender walks nothing and every dropped entry
        // keeps a live handler into this config.
        private readonly List<LightbarPaletteEntry> _basePaletteEntriesHooked = new();

        private void HookPalette(ObservableCollection<LightbarPaletteEntry> coll)
        {
            if (coll == null) return;
            coll.CollectionChanged += OnPaletteCollectionChanged;
            foreach (var entry in coll)
                if (entry != null)
                {
                    entry.PropertyChanged += OnPaletteEntryChanged;
                    _basePaletteEntriesHooked.Add(entry);
                }
        }

        private void UnhookPalette(ObservableCollection<LightbarPaletteEntry> coll)
        {
            if (coll == null) return;
            coll.CollectionChanged -= OnPaletteCollectionChanged;
            foreach (var hooked in _basePaletteEntriesHooked)
                hooked.PropertyChanged -= OnPaletteEntryChanged;
            _basePaletteEntriesHooked.Clear();
        }

        private void OnPaletteCollectionChanged(object sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            // Clear() raises Reset with NO OldItems, so the per-entry
            // unsubscribe below never runs for a cleared palette: the
            // dropped entries keep a live handler into this config and a
            // re-added entry double-subscribes (its edits then fire the
            // reactive lane twice). Both palette-replace paths Clear()
            // before repopulating, so re-sync the whole hook set on Reset.
            // The InputReactive twin in this file already tracks exactly
            // this trap (audit 2026-07-24, lens 1q).
            if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
            {
                foreach (var hooked in _basePaletteEntriesHooked)
                    hooked.PropertyChanged -= OnPaletteEntryChanged;
                _basePaletteEntriesHooked.Clear();
                if (sender is ObservableCollection<LightbarPaletteEntry> coll)
                    foreach (var entry in coll)
                        if (entry != null)
                        {
                            entry.PropertyChanged += OnPaletteEntryChanged;
                            _basePaletteEntriesHooked.Add(entry);
                        }
                NoteLightbarPaletteChange();
                return;
            }
            if (e.OldItems != null)
                foreach (LightbarPaletteEntry old in e.OldItems)
                    if (old != null)
                    {
                        old.PropertyChanged -= OnPaletteEntryChanged;
                        _basePaletteEntriesHooked.Remove(old);
                    }
            if (e.NewItems != null)
                foreach (LightbarPaletteEntry add in e.NewItems)
                    if (add != null)
                    {
                        add.PropertyChanged += OnPaletteEntryChanged;
                        _basePaletteEntriesHooked.Add(add);
                    }
            NoteLightbarPaletteChange();
        }

        private void OnPaletteEntryChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            OnPropertyChanged(nameof(LightbarPalette));
        }

        // ────────────────────────────────────────────────
        //  Adaptive Triggers — per-trigger config
        // ────────────────────────────────────────────────

        private AdaptiveTriggerMode _leftTriggerMode = AdaptiveTriggerMode.Off;
        /// <summary>Left trigger effect mode. Default Off — the trigger
        /// reverts to its standard linear response when no game has
        /// driven a custom effect.</summary>
        public AdaptiveTriggerMode LeftTriggerMode
        {
            get => _leftTriggerMode;
            set => SetProperty(ref _leftTriggerMode, value);
        }

        private AdaptiveTriggerMode _rightTriggerMode = AdaptiveTriggerMode.Off;
        /// <summary>Right trigger effect mode. Default Off.</summary>
        public AdaptiveTriggerMode RightTriggerMode
        {
            get => _rightTriggerMode;
            set => SetProperty(ref _rightTriggerMode, value);
        }

        // Mode-shared parameters. Each mode reads the subset it needs;
        // others are ignored. The synthesizer in Commit 3 reads these
        // by mode and packs the 11-byte per-trigger payload accordingly.

        private byte _leftStartPosition;
        public byte LeftStartPosition
        {
            get => _leftStartPosition;
            set => SetProperty(ref _leftStartPosition, value);
        }

        private byte _leftEndPosition = 255;
        /// <summary>End of the trigger pull range that the active effect
        /// targets. Default 255 (full pull) so a fresh slot exposes the
        /// trigger's full travel; the reset command goes back to this.</summary>
        public byte LeftEndPosition
        {
            get => _leftEndPosition;
            set => SetProperty(ref _leftEndPosition, value);
        }

        private byte _leftStrength = 200;
        /// <summary>Trigger effect force, 0-255. Default 200 (substantial)
        /// so picking a non-Off mode produces immediate noticeable
        /// resistance without the user having to move the slider first.</summary>
        public byte LeftStrength
        {
            get => _leftStrength;
            set => SetProperty(ref _leftStrength, value);
        }

        private byte _leftFrequency = 10;
        /// <summary>Vibration frequency, 0-255 (low end of the range is
        /// where the firmware actually responds — dualsense-tester
        /// caps its UI at 15). Default 10 gives a moderate buzz
        /// frequency for Vibration / MultiplePositionVibration.</summary>
        public byte LeftFrequency
        {
            get => _leftFrequency;
            set => SetProperty(ref _leftFrequency, value);
        }

        private byte _rightStartPosition;
        public byte RightStartPosition
        {
            get => _rightStartPosition;
            set => SetProperty(ref _rightStartPosition, value);
        }

        private byte _rightEndPosition = 255;
        /// <summary>End of the trigger pull range that the active effect
        /// targets. Default 255 (full pull); see <see cref="LeftEndPosition"/>.</summary>
        public byte RightEndPosition
        {
            get => _rightEndPosition;
            set => SetProperty(ref _rightEndPosition, value);
        }

        private byte _rightStrength = 200;
        /// <summary>See <see cref="LeftStrength"/>.</summary>
        public byte RightStrength
        {
            get => _rightStrength;
            set => SetProperty(ref _rightStrength, value);
        }

        private byte _rightFrequency = 10;
        /// <summary>See <see cref="LeftFrequency"/>.</summary>
        public byte RightFrequency
        {
            get => _rightFrequency;
            set => SetProperty(ref _rightFrequency, value);
        }

        // ────────────────────────────────────────────────
        //  Lighting — solid base layer
        // ────────────────────────────────────────────────

        private byte _lightbarRed;
        public byte LightbarRed
        {
            get => _lightbarRed;
            set => SetProperty(ref _lightbarRed, value);
        }

        private byte _lightbarGreen;
        public byte LightbarGreen
        {
            get => _lightbarGreen;
            set => SetProperty(ref _lightbarGreen, value);
        }

        private byte _lightbarBlue = 0xFF;
        /// <summary>Lightbar blue channel. Default 0xFF — Sony's stock
        /// player-1 indicator color is solid blue, so a fresh slot lights
        /// the bar blue rather than dark when the user opens the Lighting group.</summary>
        public byte LightbarBlue
        {
            get => _lightbarBlue;
            set => SetProperty(ref _lightbarBlue, value);
        }

        private bool _lightbarEnabled;
        /// <summary>Master toggle for the user-configured base lightbar
        /// color. Off (default) means the lightbar is whatever the game
        /// last wrote, or dark if no game is writing — matches the
        /// out-of-the-box DualSense experience. On means PadForge
        /// actively writes the configured RGB whenever no higher-priority
        /// source (game, macro, audio) is overwriting it.</summary>
        public bool LightbarEnabled
        {
            get => _lightbarEnabled;
            set => SetProperty(ref _lightbarEnabled, value);
        }

        private bool _audioPassthroughEnabled;
        /// <summary>Issue #83 — mirror the system default audio output to
        /// this pad's built-in speaker (USB Audio Class endpoint matched by
        /// Container ID, or the Bluetooth HID audio stream). Per assigned
        /// device, off by default. Macro sounds play through the speaker
        /// regardless of this toggle; this mirrors EVERYTHING the system
        /// default device plays, in parallel.</summary>
        public bool AudioPassthroughEnabled
        {
            get => _audioPassthroughEnabled;
            set => SetProperty(ref _audioPassthroughEnabled, value);
        }

        private string _audioMirrorSourceId = string.Empty;
        /// <summary>Which render endpoint the mirror captures (MMDevice ID).
        /// Empty = the system default device, re-resolved live. Lets games
        /// that output specific sounds to a separate playback device (e.g.
        /// Death Stranding's controller-speaker audio) target an endpoint
        /// that PadForge then forwards to the pad over USB or Bluetooth.</summary>
        public string AudioMirrorSourceId
        {
            get => _audioMirrorSourceId;
            set => SetProperty(ref _audioMirrorSourceId, value ?? string.Empty);
        }

        private bool _touchpadSyntheticPressure;
        /// <summary>Discussion #239. Synthesize DS2/DS3-style pressure
        /// for pads whose hardware reports touch as pressure 1.0
        /// (DualShock 4, DualSense, Steam Controller 2015): the mapping
        /// reads see no touch = 0, touch = the configured level, pad
        /// click = 100%. Per assigned device, off by default. Valve pads
        /// with true analog pressure need no synthesis and keep raw
        /// readings while this is off.</summary>
        public bool TouchpadSyntheticPressure
        {
            get => _touchpadSyntheticPressure;
            set => SetProperty(ref _touchpadSyntheticPressure, value);
        }

        private int _touchpadSyntheticTouchPercent = 50;
        /// <summary>The touch stop of the #239 synthetic curve, percent
        /// of full pressure a resting (unclicked) touch reads. Default 50
        /// per the discussion's example; clamped 0..100.</summary>
        public int TouchpadSyntheticTouchPercent
        {
            get => _touchpadSyntheticTouchPercent;
            set => SetProperty(ref _touchpadSyntheticTouchPercent, Math.Clamp(value, 0, 100));
        }

        // ────────────────────────────────────────────────
        //  Haptic mirror engage gate (#185)
        // ────────────────────────────────────────────────
        // The haptic-tone mirror buzzes the pad with everything the system
        // plays, so it can gate on an input or on game rumble instead of
        // running always. Applies to haptic-tone sinks only (Joy-Con, Switch
        // Pro, Steam family); the Sony/Wii speaker mirrors play real audio
        // and stay ungated. Macro sounds are never gated.

        private string _audioMirrorEngageMode = "Always";
        /// <summary>When the haptic mirror plays: "Always" (default),
        /// "Input" (only while the chosen input is held), or "Rumble"
        /// (only while the slot's game-driven vibration is active).
        /// Same string-mode convention as GyroAimEngageMode.</summary>
        public string AudioMirrorEngageMode
        {
            get => _audioMirrorEngageMode;
            set => SetProperty(ref _audioMirrorEngageMode, string.IsNullOrEmpty(value) ? "Always" : value);
        }

        private string _audioMirrorEngageDeviceGuid = string.Empty;
        /// <summary>Device carrying the engage input for "Input" mode,
        /// mirroring GyroAimEngageDeviceGuid. Empty = no device chosen.</summary>
        public string AudioMirrorEngageDeviceGuid
        {
            get => _audioMirrorEngageDeviceGuid;
            set => SetProperty(ref _audioMirrorEngageDeviceGuid, value ?? string.Empty);
        }

        private string _audioMirrorEngageButton = string.Empty;
        /// <summary>Input descriptor held to engage the mirror in "Input"
        /// mode, mirroring GyroAimEngageButton. Empty in Input mode reads
        /// as always-on, matching the gyro-engage convention.</summary>
        public string AudioMirrorEngageButton
        {
            get => _audioMirrorEngageButton;
            set => SetProperty(ref _audioMirrorEngageButton, value ?? string.Empty);
        }

        private int _audioMirrorEngageReleaseMs = 500;
        /// <summary>How long the mirror keeps playing after the engage
        /// source drops (ms), so the tone does not clip off instantly.
        /// The reporter's suggested half-second is the default. Clamped
        /// 0..10000 at the consumer.</summary>
        public int AudioMirrorEngageReleaseMs
        {
            get => _audioMirrorEngageReleaseMs;
            set => SetProperty(ref _audioMirrorEngageReleaseMs, value);
        }

        // ────────────────────────────────────────────────
        //  High-tone filter (#202)
        // ────────────────────────────────────────────────
        // The haptic-tone sinks (Steam family, Joy-Con) reduce everything
        // they play — mirror audio, macro sounds, the Test button — to one
        // (pitch, amplitude) pair per tick. These two fields filter that
        // pair upstream of every family encoder, so both Steam Controller
        // generations, the Deck, and the Joy-Cons behave identically. The
        // Sony / Wii speaker mirrors play real audio, not tones, and are
        // unaffected.

        private string _audioToneFilterMode = "Off";
        /// <summary>What happens to detected pitches above
        /// <see cref="AudioToneLimitHz"/>: "Off" (default, everything
        /// plays), "Cut" (silenced), or "Fold" (octave-halved into the
        /// pass band, keeping the pitch class). Same string-mode
        /// convention as <see cref="AudioMirrorEngageMode"/>.</summary>
        public string AudioToneFilterMode
        {
            get => _audioToneFilterMode;
            set => SetProperty(ref _audioToneFilterMode, string.IsNullOrEmpty(value) ? "Off" : value);
        }

        private int _audioToneLimitHz = 800;
        /// <summary>Ceiling for Cut / Fold in Hz. The tone reducer detects
        /// 40-1300 Hz; the UI offers 100-1300 and the consumer clamps.
        /// 800 by default so engine and impact rumble keep their pitch
        /// while beeps above it are folded or cut.</summary>
        public int AudioToneLimitHz
        {
            get => _audioToneLimitHz;
            set => SetProperty(ref _audioToneLimitHz, value);
        }

        // ── Controller-audio DSP chain (#347) ───────────────────────────────
        // Crossfeed, parametric EQ and the limiter that keeps a gain-positive
        // EQ from clipping the Opus encoder downstream. Per (slot, device)
        // like every other member of this bag, and never gated on OutputType.

        private int _audioCrossfeedLevel;
        /// <summary>bs2b crossfeed level: 0 off, 1-3 crossfeed, 4-6 easy
        /// crossfeed, 7 Jan Meier, 8 the bs2b default, 9 custom. Skipped
        /// outright on the speaker paths, which route a mono downmix nothing
        /// can be widened into.</summary>
        public int AudioCrossfeedLevel
        {
            get => _audioCrossfeedLevel;
            set
            {
                if (SetProperty(ref _audioCrossfeedLevel, Math.Clamp(value, 0, 9)))
                    OnPropertyChanged(nameof(AudioCrossfeedIsCustom));
            }
        }

        /// <summary>True while the custom level is picked, so the two knobs
        /// below can show themselves. They are meaningless at every preset,
        /// where the cutoff and feed come from the preset table.</summary>
        public bool AudioCrossfeedIsCustom => _audioCrossfeedLevel == 9;

        private int _audioCrossfeedCutHz = 700;
        /// <summary>Custom crossover cutoff in Hz. Range and default are
        /// libbs2b's own: BS2B_MINFCUT 300, BS2B_MAXFCUT 2000, and the
        /// library's default level is 700 Hz. Below the cutoff the two
        /// channels blend toward mono, above it they stay separated, so a
        /// lower value crossfeeds less material.</summary>
        public int AudioCrossfeedCutHz
        {
            get => _audioCrossfeedCutHz;
            set => SetProperty(ref _audioCrossfeedCutHz, Math.Clamp(value, 300, 2000));
        }

        private double _audioCrossfeedFeedDb = 4.5d;
        /// <summary>Custom feed level in dB, how much of the opposite channel
        /// arrives below the cutoff. BS2B_MINFEED is 10 and BS2B_MAXFEED 150
        /// in the library's tenths-of-a-dB units, so 1.0 to 15.0 here, with
        /// the library's 4.5 dB default.</summary>
        public double AudioCrossfeedFeedDb
        {
            get => _audioCrossfeedFeedDb;
            set => SetProperty(ref _audioCrossfeedFeedDb, Math.Clamp(value, 1.0d, 15.0d));
        }

        private bool _audioEqEnabled;
        /// <summary>Master switch for the parametric EQ. Separate from an
        /// empty band list so a user can mute a tuned EQ without losing it.</summary>
        public bool AudioEqEnabled
        {
            get => _audioEqEnabled;
            set => SetProperty(ref _audioEqEnabled, value);
        }

        private string _audioEqBands = string.Empty;
        /// <summary>The band list, encoded by EqBandCodec. One attribute so
        /// the EQ round trips with the rest of this bag.</summary>
        public string AudioEqBands
        {
            get => _audioEqBands;
            set => SetProperty(ref _audioEqBands, value ?? string.Empty);
        }

        private double _audioEqPreampDb;
        /// <summary>Preamp in dB, applied before the EQ. AutoEq profiles ship
        /// a negative preamp precisely so their boosts do not clip, so an
        /// import that dropped it would be worse than no import.</summary>
        public double AudioEqPreampDb
        {
            get => _audioEqPreampDb;
            set => SetProperty(ref _audioEqPreampDb, Math.Clamp(value, -30d, 12d));
        }

        private bool _audioLimiterEnabled = true;
        /// <summary>On by default. This chain sits upstream of the Opus
        /// encoder, so a positive EQ band without a limiter clips the encoder,
        /// and Opus clipping sounds far worse than the EQ sounds better.</summary>
        public bool AudioLimiterEnabled
        {
            get => _audioLimiterEnabled;
            set => SetProperty(ref _audioLimiterEnabled, value);
        }

        private int _audioLimiterCeiling = 98;
        /// <summary>Ceiling as a percent of full scale.</summary>
        public int AudioLimiterCeiling
        {
            get => _audioLimiterCeiling;
            set => SetProperty(ref _audioLimiterCeiling, Math.Clamp(value, 5, 100));
        }

        private bool _audioPersonaHapticsEnabled;
        /// <summary>#271 item 1: play the virtual DualSense's authored
        /// haptic audio (persona UAC channels 3/4) on this device's
        /// actuators. The track joins the device's haptic mix, which a tone
        /// sink plays as tones derived from the audio and a PcmCapable sink
        /// plays as samples. Off by default: on a tone sink the derived
        /// tones only approximate the designer's track, and the toggle is
        /// the user's choice per device.</summary>
        public bool AudioPersonaHapticsEnabled
        {
            get => _audioPersonaHapticsEnabled;
            set => SetProperty(ref _audioPersonaHapticsEnabled, value);
        }

        private int _audioPersonaHapticsGain = 100;
        /// <summary>Input gain for the persona-haptics render, percent
        /// (25-300, default 100). Applied to the persona input before it
        /// joins the device's haptic mix, so a quiet authored track can
        /// still reach the actuators.</summary>
        public int AudioPersonaHapticsGain
        {
            get => _audioPersonaHapticsGain;
            set => SetProperty(ref _audioPersonaHapticsGain, value);
        }

        private int _audioTritonLowPassHz = 250;
        /// <summary>#381: low-pass cutoff in Hz for the Steam Controller
        /// 2026 PCM haptic stream (60-1000, default 250). Above roughly
        /// 250 Hz the pad's actuators start behaving like small speakers;
        /// 250 is the requester's hardware-measured threshold on their
        /// unit, kept tunable because it is one unit's measurement, not a
        /// device specification.</summary>
        public int AudioTritonLowPassHz
        {
            get => _audioTritonLowPassHz;
            set => SetProperty(ref _audioTritonLowPassHz, Math.Clamp(value, 60, 1000));
        }

        // ────────────────────────────────────────────────
        //  Lightbar: macro-driven override (#63)
        // ────────────────────────────────────────────────
        // Transient runtime state set by MacroActionType.LightbarColor
        // when a macro fires. Held until ExpiresAtUtc, then cleared
        // implicitly by HasActiveMacroLightbarOverride flipping false on
        // the next dispatch. Not persisted — overrides are tied to a
        // specific macro execution, not to the slot's saved config.
        //
        // Priority order in the synthesizer:
        //   1. Game-driven Feature A passthrough — packet-level, separate
        //      dispatcher (DualSensePassthroughDispatcher). Game writes win.
        //   2. Macro-driven override (these fields) — held while UtcNow
        //      < ExpiresAtUtc.
        //   3. AudioLightbarEnabled / animated-mode RGB — existing path.
        //   4. LightbarEnabled base color — existing path.
        //   5. Off — bytes left zero.

        private byte _macroOverrideR;
        [System.Xml.Serialization.XmlIgnore]
        public byte MacroOverrideR
        {
            get => _macroOverrideR;
            set => SetProperty(ref _macroOverrideR, value);
        }

        private byte _macroOverrideG;
        [System.Xml.Serialization.XmlIgnore]
        public byte MacroOverrideG
        {
            get => _macroOverrideG;
            set => SetProperty(ref _macroOverrideG, value);
        }

        private byte _macroOverrideB;
        [System.Xml.Serialization.XmlIgnore]
        public byte MacroOverrideB
        {
            get => _macroOverrideB;
            set => SetProperty(ref _macroOverrideB, value);
        }

        private DateTime _macroOverrideStartUtc = DateTime.MinValue;
        /// <summary>Fire timestamp for the active override. Boundary
        /// for the hold window when <see cref="MacroOverrideHoldEndUtc"/>
        /// > Start.</summary>
        [System.Xml.Serialization.XmlIgnore]
        public DateTime MacroOverrideStartUtc
        {
            get => _macroOverrideStartUtc;
            set => SetProperty(ref _macroOverrideStartUtc, value);
        }

        private DateTime _macroOverrideHoldEndUtc = DateTime.MinValue;
        /// <summary>Hold-end timestamp. The override stays at full
        /// intensity over [Start, HoldEnd], then fades linearly from 1.0
        /// to 0.0 over [HoldEnd, Expires]. HoldEnd == Start means start
        /// fading immediately; HoldEnd == Expires means cut directly to
        /// off after the hold (no fade).</summary>
        [System.Xml.Serialization.XmlIgnore]
        public DateTime MacroOverrideHoldEndUtc
        {
            get => _macroOverrideHoldEndUtc;
            set => SetProperty(ref _macroOverrideHoldEndUtc, value);
        }

        private DateTime _macroOverrideExpiresAtUtc = DateTime.MinValue;
        [System.Xml.Serialization.XmlIgnore]
        public DateTime MacroOverrideExpiresAtUtc
        {
            get => _macroOverrideExpiresAtUtc;
            set => SetProperty(ref _macroOverrideExpiresAtUtc, value);
        }

        private MacroLightbarHoldMode _macroOverrideHoldMode = MacroLightbarHoldMode.Reactive;
        /// <summary>Reactive (decay-fade) or Sticky (held until cleared).
        /// Reactive computes intensity over the [Start, Expires] window;
        /// Sticky returns full intensity until <see cref="ClearMacroOverride"/>
        /// runs.</summary>
        [System.Xml.Serialization.XmlIgnore]
        public MacroLightbarHoldMode MacroOverrideHoldMode
        {
            get => _macroOverrideHoldMode;
            set => SetProperty(ref _macroOverrideHoldMode, value);
        }

        /// <summary>True while the macro-driven override is still within
        /// its hold window. Read by the synthesizer and the animation
        /// timer's stop-condition. Cleared implicitly by the timestamp
        /// rolling past for Reactive holds; explicitly via
        /// <see cref="ClearMacroOverride"/> for Sticky holds.</summary>
        [System.Xml.Serialization.XmlIgnore]
        public bool HasActiveMacroLightbarOverride
            => DateTime.UtcNow < _macroOverrideExpiresAtUtc;

        /// <summary>0..1 intensity scalar for the override RGB. 1.0 for
        /// Sticky holds; for Reactive holds, 1.0 across [Start, HoldEnd]
        /// then a linear ramp from 1.0 to 0.0 across [HoldEnd, Expires].
        /// The synthesizer multiplies the override RGB by this so a
        /// Reactive flash fades smoothly the same way the InputReactive
        /// lightbar mode does. Returns 0 when no override is active.</summary>
        public float ComputeMacroOverrideIntensity()
        {
            if (!HasActiveMacroLightbarOverride) return 0f;
            if (_macroOverrideHoldMode == MacroLightbarHoldMode.Sticky) return 1f;
            DateTime now = DateTime.UtcNow;
            if (now <= _macroOverrideHoldEndUtc) return 1f;
            double fade = (_macroOverrideExpiresAtUtc - _macroOverrideHoldEndUtc).TotalMilliseconds;
            if (fade <= 0) return 0f;
            double fadeElapsed = (now - _macroOverrideHoldEndUtc).TotalMilliseconds;
            return (float)Math.Clamp(1.0 - fadeElapsed / fade, 0.0, 1.0);
        }

        /// <summary>Releases any active override (Sticky or Reactive) so
        /// the synthesizer falls back to the configured Lighting group
        /// state on the next dispatch. Drives the
        /// <see cref="MacroActionType.LightbarColorClear"/> action.</summary>
        public void ClearMacroOverride()
        {
            if (_macroOverrideExpiresAtUtc != DateTime.MinValue)
                MacroOverrideExpiresAtUtc = DateTime.MinValue;
            if (_macroOverrideHoldEndUtc != DateTime.MinValue)
                MacroOverrideHoldEndUtc = DateTime.MinValue;
        }

        // ────────────────────────────────────────────────
        //  Mic LED mode (DualSense only) — mute LED state on the front edge
        // ────────────────────────────────────────────────

        // Headphone jack hardware volume, 0-100%. Maps onto the DS5
        // output report's VolumeHeadphones byte using Sony's own scePad
        // window (duaLib maps headsetVolume + 64, so the PS5-used range
        // is 0x40..0x7F; the struct comment agrees: "max 0x7f").
        // 0% writes 0x00. Owned by the Audio group card and the
        // HeadphoneVolumeUp/Down macro actions.
        private int _headphoneVolume = 100;

        // Output path (byte 7 bits 4-5). Automatic = never authored.
        private AudioOutputPath _audioOutputPath = AudioOutputPath.Automatic;

        public AudioOutputPath AudioOutputPath
        {
            get => _audioOutputPath;
            set
            {
                if (_audioOutputPath == value) return;
                _audioOutputPath = value;
                OnPropertyChanged(nameof(AudioOutputPath));
            }
        }

        public int HeadphoneVolume
        {
            get => _headphoneVolume;
            set
            {
                int v = Math.Clamp(value, 0, 100);
                if (_headphoneVolume == v) return;
                _headphoneVolume = v;
                OnPropertyChanged(nameof(HeadphoneVolume));
            }
        }

        // DualSense Bluetooth audio buffer length (#314, reported by
        // vlue-c on discussion #311). The packet 0x11 header byte that
        // governs the transport carrying speaker audio, haptics AND
        // microphone capture together, so it is not a speaker-only knob.
        //
        // 48 is the default, which is what the reference ships (DS5Dongle
        // src/config.cpp:100). PadForge sent 255 until #314. vlue-c measured
        // speaker delay across the range on two pads against both personas:
        // ~223 ms at 255, 161 at 128, 110 at 64, 70 at 32, 54 at 16, with
        // frequent dropouts at 16 and none above it. 48 is inside the 32-64
        // band he found practical and is the reference's own default.
        //
        // 16 is the floor because the reference refuses anything lower
        // (DS5Dongle src/config.cpp:99, which clamps to [16,128]).
        private int _ds5AudioBufferLength = PadForge.Common.Input.AudioPassthroughService.Ds5AudioBufferLengthDefault;

        public int Ds5AudioBufferLength
        {
            get => _ds5AudioBufferLength;
            set
            {
                int v = Math.Clamp(value, 16, 255);
                if (_ds5AudioBufferLength == v) return;
                _ds5AudioBufferLength = v;
                OnPropertyChanged(nameof(Ds5AudioBufferLength));
            }
        }

        private MicLedMode _micLedMode;
        /// <summary>Mic mute LED state. The DS5 firmware exposes three
        /// modes at byte 8 (muteLedControl): Off, Solid, Pulse. There's
        /// no separate brightness — these are the firmware-supported
        /// states.</summary>
        public MicLedMode MicLedMode
        {
            get => _micLedMode;
            set
            {
                if (SetProperty(ref _micLedMode, value))
                    OnPropertyChanged(nameof(IsMicLedFollowDevice));
            }
        }

        private string _micLedFollowDeviceId = string.Empty;
        /// <summary>CoreAudio endpoint id (the same string returned by
        /// MMDevice.ID) the FollowDeviceMute mode polls for mute state.
        /// Empty string means "no device picked yet" — synthesizer falls
        /// back to Off in that case. Persisted as a plain string so
        /// settings round-trip survives endpoint reconnects (Windows
        /// keeps the same id for a given physical device across
        /// unplug / replug cycles).</summary>
        public string MicLedFollowDeviceId
        {
            get => _micLedFollowDeviceId;
            set => SetProperty(ref _micLedFollowDeviceId, value ?? string.Empty);
        }

        /// <summary>Bound to the Mic LED follow-device dropdown's
        /// visibility — only show the picker when the user has picked
        /// FollowDeviceMute as the mic-LED mode.</summary>
        public bool IsMicLedFollowDevice => _micLedMode == MicLedMode.FollowDeviceMute;

        // Backwards-compat shim. Old XML uses bool MicLightOn; we keep
        // the property for round-tripping but route it through MicLedMode.
        // True maps to Solid; False maps to Off. Pulse is opt-in via the
        // new MicLedMode property.
        public bool MicLightOn
        {
            get => _micLedMode != MicLedMode.Off;
            set
            {
                var target = value ? MicLedMode.Solid : MicLedMode.Off;
                if (_micLedMode != target)
                    MicLedMode = target;
            }
        }

        private System.Collections.Generic.List<MicLedDeviceItem> _micLedAvailableDevices;
        /// <summary>List of audio endpoints the mic-LED FollowDeviceMute
        /// dropdown picks from. Lazily populated on first access; the
        /// PadPage's DropDownOpened handler calls
        /// <see cref="RefreshMicLedDevices"/> so the user always sees the
        /// current device list when they open the picker (covers
        /// post-launch unplug / replug).</summary>
        public System.Collections.Generic.List<MicLedDeviceItem> MicLedAvailableDevices
        {
            get
            {
                _micLedAvailableDevices ??= BuildMicLedDeviceList();
                return _micLedAvailableDevices;
            }
        }

        public void RefreshMicLedDevices()
        {
            _micLedAvailableDevices = BuildMicLedDeviceList();
            OnPropertyChanged(nameof(MicLedAvailableDevices));
        }

        private static System.Collections.Generic.List<MicLedDeviceItem> BuildMicLedDeviceList()
        {
            var list = new System.Collections.Generic.List<MicLedDeviceItem>();
            try
            {
                var endpoints = PadForge.Common.Input.AudioMuteService.EnumerateEndpoints();
                foreach (var ep in endpoints)
                {
                    string tag = ep.IsInput ? "[In]" : "[Out]";
                    list.Add(new MicLedDeviceItem(ep.Id, $"{tag} {ep.FriendlyName}"));
                }
            }
            catch
            {
                // Audio stack unavailable — combo just shows empty.
            }
            return list;
        }

        private PlayerLedMode _playerLedMode = PlayerLedMode.PlayerNumber;
        /// <summary>Bottom-row player indicator LEDs (1-5 small white
        /// LEDs below the touchpad). PlayerNumber (default, #191) = the
        /// pattern for the virtual controller's number; Off = all dark
        /// (the stealth choice); PlayerN = a fixed pattern; All = every
        /// LED lit.
        /// Bit pattern at byte 43 per dualsense-tester:
        /// Off=0x00, P1=0x04, P2=0x0A, P3=0x15, P4=0x1B, All=0x1F.</summary>
        public PlayerLedMode PlayerLedMode
        {
            get => _playerLedMode;
            set => SetProperty(ref _playerLedMode, value);
        }

        private PlayerLedBrightness _playerLedBrightness = PlayerLedBrightness.High;
        /// <summary>Brightness of the player indicator LEDs at byte 42.
        /// Firmware values: 0=High, 1=Medium, 2=Low. Doesn't affect
        /// the lightbar (lightbar brightness is implicit in RGB).</summary>
        public PlayerLedBrightness PlayerLedBrightness
        {
            get => _playerLedBrightness;
            set => SetProperty(ref _playerLedBrightness, value);
        }

        private GuideLedMode _guideLedMode = GuideLedMode.DeviceDefault;
        /// <summary>Guide/Home button LED handling (discussion #209,
        /// Switch home LED #226). DeviceDefault never writes, leaving the
        /// firmware's own brightness untouched. Fixed holds
        /// <see cref="GuideLedBrightness"/>. Battery re-maps the device's
        /// battery percent to brightness on a slow cadence, floored at 10
        /// so a low battery stays visible. Xbox One and later pads take
        /// the GIP LED command over the \\.\XboxGIP interface (USB only,
        /// XboxGipGuideLedWriter). The 2015 Steam Controller takes SDL's
        /// process-global home-LED hint (SteamHomeLedSetter). Switch Pro
        /// Controllers, right Joy-Cons, the combined pair, and the
        /// charging grip take per-device SDL_SetJoystickLED
        /// (SwitchHomeLedSetter).</summary>
        public GuideLedMode GuideLedMode
        {
            get => _guideLedMode;
            set
            {
                if (SetProperty(ref _guideLedMode, value))
                    OnPropertyChanged(nameof(IsGuideLedFixed));
            }
        }

        /// <summary>True when <see cref="GuideLedMode"/> is Fixed. Gates
        /// the brightness slider row in the Lighting group.</summary>
        [XmlIgnore]
        public bool IsGuideLedFixed => _guideLedMode == GuideLedMode.Fixed;

        private int _guideLedBrightness = 100;
        /// <summary>Fixed-mode Guide LED brightness percent, 0 (off) to
        /// 100 (full). The writers scale it onto each device's own range
        /// (0-47 for GIP per MS-GIPUSB, 0..1 for the SDL hint, a 4-bit
        /// subcommand 0x38 intensity for the Switch home LED).</summary>
        public int GuideLedBrightness
        {
            get => _guideLedBrightness;
            set => SetProperty(ref _guideLedBrightness, Math.Clamp(value, 0, 100));
        }

        // ────────────────────────────────────────────────
        //  Lightbar — unified mode picker. Replaces the old separate
        //  LightbarEnabled and AudioLightbarEnabled toggles. The legacy
        //  bools still exist below for XML round-trip and migration on
        //  load (SettingsService.ApplyDeviceSlotConfigs maps them into
        //  LightbarMode if LightbarMode is at its default).
        // ────────────────────────────────────────────────

        private LightbarMode _lightbarMode = LightbarMode.PlayerNumber;
        /// <summary>Active lightbar BASE effect. PlayerNumber (default,
        /// #191) idles on the Sony player color for the virtual
        /// controller's number and lets a game's write persist for the
        /// session. Off is a deliberate hard-off that paints black every
        /// dispatch (the stealth choice). Animated modes (Breathing /
        /// Rainbow / ColorCycle / Audio*) run on the dispatcher's
        /// periodic timer. The InputReactive* values still live in the
        /// enum for XML round-trip but are migrated on load to
        /// <see cref="InputReactiveMode"/>; see SettingsService's
        /// ApplyDeviceSlotConfigData.</summary>
        public LightbarMode LightbarMode
        {
            get => _lightbarMode;
            set
            {
                if (SetProperty(ref _lightbarMode, value))
                {
                    OnPropertyChanged(nameof(ShowPaletteForBase));
                    OnPropertyChanged(nameof(ShowPaletteForOverlay));
                }
            }
        }

        private InputReactiveMode _inputReactiveMode = InputReactiveMode.Off;
        /// <summary>Active input-reactive OVERLAY effect. Layered on
        /// top of <see cref="LightbarMode"/> — when a button press
        /// pulses, this overlay's color blends over the base color by
        /// the pulse intensity (full override at intensity 1.0, fades
        /// back to base as intensity decays to 0). Macro lightbar
        /// overrides still beat both. Off means no overlay.</summary>
        public InputReactiveMode InputReactiveMode
        {
            get => _inputReactiveMode;
            set
            {
                if (SetProperty(ref _inputReactiveMode, value))
                {
                    OnPropertyChanged(nameof(IsInputReactiveActive));
                    OnPropertyChanged(nameof(ShowPaletteForBase));
                    OnPropertyChanged(nameof(ShowPaletteForOverlay));
                    OnPropertyChanged(nameof(IsInputReactiveFixed));
                }
            }
        }

        /// <summary>True when the input-reactive overlay is enabled
        /// (any non-Off variant). UI binds Hold / Decay slider
        /// visibility to this.</summary>
        public bool IsInputReactiveActive => _inputReactiveMode != InputReactiveMode.Off;

        /// <summary>True when the palette editor is owned by the
        /// LightbarMode = ColorCycle base mode. Drives the palette
        /// instance that lives under the LightbarMode dropdown so its
        /// settings sit directly below the dropdown that revealed them.</summary>
        public bool ShowPaletteForBase =>
            _lightbarMode == LightbarMode.ColorCycle;

        /// <summary>True when the palette editor is owned by the
        /// InputReactive = Cycle overlay AND ColorCycle isn't the base
        /// (so the palette never renders twice). Drives the palette
        /// instance that lives under the InputReactive dropdown so a
        /// user picking Cycle there gets the editor next to the dropdown
        /// they just used.</summary>
        public bool ShowPaletteForOverlay =>
            _inputReactiveMode == InputReactiveMode.Cycle
            // The "AND ColorCycle isn't the base" half of this property's own
            // doc was never implemented, so base=ColorCycle + overlay=Cycle
            // rendered the palette editor TWICE, once above the InputReactive
            // dropdown and once below it, both bound to the same colors. Three
            // comments (here and at PadPage.xaml:8142) asserted the exclusion
            // that this line now actually performs (round 34).
            ;
            // The base-is-cycle exclusion belonged to the era when both modes
            // stepped ONE collection, where a second editor was a duplicate view
            // of the same colors. They own separate collections now, so the
            // exclusion hid the overlay's OWN palette whenever the base was also
            // a cycle, while the dispatcher kept stepping it. Two editors on
            // screen is the correct rendering of two palettes.

        /// <summary>True when the input-reactive overlay is the
        /// Fixed variant — the color picker for the per-press flash
        /// color shows in this case (separate from the base
        /// LightbarRed/Green/Blue used by Static / Breathing).</summary>
        public bool IsInputReactiveFixed =>
            _inputReactiveMode == InputReactiveMode.Fixed;

        // Per-press flash color used by InputReactiveMode.Fixed. Kept
        // separate from LightbarRed/Green/Blue so users can layer
        // (e.g. Static blue base + white reactive flash on press).
        // Defaults to white so a new Fixed selection produces a
        // visible flash without the user immediately reaching for
        // the picker.
        private byte _inputReactiveR = 0xFF;
        public byte InputReactiveR
        {
            get => _inputReactiveR;
            set => SetProperty(ref _inputReactiveR, value);
        }

        private byte _inputReactiveG = 0xFF;
        public byte InputReactiveG
        {
            get => _inputReactiveG;
            set => SetProperty(ref _inputReactiveG, value);
        }

        private byte _inputReactiveB = 0xFF;
        public byte InputReactiveB
        {
            get => _inputReactiveB;
            set => SetProperty(ref _inputReactiveB, value);
        }

        private int _lightbarPeriodMs = 3000;
        /// <summary>Animation period in milliseconds for time-based modes:
        /// one full Breathing fade-in/out cycle, one full Rainbow hue
        /// rotation, one full ColorCycle palette traversal, and the hue
        /// rotation speed for AudioPulseRainbow. Clamped 250..10000.</summary>
        public int LightbarPeriodMs
        {
            get => _lightbarPeriodMs;
            set => SetProperty(ref _lightbarPeriodMs, Math.Clamp(value, 250, 10000));
        }

        private bool _lightbarColorCycleSmooth = true;
        /// <summary>ColorCycle interpolation: true blends linearly between
        /// adjacent palette entries, false hops instantly at each step.</summary>
        public bool LightbarColorCycleSmooth
        {
            get => _lightbarColorCycleSmooth;
            set => SetProperty(ref _lightbarColorCycleSmooth, value);
        }

        private bool _peripheralLightingEnabled;
        /// <summary>Whether this virtual controller lights a mouse or
        /// keyboard whose own software sets its lighting (#494). Off by
        /// default, so assigning a keyboard for its keys never repaints it.
        /// The vendor lighting rows ignore it, since lighting is all they
        /// carry.</summary>
        public bool PeripheralLightingEnabled
        {
            get => _peripheralLightingEnabled;
            set
            {
                if (_peripheralLightingEnabled == value) return;
                // The pair first: the change notice runs a dispatcher pass,
                // which reads it.
                PublishPeripheralClaim(value, _peripheralClaimLevel);
                SetProperty(ref _peripheralLightingEnabled, value);
            }
        }

        private PeripheralClaimLevel _peripheralClaimLevel = PeripheralClaimLevel.Colors;
        /// <summary>How firmly this virtual controller may hold the device's
        /// lighting while it lights it (#494), the Lighting group's Lighting
        /// Hold. It qualifies <see cref="PeripheralLightingEnabled"/> for
        /// the same (slot, device) pair and starts at the lowest hold, so a
        /// device is asked for nothing but its colors until its own group
        /// says more. Only a device that offers a hold shows the choice,
        /// and a backend holds a device at no more than it offers. A vendor
        /// row and a unit row have no such choice and ask for colors alone.
        /// A value the enum does not name leaves the property as it was:
        /// the clipboard carries the number, and a number with no name
        /// would go out as a level nobody chose and fail the next save,
        /// which writes the name.</summary>
        public PeripheralClaimLevel PeripheralClaimLevel
        {
            get => _peripheralClaimLevel;
            set
            {
                if (!Enum.IsDefined(value) || _peripheralClaimLevel == value) return;
                PublishPeripheralClaim(_peripheralLightingEnabled, value);
                SetProperty(ref _peripheralClaimLevel, value);
            }
        }

        private string _keyLighting = string.Empty;
        private PadForge.Common.Input.Peripherals.KeyLightingSettings _keyLightingParsed =
            PadForge.Common.Input.Peripherals.KeyLightingSettings.Empty;

        /// <summary>This device's light colors on this virtual controller,
        /// per shift layer (#557), the Lighting group's Key Colors or Zone
        /// Colors card, in the text form
        /// <see cref="PadForge.Common.Input.Peripherals.KeyLightingSettings"/>
        /// reads and writes. A set value is read and written back, so equal
        /// colors always save as equal text, and a part the reader does not
        /// know is dropped.</summary>
        public string KeyLighting
        {
            get => _keyLighting;
            set
            {
                var parsed = PadForge.Common.Input.Peripherals.KeyLightingSettings.Parse(value);
                string text = parsed.Format();
                if (string.Equals(_keyLighting, text, StringComparison.Ordinal)) return;
                // The parsed form first: the change notice runs a dispatcher
                // pass, which reads it.
                System.Threading.Volatile.Write(ref _keyLightingParsed, parsed);
                SetProperty(ref _keyLighting, text);
            }
        }

        /// <summary>The colors <see cref="KeyLighting"/> holds, whole, for
        /// the dispatcher's thread.</summary>
        internal PadForge.Common.Input.Peripherals.KeyLightingSettings KeyLightingParsed
            => System.Threading.Volatile.Read(ref _keyLightingParsed);

        private string _ledStripCounts = string.Empty;
        private IReadOnlyList<int> _ledStripCountsParsed = PadForge.Common.Input.Peripherals.StripCounts.None;

        /// <summary>How many LEDs each strip of this device has (#557), the
        /// Lighting group's LED Strips card, in the text form
        /// <see cref="PadForge.Common.Input.Peripherals.StripCounts"/> reads and
        /// writes. Empty for a device whose strips no count was set for.</summary>
        public string LedStripCounts
        {
            get => _ledStripCounts;
            set
            {
                var parsed = PadForge.Common.Input.Peripherals.StripCounts.Parse(value);
                string text = PadForge.Common.Input.Peripherals.StripCounts.Format(parsed);
                if (string.Equals(_ledStripCounts, text, StringComparison.Ordinal)) return;
                // The parsed form first: the change notice runs a dispatcher
                // pass, which reads it.
                System.Threading.Volatile.Write(ref _ledStripCountsParsed, parsed);
                SetProperty(ref _ledStripCounts, text);
            }
        }

        /// <summary>The counts <see cref="LedStripCounts"/> holds, whole, for
        /// the dispatcher's thread.</summary>
        internal IReadOnlyList<int> LedStripCountsParsed
            => System.Threading.Volatile.Read(ref _ledStripCountsParsed);

        /// <summary>Sets the count of strip <paramref name="number"/>, from 1.</summary>
        internal void SetLedStripCount(int number, int count)
            => LedStripCounts = PadForge.Common.Input.Peripherals.StripCounts.Format(
                PadForge.Common.Input.Peripherals.StripCounts.With(LedStripCountsParsed, number, count));

        // Bit 8 the switch, the low byte the hold. One field, so a reader
        // on another thread never pairs the switch of one moment with the
        // hold of the next.
        private int _peripheralClaim = (int)PeripheralClaimLevel.Colors;

        private void PublishPeripheralClaim(bool enabled, PeripheralClaimLevel level)
            => System.Threading.Volatile.Write(ref _peripheralClaim, (enabled ? 0x100 : 0) | ((int)level & 0xFF));

        /// <summary>The Control This Device's Lighting switch and the
        /// Lighting Hold as they stood together, in one read. The
        /// dispatcher's pass can run on its timer's thread while a load
        /// writes the two one after the other on the UI thread, in the
        /// order that keeps every pair in between a safe one. True when the
        /// switch is on.</summary>
        internal bool PeripheralLightingClaim(out PeripheralClaimLevel level)
        {
            int pair = System.Threading.Volatile.Read(ref _peripheralClaim);
            level = (PeripheralClaimLevel)(pair & 0xFF);
            return (pair & 0x100) != 0;
        }

        private int _lightbarRainbowBrightness = 100;
        /// <summary>Rainbow mode brightness, 0..100. The base Rainbow effect
        /// runs at full HSV value (V=1.0) which the firmware renders as
        /// peak brightness — fine for showcasing the lightbar but visually
        /// loud at night / desk distance. This scales the final RGB output
        /// linearly so the user can dim Rainbow without affecting other
        /// modes' colors. Static / Breathing / AudioPulse already let the
        /// user pick a darker base RGB; Rainbow has hardcoded saturation
        /// and hue progression so it's the one mode that needs an explicit
        /// brightness control.</summary>
        public int LightbarRainbowBrightness
        {
            get => _lightbarRainbowBrightness;
            set => SetProperty(ref _lightbarRainbowBrightness, Math.Clamp(value, 0, 100));
        }

        // Screen Color (#559): which part of which display, and what to do
        // with its colors.
        private string _screenColorDisplay = string.Empty;
        /// <summary>The GDI name of the display Screen Color reads, or empty
        /// for the primary display. A name no longer attached reads the
        /// primary.</summary>
        public string ScreenColorDisplay
        {
            get => _screenColorDisplay;
            set => SetProperty(ref _screenColorDisplay, value ?? string.Empty);
        }

        private ScreenColorArea _screenColorArea = ScreenColorArea.WholeScreen;
        public ScreenColorArea ScreenColorArea
        {
            get => _screenColorArea;
            set => SetProperty(ref _screenColorArea, value);
        }

        private int _screenColorLeft = 25;
        public int ScreenColorLeft
        {
            get => _screenColorLeft;
            set => SetProperty(ref _screenColorLeft, Math.Clamp(value, 0, 99));
        }

        private int _screenColorTop = 25;
        public int ScreenColorTop
        {
            get => _screenColorTop;
            set => SetProperty(ref _screenColorTop, Math.Clamp(value, 0, 99));
        }

        private int _screenColorWidth = 50;
        public int ScreenColorWidth
        {
            get => _screenColorWidth;
            set => SetProperty(ref _screenColorWidth, Math.Clamp(value, 1, 100));
        }

        private int _screenColorHeight = 50;
        public int ScreenColorHeight
        {
            get => _screenColorHeight;
            set => SetProperty(ref _screenColorHeight, Math.Clamp(value, 1, 100));
        }

        private ScreenColorMethod _screenColorMethod = ScreenColorMethod.MostCommon;
        public ScreenColorMethod ScreenColorMethod
        {
            get => _screenColorMethod;
            set => SetProperty(ref _screenColorMethod, value);
        }

        private int _screenColorSaturation = 100;
        public int ScreenColorSaturation
        {
            get => _screenColorSaturation;
            set => SetProperty(ref _screenColorSaturation, Math.Clamp(value, 0, 200));
        }

        private int _screenColorBrightness = 100;
        public int ScreenColorBrightness
        {
            get => _screenColorBrightness;
            set => SetProperty(ref _screenColorBrightness, Math.Clamp(value, 0, 100));
        }

        private int _screenColorSmoothing = 30;
        public int ScreenColorSmoothing
        {
            get => _screenColorSmoothing;
            set => SetProperty(ref _screenColorSmoothing, Math.Clamp(value, 0, 100));
        }

        private bool _screenColorSpread = true;
        /// <summary>On a device with more than one light, each light shows its
        /// own spot of the area. Off, the device shows one color.</summary>
        public bool ScreenColorSpread
        {
            get => _screenColorSpread;
            set => SetProperty(ref _screenColorSpread, value);
        }

        // ── ApexFlux Opt-In Hybrid Trigger/Haptic Arbiter (Apex 5) ────
        private bool _apexFluxHybridEnabled;
        /// <summary>Opt-in hybrid DualSense + audio-fallback arbiter for Flydigi Apex 5.</summary>
        public bool ApexFluxHybridEnabled
        {
            get => _apexFluxHybridEnabled;
            set => SetProperty(ref _apexFluxHybridEnabled, value);
        }

        private int _apexFluxHoldoverMs = (int)PadForge.Engine.ApexFlux.ApexFluxArbiterConfig.DefaultHoldoverGraceMs;
        /// <summary>DualSense stream-drop holdover grace window in ms (1500–3000).</summary>
        public int ApexFluxHoldoverMs
        {
            get => _apexFluxHoldoverMs;
            set => SetProperty(ref _apexFluxHoldoverMs, Math.Clamp(value,
                (int)PadForge.Engine.ApexFlux.ApexFluxArbiterConfig.MinHoldoverGraceMs,
                (int)PadForge.Engine.ApexFlux.ApexFluxArbiterConfig.MaxHoldoverGraceMs));
        }

        private bool _apexFluxManualMute;
        /// <summary>Manual mute override for ApexFlux (forces PAUSED_SUSPENDED + General teardown).</summary>
        public bool ApexFluxManualMute
        {
            get => _apexFluxManualMute;
            set => SetProperty(ref _apexFluxManualMute, value);
        }

        private double _apexFluxTransientSensitivity = 2.5;
        /// <summary>Audio-gating transient sensitivity multiplier (0.5-8.0).</summary>
        public double ApexFluxTransientSensitivity
        {
            get => _apexFluxTransientSensitivity;
            set => SetProperty(ref _apexFluxTransientSensitivity, Math.Clamp(value, 0.5, 8.0));
        }

        private int _apexFluxPullDeadzonePercent = 8;
        /// <summary>Minimum trigger travel (%) before dynamic audio triggers engage (0-30).</summary>
        public int ApexFluxPullDeadzonePercent
        {
            get => _apexFluxPullDeadzonePercent;
            set => SetProperty(ref _apexFluxPullDeadzonePercent, Math.Clamp(value, 0, 30));
        }

        private int _apexFluxMaxTriggerForcePercent = 85;
        /// <summary>Maximum allowed trigger servo force (%) in AUDIO_FALLBACK (10-100).</summary>
        public int ApexFluxMaxTriggerForcePercent
        {
            get => _apexFluxMaxTriggerForcePercent;
            set => SetProperty(ref _apexFluxMaxTriggerForcePercent, Math.Clamp(value, 10, 100));
        }

        private int _apexFluxGripGainPercent = 75;
        /// <summary>Grip rumble gain (%) in AUDIO_FALLBACK (0-100).</summary>
        public int ApexFluxGripGainPercent
        {
            get => _apexFluxGripGainPercent;
            set => SetProperty(ref _apexFluxGripGainPercent, Math.Clamp(value, 0, 100));
        }

#if DEBUG
        private bool _apexFluxTelemetryLogEnabled = true;
#else
        private bool _apexFluxTelemetryLogEnabled;
#endif
        /// <summary>Enables dry-run / diagnostic CSV telemetry logging to apexflux_audio_telemetry.csv.</summary>
        public bool ApexFluxTelemetryLogEnabled
        {
            get => _apexFluxTelemetryLogEnabled;
            set => SetProperty(ref _apexFluxTelemetryLogEnabled, value);
        }

        // Overlay transparency, fade duration, and per-action toggles (fully opaque by default)
        private int _apexFluxOverlayOpacityPercent = 100;
        public int ApexFluxOverlayOpacityPercent
        {
            get => _apexFluxOverlayOpacityPercent;
            set => SetProperty(ref _apexFluxOverlayOpacityPercent, Math.Clamp(value, 30, 100));
        }

        private double _apexFluxOverlayDurationSeconds = 1.5;
        public double ApexFluxOverlayDurationSeconds
        {
            get => _apexFluxOverlayDurationSeconds;
            set => SetProperty(ref _apexFluxOverlayDurationSeconds, Math.Clamp(Math.Round(value, 1), 0.5, 4.0));
        }

        public RelayCommand ResetApexFluxOverlayOpacityCommand =>
            _resetApexFluxOverlayOpacity ??= new RelayCommand(() => ApexFluxOverlayOpacityPercent = 100);
        private RelayCommand _resetApexFluxOverlayOpacity;

        public RelayCommand ResetApexFluxOverlayDurationCommand =>
            _resetApexFluxOverlayDuration ??= new RelayCommand(() => ApexFluxOverlayDurationSeconds = 1.5);
        private RelayCommand _resetApexFluxOverlayDuration;

        public RelayCommand ResetApexFluxShortcutHoldMsCommand =>
            _resetApexFluxShortcutHoldMs ??= new RelayCommand(() => ApexFluxShortcutHoldMs = 500);
        private RelayCommand _resetApexFluxShortcutHoldMs;

        private bool _apexFluxOverlayProfileCalEnabled = true;
        public bool ApexFluxOverlayProfileCalEnabled
        {
            get => _apexFluxOverlayProfileCalEnabled;
            set => SetProperty(ref _apexFluxOverlayProfileCalEnabled, value);
        }

        private bool _apexFluxOverlayWeaponCalEnabled = true;
        public bool ApexFluxOverlayWeaponCalEnabled
        {
            get => _apexFluxOverlayWeaponCalEnabled;
            set => SetProperty(ref _apexFluxOverlayWeaponCalEnabled, value);
        }

        private bool _apexFluxOverlayLoadoutSwitchEnabled = true;
        public bool ApexFluxOverlayLoadoutSwitchEnabled
        {
            get => _apexFluxOverlayLoadoutSwitchEnabled;
            set => SetProperty(ref _apexFluxOverlayLoadoutSwitchEnabled, value);
        }

        private bool _apexFluxLoadoutRumbleEnabled = true;
        public bool ApexFluxLoadoutRumbleEnabled
        {
            get => _apexFluxLoadoutRumbleEnabled;
            set => SetProperty(ref _apexFluxLoadoutRumbleEnabled, value);
        }

        private bool _apexFluxOverlayWeaponSwapEnabled = true;
        public bool ApexFluxOverlayWeaponSwapEnabled
        {
            get => _apexFluxOverlayWeaponSwapEnabled;
            set => SetProperty(ref _apexFluxOverlayWeaponSwapEnabled, value);
        }

        private bool _apexFluxAudioAssistInDualSense;
        /// <summary>Optional Hybrid Audio Assist: fills quiet gaps (e.g. melee attacks with no
        /// DualSense trigger/rumble) using gated audio while native DualSense triggers are idle.</summary>
        public bool ApexFluxAudioAssistInDualSense
        {
            get => _apexFluxAudioAssistInDualSense;
            set => SetProperty(ref _apexFluxAudioAssistInDualSense, value);
        }

        // ApexFlux presets, library scanner, auto-calibration, and Space Station yield
        private bool _apexFluxAutoMatchCuratedGames = true;
        public bool ApexFluxAutoMatchCuratedGames
        {
            get => _apexFluxAutoMatchCuratedGames;
            set => SetProperty(ref _apexFluxAutoMatchCuratedGames, value);
        }

        private bool _apexFluxDynamicGameThemeEnabled = false;
        public bool ApexFluxDynamicGameThemeEnabled
        {
            get => _apexFluxDynamicGameThemeEnabled;
            set
            {
                if (SetProperty(ref _apexFluxDynamicGameThemeEnabled, value))
                {
                    PadForge.Common.Themes.ApexFluxDynamicThemeService.DynamicThemeOptInActive = value;
                    SyncDynamicThemeForCurrentPreset();
                }
            }
        }

        private string _apexFluxDefaultPresetId = "genre:balanced";
        public string ApexFluxDefaultPresetId
        {
            get => _apexFluxDefaultPresetId;
            set
            {
                string next = string.IsNullOrWhiteSpace(value) ? "genre:balanced" : value;
                if (SetProperty(ref _apexFluxDefaultPresetId, next))
                {
                    OnPropertyChanged(nameof(IsSelectedApexFluxPresetDefault));
                    OnPropertyChanged(nameof(CanSetSelectedApexFluxPresetAsDefault));
                    OnPropertyChanged(nameof(ApexFluxDefaultPresetButtonText));
                    OnPropertyChanged(nameof(IsApexFluxDefaultPresetCustomised));
                }
            }
        }

        private bool _apexFluxYieldToSpaceStation;
        public bool ApexFluxYieldToSpaceStation
        {
            get => _apexFluxYieldToSpaceStation;
            set => SetProperty(ref _apexFluxYieldToSpaceStation, value);
        }

        private bool _suppressPresetAutoApply;
        private string _apexFluxSelectedPresetId = "genre:balanced";
        public string ApexFluxSelectedPresetId
        {
            get => _apexFluxSelectedPresetId;
            set
            {
                if (string.IsNullOrWhiteSpace(value) || value.StartsWith("__hdr:", StringComparison.Ordinal)) return;
                if (SetProperty(ref _apexFluxSelectedPresetId, value))
                {
                    RefreshCalibratedHistory();
                    OnPropertyChanged(nameof(IsSelectedApexFluxPresetCustom));
                    OnPropertyChanged(nameof(CanDeleteSelectedApexFluxPreset));
                    OnPropertyChanged(nameof(IsSelectedApexFluxPresetDefault));
                    OnPropertyChanged(nameof(CanSetSelectedApexFluxPresetAsDefault));
                    OnPropertyChanged(nameof(ApexFluxDefaultPresetButtonText));
                    OnPropertyChanged(nameof(HasSelectedApexFluxCustomBanner));
                    if (!_suppressPresetAutoApply)
                    {
                        ApplyPresetById(value);
                        SyncDynamicThemeForCurrentPreset();
                    }
                }
            }
        }

        internal void SetApexFluxSelectedPresetIdSilent(string value)
        {
            if (string.IsNullOrWhiteSpace(value) || value.StartsWith("__hdr:", StringComparison.Ordinal)) return;
            _suppressPresetAutoApply = true;
            try { ApexFluxSelectedPresetId = value; }
            finally { _suppressPresetAutoApply = false; }
        }

        private void ApplyPresetById(string presetId)
        {
            if (PadForge.Engine.ApexFlux.ApexFluxCustomPresetStore.IsCustomPresetId(presetId))
            {
                var custom = PadForge.Engine.ApexFlux.ApexFluxCustomPresetStore.Default.FindById(presetId);
                if (custom != null)
                {
                    ApplyCustomApexFluxPreset(custom);
                    return;
                }
            }
            var latestCal = PadForge.Engine.ApexFlux.ApexFluxCalibrationStore.Default.GetLatestForPreset(presetId);
            if (latestCal != null)
            {
                ApplyCalibratedSnapshot(latestCal);
                return;
            }
            ApplyBasePresetById(presetId);
        }

        public bool IsSelectedApexFluxPresetDefault =>
            string.Equals(_apexFluxSelectedPresetId, _apexFluxDefaultPresetId, StringComparison.OrdinalIgnoreCase);

        public bool CanSetSelectedApexFluxPresetAsDefault => !IsSelectedApexFluxPresetDefault;

        public bool IsApexFluxDefaultPresetCustomised =>
            !string.Equals(_apexFluxDefaultPresetId, "genre:balanced", StringComparison.OrdinalIgnoreCase);

        public string ApexFluxDefaultPresetButtonText =>
            IsSelectedApexFluxPresetDefault ? "Default ✓" : "Set as Default";

        public bool HasSelectedApexFluxCustomBanner =>
            PadForge.Common.Themes.ApexFluxDynamicThemeService.HasCustomBanner(_apexFluxSelectedPresetId);

        internal void SyncDynamicThemeForCurrentPreset()
        {
            PadForge.Common.Themes.ApexFluxDynamicThemeService.DynamicThemeOptInActive = _apexFluxDynamicGameThemeEnabled;
            if (!_apexFluxDynamicGameThemeEnabled)
            {
                PadForge.Common.Themes.ApexFluxDynamicThemeService.ClearGameTheme();
                return;
            }

            string id = _apexFluxSelectedPresetId;
            if (string.IsNullOrWhiteSpace(id))
            {
                PadForge.Common.Themes.ApexFluxDynamicThemeService.ClearGameTheme();
                return;
            }

            bool hasCustomBanner = PadForge.Common.Themes.ApexFluxDynamicThemeService.HasCustomBanner(id);
            if (PadForge.Engine.ApexFlux.ApexFluxCustomPresetStore.IsCustomPresetId(id))
            {
                var custom = PadForge.Engine.ApexFlux.ApexFluxCustomPresetStore.Default.FindById(id);
                if (custom != null
                    && (!string.Equals(custom.Id, PadForge.Engine.ApexFlux.ApexFluxCustomPresetStore.DefaultCustomId, StringComparison.OrdinalIgnoreCase)
                        || hasCustomBanner))
                {
                    PadForge.Common.Themes.ApexFluxDynamicThemeService.ApplyForDetectedGame(id, custom.DisplayName, null, enabled: true);
                    return;
                }
            }
            else
            {
                var preset = PadForge.Engine.ApexFlux.ApexFluxPresets.FindById(id);
                if (preset != null && (!preset.IsGenreStarter || hasCustomBanner))
                {
                    PadForge.Common.Themes.ApexFluxDynamicThemeService.ApplyForDetectedGame(id, preset.DisplayName, null, enabled: true);
                    return;
                }
            }

            PadForge.Common.Themes.ApexFluxDynamicThemeService.ClearGameTheme();
        }

        public void ApplyDefaultApexFluxPreset()
        {
            string targetId = string.IsNullOrWhiteSpace(_apexFluxDefaultPresetId) ? "genre:balanced" : _apexFluxDefaultPresetId;
            bool exists = PadForge.Engine.ApexFlux.ApexFluxPresets.FindById(targetId) != null
                || (PadForge.Engine.ApexFlux.ApexFluxCustomPresetStore.IsCustomPresetId(targetId)
                    && PadForge.Engine.ApexFlux.ApexFluxCustomPresetStore.Default.FindById(targetId) != null);
            if (!exists)
                targetId = "genre:balanced";

            void DoApply()
            {
                SetApexFluxSelectedPresetIdSilent(targetId);
                ApplyPresetById(targetId);
                OnPropertyChanged(nameof(IsSelectedApexFluxPresetDefault));
                OnPropertyChanged(nameof(CanSetSelectedApexFluxPresetAsDefault));
                OnPropertyChanged(nameof(ApexFluxDefaultPresetButtonText));
                OnPropertyChanged(nameof(HasSelectedApexFluxCustomBanner));
                RefreshCalibratedHistory();
                SyncDynamicThemeForCurrentPreset();
            }
            var app = System.Windows.Application.Current;
            if (app != null && !app.Dispatcher.CheckAccess())
                app.Dispatcher.BeginInvoke(DoApply);
            else
                DoApply();
        }

        public RelayCommand SetSelectedApexFluxPresetAsDefaultCommand =>
            _setSelectedApexFluxPresetAsDefault ??= new RelayCommand(() =>
            {
                if (!string.IsNullOrWhiteSpace(_apexFluxSelectedPresetId))
                {
                    ApexFluxDefaultPresetId = _apexFluxSelectedPresetId;
                    var item = System.Linq.Enumerable.FirstOrDefault(_apexFluxPresetChoices,
                        c => string.Equals(c.Id, _apexFluxSelectedPresetId, StringComparison.OrdinalIgnoreCase));
                    ApexFluxCustomPresetNotice = $"Set \"{item?.DisplayName ?? _apexFluxSelectedPresetId}\" as default startup & idle profile.";
                }
            });
        private RelayCommand _setSelectedApexFluxPresetAsDefault;

        public RelayCommand ResetApexFluxDefaultPresetCommand =>
            _resetApexFluxDefaultPreset ??= new RelayCommand(() =>
            {
                ApexFluxDefaultPresetId = "genre:balanced";
                ApexFluxCustomPresetNotice = "Reset default profile to Balanced (Default).";
            });
        private RelayCommand _resetApexFluxDefaultPreset;

        public RelayCommand BrowseApexFluxCustomBannerCommand =>
            _browseApexFluxCustomBanner ??= new RelayCommand(() =>
            {
                var dlg = new Microsoft.Win32.OpenFileDialog
                {
                    Title = "Select Custom Game Banner Image",
                    Filter = "Image files (*.png;*.jpg;*.jpeg;*.webp;*.bmp)|*.png;*.jpg;*.jpeg;*.webp;*.bmp|All files (*.*)|*.*",
                    CheckFileExists = true,
                };
                if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.FileName))
                {
                    if (PadForge.Common.Themes.ApexFluxDynamicThemeService.SetCustomBanner(_apexFluxSelectedPresetId, dlg.FileName))
                    {
                        OnPropertyChanged(nameof(HasSelectedApexFluxCustomBanner));
                        SyncDynamicThemeForCurrentPreset();
                        ApexFluxCustomPresetNotice = "Saved custom banner override for this game profile.";
                    }
                    else
                    {
                        ApexFluxCustomPresetNotice = "Could not load selected image as a banner.";
                    }
                }
            });
        private RelayCommand _browseApexFluxCustomBanner;

        public RelayCommand ResetApexFluxCustomBannerCommand =>
            _resetApexFluxCustomBanner ??= new RelayCommand(() =>
            {
                PadForge.Common.Themes.ApexFluxDynamicThemeService.ClearCustomBanner(_apexFluxSelectedPresetId);
                OnPropertyChanged(nameof(HasSelectedApexFluxCustomBanner));
                SyncDynamicThemeForCurrentPreset();
                ApexFluxCustomPresetNotice = "Reset banner back to automatic Steam lookup.";
            });
        private RelayCommand _resetApexFluxCustomBanner;

        private void ApplyBasePresetById(string presetId)
        {
            if (PadForge.Engine.ApexFlux.ApexFluxCustomPresetStore.IsCustomPresetId(presetId))
            {
                var custom = PadForge.Engine.ApexFlux.ApexFluxCustomPresetStore.Default.FindById(presetId);
                if (custom != null) ApplyCustomApexFluxPreset(custom);
                return;
            }
            var preset = PadForge.Engine.ApexFlux.ApexFluxPresets.FindById(presetId);
            if (preset != null) ApplyApexFluxPreset(preset);
        }

        public bool IsSelectedApexFluxPresetCustom =>
            PadForge.Engine.ApexFlux.ApexFluxCustomPresetStore.IsCustomPresetId(_apexFluxSelectedPresetId);

        public bool CanDeleteSelectedApexFluxPreset =>
            IsSelectedApexFluxPresetCustom
            && !string.Equals(_apexFluxSelectedPresetId, PadForge.Engine.ApexFlux.ApexFluxCustomPresetStore.DefaultCustomId, StringComparison.OrdinalIgnoreCase);

        private bool _apexFluxCalibratedHistoryOpen;
        public bool ApexFluxCalibratedHistoryOpen
        {
            get => _apexFluxCalibratedHistoryOpen;
            set => SetProperty(ref _apexFluxCalibratedHistoryOpen, value);
        }

        private System.Collections.Generic.IReadOnlyList<PadForge.Engine.ApexFlux.CalibratedPresetEntry> _apexFluxCalibratedHistory =
            Array.Empty<PadForge.Engine.ApexFlux.CalibratedPresetEntry>();
        public System.Collections.Generic.IReadOnlyList<PadForge.Engine.ApexFlux.CalibratedPresetEntry> ApexFluxCalibratedHistory
        {
            get => _apexFluxCalibratedHistory;
            private set
            {
                if (SetProperty(ref _apexFluxCalibratedHistory, value))
                {
                    OnPropertyChanged(nameof(ApexFluxCalibratedHistoryButtonText));
                    OnPropertyChanged(nameof(HasApexFluxCalibratedHistory));
                }
            }
        }

        public bool HasApexFluxCalibratedHistory => _apexFluxCalibratedHistory != null && _apexFluxCalibratedHistory.Count > 0;
        public string ApexFluxCalibratedHistoryButtonText =>
            $"Calibrated ({_apexFluxCalibratedHistory?.Count ?? 0})";

        public void RefreshCalibratedHistory()
        {
            var list = PadForge.Engine.ApexFlux.ApexFluxCalibrationStore.Default.GetForPreset(_apexFluxSelectedPresetId);
            var app = System.Windows.Application.Current;
            if (app != null && !app.Dispatcher.CheckAccess())
                app.Dispatcher.BeginInvoke(() => { ApexFluxCalibratedHistory = list; RefreshWeaponProfileUi(); });
            else
            {
                ApexFluxCalibratedHistory = list;
                RefreshWeaponProfileUi();
            }
        }

        public void ApplyCalibratedSnapshot(PadForge.Engine.ApexFlux.CalibratedPresetEntry entry)
        {
            if (entry == null) return;
            void DoApply()
            {
                SetApexFluxSelectedPresetIdSilent(entry.PresetId);
                ApexFluxHybridEnabled = true;
                Apex5Custom12ZoneEnabled = true;
                PeripheralLightingEnabled = true;
                ApexFluxTransientSensitivity = entry.Sensitivity;
                ApexFluxGripGainPercent = entry.GripGainPercent;
                ApexFluxPullDeadzonePercent = entry.PullDeadzonePercent;
                ApexFluxMaxTriggerForcePercent = entry.MaxTriggerForcePercent;
                ApexFluxAudioAssistInDualSense = entry.AudioAssist;
                ApexFluxCalibratedLightSubShare = entry.LightSubShareAnchor;
                ApexFluxCalibratedHeavySubShare = entry.HeavySubShareAnchor;
                if (entry.TriggerScheme.HasValue)
                    ApexFluxTriggerScheme = entry.TriggerScheme.Value;
                else
                {
                    var basePreset = PadForge.Engine.ApexFlux.ApexFluxPresets.FindById(entry.PresetId);
                    if (basePreset != null) ApexFluxTriggerScheme = basePreset.RecommendedTriggerScheme;
                }
                ApexFluxChargeRampSpeed = entry.ChargeRampSpeed;
            }
            var app = System.Windows.Application.Current;
            if (app != null && !app.Dispatcher.CheckAccess())
                app.Dispatcher.BeginInvoke(DoApply);
            else
                DoApply();
        }

        public RelayCommand ToggleApexFluxCalibratedHistoryCommand =>
            _toggleApexFluxCalibratedHistory ??= new RelayCommand(() =>
            {
                RefreshCalibratedHistory();
                ApexFluxCalibratedHistoryOpen = !ApexFluxCalibratedHistoryOpen;
            });
        private RelayCommand _toggleApexFluxCalibratedHistory;

        public RelayCommand<PadForge.Engine.ApexFlux.CalibratedPresetEntry> ApplyCalibratedSnapshotCommand =>
            _applyCalibratedSnapshot ??= new RelayCommand<PadForge.Engine.ApexFlux.CalibratedPresetEntry>(entry =>
                ApplyCalibratedSnapshot(entry));
        private RelayCommand<PadForge.Engine.ApexFlux.CalibratedPresetEntry> _applyCalibratedSnapshot;

        public RelayCommand<PadForge.Engine.ApexFlux.CalibratedPresetEntry> DeleteCalibratedSnapshotCommand =>
            _deleteCalibratedSnapshot ??= new RelayCommand<PadForge.Engine.ApexFlux.CalibratedPresetEntry>(entry =>
            {
                if (entry != null && PadForge.Engine.ApexFlux.ApexFluxCalibrationStore.Default.DeleteSnapshot(entry.Id))
                {
                    RefreshCalibratedHistory();
                    PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.SyncWithSavedHistory(ApexFluxSelectedPresetId);
                }
            });
        private RelayCommand<PadForge.Engine.ApexFlux.CalibratedPresetEntry> _deleteCalibratedSnapshot;

        private readonly System.Collections.ObjectModel.ObservableCollection<ApexFluxPresetMenuItem> _apexFluxPresetChoices =
            new(ApexFluxPresetMenuItem.BuildMenu());
        public System.Collections.ObjectModel.ObservableCollection<ApexFluxPresetMenuItem> ApexFluxPresetChoices => _apexFluxPresetChoices;

        public void RefreshApexFluxPresetChoices()
        {
            string keepId = _apexFluxSelectedPresetId;
            var latest = ApexFluxPresetMenuItem.BuildMenu();

            // Remove deleted items without replacing ItemsSource (so WPF ComboBox keeps selection).
            for (int i = _apexFluxPresetChoices.Count - 1; i >= 0; i--)
            {
                if (!System.Linq.Enumerable.Any(latest, x => string.Equals(x.Id, _apexFluxPresetChoices[i].Id, StringComparison.OrdinalIgnoreCase)))
                    _apexFluxPresetChoices.RemoveAt(i);
            }
            // Append newly created items in-place.
            foreach (var item in latest)
            {
                if (!System.Linq.Enumerable.Any(_apexFluxPresetChoices, x => string.Equals(x.Id, item.Id, StringComparison.OrdinalIgnoreCase)))
                    _apexFluxPresetChoices.Add(item);
            }

            if (!string.IsNullOrEmpty(keepId))
                _apexFluxSelectedPresetId = keepId;
            OnPropertyChanged(nameof(ApexFluxSelectedPresetId));
            OnPropertyChanged(nameof(IsSelectedApexFluxPresetCustom));
            OnPropertyChanged(nameof(CanDeleteSelectedApexFluxPreset));
        }

        private bool _newApexFluxPresetPanelOpen;
        public bool NewApexFluxPresetPanelOpen
        {
            get => _newApexFluxPresetPanelOpen;
            set => SetProperty(ref _newApexFluxPresetPanelOpen, value);
        }

        private string _newApexFluxPresetName = string.Empty;
        public string NewApexFluxPresetName
        {
            get => _newApexFluxPresetName;
            set => SetProperty(ref _newApexFluxPresetName, value);
        }

        private string _newApexFluxPresetExeHint = string.Empty;
        public string NewApexFluxPresetExeHint
        {
            get => _newApexFluxPresetExeHint;
            set => SetProperty(ref _newApexFluxPresetExeHint, value);
        }

        private string _apexFluxCustomPresetNotice = string.Empty;
        public string ApexFluxCustomPresetNotice
        {
            get => _apexFluxCustomPresetNotice;
            private set => SetProperty(ref _apexFluxCustomPresetNotice, value);
        }

        private static string NormalizeShortcutOrDefault(string value, string fallback)
        {
            string norm = NormalizeLoadoutShortcut(value);
            return string.IsNullOrEmpty(norm) ? fallback : norm;
        }

        private string _apexFluxCalibrationHotkey = PadForge.Engine.ApexFlux.ApexFluxHotkeyParser.DefaultHotkeyText;
        public string ApexFluxCalibrationHotkey
        {
            get => _apexFluxCalibrationHotkey;
            set
            {
                string norm = NormalizeLoadoutShortcut(value);
                if (SetProperty(ref _apexFluxCalibrationHotkey, norm))
                    PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.SetHotkey(norm);
            }
        }

        private bool _apexFluxCalibrationHotkeyIsHold;
        public bool ApexFluxCalibrationHotkeyIsHold
        {
            get => _apexFluxCalibrationHotkeyIsHold;
            set
            {
                if (SetProperty(ref _apexFluxCalibrationHotkeyIsHold, value))
                    PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.NotifyShortcutModesChanged(this);
            }
        }

        public RelayCommand ClearApexFluxCalibrationHotkeyCommand =>
            _clearApexFluxCalibrationHotkey ??= new RelayCommand(() => ApexFluxCalibrationHotkey = string.Empty);
        private RelayCommand _clearApexFluxCalibrationHotkey;

        public RelayCommand ResetApexFluxCalibrationHotkeyCommand =>
            _resetApexFluxCalibrationHotkey ??= new RelayCommand(() =>
            {
                ApexFluxCalibrationHotkey = PadForge.Engine.ApexFlux.ApexFluxHotkeyParser.DefaultHotkeyText;
                ApexFluxCalibrationHotkeyIsHold = false;
            });
        private RelayCommand _resetApexFluxCalibrationHotkey;

        public string ApexFluxRecordProfileHotkeyButtonText =>
            PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.IsCapturingProfileHotkey
                ? "Press key/pad..."
                : "Record";

        public RelayCommand RecordApexFluxCalibrationHotkeyCommand =>
            _recordApexFluxCalibrationHotkey ??= new RelayCommand(() =>
            {
                HookCalibrationEvents();
                PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.ToggleCaptureHotkey(this, target: 1);
            });
        private RelayCommand _recordApexFluxCalibrationHotkey;

        private string _apexFluxWeaponCalibrationHotkey = PadForge.Engine.ApexFlux.ApexFluxHotkeyParser.DefaultWeaponHotkeyText;
        public string ApexFluxWeaponCalibrationHotkey
        {
            get => _apexFluxWeaponCalibrationHotkey;
            set
            {
                string norm = NormalizeLoadoutShortcut(value);
                if (SetProperty(ref _apexFluxWeaponCalibrationHotkey, norm))
                    PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.SetWeaponHotkey(norm);
            }
        }

        private bool _apexFluxWeaponCalibrationHotkeyIsHold;
        public bool ApexFluxWeaponCalibrationHotkeyIsHold
        {
            get => _apexFluxWeaponCalibrationHotkeyIsHold;
            set
            {
                if (SetProperty(ref _apexFluxWeaponCalibrationHotkeyIsHold, value))
                    PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.NotifyShortcutModesChanged(this);
            }
        }

        public string ApexFluxRecordWeaponHotkeyButtonText =>
            PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.IsCapturingWeaponHotkey
                ? "Press key/pad..."
                : "Record";

        public RelayCommand RecordApexFluxWeaponHotkeyCommand =>
            _recordApexFluxWeaponHotkey ??= new RelayCommand(() =>
            {
                HookCalibrationEvents();
                PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.ToggleCaptureHotkey(this, target: 2);
            });
        private RelayCommand _recordApexFluxWeaponHotkey;

        public RelayCommand ClearApexFluxWeaponCalibrationHotkeyCommand =>
            _clearApexFluxWeaponHotkey ??= new RelayCommand(() => ApexFluxWeaponCalibrationHotkey = string.Empty);
        private RelayCommand _clearApexFluxWeaponHotkey;

        public RelayCommand ResetApexFluxWeaponHotkeyCommand =>
            _resetApexFluxWeaponHotkey ??= new RelayCommand(() =>
            {
                ApexFluxWeaponCalibrationHotkey = string.Empty;
                ApexFluxWeaponCalibrationHotkeyIsHold = true;
            });
        private RelayCommand _resetApexFluxWeaponHotkey;

        private string _apexFluxWeaponSkipHotkey = PadForge.Engine.ApexFlux.ApexFluxHotkeyParser.DefaultWeaponSkipHotkeyText;
        public string ApexFluxWeaponSkipHotkey
        {
            get => _apexFluxWeaponSkipHotkey;
            set
            {
                string norm = NormalizeLoadoutShortcut(value);
                if (SetProperty(ref _apexFluxWeaponSkipHotkey, norm))
                    PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.SetWeaponSkipHotkey(norm);
            }
        }

        private bool _apexFluxWeaponSkipHotkeyIsHold;
        public bool ApexFluxWeaponSkipHotkeyIsHold
        {
            get => _apexFluxWeaponSkipHotkeyIsHold;
            set
            {
                if (SetProperty(ref _apexFluxWeaponSkipHotkeyIsHold, value))
                    PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.NotifyShortcutModesChanged(this);
            }
        }

        public string ApexFluxRecordWeaponSkipHotkeyButtonText =>
            PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.IsCapturingWeaponSkipHotkey
                ? "Press key/pad..."
                : "Record";

        public RelayCommand RecordApexFluxWeaponSkipHotkeyCommand =>
            _recordApexFluxWeaponSkipHotkey ??= new RelayCommand(() =>
            {
                HookCalibrationEvents();
                PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.ToggleCaptureHotkey(this, target: 3);
            });
        private RelayCommand _recordApexFluxWeaponSkipHotkey;

        public RelayCommand ResetApexFluxWeaponSkipHotkeyCommand =>
            _resetApexFluxWeaponSkipHotkey ??= new RelayCommand(() =>
            {
                ApexFluxWeaponSkipHotkey = string.Empty;
                ApexFluxWeaponSkipHotkeyIsHold = false;
            });
        private RelayCommand _resetApexFluxWeaponSkipHotkey;

        public RelayCommand SaveAndAdvanceApexFluxWeaponStepCommand =>
            _saveAndAdvanceApexFluxWeaponStep ??= new RelayCommand(() =>
            {
                HookCalibrationEvents();
                PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.SaveAndAdvanceWeaponStep();
            });
        private RelayCommand _saveAndAdvanceApexFluxWeaponStep;

        public RelayCommand SkipApexFluxWeaponStepCommand =>
            _skipApexFluxWeaponStep ??= new RelayCommand(() =>
            {
                HookCalibrationEvents();
                PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.SkipWeaponStep();
            });
        private RelayCommand _skipApexFluxWeaponStep;

        private string _apexFluxCustomLibraryFolders = string.Empty;
        public string ApexFluxCustomLibraryFolders
        {
            get => _apexFluxCustomLibraryFolders;
            set => SetProperty(ref _apexFluxCustomLibraryFolders, value ?? string.Empty);
        }

        private string _apexFluxLibraryScanSummary = "Scanning game libraries...";
        public string ApexFluxLibraryScanSummary
        {
            get => _apexFluxLibraryScanSummary;
            private set => SetProperty(ref _apexFluxLibraryScanSummary, value);
        }

        private System.Collections.Generic.IReadOnlyList<ApexFluxLibraryStoreGroup> _apexFluxLibraryStores =
            Array.Empty<ApexFluxLibraryStoreGroup>();
        public System.Collections.Generic.IReadOnlyList<ApexFluxLibraryStoreGroup> ApexFluxLibraryStores
        {
            get => _apexFluxLibraryStores;
            private set => SetProperty(ref _apexFluxLibraryStores, value);
        }

        public string ApexFluxCalibrationStatus => PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.StatusSummary;
        public string ApexFluxCalibrationButtonText => PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.IsRecording
            ? "Stop & Apply Pass"
            : "Start Calibration Pass";

        public bool IsDebugBuild =>
#if DEBUG
            true;
#else
            false;
#endif

        public sealed record ApexFluxBackupEntry(string FullPath, string DisplayName);

        private static string ApexFluxLocalDataDir => System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PadForge");

        private static string ApexFluxBackupsRootDir => System.IO.Path.Combine(ApexFluxLocalDataDir, "Backups");

        private System.Collections.ObjectModel.ObservableCollection<ApexFluxBackupEntry> _apexFluxBackups;
        public System.Collections.ObjectModel.ObservableCollection<ApexFluxBackupEntry> ApexFluxBackups
        {
            get
            {
                if (_apexFluxBackups == null)
                {
                    _apexFluxBackups = new System.Collections.ObjectModel.ObservableCollection<ApexFluxBackupEntry>();
                    RefreshApexFluxBackups();
                }
                return _apexFluxBackups;
            }
        }

        private ApexFluxBackupEntry _selectedApexFluxBackup;
        public ApexFluxBackupEntry SelectedApexFluxBackup
        {
            get => _selectedApexFluxBackup;
            set
            {
                if (SetProperty(ref _selectedApexFluxBackup, value) && value != null)
                {
                    ApexFluxRestorePath = value.FullPath;
                }
            }
        }

        private string _apexFluxRestorePath = string.Empty;
        public string ApexFluxRestorePath
        {
            get => _apexFluxRestorePath;
            set => SetProperty(ref _apexFluxRestorePath, value ?? string.Empty);
        }

        private string _apexFluxDebugReleaseSyncStatus = "Back up & restore ApexFlux.xml + all ApexFlux weapon profiles, loadouts, calibrations & custom presets.";
        public string ApexFluxDebugReleaseSyncStatus
        {
            get => _apexFluxDebugReleaseSyncStatus;
            private set => SetProperty(ref _apexFluxDebugReleaseSyncStatus, value);
        }

        private static string FormatBackupDisplayName(string dirPath)
        {
            string name = System.IO.Path.GetFileName(dirPath) ?? dirPath;
            // Format "2026-12-21_03-35-10_Debug" -> "2026-12-21 03:35:10 (Debug)"
            var parts = name.Split('_');
            if (parts.Length >= 2 && parts[0].Length == 10 && parts[1].Length == 8)
            {
                string time = parts[1].Replace('-', ':');
                string tag = parts.Length >= 3 ? $" ({string.Join(" ", parts, 2, parts.Length - 2)})" : string.Empty;
                return $"{parts[0]} {time}{tag}";
            }
            try
            {
                var dt = System.IO.Directory.GetLastWriteTime(dirPath);
                return $"{dt:yyyy-MM-dd HH:mm:ss} — {name}";
            }
            catch
            {
                return name;
            }
        }

        public void RefreshApexFluxBackups()
        {
            if (_apexFluxBackups == null)
                _apexFluxBackups = new System.Collections.ObjectModel.ObservableCollection<ApexFluxBackupEntry>();

            string prevPath = _selectedApexFluxBackup?.FullPath;
            _apexFluxBackups.Clear();

            try
            {
                if (System.IO.Directory.Exists(ApexFluxBackupsRootDir))
                {
                    var dirs = System.IO.Directory.GetDirectories(ApexFluxBackupsRootDir)
                        .OrderByDescending(d => System.IO.Directory.GetLastWriteTimeUtc(d))
                        .ThenByDescending(d => System.IO.Path.GetFileName(d), StringComparer.OrdinalIgnoreCase);

                    foreach (string dir in dirs)
                    {
                        _apexFluxBackups.Add(new ApexFluxBackupEntry(dir, FormatBackupDisplayName(dir)));
                    }
                }
            }
            catch { }

            if (!string.IsNullOrEmpty(prevPath))
            {
                var match = _apexFluxBackups.FirstOrDefault(b => string.Equals(b.FullPath, prevPath, StringComparison.OrdinalIgnoreCase));
                if (match != null)
                {
                    _selectedApexFluxBackup = match;
                    OnPropertyChanged(nameof(SelectedApexFluxBackup));
                }
            }
        }

        private string CreateBackupSnapshot(string tag, string xmlSourceOverride = null)
        {
            var svc = PadForge.Services.SettingsService.ActiveInstance;
            if (string.IsNullOrWhiteSpace(xmlSourceOverride))
                svc?.FlushSaveNow();

            string xmlSource = xmlSourceOverride;
            if (string.IsNullOrWhiteSpace(xmlSource))
            {
                xmlSource = svc?.SettingsFilePath;
                if (string.IsNullOrWhiteSpace(xmlSource) || !System.IO.File.Exists(xmlSource))
                    xmlSource = System.IO.Path.Combine(AppContext.BaseDirectory, PadForge.Services.SettingsService.PrimaryFileName);
            }

            string safeTag = string.IsNullOrWhiteSpace(tag) ? (IsDebugBuild ? "Debug" : "Release") : tag;
            string folderName = $"{DateTime.Now:yyyy-MM-dd_HH-mm-ss}_{safeTag}";
            string destDir = System.IO.Path.Combine(ApexFluxBackupsRootDir, folderName);
            int suffix = 2;
            while (System.IO.Directory.Exists(destDir))
                destDir = System.IO.Path.Combine(ApexFluxBackupsRootDir, $"{folderName}_{suffix++}");

            System.IO.Directory.CreateDirectory(destDir);

            if (!string.IsNullOrWhiteSpace(xmlSource) && System.IO.File.Exists(xmlSource))
            {
                System.IO.File.Copy(xmlSource, System.IO.Path.Combine(destDir, PadForge.Services.SettingsService.PrimaryFileName), overwrite: true);
            }

            if (System.IO.Directory.Exists(ApexFluxLocalDataDir))
            {
                foreach (string jsonFile in System.IO.Directory.GetFiles(ApexFluxLocalDataDir, "apexflux_*.json"))
                {
                    string fileName = System.IO.Path.GetFileName(jsonFile);
                    System.IO.File.Copy(jsonFile, System.IO.Path.Combine(destDir, fileName), overwrite: true);
                }
            }

            RefreshApexFluxBackups();
            return destDir;
        }

        public RelayCommand BackupApexFluxSettingsCommand => _backupApexFluxSettingsCmd ??= new RelayCommand(() =>
        {
            try
            {
                string dir = CreateBackupSnapshot(IsDebugBuild ? "Debug" : "Release");
                var entry = ApexFluxBackups.FirstOrDefault(b => string.Equals(b.FullPath, dir, StringComparison.OrdinalIgnoreCase));
                if (entry != null) SelectedApexFluxBackup = entry;
                else ApexFluxRestorePath = dir;
                ApexFluxDebugReleaseSyncStatus = $"Backup saved ({DateTime.Now:HH:mm:ss}) → {System.IO.Path.GetFileName(dir)}";
            }
            catch (Exception ex)
            {
                ApexFluxDebugReleaseSyncStatus = $"Backup failed: {ex.Message}";
            }
        });
        private RelayCommand _backupApexFluxSettingsCmd;

        public RelayCommand BrowseApexFluxRestoreFolderCommand => _browseApexFluxRestoreFolderCmd ??= new RelayCommand(() =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog
            {
                Title = "Select Settings Backup Folder to Restore / Import",
                InitialDirectory = System.IO.Directory.Exists(ApexFluxBackupsRootDir)
                    ? ApexFluxBackupsRootDir
                    : ApexFluxLocalDataDir,
            };
            if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
            {
                ApexFluxRestorePath = dlg.FolderName;
            }
        });
        private RelayCommand _browseApexFluxRestoreFolderCmd;

        public RelayCommand RestoreApexFluxSettingsCommand => _restoreApexFluxSettingsCmd ??= new RelayCommand(() =>
        {
            string rawPath = (ApexFluxRestorePath ?? string.Empty).Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                ApexFluxDebugReleaseSyncStatus = "Select a backup from the dropdown or browse for a folder first.";
                return;
            }

            string sourceDir = rawPath;
            string explicitXmlFile = null;
            if (System.IO.File.Exists(rawPath))
            {
                explicitXmlFile = rawPath;
                sourceDir = System.IO.Path.GetDirectoryName(rawPath) ?? string.Empty;
            }
            else if (!System.IO.Directory.Exists(sourceDir))
            {
                ApexFluxDebugReleaseSyncStatus = "Selected backup path does not exist.";
                return;
            }

            string xmlInSource = explicitXmlFile
                ?? System.IO.Path.Combine(sourceDir, PadForge.Services.SettingsService.PrimaryFileName);
            if (!System.IO.File.Exists(xmlInSource) && explicitXmlFile == null)
            {
                string legacyXmlInSource = System.IO.Path.Combine(sourceDir, PadForge.Services.SettingsService.LegacyPadForgeFileName);
                if (System.IO.File.Exists(legacyXmlInSource))
                    xmlInSource = legacyXmlInSource;
            }
            bool hasXml = System.IO.File.Exists(xmlInSource);
            string[] jsonFiles = System.IO.Directory.Exists(sourceDir)
                ? System.IO.Directory.GetFiles(sourceDir, "apexflux_*.json")
                : Array.Empty<string>();

            if (!hasXml && jsonFiles.Length == 0)
            {
                ApexFluxDebugReleaseSyncStatus = "No ApexFlux.xml, PadForge.xml, or apexflux_*.json files found in that folder.";
                return;
            }

            try
            {
                // Auto-backup current state before overwriting.
                CreateBackupSnapshot("PreRestore");

                var svc = PadForge.Services.SettingsService.ActiveInstance;
                int restoredJson = 0;

                if (jsonFiles.Length > 0)
                {
                    System.IO.Directory.CreateDirectory(ApexFluxLocalDataDir);
                    foreach (string jf in jsonFiles)
                    {
                        string dest = System.IO.Path.Combine(ApexFluxLocalDataDir, System.IO.Path.GetFileName(jf));
                        string tmp = dest + ".tmp";
                        System.IO.File.Copy(jf, tmp, overwrite: true);
                        System.IO.File.Move(tmp, dest, overwrite: true);
                        restoredJson++;
                    }

                    PadForge.Engine.ApexFlux.ApexFluxWeaponProfileStore.Default.Reload();
                    PadForge.Engine.ApexFlux.ApexFluxCalibrationStore.Default.Reload();
                    PadForge.Engine.ApexFlux.ApexFluxCustomPresetStore.Default.Reload();
                }

                if (hasXml)
                {
                    string targetXml = svc?.SettingsFilePath;
                    if (string.IsNullOrWhiteSpace(targetXml)
                        || string.Equals(System.IO.Path.GetFileName(targetXml), PadForge.Services.SettingsService.LegacyPadForgeFileName, StringComparison.OrdinalIgnoreCase))
                        targetXml = System.IO.Path.Combine(AppContext.BaseDirectory, PadForge.Services.SettingsService.PrimaryFileName);
                    string tmp = targetXml + ".tmp";
                    System.IO.File.Copy(xmlInSource, tmp, overwrite: true);
                    System.IO.File.Move(tmp, targetXml, overwrite: true);
                    svc?.LoadFromFile(targetXml);
                }

                RefreshApexFluxPresetChoices();
                RefreshWeaponProfileUi();
                string restoredXmlName = System.IO.Path.GetFileName(xmlInSource) ?? PadForge.Services.SettingsService.PrimaryFileName;
                ApexFluxDebugReleaseSyncStatus = $"Restored {(hasXml ? restoredXmlName : "")}{(hasXml && restoredJson > 0 ? " + " : "")}{(restoredJson > 0 ? $"{restoredJson} ApexFlux file(s)" : "")} ({DateTime.Now:HH:mm:ss}).";
            }
            catch (Exception ex)
            {
                ApexFluxDebugReleaseSyncStatus = $"Restore failed: {ex.Message}";
            }
        });
        private RelayCommand _restoreApexFluxSettingsCmd;

        private static string ResolveSiblingReleaseXmlPath(bool preferExistingLegacy = false)
        {
            string baseDir = AppContext.BaseDirectory ?? string.Empty;
            string sibling = baseDir.Replace(@"\bin\Debug\", @"\bin\Release\", StringComparison.OrdinalIgnoreCase);
            if (!string.Equals(sibling, baseDir, StringComparison.OrdinalIgnoreCase) && System.IO.Directory.Exists(sibling))
            {
                string primary = System.IO.Path.Combine(sibling, PadForge.Services.SettingsService.PrimaryFileName);
                if (preferExistingLegacy && !System.IO.File.Exists(primary))
                {
                    string legacy = System.IO.Path.Combine(sibling, PadForge.Services.SettingsService.LegacyPadForgeFileName);
                    if (System.IO.File.Exists(legacy))
                        return legacy;
                }
                return primary;
            }
            return null;
        }

        public RelayCommand ExportDebugToReleaseCommand => _exportDebugToReleaseCmd ??= new RelayCommand(() =>
        {
            var svc = PadForge.Services.SettingsService.ActiveInstance;
            svc?.FlushSaveNow();

            string debugXml = svc?.SettingsFilePath;
            if (string.IsNullOrWhiteSpace(debugXml) || !System.IO.File.Exists(debugXml))
                debugXml = System.IO.Path.Combine(AppContext.BaseDirectory, PadForge.Services.SettingsService.PrimaryFileName);
            if (!System.IO.File.Exists(debugXml))
            {
                string legacyDebug = System.IO.Path.Combine(AppContext.BaseDirectory, PadForge.Services.SettingsService.LegacyPadForgeFileName);
                if (System.IO.File.Exists(legacyDebug))
                    debugXml = legacyDebug;
            }
            if (!System.IO.File.Exists(debugXml))
            {
                ApexFluxDebugReleaseSyncStatus = "Debug ApexFlux.xml not found yet.";
                return;
            }

            string releaseXml = ResolveSiblingReleaseXmlPath();
            if (string.IsNullOrWhiteSpace(releaseXml))
            {
                var dlg = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "Select Release ApexFlux.xml Destination",
                    FileName = PadForge.Services.SettingsService.PrimaryFileName,
                    Filter = "ApexFlux Settings (ApexFlux.xml;PadForge.xml)|ApexFlux.xml;PadForge.xml|XML files (*.xml)|*.xml",
                };
                if (dlg.ShowDialog() != true || string.IsNullOrWhiteSpace(dlg.FileName)) return;
                releaseXml = dlg.FileName;
            }

            try
            {
                if (System.IO.File.Exists(releaseXml))
                    CreateBackupSnapshot("PreExportRelease", releaseXml);
                string tmp = releaseXml + ".tmp";
                System.IO.File.Copy(debugXml, tmp, overwrite: true);
                System.IO.File.Move(tmp, releaseXml, overwrite: true);
                ApexFluxDebugReleaseSyncStatus = $"Exported ApexFlux.xml → Release ({DateTime.Now:HH:mm:ss}).";
            }
            catch (Exception ex)
            {
                ApexFluxDebugReleaseSyncStatus = $"Export failed: {ex.Message}";
            }
        });
        private RelayCommand _exportDebugToReleaseCmd;

        public RelayCommand ImportReleaseToDebugCommand => _importReleaseToDebugCmd ??= new RelayCommand(() =>
        {
            string releaseXml = ResolveSiblingReleaseXmlPath(preferExistingLegacy: true);
            if (string.IsNullOrWhiteSpace(releaseXml) || !System.IO.File.Exists(releaseXml))
            {
                var dlg = new Microsoft.Win32.OpenFileDialog
                {
                    Title = "Select Release ApexFlux.xml (or PadForge.xml) to Import",
                    Filter = "ApexFlux Settings (ApexFlux.xml;PadForge.xml)|ApexFlux.xml;PadForge.xml|XML files (*.xml)|*.xml",
                    CheckFileExists = true,
                };
                if (dlg.ShowDialog() != true || string.IsNullOrWhiteSpace(dlg.FileName)) return;
                releaseXml = dlg.FileName;
            }

            var svc = PadForge.Services.SettingsService.ActiveInstance;
            string debugXml = svc?.SettingsFilePath;
            if (string.IsNullOrWhiteSpace(debugXml)
                || string.Equals(System.IO.Path.GetFileName(debugXml), PadForge.Services.SettingsService.LegacyPadForgeFileName, StringComparison.OrdinalIgnoreCase))
                debugXml = System.IO.Path.Combine(AppContext.BaseDirectory, PadForge.Services.SettingsService.PrimaryFileName);

            try
            {
                if (System.IO.File.Exists(debugXml))
                    CreateBackupSnapshot("PreImportDebug", debugXml);
                string tmp = debugXml + ".tmp";
                System.IO.File.Copy(releaseXml, tmp, overwrite: true);
                System.IO.File.Move(tmp, debugXml, overwrite: true);
                svc?.LoadFromFile(debugXml);
                ApexFluxDebugReleaseSyncStatus = $"Imported {System.IO.Path.GetFileName(releaseXml)} ← Release ({DateTime.Now:HH:mm:ss}).";
            }
            catch (Exception ex)
            {
                ApexFluxDebugReleaseSyncStatus = $"Import failed: {ex.Message}";
            }
        });
        private RelayCommand _importReleaseToDebugCmd;

        public sealed record ApexFluxEnumChoice<T>(T Value, string DisplayName);

        private static readonly System.Collections.Generic.IReadOnlyList<ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxTriggerEngineMode>> s_triggerEngineModes =
            new[]
            {
                new ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxTriggerEngineMode>(
                    PadForge.Engine.ApexFlux.ApexFluxTriggerEngineMode.ClassicNoLatch, "Classic (No-Latch)"),
                new ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxTriggerEngineMode>(
                    PadForge.Engine.ApexFlux.ApexFluxTriggerEngineMode.CombatAwareRamp, "Combat-Aware: Smooth Ramp (Option A)"),
                new ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxTriggerEngineMode>(
                    PadForge.Engine.ApexFlux.ApexFluxTriggerEngineMode.CombatAwareBreak, "Combat-Aware: Crisp Heavy Break (Option B)"),
            };
        public System.Collections.Generic.IReadOnlyList<ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxTriggerEngineMode>> ApexFluxTriggerEngineModeChoices => s_triggerEngineModes;

        private PadForge.Engine.ApexFlux.ApexFluxTriggerEngineMode _apexFluxTriggerEngineMode =
            PadForge.Engine.ApexFlux.ApexFluxTriggerEngineMode.CombatAwareRamp;
        public PadForge.Engine.ApexFlux.ApexFluxTriggerEngineMode ApexFluxTriggerEngineMode
        {
            get => _apexFluxTriggerEngineMode;
            set => SetProperty(ref _apexFluxTriggerEngineMode, value);
        }

        private static readonly System.Collections.Generic.IReadOnlyList<ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxTriggerScheme>> s_triggerSchemes =
            new[]
            {
                new ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxTriggerScheme>(
                    PadForge.Engine.ApexFlux.ApexFluxTriggerScheme.Symmetric, "Symmetric (Audio-Driven)"),
                new ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxTriggerScheme>(
                    PadForge.Engine.ApexFlux.ApexFluxTriggerScheme.MeleeL2LightR2Heavy, "Melee: L2 Light / R2 Heavy"),
                new ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxTriggerScheme>(
                    PadForge.Engine.ApexFlux.ApexFluxTriggerScheme.MeleeL2HeavyR2Light, "Melee: L2 Heavy / R2 Light"),
                new ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxTriggerScheme>(
                    PadForge.Engine.ApexFlux.ApexFluxTriggerScheme.ShooterL2AimR2Fire, "Shooter / Ranged: L2 Aim / R2 Fire"),
                new ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxTriggerScheme>(
                    PadForge.Engine.ApexFlux.ApexFluxTriggerScheme.ShooterL2FireR2Aim, "Shooter / Ranged: L2 Fire / R2 Aim"),
                new ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxTriggerScheme>(
                    PadForge.Engine.ApexFlux.ApexFluxTriggerScheme.RacingL2BrakeR2Throttle, "Racing: L2 Brake / R2 Throttle"),
                new ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxTriggerScheme>(
                    PadForge.Engine.ApexFlux.ApexFluxTriggerScheme.RacingL2ThrottleR2Brake, "Racing: L2 Throttle / R2 Brake"),
                new ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxTriggerScheme>(
                    PadForge.Engine.ApexFlux.ApexFluxTriggerScheme.Custom, "Custom (Per-Trigger Roles)"),
            };
        public System.Collections.Generic.IReadOnlyList<ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxTriggerScheme>> ApexFluxTriggerSchemeChoices => s_triggerSchemes;

        private static readonly System.Collections.Generic.IReadOnlyList<ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxWeaponTriggerSchemeMode>> s_weaponTriggerSchemes =
            new[]
            {
                new ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxWeaponTriggerSchemeMode>(
                    PadForge.Engine.ApexFlux.ApexFluxWeaponTriggerSchemeMode.AutoByCategoryAndGame, "Auto (Match Weapon & Game)"),
                new ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxWeaponTriggerSchemeMode>(
                    PadForge.Engine.ApexFlux.ApexFluxWeaponTriggerSchemeMode.MeleeL2LightR2Heavy, "Melee: L2 Light / R2 Heavy"),
                new ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxWeaponTriggerSchemeMode>(
                    PadForge.Engine.ApexFlux.ApexFluxWeaponTriggerSchemeMode.MeleeL2HeavyR2Light, "Melee: L2 Heavy / R2 Light"),
                new ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxWeaponTriggerSchemeMode>(
                    PadForge.Engine.ApexFlux.ApexFluxWeaponTriggerSchemeMode.ShooterL2AimR2Fire, "Shooter / Ranged: L2 Aim / R2 Fire"),
                new ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxWeaponTriggerSchemeMode>(
                    PadForge.Engine.ApexFlux.ApexFluxWeaponTriggerSchemeMode.ShooterL2FireR2Aim, "Shooter / Ranged: L2 Fire / R2 Aim"),
                new ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxWeaponTriggerSchemeMode>(
                    PadForge.Engine.ApexFlux.ApexFluxWeaponTriggerSchemeMode.Symmetric, "Symmetric (Audio-Driven)"),
                new ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxWeaponTriggerSchemeMode>(
                    PadForge.Engine.ApexFlux.ApexFluxWeaponTriggerSchemeMode.Custom, "Custom (L2 / R2 Roles)"),
            };
        public System.Collections.Generic.IReadOnlyList<ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxWeaponTriggerSchemeMode>> ApexFluxWeaponTriggerSchemeChoices => s_weaponTriggerSchemes;

        private PadForge.Engine.ApexFlux.ApexFluxTriggerScheme _apexFluxTriggerScheme =
            PadForge.Engine.ApexFlux.ApexFluxTriggerScheme.Symmetric;
        public PadForge.Engine.ApexFlux.ApexFluxTriggerScheme ApexFluxTriggerScheme
        {
            get => _apexFluxTriggerScheme;
            set
            {
                if (SetProperty(ref _apexFluxTriggerScheme, value))
                    OnPropertyChanged(nameof(IsApexFluxCustomTriggerScheme));
            }
        }

        public bool IsApexFluxCustomTriggerScheme =>
            _apexFluxTriggerScheme == PadForge.Engine.ApexFlux.ApexFluxTriggerScheme.Custom;

        private static readonly System.Collections.Generic.IReadOnlyList<ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxSingleTriggerRole>> s_singleTriggerRoles =
            new[]
            {
                new ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxSingleTriggerRole>(
                    PadForge.Engine.ApexFlux.ApexFluxSingleTriggerRole.AutoAudio, "Auto (Audio-Driven)"),
                new ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxSingleTriggerRole>(
                    PadForge.Engine.ApexFlux.ApexFluxSingleTriggerRole.LightAttack, "Light Attack (Tap + Charge)"),
                new ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxSingleTriggerRole>(
                    PadForge.Engine.ApexFlux.ApexFluxSingleTriggerRole.HeavyAttack, "Heavy Attack (Tap + Charge)"),
                new ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxSingleTriggerRole>(
                    PadForge.Engine.ApexFlux.ApexFluxSingleTriggerRole.AimDraw, "Aim / Draw Tension"),
                new ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxSingleTriggerRole>(
                    PadForge.Engine.ApexFlux.ApexFluxSingleTriggerRole.FireRanged, "Fire / Ranged Recoil"),
                new ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxSingleTriggerRole>(
                    PadForge.Engine.ApexFlux.ApexFluxSingleTriggerRole.BrakePedal, "Brake Pedal (Wall + Skid ABS)"),
                new ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxSingleTriggerRole>(
                    PadForge.Engine.ApexFlux.ApexFluxSingleTriggerRole.ThrottlePedal, "Throttle Pedal (Progressive Ramp)"),
                new ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxSingleTriggerRole>(
                    PadForge.Engine.ApexFlux.ApexFluxSingleTriggerRole.Off, "Off"),
            };
        public System.Collections.Generic.IReadOnlyList<ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxSingleTriggerRole>> ApexFluxSingleTriggerRoleChoices => s_singleTriggerRoles;

        private PadForge.Engine.ApexFlux.ApexFluxSingleTriggerRole _apexFluxCustomLeftTriggerRole =
            PadForge.Engine.ApexFlux.ApexFluxSingleTriggerRole.LightAttack;
        public PadForge.Engine.ApexFlux.ApexFluxSingleTriggerRole ApexFluxCustomLeftTriggerRole
        {
            get => _apexFluxCustomLeftTriggerRole;
            set => SetProperty(ref _apexFluxCustomLeftTriggerRole, value);
        }

        private PadForge.Engine.ApexFlux.ApexFluxSingleTriggerRole _apexFluxCustomRightTriggerRole =
            PadForge.Engine.ApexFlux.ApexFluxSingleTriggerRole.HeavyAttack;
        public PadForge.Engine.ApexFlux.ApexFluxSingleTriggerRole ApexFluxCustomRightTriggerRole
        {
            get => _apexFluxCustomRightTriggerRole;
            set => SetProperty(ref _apexFluxCustomRightTriggerRole, value);
        }

        private static readonly System.Collections.Generic.IReadOnlyList<ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxChargeRampSpeed>> s_chargeRampSpeeds =
            new[]
            {
                new ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxChargeRampSpeed>(
                    PadForge.Engine.ApexFlux.ApexFluxChargeRampSpeed.Fast, "Fast (0.9s ramp)"),
                new ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxChargeRampSpeed>(
                    PadForge.Engine.ApexFlux.ApexFluxChargeRampSpeed.Medium, "Medium (1.5s ramp)"),
                new ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxChargeRampSpeed>(
                    PadForge.Engine.ApexFlux.ApexFluxChargeRampSpeed.Slow, "Slow (2.3s ramp)"),
            };
        public System.Collections.Generic.IReadOnlyList<ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxChargeRampSpeed>> ApexFluxChargeRampSpeedChoices => s_chargeRampSpeeds;

        private PadForge.Engine.ApexFlux.ApexFluxChargeRampSpeed _apexFluxChargeRampSpeed =
            PadForge.Engine.ApexFlux.ApexFluxChargeRampSpeed.Medium;
        public PadForge.Engine.ApexFlux.ApexFluxChargeRampSpeed ApexFluxChargeRampSpeed
        {
            get => _apexFluxChargeRampSpeed;
            set => SetProperty(ref _apexFluxChargeRampSpeed, value);
        }

        public float? ApexFluxCalibratedLightSubShare { get; set; }
        public float? ApexFluxCalibratedHeavySubShare { get; set; }

        public void ApplyApexFluxPreset(PadForge.Engine.ApexFlux.ApexFluxPreset preset)
        {
            if (preset == null) return;
            void DoApply()
            {
                SetApexFluxSelectedPresetIdSilent(preset.Id);
                ApexFluxHybridEnabled = true;
                Apex5Custom12ZoneEnabled = true;
                PeripheralLightingEnabled = true;
                ApexFluxTransientSensitivity = preset.TransientSensitivity;
                ApexFluxPullDeadzonePercent = preset.PullDeadzonePercent;
                ApexFluxMaxTriggerForcePercent = preset.MaxTriggerForcePercent;
                ApexFluxGripGainPercent = preset.GripGainPercent;
                ApexFluxHoldoverMs = preset.HoldoverMs;
                ApexFluxAudioAssistInDualSense = preset.RecommendedAudioAssist;
                ApexFluxTriggerScheme = preset.RecommendedTriggerScheme;
                ApexFluxCalibratedLightSubShare = null;
                ApexFluxCalibratedHeavySubShare = null;
            }
            var app = System.Windows.Application.Current;
            if (app != null && !app.Dispatcher.CheckAccess())
                app.Dispatcher.BeginInvoke(DoApply);
            else
                DoApply();
        }

        public void ApplyCustomApexFluxPreset(PadForge.Engine.ApexFlux.ApexFluxCustomPreset custom)
        {
            if (custom == null) return;
            void DoApply()
            {
                SetApexFluxSelectedPresetIdSilent(custom.Id);
                ApexFluxHybridEnabled = custom.HybridEnabled;
                Apex5Custom12ZoneEnabled = custom.Lighting12ZoneEnabled;
                PeripheralLightingEnabled = custom.LightingControlEnabled;
                ApexFluxTransientSensitivity = custom.TransientSensitivity;
                ApexFluxPullDeadzonePercent = custom.PullDeadzonePercent;
                ApexFluxMaxTriggerForcePercent = custom.MaxTriggerForcePercent;
                ApexFluxGripGainPercent = custom.GripGainPercent;
                ApexFluxHoldoverMs = custom.HoldoverMs;
                ApexFluxAudioAssistInDualSense = custom.AudioAssist;
                ApexFluxTriggerScheme = custom.TriggerScheme;
                ApexFluxCustomLeftTriggerRole = custom.CustomLeftRole;
                ApexFluxCustomRightTriggerRole = custom.CustomRightRole;
                ApexFluxYieldToSpaceStation = custom.YieldToSpaceStation;
                ApexFluxChargeRampSpeed = custom.ChargeRampSpeed;
                ApexFluxCalibratedLightSubShare = null;
                ApexFluxCalibratedHeavySubShare = null;
            }
            var app = System.Windows.Application.Current;
            if (app != null && !app.Dispatcher.CheckAccess())
                app.Dispatcher.BeginInvoke(DoApply);
            else
                DoApply();
        }

        public RelayCommand ApplySelectedApexFluxPresetCommand =>
            _applySelectedApexFluxPreset ??= new RelayCommand(() => ApplyBasePresetById(ApexFluxSelectedPresetId));
        private RelayCommand _applySelectedApexFluxPreset;

        public RelayCommand BrowseApexFluxPresetExeCommand =>
            _browseApexFluxPresetExe ??= new RelayCommand(() =>
            {
                var dlg = new Microsoft.Win32.OpenFileDialog
                {
                    Title = "Select Game Executable (.exe)",
                    Filter = "Executable files (*.exe)|*.exe|All files (*.*)|*.*",
                    CheckFileExists = true,
                };
                if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.FileName))
                    NewApexFluxPresetExeHint = System.IO.Path.GetFileName(dlg.FileName);
            });
        private RelayCommand _browseApexFluxPresetExe;

        public RelayCommand SaveSelectedApexFluxPresetCommand =>
            _saveSelectedApexFluxPreset ??= new RelayCommand(() =>
            {
                if (!IsSelectedApexFluxPresetCustom) return;
                var saved = PadForge.Engine.ApexFlux.ApexFluxCustomPresetStore.Default.SaveOverwrite(
                    ApexFluxSelectedPresetId,
                    ApexFluxTransientSensitivity,
                    ApexFluxPullDeadzonePercent,
                    ApexFluxMaxTriggerForcePercent,
                    ApexFluxGripGainPercent,
                    ApexFluxHoldoverMs,
                    ApexFluxAudioAssistInDualSense,
                    ApexFluxTriggerScheme,
                    ApexFluxCustomLeftTriggerRole,
                    ApexFluxCustomRightTriggerRole,
                    ApexFluxYieldToSpaceStation,
                    ApexFluxHybridEnabled,
                    Apex5Custom12ZoneEnabled,
                    PeripheralLightingEnabled,
                    ApexFluxChargeRampSpeed);
                if (saved != null)
                {
                    // Existing custom preset list didn't change — avoid rebuilding ItemsSource so ComboBox stays rock-solid.
                    ApexFluxCustomPresetNotice = $"Saved \"{saved.DisplayName}\"";
                }
            });
        private RelayCommand _saveSelectedApexFluxPreset;

        public RelayCommand ToggleNewApexFluxPresetPanelCommand =>
            _toggleNewApexFluxPresetPanel ??= new RelayCommand(() =>
            {
                NewApexFluxPresetPanelOpen = !NewApexFluxPresetPanelOpen;
                ApexFluxCustomPresetNotice = string.Empty;
            });
        private RelayCommand _toggleNewApexFluxPresetPanel;

        public RelayCommand CreateNewApexFluxPresetCommand =>
            _createNewApexFluxPreset ??= new RelayCommand(() =>
            {
                var created = PadForge.Engine.ApexFlux.ApexFluxCustomPresetStore.Default.CreateNew(
                    NewApexFluxPresetName,
                    NewApexFluxPresetExeHint,
                    ApexFluxTransientSensitivity,
                    ApexFluxPullDeadzonePercent,
                    ApexFluxMaxTriggerForcePercent,
                    ApexFluxGripGainPercent,
                    ApexFluxHoldoverMs,
                    ApexFluxAudioAssistInDualSense,
                    ApexFluxTriggerScheme,
                    ApexFluxCustomLeftTriggerRole,
                    ApexFluxCustomRightTriggerRole,
                    ApexFluxYieldToSpaceStation,
                    ApexFluxHybridEnabled,
                    Apex5Custom12ZoneEnabled,
                    PeripheralLightingEnabled,
                    ApexFluxChargeRampSpeed);
                NewApexFluxPresetName = string.Empty;
                NewApexFluxPresetExeHint = string.Empty;
                NewApexFluxPresetPanelOpen = false;
                SetApexFluxSelectedPresetIdSilent(created.Id);
                RefreshApexFluxPresetChoices();
                ApexFluxCustomPresetNotice = $"Created \"{created.DisplayName}\"";
            });
        private RelayCommand _createNewApexFluxPreset;

        public RelayCommand DeleteSelectedApexFluxPresetCommand =>
            _deleteSelectedApexFluxPreset ??= new RelayCommand(() =>
            {
                if (!CanDeleteSelectedApexFluxPreset) return;
                string toDelete = ApexFluxSelectedPresetId;
                int currentIdx = -1;
                for (int i = 0; i < _apexFluxPresetChoices.Count; i++)
                {
                    if (string.Equals(_apexFluxPresetChoices[i].Id, toDelete, StringComparison.OrdinalIgnoreCase))
                    {
                        currentIdx = i;
                        break;
                    }
                }

                // Pick the previous custom preset if one exists, else fall back to Custom / Manual Tuning.
                string nextId = PadForge.Engine.ApexFlux.ApexFluxCustomPresetStore.DefaultCustomId;
                if (currentIdx > 0 && PadForge.Engine.ApexFlux.ApexFluxCustomPresetStore.IsCustomPresetId(_apexFluxPresetChoices[currentIdx - 1].Id))
                    nextId = _apexFluxPresetChoices[currentIdx - 1].Id;

                if (PadForge.Engine.ApexFlux.ApexFluxCustomPresetStore.Default.Delete(toDelete))
                {
                    // Switch and apply BEFORE removing the deleted item so ComboBox never sees a missing selection.
                    ApexFluxSelectedPresetId = nextId;
                    RefreshApexFluxPresetChoices();
                    ApexFluxCustomPresetNotice = "Deleted custom preset.";
                }
            });
        private RelayCommand _deleteSelectedApexFluxPreset;

        private bool _startupLibraryScanTriggered;
        public void TriggerStartupLibraryScanOnce()
        {
            if (_startupLibraryScanTriggered) return;
            _startupLibraryScanTriggered = true;
            RefreshCalibratedHistory();
            PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.EnsureHotkeyMonitor(this);
            RunLibraryScanAsync();
        }

        public void RunLibraryScanAsync()
        {
            string folders = ApexFluxCustomLibraryFolders;
            System.Threading.Tasks.Task.Run(() =>
            {
                var found = PadForge.Engine.ApexFlux.ApexFluxGameLibraryScanner.ScanAll(folders);
                int curatedMatches = 0;
                foreach (var g in found)
                    if (!string.IsNullOrEmpty(g.MatchedPresetId)) curatedMatches++;
                var groups = ApexFluxLibraryStoreGroup.BuildFromScan(found, folders);
                string summary = found.Count == 0
                    ? "No games found in Steam, Epic Games, or User Libraries."
                    : $"Found {found.Count} game{(found.Count == 1 ? "" : "s")} ({curatedMatches} matched curated presets).";

                void Publish()
                {
                    ApexFluxLibraryStores = groups;
                    ApexFluxLibraryScanSummary = summary;
                }
                var app = System.Windows.Application.Current;
                if (app != null && !app.Dispatcher.CheckAccess())
                    app.Dispatcher.BeginInvoke(Publish);
                else
                    Publish();
            });
        }

        public RelayCommand ScanApexFluxLibrariesCommand =>
            _scanApexFluxLibraries ??= new RelayCommand(RunLibraryScanAsync);
        private RelayCommand _scanApexFluxLibraries;

        public RelayCommand AddApexFluxLibraryFoldersCommand =>
            _addApexFluxLibraryFolders ??= new RelayCommand(() =>
            {
                var dlg = new Microsoft.Win32.OpenFolderDialog
                {
                    Title = "Select Game Library Folder(s) (GOG, Xbox, Standalone)",
                    Multiselect = true,
                };
                if (dlg.ShowDialog() != true || dlg.FolderNames == null || dlg.FolderNames.Length == 0)
                    return;

                var existing = new System.Collections.Generic.HashSet<string>(
                    (ApexFluxCustomLibraryFolders ?? string.Empty).Split(
                        new[] { ';', '\r', '\n' },
                        StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                    StringComparer.OrdinalIgnoreCase);

                foreach (string folder in dlg.FolderNames)
                    if (!string.IsNullOrWhiteSpace(folder))
                        existing.Add(folder.Trim());

                ApexFluxCustomLibraryFolders = string.Join(";", existing);
                RunLibraryScanAsync();
            });
        private RelayCommand _addApexFluxLibraryFolders;

        public RelayCommand ClearApexFluxUserFoldersCommand =>
            _clearApexFluxUserFolders ??= new RelayCommand(() =>
            {
                ApexFluxCustomLibraryFolders = string.Empty;
                RunLibraryScanAsync();
            });
        private RelayCommand _clearApexFluxUserFolders;

        private bool _calHooked;
        internal void HookCalibrationEvents()
        {
            if (_calHooked) return;
            _calHooked = true;
            PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.StatusChanged += () =>
            {
                var app = System.Windows.Application.Current;
                void Raise()
                {
                    OnPropertyChanged(nameof(ApexFluxCalibrationStatus));
                    OnPropertyChanged(nameof(ApexFluxCalibrationButtonText));
                    OnPropertyChanged(nameof(ApexFluxWeaponCalStatus));
                    OnPropertyChanged(nameof(ApexFluxWeaponWizardButtonText));
                }
                if (app != null && !app.Dispatcher.CheckAccess())
                    app.Dispatcher.BeginInvoke(Raise);
                else
                    Raise();
            };
            PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.WeaponProfileChanged += () =>
            {
                var app = System.Windows.Application.Current;
                if (app != null && !app.Dispatcher.CheckAccess())
                    app.Dispatcher.BeginInvoke(RefreshWeaponProfileUi);
                else
                    RefreshWeaponProfileUi();
            };
        }

        public RelayCommand ToggleApexFluxCalibrationCommand =>
            _toggleApexFluxCalibration ??= new RelayCommand(() =>
            {
                HookCalibrationEvents();
                PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.TogglePass(this);
            });
        private RelayCommand _toggleApexFluxCalibration;

        public RelayCommand ResetApexFluxCalibrationCommand =>
            _resetApexFluxCalibration ??= new RelayCommand(() =>
            {
                HookCalibrationEvents();
                PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.Reset();
            });
        private RelayCommand _resetApexFluxCalibration;

        // ── Calibrator 2: Loadouts + Named Weapon Library ───────────────────
        private readonly System.Collections.ObjectModel.ObservableCollection<ApexFluxWeaponCategoryItem> _apexFluxWeaponCategoryChoices = new();
        public System.Collections.ObjectModel.ObservableCollection<ApexFluxWeaponCategoryItem> ApexFluxWeaponCategoryChoices => _apexFluxWeaponCategoryChoices;

        private readonly System.Collections.ObjectModel.ObservableCollection<ApexFluxIdLabelItem> _apexFluxNamedWeaponChoices = new();
        public System.Collections.ObjectModel.ObservableCollection<ApexFluxIdLabelItem> ApexFluxNamedWeaponChoices => _apexFluxNamedWeaponChoices;

        private readonly System.Collections.ObjectModel.ObservableCollection<ApexFluxIdLabelItem> _apexFluxLoadoutChoices = new();
        public System.Collections.ObjectModel.ObservableCollection<ApexFluxIdLabelItem> ApexFluxLoadoutChoices => _apexFluxLoadoutChoices;

        private readonly System.Collections.ObjectModel.ObservableCollection<ApexFluxLoadoutSlotItem> _apexFluxActiveLoadoutSlots = new();
        public System.Collections.ObjectModel.ObservableCollection<ApexFluxLoadoutSlotItem> ApexFluxActiveLoadoutSlots => _apexFluxActiveLoadoutSlots;

        private readonly System.Collections.ObjectModel.ObservableCollection<ApexFluxSwapRuleItem> _apexFluxSwapRules = new();
        public System.Collections.ObjectModel.ObservableCollection<ApexFluxSwapRuleItem> ApexFluxSwapRules => _apexFluxSwapRules;

        private readonly System.Collections.ObjectModel.ObservableCollection<ApexFluxTempCalibrationItem> _apexFluxTempItems = new();
        public System.Collections.ObjectModel.ObservableCollection<ApexFluxTempCalibrationItem> ApexFluxTempItems => _apexFluxTempItems;
        public bool HasApexFluxTempItems => _apexFluxTempItems.Count > 0;

        private bool _apexFluxTempBannerIgnored;
        public bool ShowApexFluxTempBanner => HasApexFluxTempItems && !_apexFluxTempBannerIgnored;

        private string _apexFluxTempExpirySummary = "Unsaved Temporary Calibrations (auto-discarded in 3 days unless saved)";
        public string ApexFluxTempExpirySummary
        {
            get => _apexFluxTempExpirySummary;
            private set => SetProperty(ref _apexFluxTempExpirySummary, value);
        }

        public RelayCommand IgnoreApexFluxTempBannerCommand => _ignoreTempBannerCmd ??= new RelayCommand(() =>
        {
            _apexFluxTempBannerIgnored = true;
            OnPropertyChanged(nameof(ShowApexFluxTempBanner));
        });
        private RelayCommand _ignoreTempBannerCmd;

        private static readonly System.Collections.Generic.IReadOnlyList<ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxSwapRuleMode>> s_swapRuleModes =
            new[]
            {
                new ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxSwapRuleMode>(PadForge.Engine.ApexFlux.ApexFluxSwapRuleMode.CycleLoadout, "Cycle Weapon in Loadout"),
                new ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxSwapRuleMode>(PadForge.Engine.ApexFlux.ApexFluxSwapRuleMode.HoldReleaseTarget, "Hold-Release →"),
                new ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxSwapRuleMode>(PadForge.Engine.ApexFlux.ApexFluxSwapRuleMode.ToggleTarget, "Toggle →"),
            };
        public System.Collections.Generic.IReadOnlyList<ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxSwapRuleMode>> ApexFluxSwapRuleModeChoices => s_swapRuleModes;

        private static readonly System.Collections.Generic.IReadOnlyList<ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxWeaponClass>> s_allWeaponCategoriesFlat =
            new[]
            {
                new ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxWeaponClass>(PadForge.Engine.ApexFlux.ApexFluxWeaponClass.Light, "Light Weapon"),
                new ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxWeaponClass>(PadForge.Engine.ApexFlux.ApexFluxWeaponClass.Medium, "Medium Weapon"),
                new ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxWeaponClass>(PadForge.Engine.ApexFlux.ApexFluxWeaponClass.Heavy, "Heavy Weapon"),
                new ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxWeaponClass>(PadForge.Engine.ApexFlux.ApexFluxWeaponClass.BowCrossbow, "Bow / Crossbow"),
                new ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxWeaponClass>(PadForge.Engine.ApexFlux.ApexFluxWeaponClass.MagicSkills, "Magic / Skills"),
                new ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxWeaponClass>(PadForge.Engine.ApexFlux.ApexFluxWeaponClass.Firearms, "Guns / Firearms"),
            };
        public System.Collections.Generic.IReadOnlyList<ApexFluxEnumChoice<PadForge.Engine.ApexFlux.ApexFluxWeaponClass>> ApexFluxFlatWeaponCategoryChoices => s_allWeaponCategoriesFlat;

        private PadForge.Engine.ApexFlux.ApexFluxWeaponClass _apexFluxCategoryToAddToLoadout = PadForge.Engine.ApexFlux.ApexFluxWeaponClass.BowCrossbow;
        public PadForge.Engine.ApexFlux.ApexFluxWeaponClass ApexFluxCategoryToAddToLoadout
        {
            get => _apexFluxCategoryToAddToLoadout;
            set => SetProperty(ref _apexFluxCategoryToAddToLoadout, value);
        }

        public string ApexFluxLiveActiveWeaponDisplay =>
            $"Active Now: {PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.LiveWeaponName}";

        private bool _updatingWeaponUi;
        private readonly System.Collections.Generic.Dictionary<PadForge.Engine.ApexFlux.ApexFluxWeaponClass, string> _lastSelectedWeaponByCategory = new();

        private PadForge.Engine.ApexFlux.ApexFluxWeaponClass _apexFluxSelectedWeaponClass =
            PadForge.Engine.ApexFlux.ApexFluxWeaponClass.Light;
        public PadForge.Engine.ApexFlux.ApexFluxWeaponClass ApexFluxSelectedWeaponClass
        {
            get => _apexFluxSelectedWeaponClass;
            set
            {
                if (SetProperty(ref _apexFluxSelectedWeaponClass, value))
                {
                    if (_lastSelectedWeaponByCategory.TryGetValue(value, out string remembered) && !string.IsNullOrWhiteSpace(remembered))
                        _apexFluxSelectedNamedWeaponId = remembered;
                    else
                        _apexFluxSelectedNamedWeaponId = string.Empty;
                    RefreshWeaponProfileUi();
                }
            }
        }

        public PadForge.Engine.ApexFlux.ApexFluxWeaponClass? ApexFluxSelectedWeaponClassNullable
        {
            get => _apexFluxSelectedWeaponClass;
            set
            {
                if (value.HasValue)
                    ApexFluxSelectedWeaponClass = value.Value;
            }
        }

        public ApexFluxIdLabelItem ApexFluxSelectedNamedWeaponItem
        {
            get => System.Linq.Enumerable.FirstOrDefault(
                _apexFluxNamedWeaponChoices,
                x => string.Equals(x.Id, _apexFluxSelectedNamedWeaponId, StringComparison.OrdinalIgnoreCase));
            set
            {
                if (_updatingWeaponUi || value == null) return;
                ApexFluxSelectedNamedWeaponId = value.Id;
            }
        }

        private string _apexFluxSelectedNamedWeaponId = string.Empty;
        public string ApexFluxSelectedNamedWeaponId
        {
            get => _apexFluxSelectedNamedWeaponId;
            set
            {
                if (_updatingWeaponUi) return;
                if (string.IsNullOrWhiteSpace(value)) return;
                if (SetProperty(ref _apexFluxSelectedNamedWeaponId, value))
                {
                    _lastSelectedWeaponByCategory[_apexFluxSelectedWeaponClass] = value;
                    var w = GetActiveWeaponProfile().FindNamedWeapon(_apexFluxSelectedNamedWeaponId);
                    if (w != null) ApexFluxNamedWeaponRenameText = w.Name;
                    NotifyMoveStatuses();
                    OnPropertyChanged(nameof(CanDeleteSelectedApexFluxWeapon));
                    OnPropertyChanged(nameof(CanRenameSelectedApexFluxWeapon));
                    OnPropertyChanged(nameof(CanEditSelectedApexFluxWeapon));
                    OnPropertyChanged(nameof(ApexFluxWeaponCalStatus));
                    OnPropertyChanged(nameof(CanUndoLastWeaponCalibration));
                    OnPropertyChanged(nameof(SelectedWeaponTriggerSchemeMode));
                    OnPropertyChanged(nameof(IsSelectedWeaponCustomTriggerScheme));
                    OnPropertyChanged(nameof(SelectedWeaponCustomLeftRole));
                    OnPropertyChanged(nameof(SelectedWeaponCustomRightRole));
                }
            }
        }

        public PadForge.Engine.ApexFlux.ApexFluxWeaponTriggerSchemeMode SelectedWeaponTriggerSchemeMode
        {
            get => GetSelectedNamedWeaponData().TriggerSchemeMode;
            set
            {
                if (_updatingWeaponUi) return;
                var p = GetActiveWeaponProfile();
                var w = p.FindNamedWeapon(_apexFluxSelectedNamedWeaponId);
                if (w == null || w.IsBuiltInBase || w.Data == null) return;
                if (w.Data.TriggerSchemeMode == value) return;
                w.Data.TriggerSchemeMode = value;
                p.SyncActiveLoadoutToSlots();
                PadForge.Engine.ApexFlux.ApexFluxWeaponProfileStore.Default.Save(p);
                OnPropertyChanged(nameof(SelectedWeaponTriggerSchemeMode));
                OnPropertyChanged(nameof(IsSelectedWeaponCustomTriggerScheme));
            }
        }

        public bool IsSelectedWeaponCustomTriggerScheme =>
            SelectedWeaponTriggerSchemeMode == PadForge.Engine.ApexFlux.ApexFluxWeaponTriggerSchemeMode.Custom;

        public PadForge.Engine.ApexFlux.ApexFluxSingleTriggerRole SelectedWeaponCustomLeftRole
        {
            get => GetSelectedNamedWeaponData().CustomLeftRole;
            set
            {
                if (_updatingWeaponUi) return;
                var p = GetActiveWeaponProfile();
                var w = p.FindNamedWeapon(_apexFluxSelectedNamedWeaponId);
                if (w == null || w.IsBuiltInBase || w.Data == null) return;
                if (w.Data.CustomLeftRole == value) return;
                w.Data.CustomLeftRole = value;
                p.SyncActiveLoadoutToSlots();
                PadForge.Engine.ApexFlux.ApexFluxWeaponProfileStore.Default.Save(p);
                OnPropertyChanged(nameof(SelectedWeaponCustomLeftRole));
            }
        }

        public PadForge.Engine.ApexFlux.ApexFluxSingleTriggerRole SelectedWeaponCustomRightRole
        {
            get => GetSelectedNamedWeaponData().CustomRightRole;
            set
            {
                if (_updatingWeaponUi) return;
                var p = GetActiveWeaponProfile();
                var w = p.FindNamedWeapon(_apexFluxSelectedNamedWeaponId);
                if (w == null || w.IsBuiltInBase || w.Data == null) return;
                if (w.Data.CustomRightRole == value) return;
                w.Data.CustomRightRole = value;
                p.SyncActiveLoadoutToSlots();
                PadForge.Engine.ApexFlux.ApexFluxWeaponProfileStore.Default.Save(p);
                OnPropertyChanged(nameof(SelectedWeaponCustomRightRole));
            }
        }

        private string _apexFluxNamedWeaponRenameText = string.Empty;
        public string ApexFluxNamedWeaponRenameText
        {
            get => _apexFluxNamedWeaponRenameText;
            set => SetProperty(ref _apexFluxNamedWeaponRenameText, value ?? string.Empty);
        }

        private string _apexFluxSelectedLoadoutId = string.Empty;
        public string ApexFluxSelectedLoadoutId
        {
            get => _apexFluxSelectedLoadoutId;
            set
            {
                if (SetProperty(ref _apexFluxSelectedLoadoutId, value ?? string.Empty) && !_updatingWeaponUi && !string.IsNullOrWhiteSpace(value))
                {
                    var p = GetActiveWeaponProfile();
                    p.ActiveLoadoutId = value;
                    p.SyncActiveLoadoutToSlots();
                    PadForge.Engine.ApexFlux.ApexFluxWeaponProfileStore.Default.Save(p);
                    RefreshWeaponProfileUi();
                }
            }
        }

        private string _apexFluxLoadoutRenameText = string.Empty;
        public string ApexFluxLoadoutRenameText
        {
            get => _apexFluxLoadoutRenameText;
            set => SetProperty(ref _apexFluxLoadoutRenameText, value ?? string.Empty);
        }

        public RelayCommand AddCategoryToActiveLoadoutCommand => _addWepToLoadoutCmd ??= new RelayCommand(() =>
        {
            var p = GetActiveWeaponProfile();
            var l = p.GetActiveLoadout();
            l.EnsureWeaponIdsMigrated();
            // Pick user weapon in that category if one exists, else the category's Base profile.
            var pick = System.Linq.Enumerable.FirstOrDefault(p.NamedWeapons, w => w.Category == ApexFluxCategoryToAddToLoadout && !w.IsBuiltInBase)
                ?? System.Linq.Enumerable.FirstOrDefault(p.NamedWeapons, w => w.Category == ApexFluxCategoryToAddToLoadout);
            if (pick == null) return;
            if (!System.Linq.Enumerable.Any(l.WeaponIds, id => p.FindNamedWeapon(id)?.Category == ApexFluxCategoryToAddToLoadout))
                l.WeaponIds.Add(pick.Id);
            p.SyncActiveLoadoutToSlots();
            PadForge.Engine.ApexFlux.ApexFluxWeaponProfileStore.Default.Save(p);
            RefreshWeaponProfileUi();
        });
        private RelayCommand _addWepToLoadoutCmd;

        public RelayCommand<int> RemoveLoadoutSlotAtCommand => _remLoadoutSlotCmd ??= new RelayCommand<int>(idx =>
        {
            var p = GetActiveWeaponProfile();
            var l = p.GetActiveLoadout();
            l.EnsureWeaponIdsMigrated();
            if (idx < 0 || idx >= l.WeaponIds.Count) return;
            l.WeaponIds.RemoveAt(idx);
            p.SyncActiveLoadoutToSlots();
            PadForge.Engine.ApexFlux.ApexFluxWeaponProfileStore.Default.Save(p);
            RefreshWeaponProfileUi();
        });
        private RelayCommand<int> _remLoadoutSlotCmd;

        public RelayCommand<int> MoveLoadoutSlotLeftCommand => _moveLeftCmd ??= new RelayCommand<int>(idx => MoveLoadoutSlot(idx, -1));
        private RelayCommand<int> _moveLeftCmd;

        public RelayCommand<int> MoveLoadoutSlotRightCommand => _moveRightCmd ??= new RelayCommand<int>(idx => MoveLoadoutSlot(idx, +1));
        private RelayCommand<int> _moveRightCmd;

        private void MoveLoadoutSlot(int idx, int delta)
        {
            var p = GetActiveWeaponProfile();
            var l = p.GetActiveLoadout();
            l.EnsureWeaponIdsMigrated();
            int target = idx + delta;
            if (idx < 0 || idx >= l.WeaponIds.Count || target < 0 || target >= l.WeaponIds.Count) return;
            (l.WeaponIds[idx], l.WeaponIds[target]) = (l.WeaponIds[target], l.WeaponIds[idx]);
            p.SyncActiveLoadoutToSlots();
            PadForge.Engine.ApexFlux.ApexFluxWeaponProfileStore.Default.Save(p);
            RefreshWeaponProfileUi();
        }

        private void OnLoadoutSlotWeaponChanged(int slotIndex, string newWeaponId)
        {
            if (_updatingWeaponUi || string.IsNullOrWhiteSpace(newWeaponId)) return;
            var p = GetActiveWeaponProfile();
            var l = p.GetActiveLoadout();
            l.EnsureWeaponIdsMigrated();
            if (slotIndex < 0 || slotIndex >= l.WeaponIds.Count) return;
            l.WeaponIds[slotIndex] = newWeaponId;
            p.SyncActiveLoadoutToSlots();
            PadForge.Engine.ApexFlux.ApexFluxWeaponProfileStore.Default.Save(p);
            RefreshWeaponProfileUi();
        }

        public string ApexFluxLoadoutFavoriteButtonText
        {
            get
            {
                int slot = GetActiveWeaponProfile().GetActiveLoadout().FavoriteSlot;
                return slot is >= 1 and <= 3 ? $"★{slot} Favourite" : "☆ Favourite";
            }
        }

        private static string NormalizeLoadoutShortcut(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return string.Empty;
            string t = value.Trim();
            if (t.StartsWith("Pad:", StringComparison.OrdinalIgnoreCase))
            {
                var toks = PadForge.Engine.ApexFlux.ApexFluxControllerCombo.ParseTokens(t.Substring(4).Trim());
                return toks.Length > 0 ? "Pad: " + PadForge.Engine.ApexFlux.ApexFluxControllerCombo.FormatTokens(toks) : string.Empty;
            }
            return PadForge.Engine.ApexFlux.ApexFluxHotkeyParser.TryParse(t, out var hk) ? hk.DisplayText : string.Empty;
        }

        // 4 Loadout Shortcuts (Cycle + Fav 1/2/3 — supports BOTH Keyboard keys AND direct Controller / Back Paddle buttons!)
        private string _apexFluxLoadoutCycleHotkey = string.Empty;
        public string ApexFluxLoadoutCycleHotkey
        {
            get => _apexFluxLoadoutCycleHotkey;
            set
            {
                string norm = NormalizeLoadoutShortcut(value);
                if (SetProperty(ref _apexFluxLoadoutCycleHotkey, norm))
                    PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.SetLoadoutHotkey(0, norm);
            }
        }
        private bool _apexFluxLoadoutCycleHotkeyIsHold;
        public bool ApexFluxLoadoutCycleHotkeyIsHold
        {
            get => _apexFluxLoadoutCycleHotkeyIsHold;
            set { if (SetProperty(ref _apexFluxLoadoutCycleHotkeyIsHold, value)) PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.NotifyShortcutModesChanged(this); }
        }

        private string _apexFluxLoadoutFav1Hotkey = string.Empty;
        public string ApexFluxLoadoutFav1Hotkey
        {
            get => _apexFluxLoadoutFav1Hotkey;
            set
            {
                string norm = NormalizeLoadoutShortcut(value);
                if (SetProperty(ref _apexFluxLoadoutFav1Hotkey, norm))
                    PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.SetLoadoutHotkey(1, norm);
            }
        }
        private bool _apexFluxLoadoutFav1HotkeyIsHold;
        public bool ApexFluxLoadoutFav1HotkeyIsHold
        {
            get => _apexFluxLoadoutFav1HotkeyIsHold;
            set { if (SetProperty(ref _apexFluxLoadoutFav1HotkeyIsHold, value)) PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.NotifyShortcutModesChanged(this); }
        }

        private string _apexFluxLoadoutFav2Hotkey = string.Empty;
        public string ApexFluxLoadoutFav2Hotkey
        {
            get => _apexFluxLoadoutFav2Hotkey;
            set
            {
                string norm = NormalizeLoadoutShortcut(value);
                if (SetProperty(ref _apexFluxLoadoutFav2Hotkey, norm))
                    PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.SetLoadoutHotkey(2, norm);
            }
        }
        private bool _apexFluxLoadoutFav2HotkeyIsHold;
        public bool ApexFluxLoadoutFav2HotkeyIsHold
        {
            get => _apexFluxLoadoutFav2HotkeyIsHold;
            set { if (SetProperty(ref _apexFluxLoadoutFav2HotkeyIsHold, value)) PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.NotifyShortcutModesChanged(this); }
        }

        private string _apexFluxLoadoutFav3Hotkey = string.Empty;
        public string ApexFluxLoadoutFav3Hotkey
        {
            get => _apexFluxLoadoutFav3Hotkey;
            set
            {
                string norm = NormalizeLoadoutShortcut(value);
                if (SetProperty(ref _apexFluxLoadoutFav3Hotkey, norm))
                    PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.SetLoadoutHotkey(3, norm);
            }
        }
        private bool _apexFluxLoadoutFav3HotkeyIsHold;
        public bool ApexFluxLoadoutFav3HotkeyIsHold
        {
            get => _apexFluxLoadoutFav3HotkeyIsHold;
            set { if (SetProperty(ref _apexFluxLoadoutFav3HotkeyIsHold, value)) PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.NotifyShortcutModesChanged(this); }
        }

        private string _apexFluxWeaponCycleHotkey = string.Empty;
        public string ApexFluxWeaponCycleHotkey
        {
            get => _apexFluxWeaponCycleHotkey;
            set
            {
                string norm = NormalizeLoadoutShortcut(value);
                if (SetProperty(ref _apexFluxWeaponCycleHotkey, norm))
                    PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.SetLoadoutHotkey(4, norm);
            }
        }
        private bool _apexFluxWeaponCycleHotkeyIsHold;
        public bool ApexFluxWeaponCycleHotkeyIsHold
        {
            get => _apexFluxWeaponCycleHotkeyIsHold;
            set { if (SetProperty(ref _apexFluxWeaponCycleHotkeyIsHold, value)) PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.NotifyShortcutModesChanged(this); }
        }

        private string _apexFluxNewLoadoutHotkey = string.Empty;
        public string ApexFluxNewLoadoutHotkey
        {
            get => _apexFluxNewLoadoutHotkey;
            set
            {
                string norm = NormalizeLoadoutShortcut(value);
                if (SetProperty(ref _apexFluxNewLoadoutHotkey, norm))
                    PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.SetLoadoutHotkey(5, norm);
            }
        }
        private bool _apexFluxNewLoadoutHotkeyIsHold = true;
        public bool ApexFluxNewLoadoutHotkeyIsHold
        {
            get => _apexFluxNewLoadoutHotkeyIsHold;
            set { if (SetProperty(ref _apexFluxNewLoadoutHotkeyIsHold, value)) PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.NotifyShortcutModesChanged(this); }
        }

        private string _apexFluxOverlayHubHotkey = string.Empty;
        public string ApexFluxOverlayHubHotkey
        {
            get => _apexFluxOverlayHubHotkey;
            set
            {
                string norm = NormalizeLoadoutShortcut(value);
                if (SetProperty(ref _apexFluxOverlayHubHotkey, norm))
                    PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.SetLoadoutHotkey(6, norm);
            }
        }
        private bool _apexFluxOverlayHubHotkeyIsHold = true;
        public bool ApexFluxOverlayHubHotkeyIsHold
        {
            get => _apexFluxOverlayHubHotkeyIsHold;
            set { if (SetProperty(ref _apexFluxOverlayHubHotkeyIsHold, value)) PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.NotifyShortcutModesChanged(this); }
        }

        private string _apexFluxSwapRulesHotkey = string.Empty;
        public string ApexFluxSwapRulesHotkey
        {
            get => _apexFluxSwapRulesHotkey;
            set
            {
                string norm = NormalizeLoadoutShortcut(value);
                if (SetProperty(ref _apexFluxSwapRulesHotkey, norm))
                    PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.SetLoadoutHotkey(7, norm);
            }
        }
        private bool _apexFluxSwapRulesHotkeyIsHold = true;
        public bool ApexFluxSwapRulesHotkeyIsHold
        {
            get => _apexFluxSwapRulesHotkeyIsHold;
            set { if (SetProperty(ref _apexFluxSwapRulesHotkeyIsHold, value)) PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.NotifyShortcutModesChanged(this); }
        }

        private int _apexFluxShortcutHoldMs = 500;
        public int ApexFluxShortcutHoldMs
        {
            get => _apexFluxShortcutHoldMs;
            set
            {
                int clamped = Math.Clamp(value, 300, 1500);
                if (SetProperty(ref _apexFluxShortcutHoldMs, clamped))
                {
                    OnPropertyChanged(nameof(ApexFluxShortcutHoldDurationLabel));
                    PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.NotifyShortcutModesChanged(this);
                }
            }
        }

        public string ApexFluxShortcutHoldDurationLabel => $"{ApexFluxShortcutHoldMs / 1000.0:0.0#}s";

        public bool ApexFluxDefaultsSeeded { get; set; }
        public bool ApexFluxSeenLoadoutManagerTip { get; set; }
        public bool ApexFluxSeenSwapRulesTip { get; set; }

        public string ApexFluxRecordLoadoutCycleButtonText =>
            PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.IsCapturingLoadoutCycleHotkey ? "Press key/pad..." : "Record";
        public string ApexFluxRecordLoadoutFav1ButtonText =>
            PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.IsCapturingLoadoutFav1Hotkey ? "Press key/pad..." : "Record";
        public string ApexFluxRecordLoadoutFav2ButtonText =>
            PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.IsCapturingLoadoutFav2Hotkey ? "Press key/pad..." : "Record";
        public string ApexFluxRecordLoadoutFav3ButtonText =>
            PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.IsCapturingLoadoutFav3Hotkey ? "Press key/pad..." : "Record";
        public string ApexFluxRecordWeaponCycleButtonText =>
            PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.IsCapturingWeaponCycleHotkey ? "Press key/pad..." : "Record";
        public string ApexFluxRecordNewLoadoutButtonText =>
            PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.IsCapturingNewLoadoutHotkey ? "Press key/pad..." : "Record";
        public string ApexFluxRecordOverlayHubButtonText =>
            PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.IsCapturingOverlayHubHotkey ? "Press key/pad..." : "Record";
        public string ApexFluxRecordSwapRulesButtonText =>
            PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.IsCapturingSwapRulesHotkey ? "Press key/pad..." : "Record";

        public RelayCommand RecordApexFluxLoadoutCycleHotkeyCommand => _recLoadoutCycle ??= new RelayCommand(() => { HookCalibrationEvents(); PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.ToggleCaptureHotkey(this, 4); });
        private RelayCommand _recLoadoutCycle;
        public RelayCommand ClearApexFluxLoadoutCycleHotkeyCommand => _clrLoadoutCycle ??= new RelayCommand(() => ApexFluxLoadoutCycleHotkey = string.Empty);
        private RelayCommand _clrLoadoutCycle;

        public RelayCommand RecordApexFluxLoadoutFav1HotkeyCommand => _recLoadoutFav1 ??= new RelayCommand(() => { HookCalibrationEvents(); PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.ToggleCaptureHotkey(this, 5); });
        private RelayCommand _recLoadoutFav1;
        public RelayCommand ClearApexFluxLoadoutFav1HotkeyCommand => _clrLoadoutFav1 ??= new RelayCommand(() => ApexFluxLoadoutFav1Hotkey = string.Empty);
        private RelayCommand _clrLoadoutFav1;

        public RelayCommand RecordApexFluxLoadoutFav2HotkeyCommand => _recLoadoutFav2 ??= new RelayCommand(() => { HookCalibrationEvents(); PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.ToggleCaptureHotkey(this, 6); });
        private RelayCommand _recLoadoutFav2;
        public RelayCommand ClearApexFluxLoadoutFav2HotkeyCommand => _clrLoadoutFav2 ??= new RelayCommand(() => ApexFluxLoadoutFav2Hotkey = string.Empty);
        private RelayCommand _clrLoadoutFav2;

        public RelayCommand RecordApexFluxLoadoutFav3HotkeyCommand => _recLoadoutFav3 ??= new RelayCommand(() => { HookCalibrationEvents(); PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.ToggleCaptureHotkey(this, 7); });
        private RelayCommand _recLoadoutFav3;
        public RelayCommand ClearApexFluxLoadoutFav3HotkeyCommand => _clrLoadoutFav3 ??= new RelayCommand(() => ApexFluxLoadoutFav3Hotkey = string.Empty);
        private RelayCommand _clrLoadoutFav3;

        public RelayCommand RecordApexFluxWeaponCycleHotkeyCommand => _recWeaponCycle ??= new RelayCommand(() => { HookCalibrationEvents(); PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.ToggleCaptureHotkey(this, 8); });
        private RelayCommand _recWeaponCycle;
        public RelayCommand ClearApexFluxWeaponCycleHotkeyCommand => _clrWeaponCycle ??= new RelayCommand(() => ApexFluxWeaponCycleHotkey = string.Empty);
        private RelayCommand _clrWeaponCycle;

        public RelayCommand RecordApexFluxNewLoadoutHotkeyCommand => _recNewLoadoutHk ??= new RelayCommand(() => { HookCalibrationEvents(); PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.ToggleCaptureHotkey(this, 9); });
        private RelayCommand _recNewLoadoutHk;
        public RelayCommand ClearApexFluxNewLoadoutHotkeyCommand => _clrNewLoadoutHk ??= new RelayCommand(() => ApexFluxNewLoadoutHotkey = string.Empty);
        private RelayCommand _clrNewLoadoutHk;

        public RelayCommand RecordApexFluxOverlayHubHotkeyCommand => _recOverlayHubHk ??= new RelayCommand(() => { HookCalibrationEvents(); PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.ToggleCaptureHotkey(this, 10); });
        private RelayCommand _recOverlayHubHk;
        public RelayCommand ClearApexFluxOverlayHubHotkeyCommand => _clrOverlayHubHk ??= new RelayCommand(() => ApexFluxOverlayHubHotkey = string.Empty);
        private RelayCommand _clrOverlayHubHk;

        public RelayCommand RecordApexFluxSwapRulesHotkeyCommand => _recSwapRulesHk ??= new RelayCommand(() => { HookCalibrationEvents(); PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.ToggleCaptureHotkey(this, 11); });
        private RelayCommand _recSwapRulesHk;
        public RelayCommand ClearApexFluxSwapRulesHotkeyCommand => _clrSwapRulesHk ??= new RelayCommand(() => ApexFluxSwapRulesHotkey = string.Empty);
        private RelayCommand _clrSwapRulesHk;

        public RelayCommand ApplyFourPaddleDefaultsCommand => _applyFourPaddleDefaultsCmd ??= new RelayCommand(() => ApplyFourPaddleDefaults(overwriteExisting: true));
        private RelayCommand _applyFourPaddleDefaultsCmd;

        public void ApplyFourPaddleDefaults(bool overwriteExisting)
        {
            if (overwriteExisting)
            {
                ApexFluxLoadoutFav1Hotkey = "Pad: Paddle L1";
                ApexFluxLoadoutFav1HotkeyIsHold = false;
                ApexFluxLoadoutFav2Hotkey = "Pad: Paddle L2";
                ApexFluxLoadoutFav2HotkeyIsHold = false;
                ApexFluxWeaponCycleHotkey = "Pad: Paddle R1";
                ApexFluxWeaponCycleHotkeyIsHold = false;
                ApexFluxLoadoutCycleHotkey = "Pad: Paddle R2";
                ApexFluxLoadoutCycleHotkeyIsHold = false;

                ApexFluxOverlayHubHotkey = "Pad: Paddle L1";
                ApexFluxOverlayHubHotkeyIsHold = true;
                ApexFluxSwapRulesHotkey = "Pad: Paddle L2";
                ApexFluxSwapRulesHotkeyIsHold = true;
                ApexFluxWeaponCalibrationHotkey = "Pad: Paddle R1";
                ApexFluxWeaponCalibrationHotkeyIsHold = true;
                ApexFluxNewLoadoutHotkey = "Pad: Paddle R2";
                ApexFluxNewLoadoutHotkeyIsHold = true;
                ApexFluxDefaultsSeeded = true;
                return;
            }

            if (ApexFluxDefaultsSeeded) return;
            bool allTapSlotsEmpty = string.IsNullOrWhiteSpace(ApexFluxLoadoutFav1Hotkey)
                && string.IsNullOrWhiteSpace(ApexFluxLoadoutFav2Hotkey)
                && string.IsNullOrWhiteSpace(ApexFluxWeaponCycleHotkey)
                && string.IsNullOrWhiteSpace(ApexFluxLoadoutCycleHotkey);
            if (allTapSlotsEmpty)
            {
                ApexFluxLoadoutFav1Hotkey = "Pad: Paddle L1";
                ApexFluxLoadoutFav1HotkeyIsHold = false;
                ApexFluxLoadoutFav2Hotkey = "Pad: Paddle L2";
                ApexFluxLoadoutFav2HotkeyIsHold = false;
                ApexFluxWeaponCycleHotkey = "Pad: Paddle R1";
                ApexFluxWeaponCycleHotkeyIsHold = false;
                ApexFluxLoadoutCycleHotkey = "Pad: Paddle R2";
                ApexFluxLoadoutCycleHotkeyIsHold = false;
                ApexFluxWeaponCalibrationHotkey = "Pad: Paddle R1";
                ApexFluxWeaponCalibrationHotkeyIsHold = true;
            }
            if (string.IsNullOrWhiteSpace(ApexFluxOverlayHubHotkey))
            {
                ApexFluxOverlayHubHotkey = "Pad: Paddle L1";
                ApexFluxOverlayHubHotkeyIsHold = true;
            }
            if (string.IsNullOrWhiteSpace(ApexFluxSwapRulesHotkey))
            {
                ApexFluxSwapRulesHotkey = "Pad: Paddle L2";
                ApexFluxSwapRulesHotkeyIsHold = true;
            }
            if (string.IsNullOrWhiteSpace(ApexFluxNewLoadoutHotkey))
            {
                ApexFluxNewLoadoutHotkey = "Pad: Paddle R2";
                ApexFluxNewLoadoutHotkeyIsHold = true;
            }
            ApexFluxDefaultsSeeded = true;
        }

        public RelayCommand CycleApexFluxWeaponInLoadoutCommand => _cycleWeaponInLoadoutCmd ??= new RelayCommand(() =>
        {
            HookCalibrationEvents();
            PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.TriggerWeaponCycleInLoadout("Cycled Weapon in Loadout", this);
        });
        private RelayCommand _cycleWeaponInLoadoutCmd;

        private PadForge.Engine.ApexFlux.ApexFluxGameWeaponProfile GetActiveWeaponProfile()
            => PadForge.Engine.ApexFlux.ApexFluxWeaponProfileStore.Default.GetOrCreate(_apexFluxSelectedPresetId);

        private PadForge.Engine.ApexFlux.ApexFluxWeaponClassProfile GetSelectedNamedWeaponData()
        {
            var p = GetActiveWeaponProfile();
            var named = p.FindNamedWeapon(_apexFluxSelectedNamedWeaponId);
            if (named?.Data != null && named.Category == _apexFluxSelectedWeaponClass)
                return named.Data;
            var firstInCat = System.Linq.Enumerable.FirstOrDefault(p.NamedWeapons, w => w.Category == _apexFluxSelectedWeaponClass);
            if (firstInCat?.Data != null) return firstInCat.Data;
            return p.GetWeapon(_apexFluxSelectedWeaponClass);
        }

        public string ApexFluxWeaponHeaderText
        {
            get
            {
                var p = PadForge.Engine.ApexFlux.ApexFluxWeaponProfileStore.Default.Get(_apexFluxSelectedPresetId);
                if (p == null || !p.HasAnyCalibratedWeapon)
                    return "Auto-Calibrate Weapons & Loadouts (Auto / Uncalibrated)";
                p.EnsureLibraryInitialized();
                string activeName = p.GetLoadoutDisplayName(p.GetActiveLoadout());
                return $"Auto-Calibrate Weapons & Loadouts ({activeName})";
            }
        }

        public string ApexFluxWeaponWizardButtonText
        {
            get
            {
                var st = PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.CurrentWeaponStatus;
                if (!st.IsActive) return "Start Weapon Wizard";
                return st.IsWizardMode ? "Stop Weapon Wizard" : "Stop Recording";
            }
        }

        public string ApexFluxWeaponCalStatus
        {
            get
            {
                var st = PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.CurrentWeaponStatus;
                if (st.IsActive)
                    return $"{st.Headline} — {st.Instruction}";
                if (!CanEditSelectedApexFluxWeapon)
                    return "Built-in Base profile (read-only). Starting Weapon Wizard creates a temporary calibrated clone, or click '+ Duplicate'.";
                return "Single-pass recording: perform as many swings/holds as desired, then press Save & Next.";
            }
        }

        public string ApexFluxWeaponAmbientStatus
        {
            get
            {
                var p = PadForge.Engine.ApexFlux.ApexFluxWeaponProfileStore.Default.Get(_apexFluxSelectedPresetId);
                return p?.HasAmbientBaseline == true
                    ? $"Calibrated (Bass {p.AmbientBassFloor:F3}, Air {p.AmbientAirFloor:F3})"
                    : "Auto (Live floor)";
            }
        }

        public string ApexFluxWeaponLaStatus => FormatMoveStatus(GetSelectedNamedWeaponData().LightAttack);
        public string ApexFluxWeaponHaStatus => FormatMoveStatus(GetSelectedNamedWeaponData().HeavyAttack);
        public string ApexFluxWeaponPlungeStatus => FormatMoveStatus(GetSelectedNamedWeaponData().PlungeAttack);
        public string ApexFluxWeaponLcaStatus => FormatChargedMoveStatus(GetSelectedNamedWeaponData().LightCharged);
        public string ApexFluxWeaponHcaStatus => FormatChargedMoveStatus(GetSelectedNamedWeaponData().HeavyCharged);

        public bool IsApexFluxLcaCalibrated => CanEditSelectedApexFluxWeapon && GetSelectedNamedWeaponData().LightCharged?.Mode == PadForge.Engine.ApexFlux.ApexFluxChargeMoveMode.Calibrated;
        public bool IsApexFluxHcaCalibrated => CanEditSelectedApexFluxWeapon && GetSelectedNamedWeaponData().HeavyCharged?.Mode == PadForge.Engine.ApexFlux.ApexFluxChargeMoveMode.Calibrated;

        public string ApexFluxLcaFlipText =>
            GetSelectedNamedWeaponData().LightCharged?.ReleaseType == PadForge.Engine.ApexFlux.ApexFluxChargeReleaseType.AutoExecute
                ? "→ Hold-Rel"
                : "→ Auto-Exec";

        public string ApexFluxHcaFlipText =>
            GetSelectedNamedWeaponData().HeavyCharged?.ReleaseType == PadForge.Engine.ApexFlux.ApexFluxChargeReleaseType.AutoExecute
                ? "→ Hold-Rel"
                : "→ Auto-Exec";

        private static string FormatMoveStatus(PadForge.Engine.ApexFlux.ApexFluxMoveSignature sig)
        {
            if (sig == null) return "Auto (Default)";
            if (sig.IsDisabled) return "None (Disabled)";
            if (!sig.IsCalibrated) return "Auto (Default)";
            if (sig.PassCount <= 0)
                return $"Base Default ({sig.DurationMs:F0} ms, Sub {sig.SubBassShare * 100f:F0}%)";
            string passes = sig.PassCount > 1 ? $"{sig.PassCount}p, " : string.Empty;
            return $"Calibrated ({passes}{sig.DurationMs:F0} ms, Sub {sig.SubBassShare * 100f:F0}%)";
        }

        private static string FormatChargedMoveStatus(PadForge.Engine.ApexFlux.ApexFluxChargedMoveSignature sig)
        {
            if (sig == null || sig.Mode == PadForge.Engine.ApexFlux.ApexFluxChargeMoveMode.Auto) return "Auto (Default)";
            if (sig.Mode == PadForge.Engine.ApexFlux.ApexFluxChargeMoveMode.None) return "None (Disabled)";
            string kind = sig.ReleaseType == PadForge.Engine.ApexFlux.ApexFluxChargeReleaseType.AutoExecute
                ? "Auto-Exec"
                : "Hold-Release";
            string band = sig.UsesAirBand ? ", Wind/Air" : string.Empty;
            if (sig.PassCount <= 0)
                return $"Base Default ({kind}, {sig.TypicalDurationMs / 1000f:F1}s{band})";
            string passes = sig.PassCount > 1 ? $"{sig.PassCount}p, " : string.Empty;
            return $"Calibrated ({passes}{kind}, {sig.TypicalDurationMs / 1000f:F1}s{band})";
        }

        private void RebuildGenreSortedCategories()
        {
            bool shooterFirst = _apexFluxTriggerScheme == PadForge.Engine.ApexFlux.ApexFluxTriggerScheme.ShooterL2AimR2Fire
                || _apexFluxTriggerScheme == PadForge.Engine.ApexFlux.ApexFluxTriggerScheme.ShooterL2FireR2Aim;
            _apexFluxWeaponCategoryChoices.Clear();
            if (shooterFirst)
            {
                _apexFluxWeaponCategoryChoices.Add(ApexFluxWeaponCategoryItem.Header("Firearms"));
                _apexFluxWeaponCategoryChoices.Add(ApexFluxWeaponCategoryItem.Entry(PadForge.Engine.ApexFlux.ApexFluxWeaponClass.Firearms, "Guns / Firearms"));
                _apexFluxWeaponCategoryChoices.Add(ApexFluxWeaponCategoryItem.Header("Special"));
                _apexFluxWeaponCategoryChoices.Add(ApexFluxWeaponCategoryItem.Entry(PadForge.Engine.ApexFlux.ApexFluxWeaponClass.MagicSkills, "Magic / Skills"));
                _apexFluxWeaponCategoryChoices.Add(ApexFluxWeaponCategoryItem.Header("Ranged"));
                _apexFluxWeaponCategoryChoices.Add(ApexFluxWeaponCategoryItem.Entry(PadForge.Engine.ApexFlux.ApexFluxWeaponClass.BowCrossbow, "Bow / Crossbow"));
                _apexFluxWeaponCategoryChoices.Add(ApexFluxWeaponCategoryItem.Header("Melee"));
                _apexFluxWeaponCategoryChoices.Add(ApexFluxWeaponCategoryItem.Entry(PadForge.Engine.ApexFlux.ApexFluxWeaponClass.Light, "Light Weapon"));
                _apexFluxWeaponCategoryChoices.Add(ApexFluxWeaponCategoryItem.Entry(PadForge.Engine.ApexFlux.ApexFluxWeaponClass.Medium, "Medium Weapon"));
                _apexFluxWeaponCategoryChoices.Add(ApexFluxWeaponCategoryItem.Entry(PadForge.Engine.ApexFlux.ApexFluxWeaponClass.Heavy, "Heavy Weapon"));
            }
            else
            {
                _apexFluxWeaponCategoryChoices.Add(ApexFluxWeaponCategoryItem.Header("Melee"));
                _apexFluxWeaponCategoryChoices.Add(ApexFluxWeaponCategoryItem.Entry(PadForge.Engine.ApexFlux.ApexFluxWeaponClass.Light, "Light Weapon"));
                _apexFluxWeaponCategoryChoices.Add(ApexFluxWeaponCategoryItem.Entry(PadForge.Engine.ApexFlux.ApexFluxWeaponClass.Medium, "Medium Weapon"));
                _apexFluxWeaponCategoryChoices.Add(ApexFluxWeaponCategoryItem.Entry(PadForge.Engine.ApexFlux.ApexFluxWeaponClass.Heavy, "Heavy Weapon"));
                _apexFluxWeaponCategoryChoices.Add(ApexFluxWeaponCategoryItem.Header("Ranged"));
                _apexFluxWeaponCategoryChoices.Add(ApexFluxWeaponCategoryItem.Entry(PadForge.Engine.ApexFlux.ApexFluxWeaponClass.BowCrossbow, "Bow / Crossbow"));
                _apexFluxWeaponCategoryChoices.Add(ApexFluxWeaponCategoryItem.Header("Special"));
                _apexFluxWeaponCategoryChoices.Add(ApexFluxWeaponCategoryItem.Entry(PadForge.Engine.ApexFlux.ApexFluxWeaponClass.MagicSkills, "Magic / Skills"));
                _apexFluxWeaponCategoryChoices.Add(ApexFluxWeaponCategoryItem.Header("Firearms"));
                _apexFluxWeaponCategoryChoices.Add(ApexFluxWeaponCategoryItem.Entry(PadForge.Engine.ApexFlux.ApexFluxWeaponClass.Firearms, "Guns / Firearms"));
            }
        }

        private void NotifyMoveStatuses()
        {
            OnPropertyChanged(nameof(ApexFluxWeaponLaStatus));
            OnPropertyChanged(nameof(ApexFluxWeaponHaStatus));
            OnPropertyChanged(nameof(ApexFluxWeaponLcaStatus));
            OnPropertyChanged(nameof(ApexFluxWeaponHcaStatus));
            OnPropertyChanged(nameof(ApexFluxWeaponPlungeStatus));
            OnPropertyChanged(nameof(IsApexFluxLcaCalibrated));
            OnPropertyChanged(nameof(IsApexFluxHcaCalibrated));
            OnPropertyChanged(nameof(ApexFluxLcaFlipText));
            OnPropertyChanged(nameof(ApexFluxHcaFlipText));
        }

        public void RefreshWeaponProfileUi()
        {
            _updatingWeaponUi = true;
            HookCalibrationEvents();
            try
            {
                if (_apexFluxWeaponCategoryChoices.Count == 0)
                    RebuildGenreSortedCategories();

                var p = GetActiveWeaponProfile();

                // Populate Named Weapons in currently selected category (Built-in Bases ALWAYS at top!)
                // Preserve selection so Rename / Record / Clear / None / Auto NEVER snap back to Base!
                var inCat = System.Linq.Enumerable.ToList(
                    System.Linq.Enumerable.OrderBy(
                        System.Linq.Enumerable.Where(p.NamedWeapons, w => w.Category == _apexFluxSelectedWeaponClass),
                        w => w.IsBuiltInBase ? 0 : 1));

                string keepId = _apexFluxSelectedNamedWeaponId;
                if (string.IsNullOrWhiteSpace(keepId) || !System.Linq.Enumerable.Any(inCat, w => string.Equals(w.Id, keepId, StringComparison.OrdinalIgnoreCase)))
                {
                    // Prefer the active loadout's weapon for this category, else first user weapon, else Base.
                    var activeLoadout = p.GetActiveLoadout();
                    activeLoadout.EnsureWeaponIdsMigrated();
                    var inLoadout = System.Linq.Enumerable.FirstOrDefault(inCat, w =>
                        System.Linq.Enumerable.Contains(activeLoadout.WeaponIds, w.Id, StringComparer.OrdinalIgnoreCase));
                    var firstUser = System.Linq.Enumerable.FirstOrDefault(inCat, w => !w.IsBuiltInBase);
                    keepId = (inLoadout ?? firstUser ?? (inCat.Count > 0 ? inCat[0] : null))?.Id ?? string.Empty;
                }

                // Only rebuild ObservableCollection when IDs or DisplayNames actually changed
                bool listChanged = _apexFluxNamedWeaponChoices.Count != inCat.Count;
                if (!listChanged)
                {
                    for (int i = 0; i < inCat.Count; i++)
                    {
                        if (!string.Equals(_apexFluxNamedWeaponChoices[i].Id, inCat[i].Id, StringComparison.OrdinalIgnoreCase)
                            || !string.Equals(_apexFluxNamedWeaponChoices[i].DisplayName, inCat[i].Name, StringComparison.Ordinal))
                        {
                            listChanged = true;
                            break;
                        }
                    }
                }
                if (listChanged)
                {
                    _apexFluxNamedWeaponChoices.Clear();
                    foreach (var w in inCat)
                    {
                        var img = PadForge.Common.Input.ApexFlux.ApexFluxWeaponIcons.TryLoadCustomImage(w.CustomIconPath);
                        var vec = img == null ? PadForge.Common.Input.ApexFlux.ApexFluxWeaponIcons.GetVectorIcon(w.BuiltInIconKey, w.Category) : null;
                        _apexFluxNamedWeaponChoices.Add(new ApexFluxIdLabelItem
                        {
                            Id = w.Id,
                            DisplayName = w.Name,
                            VectorIcon = vec,
                            CustomImage = img,
                        });
                    }
                }

                _apexFluxSelectedNamedWeaponId = keepId;
                if (!string.IsNullOrWhiteSpace(keepId))
                    _lastSelectedWeaponByCategory[_apexFluxSelectedWeaponClass] = keepId;

                var selW = p.FindNamedWeapon(_apexFluxSelectedNamedWeaponId);
                _apexFluxNamedWeaponRenameText = selW?.Name ?? string.Empty;

                // Populate Loadouts dropdown
                _apexFluxLoadoutChoices.Clear();
                foreach (var l in p.Loadouts)
                    _apexFluxLoadoutChoices.Add(new ApexFluxIdLabelItem { Id = l.Id, DisplayName = p.GetLoadoutDisplayName(l) });

                var activeL = p.GetActiveLoadout();
                activeL.EnsureWeaponIdsMigrated();
                _apexFluxSelectedLoadoutId = activeL.Id;
                _apexFluxLoadoutRenameText = activeL.CustomName ?? string.Empty;
                PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.SyncLiveWeaponWithLoadout(p, notify: false);

                // Populate reorderable clickable Active Loadout slot cards
                _apexFluxActiveLoadoutSlots.Clear();
                int slotCount = activeL.WeaponIds.Count;
                for (int i = 0; i < slotCount; i++)
                {
                    string wid = activeL.WeaponIds[i];
                    var w = p.FindNamedWeapon(wid);
                    if (w == null) continue;
                    string badge = w.Category switch
                    {
                        PadForge.Engine.ApexFlux.ApexFluxWeaponClass.Light => "LW",
                        PadForge.Engine.ApexFlux.ApexFluxWeaponClass.Medium => "MW",
                        PadForge.Engine.ApexFlux.ApexFluxWeaponClass.Heavy => "HW",
                        PadForge.Engine.ApexFlux.ApexFluxWeaponClass.BowCrossbow => "Ranged",
                        PadForge.Engine.ApexFlux.ApexFluxWeaponClass.MagicSkills => "Skill",
                        _ => "Gun",
                    };
                    var catChoices = new System.Collections.Generic.List<ApexFluxIdLabelItem>();
                    foreach (var cw in System.Linq.Enumerable.OrderBy(
                        System.Linq.Enumerable.Where(p.NamedWeapons, x => x.Category == w.Category),
                        x => x.IsBuiltInBase ? 0 : 1))
                    {
                        var img = PadForge.Common.Input.ApexFlux.ApexFluxWeaponIcons.TryLoadCustomImage(cw.CustomIconPath);
                        var vec = img == null ? PadForge.Common.Input.ApexFlux.ApexFluxWeaponIcons.GetVectorIcon(cw.BuiltInIconKey, cw.Category) : null;
                        catChoices.Add(new ApexFluxIdLabelItem { Id = cw.Id, DisplayName = cw.Name, VectorIcon = vec, CustomImage = img });
                    }
                    _apexFluxActiveLoadoutSlots.Add(new ApexFluxLoadoutSlotItem(
                        slotIndex: i,
                        category: w.Category,
                        categoryBadge: badge,
                        selectedWeaponId: w.Id,
                        choices: catChoices,
                        canMoveLeft: i > 0,
                        canMoveRight: i < slotCount - 1,
                        onWeaponChanged: OnLoadoutSlotWeaponChanged));
                }

                // Populate dynamic Swap Rules list
                _apexFluxSwapRules.Clear();
                string capturingId = PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.CapturingSwapRuleId;
                foreach (var rule in p.SwapRules)
                {
                    bool cap = string.Equals(capturingId, rule.Id, StringComparison.OrdinalIgnoreCase);
                    string comboText = cap
                        ? "Press 1 or 2 controller inputs..."
                        : (string.IsNullOrWhiteSpace(rule.Combo) ? "Not set" : rule.Combo);
                    _apexFluxSwapRules.Add(new ApexFluxSwapRuleItem(
                        rule.Id,
                        comboText,
                        cap ? "Cancel" : "Capture",
                        rule.Mode,
                        rule.TargetCategory,
                        OnSwapRuleUpdated));
                }

                // Populate Unsaved Temp Calibrations list (3-day disk retention)
                int prevTempCount = _apexFluxTempItems.Count;
                _apexFluxTempItems.Clear();
                DateTime utcNow = DateTime.UtcNow;
                DateTime? earliestCreatedUtc = null;
                foreach (var l in p.Loadouts)
                {
                    if (!l.IsTemporary) continue;
                    string lName = string.IsNullOrWhiteSpace(l.CustomName)
                        ? p.GetLoadoutDisplayName(l)
                        : l.CustomName;
                    string exp = PadForge.Engine.ApexFlux.ApexFluxGameWeaponProfile.FormatTempExpiryCountdown(l.TempCreatedUtc, utcNow);
                    if (l.TempCreatedUtc.HasValue && (!earliestCreatedUtc.HasValue || l.TempCreatedUtc.Value < earliestCreatedUtc.Value))
                        earliestCreatedUtc = l.TempCreatedUtc.Value;
                    _apexFluxTempItems.Add(new ApexFluxTempCalibrationItem(
                        l.Id, true, "Temp Loadout", lName, $"Auto-discards in {exp}", OnSaveTempItem, OnDiscardTempItem));
                }
                foreach (var w in p.NamedWeapons)
                {
                    if (!w.IsTemporary) continue;
                    string exp = PadForge.Engine.ApexFlux.ApexFluxGameWeaponProfile.FormatTempExpiryCountdown(w.TempCreatedUtc, utcNow);
                    if (w.TempCreatedUtc.HasValue && (!earliestCreatedUtc.HasValue || w.TempCreatedUtc.Value < earliestCreatedUtc.Value))
                        earliestCreatedUtc = w.TempCreatedUtc.Value;
                    _apexFluxTempItems.Add(new ApexFluxTempCalibrationItem(
                        w.Id, false, "Temp Weapon", w.Name, $"Auto-discards in {exp}", OnSaveTempItem, OnDiscardTempItem));
                }
                if (_apexFluxTempItems.Count > prevTempCount)
                    _apexFluxTempBannerIgnored = false;
                string summaryExp = PadForge.Engine.ApexFlux.ApexFluxGameWeaponProfile.FormatTempExpiryCountdown(earliestCreatedUtc, utcNow);
                ApexFluxTempExpirySummary = $"Unsaved Temporary Calibrations (auto-discarded in {summaryExp} unless saved)";
            }
            finally
            {
                _updatingWeaponUi = false;
            }

            OnPropertyChanged(nameof(ApexFluxSelectedWeaponClassNullable));
            OnPropertyChanged(nameof(ApexFluxSelectedNamedWeaponId));
            OnPropertyChanged(nameof(ApexFluxSelectedNamedWeaponItem));
            OnPropertyChanged(nameof(ApexFluxNamedWeaponRenameText));
            OnPropertyChanged(nameof(CanDeleteSelectedApexFluxWeapon));
            OnPropertyChanged(nameof(CanRenameSelectedApexFluxWeapon));
            OnPropertyChanged(nameof(CanEditSelectedApexFluxWeapon));
            OnPropertyChanged(nameof(CanUndoLastWeaponCalibration));
            OnPropertyChanged(nameof(SelectedWeaponTriggerSchemeMode));
            OnPropertyChanged(nameof(IsSelectedWeaponCustomTriggerScheme));
            OnPropertyChanged(nameof(SelectedWeaponCustomLeftRole));
            OnPropertyChanged(nameof(SelectedWeaponCustomRightRole));
            OnPropertyChanged(nameof(HasApexFluxTempItems));
            OnPropertyChanged(nameof(ShowApexFluxTempBanner));
            OnPropertyChanged(nameof(ApexFluxSelectedLoadoutId));
            OnPropertyChanged(nameof(ApexFluxLoadoutRenameText));
            OnPropertyChanged(nameof(ApexFluxLoadoutFavoriteButtonText));
            OnPropertyChanged(nameof(ApexFluxLiveActiveWeaponDisplay));
            OnPropertyChanged(nameof(ApexFluxWeaponHeaderText));
            OnPropertyChanged(nameof(ApexFluxWeaponWizardButtonText));
            OnPropertyChanged(nameof(ApexFluxWeaponCalStatus));
            OnPropertyChanged(nameof(ApexFluxWeaponAmbientStatus));
            NotifyMoveStatuses();
            OnPropertyChanged(nameof(ApexFluxRecordProfileHotkeyButtonText));
            OnPropertyChanged(nameof(ApexFluxRecordWeaponHotkeyButtonText));
            OnPropertyChanged(nameof(ApexFluxRecordWeaponSkipHotkeyButtonText));
            OnPropertyChanged(nameof(ApexFluxRecordLoadoutCycleButtonText));
            OnPropertyChanged(nameof(ApexFluxRecordLoadoutFav1ButtonText));
            OnPropertyChanged(nameof(ApexFluxRecordLoadoutFav2ButtonText));
            OnPropertyChanged(nameof(ApexFluxRecordLoadoutFav3ButtonText));
            OnPropertyChanged(nameof(ApexFluxRecordWeaponCycleButtonText));
            OnPropertyChanged(nameof(ApexFluxRecordNewLoadoutButtonText));
            OnPropertyChanged(nameof(ApexFluxRecordOverlayHubButtonText));
            OnPropertyChanged(nameof(ApexFluxRecordSwapRulesButtonText));
        }

        // Loadout Management Commands
        public RelayCommand CreateNewApexFluxLoadoutCommand => _newLoadoutCmd ??= new RelayCommand(() =>
        {
            var p = GetActiveWeaponProfile();
            var nl = new PadForge.Engine.ApexFlux.ApexFluxWeaponLoadout
            {
                CustomName = string.IsNullOrWhiteSpace(ApexFluxLoadoutRenameText) ? string.Empty : ApexFluxLoadoutRenameText.Trim(),
                WeaponIds = new System.Collections.Generic.List<string>(p.GetActiveLoadout().WeaponIds),
            };
            p.Loadouts.Add(nl);
            p.ActiveLoadoutId = nl.Id;
            p.SyncActiveLoadoutToSlots();
            PadForge.Engine.ApexFlux.ApexFluxWeaponProfileStore.Default.Save(p);
            RefreshWeaponProfileUi();
        });
        private RelayCommand _newLoadoutCmd;

        public RelayCommand DuplicateApexFluxLoadoutCommand => _dupLoadoutCmd ??= new RelayCommand(() =>
        {
            var p = GetActiveWeaponProfile();
            var src = p.GetActiveLoadout();
            src.EnsureWeaponIdsMigrated();
            string baseDisplay = string.IsNullOrWhiteSpace(src.CustomName)
                ? p.GetLoadoutDisplayName(src).TrimStart('★', '1', '2', '3', ' ')
                : src.CustomName.Trim();
            var existingNames = System.Linq.Enumerable.Select(p.Loadouts, l =>
                string.IsNullOrWhiteSpace(l.CustomName) ? p.GetLoadoutDisplayName(l).TrimStart('★', '1', '2', '3', ' ') : l.CustomName.Trim());
            var copy = new PadForge.Engine.ApexFlux.ApexFluxWeaponLoadout
            {
                CustomName = PadForge.Engine.ApexFlux.ApexFluxGameWeaponProfile.FormatCopyName(baseDisplay, existingNames),
                WeaponIds = new System.Collections.Generic.List<string>(src.WeaponIds),
                FavoriteSlot = 0,
                IsTemporary = false,
            };
            p.Loadouts.Add(copy);
            p.ActiveLoadoutId = copy.Id;
            p.SyncActiveLoadoutToSlots();
            PadForge.Engine.ApexFlux.ApexFluxWeaponProfileStore.Default.Save(p);
            RefreshWeaponProfileUi();
        });
        private RelayCommand _dupLoadoutCmd;

        public RelayCommand RenameApexFluxLoadoutCommand => _renameLoadoutCmd ??= new RelayCommand(() =>
        {
            var p = GetActiveWeaponProfile();
            var l = p.GetActiveLoadout();
            l.CustomName = ApexFluxLoadoutRenameText?.Trim() ?? string.Empty;
            PadForge.Engine.ApexFlux.ApexFluxWeaponProfileStore.Default.Save(p);
            RefreshWeaponProfileUi();
        });
        private RelayCommand _renameLoadoutCmd;

        public RelayCommand DeleteApexFluxLoadoutCommand => _delLoadoutCmd ??= new RelayCommand(() =>
        {
            var p = GetActiveWeaponProfile();
            if (p.Loadouts.Count <= 1) return;
            p.Loadouts.RemoveAll(l => string.Equals(l.Id, p.ActiveLoadoutId, StringComparison.OrdinalIgnoreCase));
            p.ActiveLoadoutId = p.Loadouts[0].Id;
            p.SyncActiveLoadoutToSlots();
            PadForge.Engine.ApexFlux.ApexFluxWeaponProfileStore.Default.Save(p);
            RefreshWeaponProfileUi();
        });
        private RelayCommand _delLoadoutCmd;

        public RelayCommand CycleApexFluxLoadoutFavoriteCommand => _favLoadoutCmd ??= new RelayCommand(() =>
        {
            var p = GetActiveWeaponProfile();
            var l = p.GetActiveLoadout();
            int nextSlot;
            if (l.FavoriteSlot == 0)
            {
                // Start at the first free favorite slot (1..3) to avoid accidentally overwriting existing favorites;
                // if all 3 are taken, start at 1 (user can keep clicking to cycle 1 -> 2 -> 3 -> Off).
                nextSlot = 1;
                for (int candidate = 1; candidate <= 3; candidate++)
                {
                    bool taken = System.Linq.Enumerable.Any(p.Loadouts, o => o.FavoriteSlot == candidate);
                    if (!taken) { nextSlot = candidate; break; }
                }
            }
            else
            {
                nextSlot = (l.FavoriteSlot + 1) % 4; // 1 -> 2 -> 3 -> 0
            }
            if (nextSlot > 0)
            {
                foreach (var other in p.Loadouts)
                    if (other.FavoriteSlot == nextSlot) other.FavoriteSlot = 0;
            }
            l.FavoriteSlot = nextSlot;
            PadForge.Engine.ApexFlux.ApexFluxWeaponProfileStore.Default.Save(p);
            RefreshWeaponProfileUi();
        });
        private RelayCommand _favLoadoutCmd;

        public bool CanDeleteSelectedApexFluxWeapon
        {
            get
            {
                var p = GetActiveWeaponProfile();
                var w = p.FindNamedWeapon(_apexFluxSelectedNamedWeaponId);
                return w != null && !w.IsBuiltInBase;
            }
        }

        public bool CanRenameSelectedApexFluxWeapon => CanDeleteSelectedApexFluxWeapon;
        public bool CanEditSelectedApexFluxWeapon => CanDeleteSelectedApexFluxWeapon;

        // Dynamic Swap Rules Commands
        public RelayCommand AddApexFluxSwapRuleCommand => _addSwapRuleCmd ??= new RelayCommand(() =>
        {
            var p = GetActiveWeaponProfile();
            p.SwapRules.Add(new PadForge.Engine.ApexFlux.ApexFluxWeaponSwapRule
            {
                Mode = PadForge.Engine.ApexFlux.ApexFluxSwapRuleMode.CycleLoadout,
                TargetCategory = PadForge.Engine.ApexFlux.ApexFluxWeaponClass.BowCrossbow,
            });
            PadForge.Engine.ApexFlux.ApexFluxWeaponProfileStore.Default.Save(p);
            RefreshWeaponProfileUi();
        });
        private RelayCommand _addSwapRuleCmd;

        public RelayCommand<string> RemoveApexFluxSwapRuleCommand => _remSwapRuleCmd ??= new RelayCommand<string>(ruleId =>
        {
            if (string.IsNullOrWhiteSpace(ruleId)) return;
            var p = GetActiveWeaponProfile();
            p.SwapRules.RemoveAll(r => string.Equals(r.Id, ruleId, StringComparison.OrdinalIgnoreCase));
            PadForge.Engine.ApexFlux.ApexFluxWeaponProfileStore.Default.Save(p);
            RefreshWeaponProfileUi();
        });
        private RelayCommand<string> _remSwapRuleCmd;

        public RelayCommand<string> CaptureApexFluxSwapRuleCommand => _capSwapRuleCmd ??= new RelayCommand<string>(ruleId =>
        {
            if (string.IsNullOrWhiteSpace(ruleId)) return;
            HookCalibrationEvents();
            if (string.Equals(PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.CapturingSwapRuleId, ruleId, StringComparison.OrdinalIgnoreCase))
                PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.CancelCaptureSwapCombo();
            else
                PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.BeginCaptureSwapRule(this, ruleId);
        });
        private RelayCommand<string> _capSwapRuleCmd;

        private void OnSwapRuleUpdated(string ruleId, PadForge.Engine.ApexFlux.ApexFluxSwapRuleMode mode, PadForge.Engine.ApexFlux.ApexFluxWeaponClass targetCat)
        {
            if (_updatingWeaponUi || string.IsNullOrWhiteSpace(ruleId)) return;
            var p = GetActiveWeaponProfile();
            var rule = p.SwapRules.Find(r => string.Equals(r.Id, ruleId, StringComparison.OrdinalIgnoreCase));
            if (rule == null) return;
            rule.Mode = mode;
            rule.TargetCategory = targetCat;
            PadForge.Engine.ApexFlux.ApexFluxWeaponProfileStore.Default.Save(p);
            RefreshWeaponProfileUi();
        }

        // Named Weapon Management Commands (+ Duplicate/Inherit ANY profile, Base or Custom!)
        public RelayCommand CreateNewApexFluxWeaponCommand => _newNamedWepCmd ??= new RelayCommand(() =>
        {
            var p = GetActiveWeaponProfile();
            var selected = p.FindNamedWeapon(_apexFluxSelectedNamedWeaponId);
            var template = PadForge.Engine.ApexFlux.ApexFluxGameWeaponProfile.FindBuiltInTemplate(
                selected?.BaseTemplateId, _apexFluxSelectedWeaponClass);
            string sourceName = selected?.Name ?? template.Name;
            var existingNames = System.Linq.Enumerable.Select(p.NamedWeapons, w => w.Name);
            string name = PadForge.Engine.ApexFlux.ApexFluxGameWeaponProfile.FormatCopyName(sourceName, existingNames);
            var nw = new PadForge.Engine.ApexFlux.ApexFluxNamedWeaponProfile
            {
                Name = name,
                Category = _apexFluxSelectedWeaponClass,
                IsBuiltInBase = false,
                IsTemporary = false,
                BaseTemplateId = selected?.BaseTemplateId ?? template.Id,
                BuiltInIconKey = selected?.BuiltInIconKey ?? template.Id,
                CustomIconPath = selected?.CustomIconPath ?? string.Empty,
                Data = (selected?.Data ?? template.Data).Clone(),
            };
            p.NamedWeapons.Add(nw);
            _apexFluxSelectedNamedWeaponId = nw.Id;
            PadForge.Engine.ApexFlux.ApexFluxWeaponProfileStore.Default.Save(p);
            RefreshWeaponProfileUi();
        });
        private RelayCommand _newNamedWepCmd;

        private void OnSaveTempItem(string id, bool isLoadout, string newName)
        {
            var p = GetActiveWeaponProfile();
            string cleanName = newName?.Trim() ?? string.Empty;
            if (isLoadout)
            {
                var l = p.Loadouts.Find(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
                if (l == null) return;
                l.IsTemporary = false;
                if (!string.IsNullOrWhiteSpace(cleanName))
                    l.CustomName = cleanName;
                l.EnsureWeaponIdsMigrated();
                foreach (string wid in l.WeaponIds)
                {
                    var w = p.FindNamedWeapon(wid);
                    if (w != null && w.IsTemporary)
                        w.IsTemporary = false;
                }
            }
            else
            {
                var w = p.FindNamedWeapon(id);
                if (w == null) return;
                w.IsTemporary = false;
                if (!string.IsNullOrWhiteSpace(cleanName))
                    w.Name = cleanName;
            }
            p.SyncActiveLoadoutToSlots();
            PadForge.Engine.ApexFlux.ApexFluxWeaponProfileStore.Default.Save(p);
            RefreshWeaponProfileUi();
        }

        private void OnDiscardTempItem(string id, bool isLoadout)
        {
            var p = GetActiveWeaponProfile();
            if (isLoadout)
            {
                var target = p.Loadouts.Find(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
                if (target != null)
                {
                    var tempIds = new System.Collections.Generic.List<string>(target.WeaponIds);
                    p.Loadouts.RemoveAll(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
                    foreach (string wid in tempIds)
                    {
                        var w = p.FindNamedWeapon(wid);
                        bool usedElsewhere = System.Linq.Enumerable.Any(p.Loadouts,
                            other => System.Linq.Enumerable.Contains(other.WeaponIds, wid, StringComparer.OrdinalIgnoreCase));
                        if (w != null && w.IsTemporary && !usedElsewhere)
                            p.NamedWeapons.RemoveAll(x => string.Equals(x.Id, wid, StringComparison.OrdinalIgnoreCase));
                    }
                }
            }
            else
            {
                p.NamedWeapons.RemoveAll(w => string.Equals(w.Id, id, StringComparison.OrdinalIgnoreCase));
                foreach (var l in p.Loadouts)
                    l.WeaponIds.RemoveAll(wid => string.Equals(wid, id, StringComparison.OrdinalIgnoreCase));
            }
            if (p.Loadouts.Count == 0 || !System.Linq.Enumerable.Any(p.Loadouts, l => string.Equals(l.Id, p.ActiveLoadoutId, StringComparison.OrdinalIgnoreCase)))
                p.ActiveLoadoutId = p.Loadouts.Count > 0 ? p.Loadouts[0].Id : string.Empty;
            p.EnsureLibraryInitialized();
            p.SyncActiveLoadoutToSlots();
            PadForge.Engine.ApexFlux.ApexFluxWeaponProfileStore.Default.Save(p);
            RefreshWeaponProfileUi();
        }

        public RelayCommand SaveAllApexFluxTempCommand => _saveAllTempCmd ??= new RelayCommand(() =>
        {
            var p = GetActiveWeaponProfile();
            foreach (var item in System.Linq.Enumerable.ToList(_apexFluxTempItems))
            {
                string cleanName = item.EditName?.Trim() ?? string.Empty;
                if (item.IsLoadout)
                {
                    var l = p.Loadouts.Find(x => string.Equals(x.Id, item.Id, StringComparison.OrdinalIgnoreCase));
                    if (l != null)
                    {
                        l.IsTemporary = false;
                        if (!string.IsNullOrWhiteSpace(cleanName)) l.CustomName = cleanName;
                    }
                }
                else
                {
                    var w = p.FindNamedWeapon(item.Id);
                    if (w != null)
                    {
                        w.IsTemporary = false;
                        if (!string.IsNullOrWhiteSpace(cleanName)) w.Name = cleanName;
                    }
                }
            }
            foreach (var w in p.NamedWeapons) w.IsTemporary = false;
            foreach (var l in p.Loadouts) l.IsTemporary = false;
            p.SyncActiveLoadoutToSlots();
            PadForge.Engine.ApexFlux.ApexFluxWeaponProfileStore.Default.Save(p);
            RefreshWeaponProfileUi();
        });
        private RelayCommand _saveAllTempCmd;

        public RelayCommand DiscardAllApexFluxTempCommand => _discardAllTempCmd ??= new RelayCommand(() =>
        {
            var p = GetActiveWeaponProfile();
            var cleaned = PadForge.Engine.ApexFlux.ApexFluxGameWeaponProfile.CreateDiskSnapshot(p);
            PadForge.Engine.ApexFlux.ApexFluxWeaponProfileStore.Default.Save(cleaned);
            RefreshWeaponProfileUi();
        });
        private RelayCommand _discardAllTempCmd;

        public RelayCommand RenameApexFluxWeaponCommand => _renameNamedWepCmd ??= new RelayCommand(() =>
        {
            if (string.IsNullOrWhiteSpace(ApexFluxNamedWeaponRenameText)) return;
            var p = GetActiveWeaponProfile();
            var w = p.FindNamedWeapon(_apexFluxSelectedNamedWeaponId);
            if (w == null || w.IsBuiltInBase) return;
            w.Name = ApexFluxNamedWeaponRenameText.Trim();
            PadForge.Engine.ApexFlux.ApexFluxWeaponProfileStore.Default.Save(p);
            RefreshWeaponProfileUi();
        });
        private RelayCommand _renameNamedWepCmd;

        public RelayCommand BrowseApexFluxWeaponImageCommand => _browseWepImgCmd ??= new RelayCommand(() =>
        {
            var p = GetActiveWeaponProfile();
            var w = p.FindNamedWeapon(_apexFluxSelectedNamedWeaponId);
            if (w == null || w.IsBuiltInBase) return;
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Select Custom Weapon Icon Image",
                Filter = "Image files (*.png;*.jpg;*.jpeg;*.webp;*.ico)|*.png;*.jpg;*.jpeg;*.webp;*.ico|All files (*.*)|*.*",
                CheckFileExists = true,
            };
            if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.FileName))
            {
                w.CustomIconPath = dlg.FileName;
                PadForge.Engine.ApexFlux.ApexFluxWeaponProfileStore.Default.Save(p);
                RefreshWeaponProfileUi();
            }
        });
        private RelayCommand _browseWepImgCmd;

        public RelayCommand ClearApexFluxWeaponImageCommand => _clearWepImgCmd ??= new RelayCommand(() =>
        {
            var p = GetActiveWeaponProfile();
            var w = p.FindNamedWeapon(_apexFluxSelectedNamedWeaponId);
            if (w == null || w.IsBuiltInBase) return;
            w.CustomIconPath = string.Empty;
            PadForge.Engine.ApexFlux.ApexFluxWeaponProfileStore.Default.Save(p);
            RefreshWeaponProfileUi();
        });
        private RelayCommand _clearWepImgCmd;

        public bool CanUndoLastWeaponCalibration
        {
            get
            {
                var p = GetActiveWeaponProfile();
                var w = p.FindNamedWeapon(_apexFluxSelectedNamedWeaponId);
                return w != null && !w.IsBuiltInBase && w.PreviousData != null;
            }
        }

        public RelayCommand UndoLastWeaponCalibrationCommand => _undoLastWeaponCalCmd ??= new RelayCommand(() =>
        {
            var p = GetActiveWeaponProfile();
            var w = p.FindNamedWeapon(_apexFluxSelectedNamedWeaponId);
            if (w == null || w.IsBuiltInBase || !w.TryUndoLastCalibration()) return;
            p.SyncActiveLoadoutToSlots();
            PadForge.Engine.ApexFlux.ApexFluxWeaponProfileStore.Default.Save(p);
            PadForge.Common.Input.ApexFlux.ApexFluxRuntime.PushLiveWeaponProfilePreview(p);
            RefreshWeaponProfileUi();
        });
        private RelayCommand _undoLastWeaponCalCmd;

        public RelayCommand ResetSelectedApexFluxWeaponToBaseCommand => _resetSelectedWepBaseCmd ??= new RelayCommand(() =>
        {
            var p = GetActiveWeaponProfile();
            var w = p.FindNamedWeapon(_apexFluxSelectedNamedWeaponId);
            if (w == null) return;
            var template = PadForge.Engine.ApexFlux.ApexFluxGameWeaponProfile.FindBuiltInTemplate(
                w.BaseTemplateId, w.Category);
            w.Data = template.Data.Clone();
            p.SyncActiveLoadoutToSlots();
            PadForge.Engine.ApexFlux.ApexFluxWeaponProfileStore.Default.Save(p);
            RefreshWeaponProfileUi();
        });
        private RelayCommand _resetSelectedWepBaseCmd;

        public RelayCommand DeleteApexFluxWeaponCommand => _delNamedWepCmd ??= new RelayCommand(() =>
        {
            var p = GetActiveWeaponProfile();
            var w = p.FindNamedWeapon(_apexFluxSelectedNamedWeaponId);
            if (w == null || w.IsBuiltInBase) return;
            p.NamedWeapons.RemoveAll(x => string.Equals(x.Id, _apexFluxSelectedNamedWeaponId, StringComparison.OrdinalIgnoreCase));
            _apexFluxSelectedNamedWeaponId = string.Empty;
            p.SyncActiveLoadoutToSlots();
            PadForge.Engine.ApexFlux.ApexFluxWeaponProfileStore.Default.Save(p);
            RefreshWeaponProfileUi();
        });
        private RelayCommand _delNamedWepCmd;

        public RelayCommand FlipApexFluxWeaponLcaTypeCommand => _flipLcaCmd ??= new RelayCommand(() => FlipChargedReleaseType(isHeavy: false));
        private RelayCommand _flipLcaCmd;

        public RelayCommand FlipApexFluxWeaponHcaTypeCommand => _flipHcaCmd ??= new RelayCommand(() => FlipChargedReleaseType(isHeavy: true));
        private RelayCommand _flipHcaCmd;

        private void FlipChargedReleaseType(bool isHeavy)
        {
            var p = GetActiveWeaponProfile();
            var w = p.FindNamedWeapon(_apexFluxSelectedNamedWeaponId);
            var data = w?.Data ?? p.GetWeapon(_apexFluxSelectedWeaponClass);
            var sig = isHeavy ? data.HeavyCharged : data.LightCharged;
            if (sig.Mode != PadForge.Engine.ApexFlux.ApexFluxChargeMoveMode.Calibrated) return;
            sig.ReleaseType = sig.ReleaseType == PadForge.Engine.ApexFlux.ApexFluxChargeReleaseType.AutoExecute
                ? PadForge.Engine.ApexFlux.ApexFluxChargeReleaseType.HoldToRelease
                : PadForge.Engine.ApexFlux.ApexFluxChargeReleaseType.AutoExecute;
            p.SyncActiveLoadoutToSlots();
            PadForge.Engine.ApexFlux.ApexFluxWeaponProfileStore.Default.Save(p);
            RefreshWeaponProfileUi();
        }

        public RelayCommand ToggleApexFluxWeaponWizardCommand =>
            _toggleApexFluxWeaponWizard ??= new RelayCommand(() =>
            {
                HookCalibrationEvents();
                if (PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.IsWeaponCalibrating)
                    PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.StopWeaponCalibration();
                else
                    PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.StartWeaponWizard(this, ApexFluxSelectedWeaponClass, ApexFluxSelectedNamedWeaponId, invokedFromInGameShortcut: false);
            });
        private RelayCommand _toggleApexFluxWeaponWizard;

        public RelayCommand RecordApexFluxWeaponLaCommand =>
            _recordApexFluxWeaponLa ??= new RelayCommand(() =>
            {
                HookCalibrationEvents();
                PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.StartSingleWeaponMove(
                    this, ApexFluxSelectedWeaponClass, PadForge.Engine.ApexFlux.ApexFluxWeaponMoveKind.LightAttack, ApexFluxSelectedNamedWeaponId);
            });
        private RelayCommand _recordApexFluxWeaponLa;

        public RelayCommand RecordApexFluxWeaponHaCommand =>
            _recordApexFluxWeaponHa ??= new RelayCommand(() =>
            {
                HookCalibrationEvents();
                PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.StartSingleWeaponMove(
                    this, ApexFluxSelectedWeaponClass, PadForge.Engine.ApexFlux.ApexFluxWeaponMoveKind.HeavyAttack, ApexFluxSelectedNamedWeaponId);
            });
        private RelayCommand _recordApexFluxWeaponHa;

        public RelayCommand RecordApexFluxWeaponLcaCommand =>
            _recordApexFluxWeaponLca ??= new RelayCommand(() =>
            {
                HookCalibrationEvents();
                PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.StartSingleWeaponMove(
                    this, ApexFluxSelectedWeaponClass, PadForge.Engine.ApexFlux.ApexFluxWeaponMoveKind.LightCharged, ApexFluxSelectedNamedWeaponId);
            });
        private RelayCommand _recordApexFluxWeaponLca;

        public RelayCommand RecordApexFluxWeaponHcaCommand =>
            _recordApexFluxWeaponHca ??= new RelayCommand(() =>
            {
                HookCalibrationEvents();
                PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.StartSingleWeaponMove(
                    this, ApexFluxSelectedWeaponClass, PadForge.Engine.ApexFlux.ApexFluxWeaponMoveKind.HeavyCharged, ApexFluxSelectedNamedWeaponId);
            });
        private RelayCommand _recordApexFluxWeaponHca;

        public RelayCommand RecordApexFluxWeaponPlungeCommand =>
            _recordApexFluxWeaponPlunge ??= new RelayCommand(() =>
            {
                HookCalibrationEvents();
                PadForge.Common.Input.ApexFlux.ApexFluxCalibrationService.StartSingleWeaponMove(
                    this, ApexFluxSelectedWeaponClass, PadForge.Engine.ApexFlux.ApexFluxWeaponMoveKind.PlungeAttack, ApexFluxSelectedNamedWeaponId);
            });
        private RelayCommand _recordApexFluxWeaponPlunge;

        public RelayCommand SetApexFluxWeaponLcaNoneCommand =>
            _setApexFluxWeaponLcaNone ??= new RelayCommand(() => SetChargedMoveMode(isHeavy: false, PadForge.Engine.ApexFlux.ApexFluxChargeMoveMode.None));
        private RelayCommand _setApexFluxWeaponLcaNone;

        public RelayCommand SetApexFluxWeaponLcaAutoCommand =>
            _setApexFluxWeaponLcaAuto ??= new RelayCommand(() => SetChargedMoveMode(isHeavy: false, PadForge.Engine.ApexFlux.ApexFluxChargeMoveMode.Auto));
        private RelayCommand _setApexFluxWeaponLcaAuto;

        public RelayCommand SetApexFluxWeaponHcaNoneCommand =>
            _setApexFluxWeaponHcaNone ??= new RelayCommand(() => SetChargedMoveMode(isHeavy: true, PadForge.Engine.ApexFlux.ApexFluxChargeMoveMode.None));
        private RelayCommand _setApexFluxWeaponHcaNone;

        public RelayCommand SetApexFluxWeaponHcaAutoCommand =>
            _setApexFluxWeaponHcaAuto ??= new RelayCommand(() => SetChargedMoveMode(isHeavy: true, PadForge.Engine.ApexFlux.ApexFluxChargeMoveMode.Auto));
        private RelayCommand _setApexFluxWeaponHcaAuto;

        public RelayCommand ResetApexFluxWeaponLaCommand =>
            _resetApexFluxWeaponLa ??= new RelayCommand(() => SetRegularMoveMode(PadForge.Engine.ApexFlux.ApexFluxWeaponMoveKind.LightAttack, disabled: false));
        private RelayCommand _resetApexFluxWeaponLa;

        public RelayCommand SetApexFluxWeaponLaNoneCommand =>
            _setApexFluxWeaponLaNone ??= new RelayCommand(() => SetRegularMoveMode(PadForge.Engine.ApexFlux.ApexFluxWeaponMoveKind.LightAttack, disabled: true));
        private RelayCommand _setApexFluxWeaponLaNone;

        public RelayCommand ResetApexFluxWeaponHaCommand =>
            _resetApexFluxWeaponHa ??= new RelayCommand(() => SetRegularMoveMode(PadForge.Engine.ApexFlux.ApexFluxWeaponMoveKind.HeavyAttack, disabled: false));
        private RelayCommand _resetApexFluxWeaponHa;

        public RelayCommand SetApexFluxWeaponHaNoneCommand =>
            _setApexFluxWeaponHaNone ??= new RelayCommand(() => SetRegularMoveMode(PadForge.Engine.ApexFlux.ApexFluxWeaponMoveKind.HeavyAttack, disabled: true));
        private RelayCommand _setApexFluxWeaponHaNone;

        public RelayCommand ResetApexFluxWeaponPlungeCommand =>
            _resetApexFluxWeaponPlunge ??= new RelayCommand(() => SetRegularMoveMode(PadForge.Engine.ApexFlux.ApexFluxWeaponMoveKind.PlungeAttack, disabled: false));
        private RelayCommand _resetApexFluxWeaponPlunge;

        public RelayCommand SetApexFluxWeaponPlungeNoneCommand =>
            _setApexFluxWeaponPlungeNone ??= new RelayCommand(() => SetRegularMoveMode(PadForge.Engine.ApexFlux.ApexFluxWeaponMoveKind.PlungeAttack, disabled: true));
        private RelayCommand _setApexFluxWeaponPlungeNone;

        public RelayCommand ResetAllApexFluxWeaponsCommand =>
            _resetAllApexFluxWeapons ??= new RelayCommand(() =>
            {
                PadForge.Engine.ApexFlux.ApexFluxWeaponProfileStore.Default.Clear(_apexFluxSelectedPresetId);
                _apexFluxSelectedNamedWeaponId = string.Empty;
                RefreshWeaponProfileUi();
            });
        private RelayCommand _resetAllApexFluxWeapons;

        private void SetChargedMoveMode(bool isHeavy, PadForge.Engine.ApexFlux.ApexFluxChargeMoveMode mode)
        {
            if (!CanEditSelectedApexFluxWeapon) return;
            var p = GetActiveWeaponProfile();
            var named = p.FindNamedWeapon(_apexFluxSelectedNamedWeaponId);
            if (named == null || named.IsBuiltInBase) return;
            var wp = named.Data;
            var sig = isHeavy ? wp.HeavyCharged : wp.LightCharged;
            sig.Mode = mode;
            if (mode != PadForge.Engine.ApexFlux.ApexFluxChargeMoveMode.Calibrated)
            {
                sig.ReleaseType = PadForge.Engine.ApexFlux.ApexFluxChargeReleaseType.Unknown;
                sig.SampleCount = 0;
                sig.PassCount = 0;
            }
            p.SyncActiveLoadoutToSlots();
            PadForge.Engine.ApexFlux.ApexFluxWeaponProfileStore.Default.Save(p);
            RefreshWeaponProfileUi();
        }

        private void SetRegularMoveMode(PadForge.Engine.ApexFlux.ApexFluxWeaponMoveKind kind, bool disabled)
        {
            if (!CanEditSelectedApexFluxWeapon) return;
            var p = GetActiveWeaponProfile();
            var named = p.FindNamedWeapon(_apexFluxSelectedNamedWeaponId);
            if (named == null || named.IsBuiltInBase) return;
            var wp = named.Data;
            var sig = new PadForge.Engine.ApexFlux.ApexFluxMoveSignature { IsDisabled = disabled };
            if (kind == PadForge.Engine.ApexFlux.ApexFluxWeaponMoveKind.LightAttack) wp.LightAttack = sig;
            else if (kind == PadForge.Engine.ApexFlux.ApexFluxWeaponMoveKind.HeavyAttack) wp.HeavyAttack = sig;
            else if (kind == PadForge.Engine.ApexFlux.ApexFluxWeaponMoveKind.PlungeAttack) wp.PlungeAttack = sig;
            p.SyncActiveLoadoutToSlots();
            PadForge.Engine.ApexFlux.ApexFluxWeaponProfileStore.Default.Save(p);
            RefreshWeaponProfileUi();
        }

        // Apex 5 12-zone custom screen mirroring RGB
        private bool _apex5Custom12ZoneEnabled;
        /// <summary>Opt-in 12-zone custom screen mirroring sub-mode under Screen Color for Apex 5.</summary>
        public bool Apex5Custom12ZoneEnabled
        {
            get => _apex5Custom12ZoneEnabled;
            set => SetProperty(ref _apex5Custom12ZoneEnabled, value);
        }

        private string _apex5Custom12ZoneLayout = PadForge.Engine.ApexFlux.Apex5RgbZoneMapping.CreateDefault().Serialize();
        /// <summary>Serialized 12-zone normalised rects + zoneIndex-&gt;ledIndex (0..11) routing table.</summary>
        public string Apex5Custom12ZoneLayout
        {
            get => _apex5Custom12ZoneLayout;
            set => SetProperty(ref _apex5Custom12ZoneLayout, string.IsNullOrWhiteSpace(value)
                ? PadForge.Engine.ApexFlux.Apex5RgbZoneMapping.CreateDefault().Serialize()
                : value);
        }

        public RelayCommand ResetApex5Custom12ZoneLayoutCommand =>
            _resetApex5Custom12ZoneLayout ??= new RelayCommand(() =>
                Apex5Custom12ZoneLayout = PadForge.Engine.ApexFlux.Apex5RgbZoneMapping.CreateDefault().Serialize());
        private RelayCommand _resetApex5Custom12ZoneLayout;

        private int _apex5DockFastRetries = 12;
        /// <summary>Number of fast 5-second lighting recovery retries after dock/sleep before falling back to 60 s heartbeat.</summary>
        public int Apex5DockFastRetries
        {
            get => _apex5DockFastRetries;
            set
            {
                int clamped = Math.Clamp(value, 0, 60);
                if (SetProperty(ref _apex5DockFastRetries, clamped))
                    PadForge.Common.Input.Peripherals.FlydigiApexLighting.Apex5FastRetryLimit = clamped;
            }
        }

        public RelayCommand ResetApex5DockFastRetriesCommand =>
            _resetApex5DockFastRetries ??= new RelayCommand(() => Apex5DockFastRetries = 12);
        private RelayCommand _resetApex5DockFastRetries;

        public RelayCommand<string> IdentifyApex5LedCommand =>
            _identifyApex5Led ??= new RelayCommand<string>(param =>
            {
                if (!string.IsNullOrEmpty(param) && int.TryParse(param, out int led))
                {
                    PadForge.Common.Input.ScreenColor.Apex5TwelveZoneSampler.TriggerIdentifyLed(led, Environment.TickCount64);
                    PadForge.Common.Input.UserEffectsDispatcher.RequestPeripheralRefreshAll(evenUnlit: true);
                }
            });
        private RelayCommand<string> _identifyApex5Led;

        // Battery-mode endpoint colors. Defaults to red @ 0% → green @ 100%
        // matching the canonical "low fuel = red, full = green" convention.
        // The synthesizer linearly interpolates between Low and High using
        // the current per-device battery percent.
        private byte _lightbarBatteryLowR  = 0xFF;
        public byte LightbarBatteryLowR  { get => _lightbarBatteryLowR;  set => SetProperty(ref _lightbarBatteryLowR,  value); }
        private byte _lightbarBatteryLowG;
        public byte LightbarBatteryLowG  { get => _lightbarBatteryLowG;  set => SetProperty(ref _lightbarBatteryLowG,  value); }
        private byte _lightbarBatteryLowB;
        public byte LightbarBatteryLowB  { get => _lightbarBatteryLowB;  set => SetProperty(ref _lightbarBatteryLowB,  value); }

        private byte _lightbarBatteryHighR;
        public byte LightbarBatteryHighR { get => _lightbarBatteryHighR; set => SetProperty(ref _lightbarBatteryHighR, value); }
        private byte _lightbarBatteryHighG = 0xFF;
        public byte LightbarBatteryHighG { get => _lightbarBatteryHighG; set => SetProperty(ref _lightbarBatteryHighG, value); }
        private byte _lightbarBatteryHighB;
        public byte LightbarBatteryHighB { get => _lightbarBatteryHighB; set => SetProperty(ref _lightbarBatteryHighB, value); }

        // Variable-length palette shared by ColorCycle and InputReactive
        // modes. Defaults to four primaries (red, green, blue, yellow);
        // user can add or remove entries from the Lighting group. Synth
        // iterates with idx % Count so any size from 1..N works.
        //
        // Threading: the collection is changed on the UI thread (palette
        // commands, settings load) and read on the lighting timer thread
        // (Ds5EffectSynthesizer's Color Cycle color) and the engine thread (a
        // macro's palette step). ObservableCollection<T> is not thread-safe, so
        // those reads go through SnapshotLightbarPalette(), the copy each
        // finished change publishes, and never take the lock. A lighting pass
        // reads the palette while it holds the device lock, and a change's
        // notice starts a pass that takes the device lock. A read that waited
        // on this lock while a change held it and waited on the device lock
        // stopped both threads for good. So the writers change the list under
        // the lock and announce the change after letting go of it: nothing
        // waits on another lock while holding this one.
        private readonly object _lightbarPaletteLock = new();
        private ObservableCollection<LightbarPaletteEntry> _lightbarPalette
            = new ObservableCollection<LightbarPaletteEntry>
            {
                new LightbarPaletteEntry(0xFF, 0x00, 0x00),
                new LightbarPaletteEntry(0x00, 0xFF, 0x00),
                new LightbarPaletteEntry(0x00, 0x00, 0xFF),
                new LightbarPaletteEntry(0xFF, 0xFF, 0x00),
            };
        // The palette as its last finished change left it. The entries are the
        // live ones, so a color edit shows in the next read without a republish.
        private volatile LightbarPaletteEntry[] _lightbarPaletteCopy;
        // Set while ChangeLightbarPalette runs a change under the lock. The
        // collection handler then only notes the change, and the writer
        // publishes and announces it once the change is whole.
        private bool _lightbarPaletteChanging, _lightbarPaletteChanged;
        public ObservableCollection<LightbarPaletteEntry> LightbarPalette
        {
            get => _lightbarPalette;
            set
            {
                var v = value ?? new ObservableCollection<LightbarPaletteEntry>();
                if (_lightbarPalette == v) return;
                lock (_lightbarPaletteLock)
                {
                    UnhookPalette(_lightbarPalette);
                    _lightbarPalette = v;
                    HookPalette(_lightbarPalette);
                    _lightbarPaletteCopy = v.ToArray();
                }
                OnPropertyChanged(nameof(LightbarPalette));
            }
        }

        /// <summary>The palette as its last finished change left it. Readers on
        /// other threads call this instead of touching <see cref="LightbarPalette"/>.
        /// It takes no lock, so a lighting pass that holds the device lock never
        /// waits on a palette change. Every caller shares the array: read it,
        /// never write into it.</summary>
        public LightbarPaletteEntry[] SnapshotLightbarPalette() => _lightbarPaletteCopy;

        /// <summary>Replaces the palette's entries in one change. Settings load
        /// drives this when restoring a saved config.</summary>
        public void ReplaceLightbarPalette(IEnumerable<LightbarPaletteEntry> entries)
            => ChangeLightbarPalette(palette =>
            {
                palette.Clear();
                if (entries != null)
                    foreach (var e in entries)
                        palette.Add(e);
            });

        /// <summary>Runs one change to the palette under the lock, publishes the
        /// finished copy, and announces it after letting go of the lock, so the
        /// pass the notice starts reads the whole change.</summary>
        private void ChangeLightbarPalette(Action<ObservableCollection<LightbarPaletteEntry>> change)
        {
            bool changed;
            lock (_lightbarPaletteLock)
            {
                _lightbarPaletteChanging = true;
                _lightbarPaletteChanged = false;
                try { change(_lightbarPalette); }
                finally
                {
                    _lightbarPaletteChanging = false;
                    changed = _lightbarPaletteChanged;
                    if (changed) _lightbarPaletteCopy = _lightbarPalette.ToArray();
                }
            }
            if (changed) OnPropertyChanged(nameof(LightbarPalette));
        }

        /// <summary>A change inside ChangeLightbarPalette waits for the writer to
        /// announce it. One made on the collection by anything else is
        /// published and announced here.</summary>
        private void NoteLightbarPaletteChange()
        {
            if (_lightbarPaletteChanging) { _lightbarPaletteChanged = true; return; }
            _lightbarPaletteCopy = _lightbarPalette.ToArray();
            OnPropertyChanged(nameof(LightbarPalette));
        }

        public RelayCommand AddPaletteColorCommand =>
            _addPalette ??= new RelayCommand(() => ChangeLightbarPalette(palette =>
            {
                // Roll a fresh hue distinct from the last entry. Keeps the
                // newly added swatch visually different from the one above
                // so the user can immediately see it landed.
                byte r = 0xFF, g = 0xFF, b = 0xFF;
                if (palette.Count > 0)
                {
                    var last = palette[palette.Count - 1];
                    if (last.R == 0xFF && last.G == 0x00 && last.B == 0x00) { r = 0x00; g = 0xFF; b = 0x00; }
                    else if (last.R == 0x00 && last.G == 0xFF && last.B == 0x00) { r = 0x00; g = 0x00; b = 0xFF; }
                    else if (last.R == 0x00 && last.G == 0x00 && last.B == 0xFF) { r = 0xFF; g = 0xFF; b = 0x00; }
                    else { r = 0xFF; g = 0x00; b = 0x00; }
                }
                palette.Add(new LightbarPaletteEntry(r, g, b));
            }));
        private RelayCommand _addPalette;

        public RelayCommand<LightbarPaletteEntry> RemovePaletteColorCommand =>
            _removePalette ??= new RelayCommand<LightbarPaletteEntry>(entry =>
            {
                if (entry == null) return;
                ChangeLightbarPalette(palette =>
                {
                    if (palette.Count > 1) palette.Remove(entry); // never let it go empty
                });
            });
        private RelayCommand<LightbarPaletteEntry> _removePalette;

        // ── InputReactive = Cycle palette — SEPARATE from the ColorCycle palette above. ──
        // The base ColorCycle effect and the InputReactive Cycle overlay each step their own
        // palette. They were briefly wired to the one collection above, so editing one changed
        // the other; that was never intended. Same threading contract: other threads read
        // SnapshotLightbarInputReactivePalette(), the copy each finished change publishes,
        // and the writers announce a change after letting go of the lock.
        private readonly object _lightbarInputReactivePaletteLock = new();
        private ObservableCollection<LightbarPaletteEntry> _lightbarInputReactivePalette
            = new ObservableCollection<LightbarPaletteEntry>
            {
                new LightbarPaletteEntry(0xFF, 0x00, 0x00),
                new LightbarPaletteEntry(0x00, 0xFF, 0x00),
                new LightbarPaletteEntry(0x00, 0x00, 0xFF),
                new LightbarPaletteEntry(0xFF, 0xFF, 0x00),
            };
        private volatile LightbarPaletteEntry[] _lightbarInputReactivePaletteCopy;
        private bool _inputReactivePaletteChanging, _inputReactivePaletteChanged;
        public ObservableCollection<LightbarPaletteEntry> LightbarInputReactivePalette
        {
            get => _lightbarInputReactivePalette;
            set
            {
                var v = value ?? new ObservableCollection<LightbarPaletteEntry>();
                if (_lightbarInputReactivePalette == v) return;
                lock (_lightbarInputReactivePaletteLock)
                {
                    UnhookInputReactivePalette(_lightbarInputReactivePalette);
                    _lightbarInputReactivePalette = v;
                    HookInputReactivePalette(_lightbarInputReactivePalette);
                    _lightbarInputReactivePaletteCopy = v.ToArray();
                }
                OnPropertyChanged(nameof(LightbarInputReactivePalette));
            }
        }

        /// <summary>The twin of <see cref="SnapshotLightbarPalette"/>: no lock,
        /// and every caller shares the array.</summary>
        public LightbarPaletteEntry[] SnapshotLightbarInputReactivePalette() => _lightbarInputReactivePaletteCopy;

        public void ReplaceLightbarInputReactivePalette(IEnumerable<LightbarPaletteEntry> entries)
            => ChangeInputReactivePalette(palette =>
            {
                palette.Clear();
                if (entries != null)
                    foreach (var e in entries) palette.Add(e);
            });

        /// <summary>The twin of <see cref="ChangeLightbarPalette"/>.</summary>
        private void ChangeInputReactivePalette(Action<ObservableCollection<LightbarPaletteEntry>> change)
        {
            bool changed;
            lock (_lightbarInputReactivePaletteLock)
            {
                _inputReactivePaletteChanging = true;
                _inputReactivePaletteChanged = false;
                try { change(_lightbarInputReactivePalette); }
                finally
                {
                    _inputReactivePaletteChanging = false;
                    changed = _inputReactivePaletteChanged;
                    if (changed) _lightbarInputReactivePaletteCopy = _lightbarInputReactivePalette.ToArray();
                }
            }
            if (changed) OnPropertyChanged(nameof(LightbarInputReactivePalette));
        }

        /// <summary>The twin of <see cref="NoteLightbarPaletteChange"/>.</summary>
        private void NoteInputReactivePaletteChange()
        {
            if (_inputReactivePaletteChanging) { _inputReactivePaletteChanged = true; return; }
            _lightbarInputReactivePaletteCopy = _lightbarInputReactivePalette.ToArray();
            OnPropertyChanged(nameof(LightbarInputReactivePalette));
        }

        // Subscribed entries tracked explicitly because Clear() raises
        // Reset with no OldItems, which would otherwise skip the per-entry
        // unsubscribes (same idiom as MappingItem's _extraSourcesHooked).
        private readonly List<LightbarPaletteEntry> _paletteEntriesHooked = new();

        private void HookInputReactivePalette(ObservableCollection<LightbarPaletteEntry> coll)
        {
            if (coll == null) return;
            coll.CollectionChanged += OnInputReactivePaletteCollectionChanged;
            foreach (var entry in coll)
                if (entry != null)
                {
                    entry.PropertyChanged += OnInputReactivePaletteEntryChanged;
                    _paletteEntriesHooked.Add(entry);
                }
        }
        private void UnhookInputReactivePalette(ObservableCollection<LightbarPaletteEntry> coll)
        {
            if (coll == null) return;
            coll.CollectionChanged -= OnInputReactivePaletteCollectionChanged;
            foreach (var hooked in _paletteEntriesHooked)
                hooked.PropertyChanged -= OnInputReactivePaletteEntryChanged;
            _paletteEntriesHooked.Clear();
        }
        private void OnInputReactivePaletteCollectionChanged(object sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
            {
                foreach (var hooked in _paletteEntriesHooked)
                    hooked.PropertyChanged -= OnInputReactivePaletteEntryChanged;
                _paletteEntriesHooked.Clear();
                if (sender is ObservableCollection<LightbarPaletteEntry> coll)
                    foreach (var entry in coll)
                        if (entry != null)
                        {
                            entry.PropertyChanged += OnInputReactivePaletteEntryChanged;
                            _paletteEntriesHooked.Add(entry);
                        }
            }
            else
            {
                if (e.OldItems != null)
                    foreach (LightbarPaletteEntry old in e.OldItems)
                        if (old != null)
                        {
                            old.PropertyChanged -= OnInputReactivePaletteEntryChanged;
                            _paletteEntriesHooked.Remove(old);
                        }
                if (e.NewItems != null)
                    foreach (LightbarPaletteEntry add in e.NewItems)
                        if (add != null)
                        {
                            add.PropertyChanged += OnInputReactivePaletteEntryChanged;
                            _paletteEntriesHooked.Add(add);
                        }
            }
            NoteInputReactivePaletteChange();
        }
        private void OnInputReactivePaletteEntryChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
            => OnPropertyChanged(nameof(LightbarInputReactivePalette));

        public RelayCommand AddInputReactivePaletteColorCommand =>
            _addInputReactivePalette ??= new RelayCommand(() => ChangeInputReactivePalette(palette =>
            {
                byte r = 0xFF, g = 0xFF, b = 0xFF;
                if (palette.Count > 0)
                {
                    var last = palette[palette.Count - 1];
                    if (last.R == 0xFF && last.G == 0x00 && last.B == 0x00) { r = 0x00; g = 0xFF; b = 0x00; }
                    else if (last.R == 0x00 && last.G == 0xFF && last.B == 0x00) { r = 0x00; g = 0x00; b = 0xFF; }
                    else if (last.R == 0x00 && last.G == 0x00 && last.B == 0xFF) { r = 0xFF; g = 0xFF; b = 0x00; }
                    else { r = 0xFF; g = 0x00; b = 0x00; }
                }
                palette.Add(new LightbarPaletteEntry(r, g, b));
            }));
        private RelayCommand _addInputReactivePalette;

        public RelayCommand<LightbarPaletteEntry> RemoveInputReactivePaletteColorCommand =>
            _removeInputReactivePalette ??= new RelayCommand<LightbarPaletteEntry>(entry =>
            {
                if (entry == null) return;
                ChangeInputReactivePalette(palette =>
                {
                    if (palette.Count > 1) palette.Remove(entry); // never let it go empty
                });
            });
        private RelayCommand<LightbarPaletteEntry> _removeInputReactivePalette;

        public RelayCommand ResetInputReactivePaletteCommand =>
            _resetInputReactivePalette ??= new RelayCommand(() => ChangeInputReactivePalette(palette =>
            {
                palette.Clear();
                palette.Add(new LightbarPaletteEntry(0xFF, 0x00, 0x00));
                palette.Add(new LightbarPaletteEntry(0x00, 0xFF, 0x00));
                palette.Add(new LightbarPaletteEntry(0x00, 0x00, 0xFF));
                palette.Add(new LightbarPaletteEntry(0xFF, 0xFF, 0x00));
            }));
        private RelayCommand _resetInputReactivePalette;

        private int _lightbarInputHoldMs;
        /// <summary>Hold time for InputReactive pulses, in milliseconds.
        /// A button press flashes the chosen color at full intensity for
        /// this long before the fade starts. Set to 0 (default) for an
        /// immediate fade out — matches the v3.1.0 behavior.</summary>
        public int LightbarInputHoldMs
        {
            get => _lightbarInputHoldMs;
            set => SetProperty(ref _lightbarInputHoldMs, Math.Clamp(value, 0, 5000));
        }

        private int _lightbarInputDecayMs = 600;
        /// <summary>Fade-out duration for InputReactive pulses (after the
        /// hold period elapses), in milliseconds. Set to 0 for a hard
        /// cutoff — useful with a non-zero <see cref="LightbarInputHoldMs"/>
        /// to produce a clean on/off blink. The pre-v3.1.1 single-decay
        /// behavior is recovered by Hold=0, Decay=600 (the default).</summary>
        public int LightbarInputDecayMs
        {
            get => _lightbarInputDecayMs;
            set => SetProperty(ref _lightbarInputDecayMs, Math.Clamp(value, 0, 5000));
        }

        // ────────────────────────────────────────────────
        //  Master enable for Feature B (user-configured effects)
        // ────────────────────────────────────────────────

        // ────────────────────────────────────────────────
        //  Audio-to-lightbar (DSY-style) — modulates the user's
        //  configured lightbar color by the system audio peak. Taps
        //  AudioBassDetector pre-filter so the lightbar follows the
        //  full audio spectrum, independent of the bass-cutoff setting
        //  the audio-rumble feature uses.
        // ────────────────────────────────────────────────

        private bool _audioLightbarEnabled;
        /// <summary>When true, the lightbar RGB is multiplied by the
        /// system audio peak each tick — pulsing the user's chosen
        /// color with whatever is playing through the default render
        /// device. When the user has both <c>LightbarEnabled</c> and
        /// this on, this wins; the static color is the "max" point of
        /// the modulation.</summary>
        public bool AudioLightbarEnabled
        {
            get => _audioLightbarEnabled;
            set => SetProperty(ref _audioLightbarEnabled, value);
        }

        private double _audioLightbarSensitivity = 4.0;
        /// <summary>Pre-clamp gain applied to the audio peak before it
        /// modulates the lightbar. Same range/default as the audio-rumble
        /// sensitivity so the two controls feel consistent.</summary>
        public double AudioLightbarSensitivity
        {
            get => _audioLightbarSensitivity;
            set => SetProperty(ref _audioLightbarSensitivity, Math.Clamp(value, 1.0, 20.0));
        }

        private AudioLightbarMode _audioLightbarMode = AudioLightbarMode.Pulse;
        /// <summary>Which audio-to-lightbar behavior to use.
        /// <para>Pulse — DSY-style: multiply the user's static base
        /// color by the audio peak each tick. Black at silence, full
        /// color at peak.</para>
        /// <para>Thresholds — issue #55 primary request: pick from
        /// three colors based on which audio band the peak falls into
        /// (quiet / medium / loud). Use case is FPS games where the
        /// lightbar shifts green→yellow→red as ambient noise rises.</para>
        /// </summary>
        public AudioLightbarMode AudioLightbarMode
        {
            get => _audioLightbarMode;
            set => SetProperty(ref _audioLightbarMode, value);
        }

        // Threshold-mode color triplets. Defaults map the FPS use case
        // from the issue: green when quiet, yellow when audio rises,
        // red on loud transients.
        private byte _audioLowR;
        public byte AudioLowR { get => _audioLowR; set => SetProperty(ref _audioLowR, value); }
        private byte _audioLowG = 0xFF;
        public byte AudioLowG { get => _audioLowG; set => SetProperty(ref _audioLowG, value); }
        private byte _audioLowB;
        public byte AudioLowB { get => _audioLowB; set => SetProperty(ref _audioLowB, value); }

        private byte _audioMidR = 0xFF;
        public byte AudioMidR { get => _audioMidR; set => SetProperty(ref _audioMidR, value); }
        private byte _audioMidG = 0xFF;
        public byte AudioMidG { get => _audioMidG; set => SetProperty(ref _audioMidG, value); }
        private byte _audioMidB;
        public byte AudioMidB { get => _audioMidB; set => SetProperty(ref _audioMidB, value); }

        private byte _audioHighR = 0xFF;
        public byte AudioHighR { get => _audioHighR; set => SetProperty(ref _audioHighR, value); }
        private byte _audioHighG;
        public byte AudioHighG { get => _audioHighG; set => SetProperty(ref _audioHighG, value); }
        private byte _audioHighB;
        public byte AudioHighB { get => _audioHighB; set => SetProperty(ref _audioHighB, value); }

        private double _audioLowToMidPercent = 33;
        /// <summary>Audio peak (post-sensitivity) percentage at which
        /// the lightbar transitions from the Low color to the Mid color.
        /// 0..100, default 33 — matches a roughly even split into
        /// thirds against the Mid→High threshold's default of 66.</summary>
        public double AudioLowToMidPercent
        {
            get => _audioLowToMidPercent;
            set => SetProperty(ref _audioLowToMidPercent, Math.Clamp(value, 0, 100));
        }

        private double _audioMidToHighPercent = 66;
        /// <summary>Audio peak (post-sensitivity) percentage at which
        /// the lightbar transitions from the Mid color to the High
        /// color. 0..100, default 66.</summary>
        public double AudioMidToHighPercent
        {
            get => _audioMidToHighPercent;
            set => SetProperty(ref _audioMidToHighPercent, Math.Clamp(value, 0, 100));
        }

        private double _audioCrossFadePercent = 5.0;
        /// <summary>Half-width of the crossfade window (in audio peak
        /// percentage) around each threshold boundary in CrossFade mode.
        /// 0..50, default 5. At 5, a peak within ±5% of a threshold is
        /// blended between the adjacent colors; outside that window the
        /// behavior matches the discrete Thresholds mode. Above 0,
        /// peak% < threshold% - this stays the prior color; peak% >
        /// threshold% + this stays the next color.</summary>
        public double AudioCrossFadePercent
        {
            get => _audioCrossFadePercent;
            set => SetProperty(ref _audioCrossFadePercent, Math.Clamp(value, 0, 50));
        }

        // ────────────────────────────────────────────────
        //  Reset commands (per-control)
        //  Mirror the per-row reset pattern on the Sticks / Triggers groups.
        //  Each command resets one logical control to its safe default;
        //  every PropertyChanged that fires from a Reset feeds through
        //  UserEffectsDispatcher and immediately re-syncs the physical
        //  pad.
        // ────────────────────────────────────────────────

        public RelayCommand ResetLeftTriggerCommand =>
            _resetLeftTrigger ??= new RelayCommand(() =>
            {
                LeftTriggerMode = AdaptiveTriggerMode.Off;
                LeftStartPosition = 0;
                LeftEndPosition = 255;
                LeftStrength = 200;
                LeftFrequency = 10;
            });
        private RelayCommand _resetLeftTrigger;

        public RelayCommand ResetRightTriggerCommand =>
            _resetRightTrigger ??= new RelayCommand(() =>
            {
                RightTriggerMode = AdaptiveTriggerMode.Off;
                RightStartPosition = 0;
                RightEndPosition = 255;
                RightStrength = 200;
                RightFrequency = 10;
            });
        private RelayCommand _resetRightTrigger;

        /// <summary>Both triggers back to their defaults, for the Reset All
        /// of the one card that holds the two (#574).</summary>
        public RelayCommand ResetAdaptiveTriggersCommand =>
            _resetAdaptiveTriggers ??= new RelayCommand(() =>
            {
                ResetLeftTriggerCommand.Execute(null);
                ResetRightTriggerCommand.Execute(null);
            });
        private RelayCommand _resetAdaptiveTriggers;

        public RelayCommand ResetLeftRangeCommand =>
            _resetLeftRange ??= new RelayCommand(() =>
            {
                LeftStartPosition = 0;
                LeftEndPosition = 255;
            });
        private RelayCommand _resetLeftRange;

        public RelayCommand ResetRightRangeCommand =>
            _resetRightRange ??= new RelayCommand(() =>
            {
                RightStartPosition = 0;
                RightEndPosition = 255;
            });
        private RelayCommand _resetRightRange;

        public RelayCommand ResetLeftStrengthCommand =>
            _resetLeftStrength ??= new RelayCommand(() => LeftStrength = 200);
        private RelayCommand _resetLeftStrength;

        public RelayCommand ResetRightStrengthCommand =>
            _resetRightStrength ??= new RelayCommand(() => RightStrength = 200);
        private RelayCommand _resetRightStrength;

        public RelayCommand ResetLeftFrequencyCommand =>
            _resetLeftFrequency ??= new RelayCommand(() => LeftFrequency = 10);
        private RelayCommand _resetLeftFrequency;

        public RelayCommand ResetRightFrequencyCommand =>
            _resetRightFrequency ??= new RelayCommand(() => RightFrequency = 10);
        private RelayCommand _resetRightFrequency;

        // GameCube sub-preset for Weapon mode — fills the Range + Strength
        // sliders with byte values that match DualSenseSupport / DSY's
        // GameCube preset (start ≈ 56 %, end ≈ 63 %, max force) so the
        // physical click feel matches a real GameCube trigger. The user
        // can still tweak the sliders afterwards; this is a one-click
        // loader, not a lock.
        public RelayCommand ApplyLeftGameCubePresetCommand =>
            _applyLeftGameCubePreset ??= new RelayCommand(() =>
            {
                LeftStartPosition = 0x90; // 144 / 255 ≈ 56 %
                LeftEndPosition   = 0xA0; // 160 / 255 ≈ 63 %
                LeftStrength      = 0xFF; // max force
            });
        private RelayCommand _applyLeftGameCubePreset;

        public RelayCommand ApplyRightGameCubePresetCommand =>
            _applyRightGameCubePreset ??= new RelayCommand(() =>
            {
                RightStartPosition = 0x90;
                RightEndPosition   = 0xA0;
                RightStrength      = 0xFF;
            });
        private RelayCommand _applyRightGameCubePreset;

        /// <summary>Section-level reset for the lightbar card on the
        /// Lighting group. Restores every lightbar field to its initial
        /// value: base mode + per-press overlay + palette + base color +
        /// input-reactive color + period + smooth toggle + hold/decay
        /// timing + audio threshold colors + audio mid/high split and
        /// crossfade. Mirrors the catch-all "Reset All" buttons on the
        /// FFB / Sticks / Triggers groups so users have one button to undo
        /// a slot's lighting tweaks without walking the per-row resets.</summary>
        public RelayCommand ResetLightbarAllCommand =>
            _resetLightbarAll ??= new RelayCommand(() =>
            {
                LightbarMode = LightbarMode.PlayerNumber;
                InputReactiveMode = InputReactiveMode.Off;
                LightbarRed = 0;
                LightbarGreen = 0;
                LightbarBlue = 0xFF;
                InputReactiveR = 0xFF;
                InputReactiveG = 0xFF;
                InputReactiveB = 0xFF;
                LightbarPeriodMs = 3000;
                LightbarColorCycleSmooth = true;
                LightbarRainbowBrightness = 100;
                ScreenColorDisplay = string.Empty;
                ScreenColorArea = ScreenColorArea.WholeScreen;
                ScreenColorLeft = 25;
                ScreenColorTop = 25;
                ScreenColorWidth = 50;
                ScreenColorHeight = 50;
                ScreenColorMethod = ScreenColorMethod.MostCommon;
                ScreenColorSaturation = 100;
                ScreenColorBrightness = 100;
                ScreenColorSmoothing = 30;
                ScreenColorSpread = true;
                LightbarBatteryLowR = 0xFF; LightbarBatteryLowG = 0; LightbarBatteryLowB = 0;
                LightbarBatteryHighR = 0; LightbarBatteryHighG = 0xFF; LightbarBatteryHighB = 0;
                LightbarInputHoldMs = 0;
                LightbarInputDecayMs = 600;
                AudioLightbarSensitivity = 4.0;
                AudioLowR = 0; AudioLowG = 0xFF; AudioLowB = 0;
                AudioMidR = 0xFF; AudioMidG = 0xFF; AudioMidB = 0;
                AudioHighR = 0xFF; AudioHighG = 0; AudioHighB = 0;
                AudioLowToMidPercent = 33;
                AudioMidToHighPercent = 66;
                AudioCrossFadePercent = 5.0;
                ResetPaletteCommand?.Execute(null);
                ResetInputReactivePaletteCommand?.Execute(null);
            });
        private RelayCommand _resetLightbarAll;

        /// <summary>Section-level reset for the indicator-LEDs card on
        /// the Lighting group. Player number row brightness + mode + mic
        /// mute LED mode and its follow-device pick. Mirrors the lightbar
        /// card's Reset All shape.</summary>
        public RelayCommand ResetIndicatorLedsAllCommand =>
            _resetIndicatorLedsAll ??= new RelayCommand(() =>
            {
                PlayerLedBrightness = PlayerLedBrightness.High;
                PlayerLedMode = PlayerLedMode.PlayerNumber;
                MicLedMode = MicLedMode.Off;
                MicLedFollowDeviceId = string.Empty;
            });
        private RelayCommand _resetIndicatorLedsAll;

        public RelayCommand ResetLightbarRedCommand =>
            _resetLightbarR ??= new RelayCommand(() => LightbarRed = 0);
        private RelayCommand _resetLightbarR;

        public RelayCommand ResetLightbarGreenCommand =>
            _resetLightbarG ??= new RelayCommand(() => LightbarGreen = 0);
        private RelayCommand _resetLightbarG;

        public RelayCommand ResetLightbarBlueCommand =>
            _resetLightbarB ??= new RelayCommand(() => LightbarBlue = 0xFF);
        private RelayCommand _resetLightbarB;

        // ── Audio-lightbar threshold reset commands ──
        // Defaults match the FPS use case from issue #55: green low,
        // yellow mid, red high.
        public RelayCommand ResetAudioLowRCommand =>
            _resetAudLowR ??= new RelayCommand(() => AudioLowR = 0);
        private RelayCommand _resetAudLowR;
        public RelayCommand ResetAudioLowGCommand =>
            _resetAudLowG ??= new RelayCommand(() => AudioLowG = 0xFF);
        private RelayCommand _resetAudLowG;
        public RelayCommand ResetAudioLowBCommand =>
            _resetAudLowB ??= new RelayCommand(() => AudioLowB = 0);
        private RelayCommand _resetAudLowB;

        public RelayCommand ResetAudioMidRCommand =>
            _resetAudMidR ??= new RelayCommand(() => AudioMidR = 0xFF);
        private RelayCommand _resetAudMidR;
        public RelayCommand ResetAudioMidGCommand =>
            _resetAudMidG ??= new RelayCommand(() => AudioMidG = 0xFF);
        private RelayCommand _resetAudMidG;
        public RelayCommand ResetAudioMidBCommand =>
            _resetAudMidB ??= new RelayCommand(() => AudioMidB = 0);
        private RelayCommand _resetAudMidB;

        public RelayCommand ResetAudioHighRCommand =>
            _resetAudHighR ??= new RelayCommand(() => AudioHighR = 0xFF);
        private RelayCommand _resetAudHighR;
        public RelayCommand ResetAudioHighGCommand =>
            _resetAudHighG ??= new RelayCommand(() => AudioHighG = 0);
        private RelayCommand _resetAudHighG;
        public RelayCommand ResetAudioHighBCommand =>
            _resetAudHighB ??= new RelayCommand(() => AudioHighB = 0);
        private RelayCommand _resetAudHighB;

        // ── Lightbar mode-parameter resets ──
        // One-tap defaults for the per-mode parameter sliders / checkboxes
        // / the palette collection. Match the field initializers so a
        // reset always lands on the same value a fresh slot starts at.

        public RelayCommand ResetLightbarModeCommand =>
            _resetLightbarMode ??= new RelayCommand(() => LightbarMode = LightbarMode.PlayerNumber);
        private RelayCommand _resetLightbarMode;

        public RelayCommand ResetInputReactiveModeCommand =>
            _resetInputReactiveMode ??= new RelayCommand(() => InputReactiveMode = InputReactiveMode.Off);
        private RelayCommand _resetInputReactiveMode;

        public RelayCommand ResetInputReactiveRCommand =>
            _resetInputReactiveR ??= new RelayCommand(() => InputReactiveR = 0xFF);
        private RelayCommand _resetInputReactiveR;
        public RelayCommand ResetInputReactiveGCommand =>
            _resetInputReactiveG ??= new RelayCommand(() => InputReactiveG = 0xFF);
        private RelayCommand _resetInputReactiveG;
        public RelayCommand ResetInputReactiveBCommand =>
            _resetInputReactiveB ??= new RelayCommand(() => InputReactiveB = 0xFF);
        private RelayCommand _resetInputReactiveB;

        public RelayCommand ResetPlayerLedBrightnessCommand =>
            _resetPlayerLedBrightness ??= new RelayCommand(() => PlayerLedBrightness = PlayerLedBrightness.High);
        private RelayCommand _resetPlayerLedBrightness;

        public RelayCommand ResetPlayerLedModeCommand =>
            _resetPlayerLedMode ??= new RelayCommand(() => PlayerLedMode = PlayerLedMode.PlayerNumber);
        private RelayCommand _resetPlayerLedMode;

        public RelayCommand ResetMicLedModeCommand =>
            _resetMicLedMode ??= new RelayCommand(() => MicLedMode = MicLedMode.Off);
        private RelayCommand _resetMicLedMode;

        public RelayCommand ResetHeadphoneVolumeCommand =>
            _resetHeadphoneVolume ??= new RelayCommand(() => HeadphoneVolume = 100);
        private RelayCommand _resetHeadphoneVolume;

        public RelayCommand ResetDs5AudioBufferLengthCommand =>
            _resetDs5AudioBufferLength ??= new RelayCommand(() => Ds5AudioBufferLength = PadForge.Common.Input.AudioPassthroughService.Ds5AudioBufferLengthDefault);
        private RelayCommand _resetDs5AudioBufferLength;

        public RelayCommand ResetAudioOutputPathCommand =>
            _resetAudioOutputPath ??= new RelayCommand(() => AudioOutputPath = AudioOutputPath.Automatic);
        private RelayCommand _resetAudioOutputPath;

        /// <summary>Section-level reset for the Guide Button LED card on
        /// the Lighting group (#209). Mirrors the indicator-LEDs card's
        /// Reset All shape.</summary>
        public RelayCommand ResetGuideLedAllCommand =>
            _resetGuideLedAll ??= new RelayCommand(() =>
            {
                GuideLedMode = GuideLedMode.DeviceDefault;
                GuideLedBrightness = 100;
            });
        private RelayCommand _resetGuideLedAll;

        public RelayCommand ResetGuideLedModeCommand =>
            _resetGuideLedMode ??= new RelayCommand(() => GuideLedMode = GuideLedMode.DeviceDefault);
        private RelayCommand _resetGuideLedMode;

        public RelayCommand ResetGuideLedBrightnessCommand =>
            _resetGuideLedBrightness ??= new RelayCommand(() => GuideLedBrightness = 100);
        private RelayCommand _resetGuideLedBrightness;

        public RelayCommand ResetLightbarPeriodCommand =>
            _resetLightbarPeriod ??= new RelayCommand(() => LightbarPeriodMs = 3000);
        private RelayCommand _resetLightbarPeriod;

        public RelayCommand ResetLightbarRainbowBrightnessCommand =>
            _resetLightbarRainbowBrightness ??= new RelayCommand(() => LightbarRainbowBrightness = 100);
        private RelayCommand _resetLightbarRainbowBrightness;

        public RelayCommand ResetScreenColorDisplayCommand =>
            _resetScreenColorDisplay ??= new RelayCommand(() => ScreenColorDisplay = string.Empty);
        private RelayCommand _resetScreenColorDisplay;

        public RelayCommand ResetScreenColorAreaCommand =>
            _resetScreenColorArea ??= new RelayCommand(() => ScreenColorArea = ScreenColorArea.WholeScreen);
        private RelayCommand _resetScreenColorArea;

        public RelayCommand ResetScreenColorLeftCommand =>
            _resetScreenColorLeft ??= new RelayCommand(() => ScreenColorLeft = 25);
        private RelayCommand _resetScreenColorLeft;

        public RelayCommand ResetScreenColorTopCommand =>
            _resetScreenColorTop ??= new RelayCommand(() => ScreenColorTop = 25);
        private RelayCommand _resetScreenColorTop;

        public RelayCommand ResetScreenColorWidthCommand =>
            _resetScreenColorWidth ??= new RelayCommand(() => ScreenColorWidth = 50);
        private RelayCommand _resetScreenColorWidth;

        public RelayCommand ResetScreenColorHeightCommand =>
            _resetScreenColorHeight ??= new RelayCommand(() => ScreenColorHeight = 50);
        private RelayCommand _resetScreenColorHeight;

        public RelayCommand ResetScreenColorSpreadCommand =>
            _resetScreenColorSpread ??= new RelayCommand(() => ScreenColorSpread = true);
        private RelayCommand _resetScreenColorSpread;

        public RelayCommand ResetScreenColorMethodCommand =>
            _resetScreenColorMethod ??= new RelayCommand(() => ScreenColorMethod = ScreenColorMethod.MostCommon);
        private RelayCommand _resetScreenColorMethod;

        public RelayCommand ResetScreenColorSaturationCommand =>
            _resetScreenColorSaturation ??= new RelayCommand(() => ScreenColorSaturation = 100);
        private RelayCommand _resetScreenColorSaturation;

        public RelayCommand ResetScreenColorBrightnessCommand =>
            _resetScreenColorBrightness ??= new RelayCommand(() => ScreenColorBrightness = 100);
        private RelayCommand _resetScreenColorBrightness;

        public RelayCommand ResetScreenColorSmoothingCommand =>
            _resetScreenColorSmoothing ??= new RelayCommand(() => ScreenColorSmoothing = 30);
        private RelayCommand _resetScreenColorSmoothing;

        // Per-channel resets for the Battery low/high picker — matches
        // the inline ResetButtonTight layout used by the Static base
        // color and the audio-band pickers.
        public RelayCommand ResetLightbarBatteryLowRCommand =>
            _resetBatLowR ??= new RelayCommand(() => LightbarBatteryLowR = 0xFF);
        private RelayCommand _resetBatLowR;
        public RelayCommand ResetLightbarBatteryLowGCommand =>
            _resetBatLowG ??= new RelayCommand(() => LightbarBatteryLowG = 0);
        private RelayCommand _resetBatLowG;
        public RelayCommand ResetLightbarBatteryLowBCommand =>
            _resetBatLowB ??= new RelayCommand(() => LightbarBatteryLowB = 0);
        private RelayCommand _resetBatLowB;

        public RelayCommand ResetLightbarBatteryHighRCommand =>
            _resetBatHighR ??= new RelayCommand(() => LightbarBatteryHighR = 0);
        private RelayCommand _resetBatHighR;
        public RelayCommand ResetLightbarBatteryHighGCommand =>
            _resetBatHighG ??= new RelayCommand(() => LightbarBatteryHighG = 0xFF);
        private RelayCommand _resetBatHighG;
        public RelayCommand ResetLightbarBatteryHighBCommand =>
            _resetBatHighB ??= new RelayCommand(() => LightbarBatteryHighB = 0);
        private RelayCommand _resetBatHighB;

        public RelayCommand ResetLightbarInputHoldCommand =>
            _resetLightbarInputHold ??= new RelayCommand(() => LightbarInputHoldMs = 0);
        private RelayCommand _resetLightbarInputHold;

        public RelayCommand ResetLightbarInputDecayCommand =>
            _resetLightbarInputDecay ??= new RelayCommand(() => LightbarInputDecayMs = 600);
        private RelayCommand _resetLightbarInputDecay;

        public RelayCommand ResetLightbarColorCycleSmoothCommand =>
            _resetLightbarColorCycleSmooth ??= new RelayCommand(() => LightbarColorCycleSmooth = true);
        private RelayCommand _resetLightbarColorCycleSmooth;

        public RelayCommand ResetPeripheralLightingEnabledCommand =>
            _resetPeripheralLightingEnabled ??= new RelayCommand(() => PeripheralLightingEnabled = false);
        private RelayCommand _resetPeripheralLightingEnabled;

        public RelayCommand ResetPeripheralClaimLevelCommand =>
            _resetPeripheralClaimLevel ??= new RelayCommand(() => PeripheralClaimLevel = PeripheralClaimLevel.Colors);
        private RelayCommand _resetPeripheralClaimLevel;

        public RelayCommand ResetLedStripCountsCommand =>
            _resetLedStripCounts ??= new RelayCommand(() => LedStripCounts = string.Empty);
        private RelayCommand _resetLedStripCounts;

        /// <summary>The Key Colors card's Reset All (#557): every layer's
        /// light colors and Other Lights rule, back to none.</summary>
        public RelayCommand ResetKeyLightingCommand =>
            _resetKeyLighting ??= new RelayCommand(() => KeyLighting = string.Empty);
        private RelayCommand _resetKeyLighting;

        public RelayCommand ResetAudioLightbarSensitivityCommand =>
            _resetAudSens ??= new RelayCommand(() => AudioLightbarSensitivity = 4.0);
        private RelayCommand _resetAudSens;

        public RelayCommand ResetAudioLowToMidPercentCommand =>
            _resetAudLowMid ??= new RelayCommand(() => AudioLowToMidPercent = 33);
        private RelayCommand _resetAudLowMid;

        public RelayCommand ResetAudioMidToHighPercentCommand =>
            _resetAudMidHigh ??= new RelayCommand(() => AudioMidToHighPercent = 66);
        private RelayCommand _resetAudMidHigh;

        public RelayCommand ResetAudioCrossFadePercentCommand =>
            _resetAudCrossFade ??= new RelayCommand(() => AudioCrossFadePercent = 5.0);
        private RelayCommand _resetAudCrossFade;

        public RelayCommand ResetPaletteCommand =>
            _resetPalette ??= new RelayCommand(() => ChangeLightbarPalette(palette =>
            {
                palette.Clear();
                palette.Add(new LightbarPaletteEntry(0xFF, 0x00, 0x00));
                palette.Add(new LightbarPaletteEntry(0x00, 0xFF, 0x00));
                palette.Add(new LightbarPaletteEntry(0x00, 0x00, 0xFF));
                palette.Add(new LightbarPaletteEntry(0xFF, 0xFF, 0x00));
            }));
        private RelayCommand _resetPalette;
    }

    /// <summary>Sony's seven canonical adaptive trigger effect modes
    /// from the PS5 SDK (<c>ScePadTriggerEffectParam</c>). Wire-encoding
    /// of each mode into the 11-byte per-trigger payload happens in the
    /// synthesizer that lands in Commit 3.</summary>
    public enum AdaptiveTriggerMode
    {
        Off = 0,
        Feedback = 1,
        Weapon = 2,
        Vibration = 3,
        MultiplePositionFeedback = 4,
        SlopeFeedback = 5,
        MultiplePositionVibration = 6,
    }

    /// <summary>Where the DualSense plays its audio (output report
    /// byte 7 bits 4-5, OutputPathSelect). Values 1-4 map to firmware
    /// paths 0-3, the four Sony names in duaLib's scePad surface
    /// (SCE_PAD_AUDIO_PATH_*). Automatic writes nothing and preserves
    /// the #83 behavior: firmware routing, with PadForge forcing the
    /// speaker only while it plays sounds there. Persisted numerically,
    /// so values are APPEND-ONLY.</summary>
    public enum AudioOutputPath
    {
        Automatic = 0,
        StereoHeadset = 1,      // firmware path 0, L_R_X
        MonoHeadset = 2,        // path 1, L_L_X (left channel, both ears)
        HeadsetAndSpeaker = 3,  // path 2, L_L_R (headset side is MONO)
        SpeakerOnly = 4,        // path 3, X_X_R

        /// <summary>DS5_Bridge's pattern (set_headset /
        /// bt_rearm_speaker_output_route): follow the pad's own jack
        /// detect, headphones while plugged, speaker while not. Jack state
        /// is the PluggedHeadphones bit (status byte bit 0), read from USB
        /// input report 0x01 or Bluetooth report 0x31 by the persona
        /// readers or by AudioPassthroughService's JackWatch. Until a
        /// reading arrives it resolves to Default.</summary>
        FollowHeadphoneJack = 5,
    }

    /// <summary>Mic mute LED mode. Values 0-2 map directly to byte 8
    /// (muteLedControl) per dualsense-tester's MuteButtonLedControl
    /// (0=Off, 1=Solid, 2=Pulse). FollowDeviceMute is resolved by the
    /// synthesizer via <c>AudioMuteService.GetMuteState</c> against
    /// <c>MicLedFollowDeviceId</c> — muted endpoint -> Solid (1),
    /// unmuted -> Off (0). Unknown / disconnected device falls back to
    /// Off so a stale config doesn't strand the LED in a wrong state.</summary>
    public enum MicLedMode
    {
        Off = 0,
        Solid = 1,
        Pulse = 2,
        FollowDeviceMute = 3,
    }

    /// <summary>One row in the mic-LED FollowDeviceMute device-picker
    /// ComboBox. Display carries the user-facing label (already prefixed
    /// with [In] / [Out]); Id is the CoreAudio endpoint string the
    /// synthesizer hands to <c>AudioMuteService.GetMuteState</c>.</summary>
    public sealed class MicLedDeviceItem
    {
        public string Id { get; }
        public string Display { get; }
        public MicLedDeviceItem(string id, string display) { Id = id; Display = display; }

        // Two entries for one endpoint are the same entry: the picker's list
        // is made again each time it opens, and an entry it could not find
        // in the new list was written back as no device, a change to a saved
        // setting from opening a drop-down.
        public override bool Equals(object obj) => obj is MicLedDeviceItem other
            && string.Equals(Id, other.Id, StringComparison.Ordinal);

        public override int GetHashCode() => Id == null ? 0 : StringComparer.Ordinal.GetHashCode(Id);
    }

    /// <summary>Player indicator LED selection. The ComboBox binds it by
    /// SelectedValue and each item's Tag, so the values keep their numbers
    /// whatever the list's order. The synthesizer translates 0-5 to the
    /// wire-form bit patterns
    /// at byte 43 (playerIndicator):
    /// Off=0x00, Player1=0x04, Player2=0x0A, Player3=0x15,
    /// Player4=0x1B, All=0x1F (per dualsense-tester's
    /// PlayerLedControl). The 0x20 no-fade flag is ORed in
    /// independently by the synthesizer.</summary>
    public enum PlayerLedMode
    {
        /// <summary>All pips dark. A deliberate choice since the
        /// PlayerNumber default landed: pre-v4 saves that stored Off
        /// meant "unset" and are lifted to PlayerNumber on load
        /// (LightingRev 0 migration in ApplyDeviceSlotConfigData).</summary>
        Off = 0,
        Player1 = 1,
        Player2 = 2,
        Player3 = 3,
        Player4 = 4,
        All = 5,
        /// <summary>Default (#191): the pips idle showing the virtual
        /// controller's player number. Appended after All. Macro cycle
        /// CSVs persist enum ints, so existing values never renumber.</summary>
        PlayerNumber = 6,
        /// <summary>The pips show the battery charge as a bar filling from
        /// the left, one pip per fifth (Ds5EffectSynthesizer.BatteryPips).
        /// Appended after PlayerNumber for the same reason.</summary>
        Battery = 7,
    }

    /// <summary>Player indicator brightness at byte 42 (ledBrightness).
    /// Firmware values are inverted from intuitive: 0=High, 2=Low.</summary>
    public enum PlayerLedBrightness
    {
        High = 0,
        Medium = 1,
        Low = 2,
    }

    /// <summary>Guide/Home button LED mode (discussion #209). Sequential
    /// 0-2 to map 1:1 with the ComboBox dropdown via
    /// <c>EnumIndexConverter</c>. DeviceDefault is the do-nothing default:
    /// PadForge never writes, so people who like the firmware's own
    /// brightness keep it untouched.</summary>
    public enum GuideLedMode
    {
        /// <summary>Write nothing, ever. The firmware value stands.</summary>
        DeviceDefault = 0,
        /// <summary>Hold <c>GuideLedBrightness</c>.</summary>
        Fixed = 1,
        /// <summary>Track the battery percent (fuller is brighter),
        /// floored at 10, re-applied on a slow cadence.</summary>
        Battery = 2,
    }

    /// <summary>One entry in the user-defined lightbar palette. Used by
    /// ColorCycle (walked over time) and InputReactive (cycled on each
    /// button press when randomize is off). ObservableObject so the
    /// dispatcher repaints whenever the user drags a slider on any entry
    /// — bubble PropertyChanged is wired in DeviceSlotConfig's
    /// constructor.</summary>
    public class LightbarPaletteEntry : ObservableObject
    {
        public LightbarPaletteEntry() { }
        public LightbarPaletteEntry(byte r, byte g, byte b)
        {
            _r = r; _g = g; _b = b;
        }

        private byte _r;
        public byte R { get => _r; set { if (SetProperty(ref _r, value)) OnPropertyChanged(nameof(Hex)); } }

        private byte _g;
        public byte G { get => _g; set { if (SetProperty(ref _g, value)) OnPropertyChanged(nameof(Hex)); } }

        private byte _b;
        public byte B { get => _b; set { if (SetProperty(ref _b, value)) OnPropertyChanged(nameof(Hex)); } }

        /// <summary>Two-way HEX shim. Get formats RRGGBB; set parses and
        /// writes through to R/G/B. Always fires PropertyChanged at the
        /// end so a TextBox bound with UpdateSourceTrigger=LostFocus
        /// re-displays the canonical form after invalid input.</summary>
        [System.Xml.Serialization.XmlIgnore]
        public string Hex
        {
            get => $"{_r:X2}{_g:X2}{_b:X2}";
            set
            {
                if (!string.IsNullOrEmpty(value))
                {
                    var s = value.Trim();
                    if (s.StartsWith("#")) s = s.Substring(1);
                    if (s.Length == 6
                        && byte.TryParse(s.Substring(0, 2), System.Globalization.NumberStyles.HexNumber,
                            System.Globalization.CultureInfo.InvariantCulture, out var nr)
                        && byte.TryParse(s.Substring(2, 2), System.Globalization.NumberStyles.HexNumber,
                            System.Globalization.CultureInfo.InvariantCulture, out var ng)
                        && byte.TryParse(s.Substring(4, 2), System.Globalization.NumberStyles.HexNumber,
                            System.Globalization.CultureInfo.InvariantCulture, out var nb))
                    {
                        R = nr; G = ng; B = nb;
                    }
                }
                OnPropertyChanged(nameof(Hex));
            }
        }
    }

    /// <summary>Unified lightbar effect picker. Replaces the legacy
    /// LightbarEnabled + AudioLightbarEnabled + AudioLightbarMode trio.
    /// Migration runs in SettingsService.ApplyDeviceSlotConfigs when
    /// the saved value is the default Off — old XML maps to Static,
    /// AudioPulse, AudioThresholds, AudioGradient, or AudioCrossFade
    /// based on which legacy bool was on.
    /// <para>Idle modes (Off, Static) only produce work on config
    /// changes. Animated modes (Breathing, Rainbow, ColorCycle, every
    /// Audio* variant, InputReactive) drive the dispatcher's periodic
    /// timer at ~30 Hz.</para></summary>
    public enum LightbarMode
    {
        Off = 0,
        Static = 1,
        Breathing = 2,
        Rainbow = 3,
        ColorCycle = 4,
        AudioPulse = 5,
        AudioPulseRandom = 6,
        AudioPulseRainbow = 7,
        AudioThresholds = 8,
        AudioGradient = 9,
        AudioCrossFade = 10,
        // ── Legacy (v3.1.x) ── these values stay in the enum for
        // XML round-trip + macro-action backward compat. They are NOT
        // exposed in the Lighting group dropdown anymore. The dispatcher
        // migrates them on load and on macro apply into
        // InputReactiveMode (overlay) + LightbarMode = Off (base).
        // See SettingsService.ApplyDeviceSlotConfigData and
        // ApplyLightbarModeSetMigrated in the macro engine.
        InputReactive = 11,           // (legacy) random hue per press
        InputReactiveCycle = 12,      // (legacy) step through the configured palette per press
        InputReactiveFixed = 13,      // (legacy) single color (LightbarRed/Green/Blue) flashed per press
        // v3.3+ additions
        Battery = 14,                 // gradient between Battery Low / High colors driven by current battery level
        Strobe = 15,                  // square-wave on/off at LightbarPeriodMs cadence using LightbarRed/Green/Blue
        /// <summary>Default (#191): the lightbar idles showing the Sony
        /// player color for the virtual controller's number; a game
        /// writing lighting takes over and its last write persists for
        /// the session. Off (above) is now a deliberate hard-off that
        /// paints black. Pre-v4 saves that stored Off meant "unset" and
        /// are lifted to this value on load (LightingRev 0 migration).
        /// Appended after Strobe. Macro cycle CSVs persist enum ints,
        /// so existing values never renumber.</summary>
        PlayerNumber = 16,
        /// <summary>The colors on the screen, from one area of one display
        /// (#559). Appended after PlayerNumber.</summary>
        ScreenColor = 17,
    }

    /// <summary>One line of the Lighting group's Display box (#559). A record, so
    /// two lists compare by what they say.</summary>
    public sealed record ScreenDisplayChoice(string Id, string Label)
    {
        /// <summary>What a screen reader says for the line: a ComboBox names a
        /// data item by its ToString, whatever DisplayMemberPath draws.</summary>
        public override string ToString() => Label;

        /// <summary>Test seam: the displays as (GDI name, width, height). Null
        /// in production.</summary>
        internal static Func<IReadOnlyList<(string Name, int Width, int Height)>> DisplaysSeam;

        private static IReadOnlyList<(string Name, int Width, int Height)> Displays()
        {
            if (DisplaysSeam != null) return DisplaysSeam();
            return System.Windows.Forms.Screen.AllScreens
                .Select(s => (s.DeviceName, s.Bounds.Width, s.Bounds.Height))
                .ToList();
        }

        /// <summary>The primary display first, then every display by its number,
        /// then <paramref name="saved"/> when it is not connected.</summary>
        internal static List<ScreenDisplayChoice> ListFor(string saved)
        {
            var s = Resources.Strings.Strings.Instance;
            var list = new List<ScreenDisplayChoice> { new(string.Empty, s.Pad_Lighting_ScreenDisplayPrimary) };
            var displays = Displays();
            foreach (var d in displays.OrderBy(d => NumberOf(d.Name).Length).ThenBy(d => NumberOf(d.Name), StringComparer.Ordinal))
            {
                // The saved spelling, as the box looks its line up by exact text.
                string id = string.Equals(d.Name, saved, StringComparison.OrdinalIgnoreCase) ? saved : d.Name;
                list.Add(new ScreenDisplayChoice(id, string.Format(s.Pad_Lighting_ScreenDisplayItem, NumberOf(d.Name), d.Width, d.Height)));
            }
            if (!string.IsNullOrEmpty(saved) && !displays.Any(d => string.Equals(d.Name, saved, StringComparison.OrdinalIgnoreCase)))
                list.Add(new ScreenDisplayChoice(saved, string.Format(s.Pad_Lighting_ScreenDisplayGone, NumberOf(saved))));
            return list;
        }

        private static string NumberOf(string name) => name.StartsWith(@"\\.\DISPLAY", StringComparison.OrdinalIgnoreCase)
            ? name.Substring(@"\\.\DISPLAY".Length)
            : name;
    }

    /// <summary>The part of a display Screen Color reads (#559). Saved as
    /// names, and new ones go at the end.</summary>
    public enum ScreenColorArea
    {
        WholeScreen = 0,
        TopLeft = 1,
        Top = 2,
        TopRight = 3,
        Left = 4,
        Center = 5,
        Right = 6,
        BottomLeft = 7,
        Bottom = 8,
        BottomRight = 9,
        Custom = 10,
    }

    /// <summary>How Screen Color turns an area into one color (#559).</summary>
    public enum ScreenColorMethod
    {
        /// <summary>The color most of the area has, weighed by how colorful it
        /// is.</summary>
        MostCommon = 0,
        /// <summary>The mean of the area.</summary>
        Average = 1,
    }

    /// <summary>Input-reactive overlay variant. Independent of the
    /// base <see cref="LightbarMode"/>: the overlay flashes the
    /// chosen color on top of whatever base mode the user picked,
    /// fading back to the base over the configured Hold + Decay
    /// window. Off disables the overlay entirely.</summary>
    public enum InputReactiveMode
    {
        Off = 0,
        /// <summary>Random hue rolled on each button press.</summary>
        Random = 1,
        /// <summary>Step through the configured lightbar palette
        /// on each button press.</summary>
        Cycle = 2,
        /// <summary>Flash one fixed color on each button press, taken from
        /// <see cref="DeviceSlotConfig.InputReactiveR"/> and friends. That is
        /// deliberately NOT the base LightbarRed/Green/Blue, so a user can
        /// layer a white flash over a blue Static base. This doc used to name
        /// the base RGB, contradicting both IsInputReactiveFixed's own doc and
        /// the consumer.</summary>
        Fixed = 3,
    }

    /// <summary>Audio-driven lightbar behavior. Issue #55 listed the
    /// threshold variant as primary and pulse-modulation as the
    /// alternative; PadForge ships both, plus two interpolation
    /// variants for the threshold path.</summary>
    public enum AudioLightbarMode
    {
        /// <summary>DSY-style brightness modulation: lightbar RGB =
        /// base color × audio peak. Pulses one color with audio.</summary>
        Pulse = 0,
        /// <summary>Three discrete colors with hard boundaries at the
        /// thresholds. Color snaps the moment the peak crosses.
        /// Issue #55 primary description.</summary>
        Thresholds = 1,
        /// <summary>Three colors, linearly interpolated across the peak
        /// range: 0 → Low, lowMid% → Mid, midHigh% → High. Above
        /// midHigh% stays at High. Smooth color transitions.</summary>
        Gradient = 2,
        /// <summary>Three discrete colors with a crossfade window
        /// around each threshold. Mostly the Thresholds behavior, but
        /// the boundary edges blend across <c>AudioCrossFadePercent</c>
        /// width to soften the snap.</summary>
        CrossFade = 3,
    }

    /// <summary>How firmly a virtual controller may hold a Logitech device's
    /// lighting while it lights it (#494), the Lighting group's Lighting
    /// Hold. Each step up takes one more thing from the device for as long
    /// as it is lit, for a device whose own behavior takes the color away
    /// at the step below. The number is the level a lighting claim carries
    /// (<see cref="PadForge.Common.Input.Peripherals.PeripheralOutputs.SetLighting"/>)
    /// and the place of the option in the group's picker, and the clipboard
    /// carries it, so a member is appended and never renumbered. The saved
    /// form is the name.</summary>
    public enum PeripheralClaimLevel
    {
        /// <summary>Colors alone, the default. The device keeps its own
        /// power saving, and the profile saved on it keeps running.</summary>
        Colors = 0,
        /// <summary>Its lighting power too: the device stops dimming and
        /// switching off its lights by itself.</summary>
        Power = 1,
        /// <summary>Its on-board memory mode off as well, so the profile
        /// saved on the device (its buttons, DPI and report rate) does not
        /// apply while it is lit.</summary>
        HostMode = 2,
    }

    /// <summary>Serializable mirror of <see cref="DeviceSlotConfig"/>.
    /// XML round-trip via SettingsService. Fields use XmlAttribute to
    /// keep the serialized form compact and aligned with the adjacent
    /// per-slot config records.</summary>
    public class DeviceSlotConfigData
    {
        [XmlAttribute] public int SlotIndex { get; set; }
        /// <summary>Per-device entry: InstanceGuid of the physical
        /// device this Lighting group config applies to. Empty
        /// (Guid.Empty serialized as "00000000-0000-0000-0000-000000000000")
        /// means a legacy slot-level entry — loader fans out to every
        /// mapped device on the slot.</summary>
        [XmlAttribute] public Guid DeviceGuid { get; set; }
        [XmlAttribute] public AdaptiveTriggerMode LeftTriggerMode { get; set; } = AdaptiveTriggerMode.Off;
        [XmlAttribute] public AdaptiveTriggerMode RightTriggerMode { get; set; } = AdaptiveTriggerMode.Off;
        [XmlAttribute] public byte LeftStartPosition { get; set; }
        [XmlAttribute] public byte LeftEndPosition { get; set; } = 255;
        [XmlAttribute] public byte LeftStrength { get; set; } = 200;
        [XmlAttribute] public byte LeftFrequency { get; set; } = 10;
        [XmlAttribute] public byte RightStartPosition { get; set; }
        [XmlAttribute] public byte RightEndPosition { get; set; } = 255;
        [XmlAttribute] public byte RightStrength { get; set; } = 200;
        [XmlAttribute] public byte RightFrequency { get; set; } = 10;
        [XmlAttribute] public byte LightbarRed { get; set; }
        [XmlAttribute] public byte LightbarGreen { get; set; }
        [XmlAttribute] public byte LightbarBlue { get; set; } = 0xFF;
        [XmlAttribute] public bool LightbarEnabled { get; set; }
        [XmlAttribute] public bool AudioPassthroughEnabled { get; set; }
        [XmlAttribute] public string AudioMirrorSourceId { get; set; } = string.Empty;
        // Synthetic touchpad pressure (#239). Defaults match the VM: off / 50.
        [XmlAttribute] public bool TouchpadSyntheticPressure { get; set; }
        [XmlAttribute] public int TouchpadSyntheticTouchPercent { get; set; } = 50;
        // Haptic mirror engage gate (#185). Defaults match the VM: Always / 500 ms.
        [XmlAttribute] public string AudioMirrorEngageMode { get; set; } = "Always";
        [XmlAttribute] public string AudioMirrorEngageDeviceGuid { get; set; } = string.Empty;
        [XmlAttribute] public string AudioMirrorEngageButton { get; set; } = string.Empty;
        [XmlAttribute] public int AudioMirrorEngageReleaseMs { get; set; } = 500;
        // High-tone filter (#202). Defaults match the VM: Off / 800 Hz.
        [XmlAttribute] public string AudioToneFilterMode { get; set; } = "Off";
        [XmlAttribute] public int AudioToneLimitHz { get; set; } = 800;
        // Audio DSP chain (#347). Defaults match the VM: no crossfeed, no EQ,
        // limiter on at 98 percent. A legacy config missing every attribute
        // therefore loads as the pre-feature behavior except that the
        // limiter is armed, which only ever removes clipping.
        [XmlAttribute] public int AudioCrossfeedLevel { get; set; }
        [XmlAttribute] public int AudioCrossfeedCutHz { get; set; } = 700;
        [XmlAttribute] public double AudioCrossfeedFeedDb { get; set; } = 4.5d;
        [XmlAttribute] public bool AudioEqEnabled { get; set; }
        [XmlAttribute] public string AudioEqBands { get; set; } = string.Empty;
        [XmlAttribute] public double AudioEqPreampDb { get; set; }
        [XmlAttribute] public bool AudioLimiterEnabled { get; set; } = true;
        [XmlAttribute] public int AudioLimiterCeiling { get; set; } = 98;
        // Persona haptics on the actuators (#271 item 1). Defaults match
        // the VM: off / 100%.
        [XmlAttribute] public bool AudioPersonaHapticsEnabled { get; set; }
        [XmlAttribute] public int AudioPersonaHapticsGain { get; set; } = 100;
        // #381: Triton PCM low-pass cutoff. Missing attribute on legacy
        // XML keeps the initializer, the 250 Hz default.
        [XmlAttribute] public int AudioTritonLowPassHz { get; set; } = 250;
        // Headphone jack hardware volume (0-100, default 100). Missing
        // attribute on legacy XML keeps the initializer, so old configs
        // load as full volume, the pre-feature effective behavior.
        [XmlAttribute] public int HeadphoneVolume { get; set; } = 100;

        /// <summary>#314. 48, the reference implementation's own default.</summary>
        [XmlAttribute] public int Ds5AudioBufferLength { get; set; } = PadForge.Common.Input.AudioPassthroughService.Ds5AudioBufferLengthDefault;
        [XmlAttribute] public AudioOutputPath AudioOutputPath { get; set; } = AudioOutputPath.Automatic;
        [XmlAttribute] public MicLedMode MicLedMode { get; set; } = MicLedMode.Off;
        [XmlAttribute] public string MicLedFollowDeviceId { get; set; } = string.Empty;
        [XmlAttribute] public PlayerLedMode PlayerLedMode { get; set; } = PlayerLedMode.Off;
        [XmlAttribute] public PlayerLedBrightness PlayerLedBrightness { get; set; } = PlayerLedBrightness.High;
        // Guide Button LED (#209). Defaults match the VM: DeviceDefault / 100,
        // so attribute-absent old saves load as "write nothing".
        [XmlAttribute] public GuideLedMode GuideLedMode { get; set; } = GuideLedMode.DeviceDefault;
        [XmlAttribute] public int GuideLedBrightness { get; set; } = 100;
        // Round-trip the legacy MicLightOn so old XML still loads. Mapped
        // to MicLedMode in the UI binding layer.
        [XmlAttribute] public bool MicLightOn { get; set; }

        // Audio-to-lightbar (Round 2)
        [XmlAttribute] public bool AudioLightbarEnabled { get; set; }
        [XmlAttribute] public double AudioLightbarSensitivity { get; set; } = 4.0;
        [XmlAttribute] public AudioLightbarMode AudioLightbarMode { get; set; } = AudioLightbarMode.Pulse;
        [XmlAttribute] public byte AudioLowR { get; set; } = 0x00;
        [XmlAttribute] public byte AudioLowG { get; set; } = 0xFF;
        [XmlAttribute] public byte AudioLowB { get; set; } = 0x00;
        [XmlAttribute] public byte AudioMidR { get; set; } = 0xFF;
        [XmlAttribute] public byte AudioMidG { get; set; } = 0xFF;
        [XmlAttribute] public byte AudioMidB { get; set; } = 0x00;
        [XmlAttribute] public byte AudioHighR { get; set; } = 0xFF;
        [XmlAttribute] public byte AudioHighG { get; set; } = 0x00;
        [XmlAttribute] public byte AudioHighB { get; set; } = 0x00;
        [XmlAttribute] public double AudioLowToMidPercent { get; set; } = 33;
        [XmlAttribute] public double AudioMidToHighPercent { get; set; } = 66;
        [XmlAttribute] public double AudioCrossFadePercent { get; set; } = 5.0;

        // Unified lightbar mode (v3.1.0+). When this is at the default
        // Off, SettingsService.ApplyDeviceSlotConfigs falls back to the
        // legacy LightbarEnabled / AudioLightbarEnabled / AudioLightbarMode
        // trio above to migrate old saves.
        [XmlAttribute] public LightbarMode LightbarMode { get; set; } = LightbarMode.Off;
        [XmlAttribute] public int LightbarPeriodMs { get; set; } = 3000;
        [XmlAttribute] public bool LightbarColorCycleSmooth { get; set; } = true;
        /// <summary>#494: off when absent, so a save from before the switch
        /// leaves every mouse and keyboard to its own software.</summary>
        [XmlAttribute] public bool PeripheralLightingEnabled { get; set; }
        /// <summary>#494: the lowest hold when absent, so a save from before
        /// the choice asks no device for more than its colors.</summary>
        [XmlAttribute] public PeripheralClaimLevel PeripheralClaimLevel { get; set; } = PeripheralClaimLevel.Colors;
        /// <summary>#557: the device's light colors per shift layer
        /// (KeyLightingSettings text). Empty when absent, so a save from
        /// before them colors no key.</summary>
        [XmlAttribute] public string KeyLighting { get; set; } = string.Empty;

        /// <summary>How many LEDs each strip of the device has (#557,
        /// StripCounts text). Empty when absent, so a save from before the
        /// setting loads as no count on any strip.</summary>
        [XmlAttribute] public string LedStripCounts { get; set; } = string.Empty;
        [XmlAttribute] public int LightbarRainbowBrightness { get; set; } = 100;
        // Screen Color (#559). A save from before it loads these defaults.
        [XmlAttribute] public string ScreenColorDisplay { get; set; } = string.Empty;
        [XmlAttribute] public ScreenColorArea ScreenColorArea { get; set; } = ScreenColorArea.WholeScreen;
        [XmlAttribute] public int ScreenColorLeft { get; set; } = 25;
        [XmlAttribute] public int ScreenColorTop { get; set; } = 25;
        [XmlAttribute] public int ScreenColorWidth { get; set; } = 50;
        [XmlAttribute] public int ScreenColorHeight { get; set; } = 50;
        [XmlAttribute] public ScreenColorMethod ScreenColorMethod { get; set; } = ScreenColorMethod.MostCommon;
        [XmlAttribute] public int ScreenColorSaturation { get; set; } = 100;
        [XmlAttribute] public int ScreenColorBrightness { get; set; } = 100;
        [XmlAttribute] public int ScreenColorSmoothing { get; set; } = 30;
        [XmlAttribute] public bool ScreenColorSpread { get; set; } = true;
        [XmlAttribute] public bool ApexFluxHybridEnabled { get; set; } = false;
        [XmlAttribute] public int ApexFluxHoldoverMs { get; set; } = (int)PadForge.Engine.ApexFlux.ApexFluxArbiterConfig.DefaultHoldoverGraceMs;
        [XmlAttribute] public bool ApexFluxManualMute { get; set; } = false;
        [XmlAttribute] public double ApexFluxTransientSensitivity { get; set; } = 2.5;
        [XmlAttribute] public int ApexFluxPullDeadzonePercent { get; set; } = 8;
        [XmlAttribute] public int ApexFluxMaxTriggerForcePercent { get; set; } = 85;
        [XmlAttribute] public int ApexFluxGripGainPercent { get; set; } = 75;
#if DEBUG
        [XmlAttribute] public bool ApexFluxTelemetryLogEnabled { get; set; } = true;
#else
        [XmlAttribute] public bool ApexFluxTelemetryLogEnabled { get; set; } = false;
#endif
        [XmlAttribute] public int ApexFluxOverlayOpacityPercent { get; set; } = 100;
        [XmlAttribute] public double ApexFluxOverlayDurationSeconds { get; set; } = 1.5;
        [XmlAttribute] public bool ApexFluxOverlayProfileCalEnabled { get; set; } = true;
        [XmlAttribute] public bool ApexFluxOverlayWeaponCalEnabled { get; set; } = true;
        [XmlAttribute] public bool ApexFluxOverlayLoadoutSwitchEnabled { get; set; } = true;
        [XmlAttribute] public bool ApexFluxLoadoutRumbleEnabled { get; set; } = true;
        [XmlAttribute] public bool ApexFluxOverlayWeaponSwapEnabled { get; set; } = true;
        [XmlAttribute] public bool ApexFluxAudioAssistInDualSense { get; set; } = false;
        [XmlAttribute] public bool ApexFluxAutoMatchCuratedGames { get; set; } = true;
        [XmlAttribute] public bool ApexFluxDynamicGameThemeEnabled { get; set; } = false;
        [XmlAttribute] public string ApexFluxDefaultPresetId { get; set; } = "genre:balanced";
        [XmlAttribute] public bool ApexFluxYieldToSpaceStation { get; set; } = false;
        [XmlAttribute] public string ApexFluxSelectedPresetId { get; set; } = "genre:balanced";
        [XmlAttribute] public string ApexFluxCalibrationHotkey { get; set; } = "Ctrl+Shift+F10";
        [XmlAttribute] public string ApexFluxWeaponCalibrationHotkey { get; set; } = "Ctrl+Shift+F12";
        [XmlAttribute] public string ApexFluxWeaponSkipHotkey { get; set; } = "Ctrl+Shift+F11";
        [XmlAttribute] public string ApexFluxLoadoutCycleHotkey { get; set; } = "";
        [XmlAttribute] public string ApexFluxLoadoutFav1Hotkey { get; set; } = "";
        [XmlAttribute] public string ApexFluxLoadoutFav2Hotkey { get; set; } = "";
        [XmlAttribute] public string ApexFluxLoadoutFav3Hotkey { get; set; } = "";
        [XmlAttribute] public string ApexFluxWeaponCycleHotkey { get; set; } = "";
        [XmlAttribute] public string ApexFluxNewLoadoutHotkey { get; set; } = "";
        [XmlAttribute] public string ApexFluxOverlayHubHotkey { get; set; } = "";
        [XmlAttribute] public string ApexFluxSwapRulesHotkey { get; set; } = "";
        [XmlAttribute] public bool ApexFluxCalibrationHotkeyIsHold { get; set; }
        [XmlAttribute] public bool ApexFluxWeaponCalibrationHotkeyIsHold { get; set; }
        [XmlAttribute] public bool ApexFluxWeaponSkipHotkeyIsHold { get; set; }
        [XmlAttribute] public bool ApexFluxLoadoutCycleHotkeyIsHold { get; set; }
        [XmlAttribute] public bool ApexFluxLoadoutFav1HotkeyIsHold { get; set; }
        [XmlAttribute] public bool ApexFluxLoadoutFav2HotkeyIsHold { get; set; }
        [XmlAttribute] public bool ApexFluxLoadoutFav3HotkeyIsHold { get; set; }
        [XmlAttribute] public bool ApexFluxWeaponCycleHotkeyIsHold { get; set; }
        [XmlAttribute] public bool ApexFluxNewLoadoutHotkeyIsHold { get; set; } = true;
        [XmlAttribute] public bool ApexFluxOverlayHubHotkeyIsHold { get; set; } = true;
        [XmlAttribute] public bool ApexFluxSwapRulesHotkeyIsHold { get; set; } = true;
        [XmlAttribute] public int ApexFluxShortcutHoldMs { get; set; } = 500;
        [XmlAttribute] public bool ApexFluxDefaultsSeeded { get; set; }
        [XmlAttribute] public bool ApexFluxSeenLoadoutManagerTip { get; set; }
        [XmlAttribute] public bool ApexFluxSeenSwapRulesTip { get; set; }
        [XmlAttribute] public string ApexFluxCustomLibraryFolders { get; set; } = string.Empty;
        [XmlAttribute] public PadForge.Engine.ApexFlux.ApexFluxTriggerEngineMode ApexFluxTriggerEngineMode { get; set; } = PadForge.Engine.ApexFlux.ApexFluxTriggerEngineMode.CombatAwareRamp;
        [XmlAttribute] public PadForge.Engine.ApexFlux.ApexFluxTriggerScheme ApexFluxTriggerScheme { get; set; } = PadForge.Engine.ApexFlux.ApexFluxTriggerScheme.Symmetric;
        [XmlAttribute] public PadForge.Engine.ApexFlux.ApexFluxSingleTriggerRole ApexFluxCustomLeftTriggerRole { get; set; } = PadForge.Engine.ApexFlux.ApexFluxSingleTriggerRole.LightAttack;
        [XmlAttribute] public PadForge.Engine.ApexFlux.ApexFluxSingleTriggerRole ApexFluxCustomRightTriggerRole { get; set; } = PadForge.Engine.ApexFlux.ApexFluxSingleTriggerRole.HeavyAttack;
        [XmlAttribute] public PadForge.Engine.ApexFlux.ApexFluxChargeRampSpeed ApexFluxChargeRampSpeed { get; set; } = PadForge.Engine.ApexFlux.ApexFluxChargeRampSpeed.Medium;
        [XmlAttribute] public bool Apex5Custom12ZoneEnabled { get; set; } = false;
        [XmlAttribute] public string Apex5Custom12ZoneLayout { get; set; } = string.Empty;
        [XmlAttribute] public int Apex5DockFastRetries { get; set; } = 12;
        [XmlAttribute] public byte LightbarBatteryLowR  { get; set; } = 0xFF;
        [XmlAttribute] public byte LightbarBatteryLowG  { get; set; } = 0x00;
        [XmlAttribute] public byte LightbarBatteryLowB  { get; set; } = 0x00;
        [XmlAttribute] public byte LightbarBatteryHighR { get; set; } = 0x00;
        [XmlAttribute] public byte LightbarBatteryHighG { get; set; } = 0xFF;
        [XmlAttribute] public byte LightbarBatteryHighB { get; set; } = 0x00;
        [XmlArray("LightbarPalette")]
        [XmlArrayItem("Color")]
        public LightbarPaletteEntryData[] LightbarPalette { get; set; }
        /// <summary>Dedicated palette for the InputReactive = Cycle overlay, separate from
        /// the ColorCycle palette above. Null on pre-split saves — load seeds it from
        /// <see cref="LightbarPalette"/> so existing setups keep their colors.</summary>
        [XmlArray("LightbarInputReactivePalette")]
        [XmlArrayItem("Color")]
        public LightbarPaletteEntryData[] LightbarInputReactivePalette { get; set; }
        [XmlAttribute] public int LightbarInputHoldMs { get; set; } = 0;
        [XmlAttribute] public int LightbarInputDecayMs { get; set; } = 600;
        [XmlAttribute] public bool LightbarInputRandomize { get; set; } = true;

        /// <summary>Input-reactive overlay variant (v3.2+). Independent
        /// of <see cref="LightbarMode"/> so users can layer a reactive
        /// flash over a static / animated base. Defaults to Off so
        /// older saves load with no behavior change.</summary>
        [XmlAttribute] public InputReactiveMode InputReactiveMode { get; set; } = InputReactiveMode.Off;

        /// <summary>Lighting schema revision (#191 follow-up). 0 = the
        /// save predates the PlayerNumber default, when Off doubled as
        /// "unset": the loader lifts Off to PlayerNumber for both
        /// LightbarMode and PlayerLedMode and still runs the v3.0
        /// LightbarEnabled / AudioLightbarEnabled fallback. 1 = the
        /// save wrote PlayerNumber-aware values: Off is a deliberate
        /// hard-off and every mode is taken literally. The enum
        /// defaults above stay at Off so attribute-absent old saves
        /// resolve through the same rev-0 path.</summary>
        [XmlAttribute] public int LightingRev { get; set; }

        /// <summary>Per-press flash color used by
        /// <see cref="InputReactiveMode.Fixed"/>. Kept separate from
        /// LightbarRed/Green/Blue so the base mode (Static / Breathing /
        /// etc.) and the reactive flash can each pick independent
        /// colors. Defaults to white.</summary>
        [XmlAttribute] public byte InputReactiveR { get; set; } = 0xFF;
        [XmlAttribute] public byte InputReactiveG { get; set; } = 0xFF;
        [XmlAttribute] public byte InputReactiveB { get; set; } = 0xFF;
    }

    /// <summary>Serializable mirror of <see cref="LightbarPaletteEntry"/>.
    /// Plain struct: three byte XmlAttributes per Color element.</summary>
    public class LightbarPaletteEntryData
    {
        [XmlAttribute] public byte R { get; set; }
        [XmlAttribute] public byte G { get; set; }
        [XmlAttribute] public byte B { get; set; }
    }
}
