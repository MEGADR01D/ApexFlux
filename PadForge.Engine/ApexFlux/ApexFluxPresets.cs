using System;
using System.Collections.Generic;
using System.IO;

namespace PadForge.Engine.ApexFlux
{
    public enum ApexFluxGenre
    {
        Balanced,
        ActionRpgMelee,
        FpsShooter,
        Platformer2D,
        RacingSim,
    }

    public enum DualSenseSupportTier
    {
        Unknown,
        None,
        Partial,
        Full,
    }

    /// <summary>
    /// Starter genre preset or curated game preset for the ApexFlux Hybrid Engine (Phase 5).
    /// Provides offline DualSense support metadata (auto-toggling Hybrid Audio Assist) and
    /// read-only executable filename hints (zero memory hooks).
    /// </summary>
    public sealed record ApexFluxPreset(
        string Id,
        string DisplayName,
        bool IsGenreStarter,
        ApexFluxGenre Genre,
        DualSenseSupportTier DualSenseTier,
        bool RecommendedAudioAssist,
        double TransientSensitivity,
        int PullDeadzonePercent,
        int MaxTriggerForcePercent,
        int GripGainPercent,
        int HoldoverMs,
        string[] ExecutableHints,
        string Notes);

    public static class ApexFluxPresets
    {
        public static readonly IReadOnlyList<ApexFluxPreset> GenreStarters = new[]
        {
            new ApexFluxPreset(
                Id: "genre:balanced",
                DisplayName: "Genre: Balanced (Default)",
                IsGenreStarter: true,
                Genre: ApexFluxGenre.Balanced,
                DualSenseTier: DualSenseSupportTier.Unknown,
                RecommendedAudioAssist: false,
                TransientSensitivity: 3.0,
                PullDeadzonePercent: 8,
                MaxTriggerForcePercent: 85,
                GripGainPercent: 75,
                HoldoverMs: 2000,
                ExecutableHints: Array.Empty<string>(),
                Notes: "General-purpose starting point for most games."),

            new ApexFluxPreset(
                Id: "genre:action-rpg",
                DisplayName: "Genre: Action RPG / Melee",
                IsGenreStarter: true,
                Genre: ApexFluxGenre.ActionRpgMelee,
                DualSenseTier: DualSenseSupportTier.Partial,
                RecommendedAudioAssist: true,
                TransientSensitivity: 4.5,
                PullDeadzonePercent: 8,
                MaxTriggerForcePercent: 95,
                GripGainPercent: 80,
                HoldoverMs: 2000,
                ExecutableHints: Array.Empty<string>(),
                Notes: "Higher transient sensitivity to catch crisp light-weapon slashes, parries, and combos."),

            new ApexFluxPreset(
                Id: "genre:fps",
                DisplayName: "Genre: FPS / Shooter",
                IsGenreStarter: true,
                Genre: ApexFluxGenre.FpsShooter,
                DualSenseTier: DualSenseSupportTier.Unknown,
                RecommendedAudioAssist: false,
                TransientSensitivity: 3.2,
                PullDeadzonePercent: 6,
                MaxTriggerForcePercent: 95,
                GripGainPercent: 75,
                HoldoverMs: 1800,
                ExecutableHints: Array.Empty<string>(),
                Notes: "Low pull deadzone for crisp semi-auto/recoil shots while rejecting background ambience."),

            new ApexFluxPreset(
                Id: "genre:platformer-2d",
                DisplayName: "Genre: 2D Platformer / Metroidvania",
                IsGenreStarter: true,
                Genre: ApexFluxGenre.Platformer2D,
                DualSenseTier: DualSenseSupportTier.None,
                RecommendedAudioAssist: true,
                TransientSensitivity: 4.2,
                PullDeadzonePercent: 10,
                MaxTriggerForcePercent: 70,
                GripGainPercent: 65,
                HoldoverMs: 1500,
                ExecutableHints: Array.Empty<string>(),
                Notes: "Snappy light-hit rumble with gentler trigger force for fast dash/parry inputs."),

            new ApexFluxPreset(
                Id: "genre:racing",
                DisplayName: "Genre: Racing / Sim",
                IsGenreStarter: true,
                Genre: ApexFluxGenre.RacingSim,
                DualSenseTier: DualSenseSupportTier.Unknown,
                RecommendedAudioAssist: false,
                TransientSensitivity: 2.4,
                PullDeadzonePercent: 4,
                MaxTriggerForcePercent: 100,
                GripGainPercent: 85,
                HoldoverMs: 2200,
                ExecutableHints: Array.Empty<string>(),
                Notes: "Lower sensitivity so continuous engine drone stays calm while curbs, gear shifts, and impacts punch through."),
        };

        public static readonly IReadOnlyList<ApexFluxPreset> CuratedGames = new[]
        {
            new ApexFluxPreset(
                Id: "game:where-winds-meet",
                DisplayName: "Where Winds Meet",
                IsGenreStarter: false,
                Genre: ApexFluxGenre.ActionRpgMelee,
                DualSenseTier: DualSenseSupportTier.Partial,
                RecommendedAudioAssist: true,
                TransientSensitivity: 4.5,
                PullDeadzonePercent: 8,
                MaxTriggerForcePercent: 100,
                GripGainPercent: 75,
                HoldoverMs: 2000,
                ExecutableHints: new[] { "wwm.exe", "WhereWindsMeet.exe", "YYSLS.exe" },
                Notes: "Native DualSense bow triggers + Hybrid Audio Assist fills quiet sword/melee gaps."),

            new ApexFluxPreset(
                Id: "game:cyberpunk-2077",
                DisplayName: "Cyberpunk 2077",
                IsGenreStarter: false,
                Genre: ApexFluxGenre.FpsShooter,
                DualSenseTier: DualSenseSupportTier.Full,
                RecommendedAudioAssist: false,
                TransientSensitivity: 3.2,
                PullDeadzonePercent: 6,
                MaxTriggerForcePercent: 95,
                GripGainPercent: 75,
                HoldoverMs: 1800,
                ExecutableHints: new[] { "Cyberpunk2077.exe" },
                Notes: "Strong native PC DualSense adaptive triggers; audio fallback stays dormant unless native goes silent."),

            new ApexFluxPreset(
                Id: "game:monster-hunter-wilds",
                DisplayName: "Monster Hunter Wilds",
                IsGenreStarter: false,
                Genre: ApexFluxGenre.ActionRpgMelee,
                DualSenseTier: DualSenseSupportTier.Full,
                RecommendedAudioAssist: true,
                TransientSensitivity: 4.0,
                PullDeadzonePercent: 8,
                MaxTriggerForcePercent: 95,
                GripGainPercent: 80,
                HoldoverMs: 2000,
                ExecutableHints: new[] { "MonsterHunterWilds.exe", "MHWilds.exe" },
                Notes: "Native DualSense support with optional Audio Assist for lighter weapon hits."),

            new ApexFluxPreset(
                Id: "game:silksong",
                DisplayName: "Hollow Knight: Silksong",
                IsGenreStarter: false,
                Genre: ApexFluxGenre.Platformer2D,
                DualSenseTier: DualSenseSupportTier.None,
                RecommendedAudioAssist: true,
                TransientSensitivity: 4.5,
                PullDeadzonePercent: 10,
                MaxTriggerForcePercent: 70,
                GripGainPercent: 70,
                HoldoverMs: 1500,
                ExecutableHints: new[] { "Hollow Knight Silksong.exe", "Silksong.exe" },
                Notes: "Pure audio-gated haptics tuned for crisp needle strikes, parries, and boss slams."),

            new ApexFluxPreset(
                Id: "game:phantom-blade-zero",
                DisplayName: "Phantom Blade Zero",
                IsGenreStarter: false,
                Genre: ApexFluxGenre.ActionRpgMelee,
                DualSenseTier: DualSenseSupportTier.Partial,
                RecommendedAudioAssist: true,
                TransientSensitivity: 4.4,
                PullDeadzonePercent: 8,
                MaxTriggerForcePercent: 95,
                GripGainPercent: 80,
                HoldoverMs: 2000,
                ExecutableHints: new[] { "PhantomBladeZero.exe", "PBZero-Win64-Shipping.exe", "SGame-Win64-Shipping.exe" },
                Notes: "Fast kung-fu blade combos with Hybrid Audio Assist; also supports Yield to Space Station if desired."),

            new ApexFluxPreset(
                Id: "game:crimson-desert",
                DisplayName: "Crimson Desert",
                IsGenreStarter: false,
                Genre: ApexFluxGenre.ActionRpgMelee,
                DualSenseTier: DualSenseSupportTier.Partial,
                RecommendedAudioAssist: true,
                TransientSensitivity: 4.2,
                PullDeadzonePercent: 8,
                MaxTriggerForcePercent: 95,
                GripGainPercent: 80,
                HoldoverMs: 2000,
                ExecutableHints: new[] { "CrimsonDesert.exe", "CrimsonDesert64.exe" },
                Notes: "Heavy melee & archery hybrid tuned for open-world combat."),

            new ApexFluxPreset(
                Id: "game:007-first-light",
                DisplayName: "007 First Light",
                IsGenreStarter: false,
                Genre: ApexFluxGenre.FpsShooter,
                DualSenseTier: DualSenseSupportTier.Partial,
                RecommendedAudioAssist: true,
                TransientSensitivity: 3.4,
                PullDeadzonePercent: 6,
                MaxTriggerForcePercent: 95,
                GripGainPercent: 75,
                HoldoverMs: 1800,
                ExecutableHints: new[] { "007FirstLight.exe", "Project007.exe" },
                Notes: "Action-espionage gunplay & gadgets with crisp trigger pull response."),

            new ApexFluxPreset(
                Id: "game:onimusha",
                DisplayName: "Onimusha: Way of the Sword",
                IsGenreStarter: false,
                Genre: ApexFluxGenre.ActionRpgMelee,
                DualSenseTier: DualSenseSupportTier.Partial,
                RecommendedAudioAssist: true,
                TransientSensitivity: 4.5,
                PullDeadzonePercent: 8,
                MaxTriggerForcePercent: 95,
                GripGainPercent: 80,
                HoldoverMs: 2000,
                ExecutableHints: new[] { "Onimusha.exe", "OnimushaWotS.exe" },
                Notes: "High-sensitivity melee tuning for Issen counter-slashes and sword clashes."),
        };

        private static readonly IReadOnlyList<ApexFluxPreset> s_all = BuildAll();

        public static IReadOnlyList<ApexFluxPreset> All => s_all;

        private static IReadOnlyList<ApexFluxPreset> BuildAll()
        {
            var list = new List<ApexFluxPreset>(GenreStarters.Count + CuratedGames.Count);
            list.AddRange(GenreStarters);
            list.AddRange(CuratedGames);
            return list;
        }

        public static ApexFluxPreset FindById(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            for (int i = 0; i < s_all.Count; i++)
            {
                if (string.Equals(s_all[i].Id, id, StringComparison.OrdinalIgnoreCase))
                    return s_all[i];
            }
            return null;
        }

        public static ApexFluxPreset ForGenre(ApexFluxGenre genre)
        {
            for (int i = 0; i < GenreStarters.Count; i++)
                if (GenreStarters[i].Genre == genre) return GenreStarters[i];
            return GenreStarters[0];
        }

        /// <summary>
        /// Matches a foreground executable path or filename against curated game presets
        /// (case-insensitive basename match, zero memory inspection).
        /// </summary>
        public static bool TryMatchExecutable(string exePathOrName, out ApexFluxPreset preset)
        {
            preset = null;
            if (string.IsNullOrWhiteSpace(exePathOrName)) return false;
            string name = Path.GetFileName(exePathOrName);
            if (string.IsNullOrEmpty(name)) return false;

            for (int i = 0; i < CuratedGames.Count; i++)
            {
                var hints = CuratedGames[i].ExecutableHints;
                for (int h = 0; h < hints.Length; h++)
                {
                    if (string.Equals(name, hints[h], StringComparison.OrdinalIgnoreCase))
                    {
                        preset = CuratedGames[i];
                        return true;
                    }
                }
            }
            return false;
        }
    }
}
