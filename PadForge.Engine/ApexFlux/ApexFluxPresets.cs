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
    /// Genre starter or per-game tuning preset for the ApexFlux hybrid engine.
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
        string[] TitleKeywords,
        string Notes)
    {
        public ApexFluxTriggerScheme RecommendedTriggerScheme => Genre switch
        {
            ApexFluxGenre.ActionRpgMelee => ApexFluxTriggerScheme.MeleeL2LightR2Heavy,
            ApexFluxGenre.FpsShooter => ApexFluxTriggerScheme.ShooterL2AimR2Fire,
            ApexFluxGenre.RacingSim => ApexFluxTriggerScheme.RacingL2BrakeR2Throttle,
            _ => ApexFluxTriggerScheme.Symmetric,
        };
    }

    public static class ApexFluxPresets
    {
        public static readonly IReadOnlyList<ApexFluxPreset> GenreStarters = new[]
        {
            new ApexFluxPreset(
                Id: "genre:balanced",
                DisplayName: "Balanced (Default)",
                IsGenreStarter: true,
                Genre: ApexFluxGenre.Balanced,
                DualSenseTier: DualSenseSupportTier.Unknown,
                RecommendedAudioAssist: true,
                TransientSensitivity: 3.0,
                PullDeadzonePercent: 8,
                MaxTriggerForcePercent: 85,
                GripGainPercent: 75,
                HoldoverMs: 2000,
                ExecutableHints: Array.Empty<string>(),
                TitleKeywords: Array.Empty<string>(),
                Notes: "General-purpose starting point with Hybrid Audio Assist enabled by default."),

            new ApexFluxPreset(
                Id: "genre:action-rpg",
                DisplayName: "Action RPG / Melee",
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
                TitleKeywords: new[] { "souls", "elden", "sekiro", "wukong", "lies of p", "nioh", "monster hunter", "devil may cry", "ninja gaiden", "god of war", "ghost of", "witcher", "dragon", "assassin" },
                Notes: "Higher transient sensitivity to catch crisp light-weapon slashes, parries, and combos."),

            new ApexFluxPreset(
                Id: "genre:fps",
                DisplayName: "FPS / Shooter",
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
                TitleKeywords: new[] { "doom", "halo", "call of duty", "battlefield", "borderlands", "metro", "bioshock", "wolfenstein", "far cry", "resident evil", "helldivers", "warframe", "destiny", "apex", "titanfall", "sniper" },
                Notes: "Low pull deadzone for crisp semi-auto/recoil shots while rejecting background ambience."),

            new ApexFluxPreset(
                Id: "genre:platformer-2d",
                DisplayName: "2D Platformer / Metroidvania",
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
                TitleKeywords: new[] { "hollow knight", "ori and the", "celeste", "dead cells", "blasphemous", "nine sols", "metroid", "cuphead", "hades", "castlevania", "prince of persia" },
                Notes: "Snappy light-hit rumble with gentler trigger force for fast dash/parry inputs."),

            new ApexFluxPreset(
                Id: "genre:racing",
                DisplayName: "Racing / Sim",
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
                TitleKeywords: new[] { "forza", "f1 ", "assetto", "dirt", "rally", "gran turismo", "need for speed", "motorsport", "wreckfest", "beamng", "iracing", "grid" },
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
                TitleKeywords: new[] { "where winds meet", "yysls" },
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
                TitleKeywords: new[] { "cyberpunk 2077", "cyberpunk2077" },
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
                TitleKeywords: new[] { "monster hunter wilds", "monsterhunterwilds", "mhwilds" },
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
                TitleKeywords: new[] { "silksong" },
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
                TitleKeywords: new[] { "phantom blade zero", "phantombladezero", "pbzero" },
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
                TitleKeywords: new[] { "crimson desert", "crimsondesert" },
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
                ExecutableHints: new[] { "007FirstLight.exe", "FirstLight.exe", "Project007.exe" },
                TitleKeywords: new[] { "007 first light", "first light", "project 007", "007firstlight" },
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
                TitleKeywords: new[] { "onimusha" },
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
        /// 3-tier curated game matcher (zero memory hooks):
        /// 1. Store manifest display name (highest accuracy even for generic Win64-Shipping binaries)
        /// 2. Game install folder name
        /// 3. Executable filename hints
        /// </summary>
        public static bool TryMatchGame(string displayName, string folderName, string exePathOrName, out ApexFluxPreset preset)
        {
            preset = null;

            // Tier 1: Store app manifest DisplayName
            if (TryMatchByTitle(displayName, out preset)) return true;

            // Tier 2: Game folder name
            if (TryMatchByTitle(folderName, out preset)) return true;

            // Tier 3: Executable basename hints (and full path folder fallback)
            if (TryMatchExecutable(exePathOrName, out preset)) return true;

            if (!string.IsNullOrWhiteSpace(exePathOrName))
            {
                string dir = Path.GetDirectoryName(exePathOrName);
                if (!string.IsNullOrEmpty(dir) && TryMatchByTitle(dir, out preset))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Matches a foreground executable path or filename against curated game presets.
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

        /// <summary>
        /// Resolves the best fallback Genre Starter preset from a game's title/folder/exe,
        /// defaulting to <see cref="ApexFluxGenre.Balanced"/> (with Hybrid Audio Assist ON).
        /// </summary>
        public static ApexFluxPreset InferGenrePreset(string displayName, string folderName, string exePathOrName, int? steamAppId = null)
        {
            if (ApexFluxGenreLookupService.Default.TryGetCachedGenre(displayName, steamAppId, out var cachedGenre)
                && cachedGenre != ApexFluxGenre.Balanced)
            {
                return ForGenre(cachedGenre);
            }

            string combined = $"{displayName} {folderName} {Path.GetFileNameWithoutExtension(exePathOrName ?? string.Empty)}".ToLowerInvariant();
            if (!string.IsNullOrWhiteSpace(combined))
            {
                for (int i = 1; i < GenreStarters.Count; i++)
                {
                    var kw = GenreStarters[i].TitleKeywords;
                    for (int k = 0; k < kw.Length; k++)
                    {
                        if (combined.Contains(kw[k], StringComparison.Ordinal))
                            return GenreStarters[i];
                    }
                }
            }
            return ForGenre(ApexFluxGenre.Balanced);
        }

        /// <summary>
        /// Returns default built-in base weapon template IDs when creating a new loadout in-game
        /// for the given preset or genre. Returns empty for RacingSim profiles.
        /// </summary>
        public static string[] GetDefaultLoadoutBaseTemplateIds(string presetId, ApexFluxGenre genre)
        {
            if (string.Equals(presetId, "game:where-winds-meet", StringComparison.OrdinalIgnoreCase)
                || string.Equals(presetId, "game:crimson-desert", StringComparison.OrdinalIgnoreCase))
            {
                return new[] { "base-lw", "base-hw" };
            }

            return genre switch
            {
                ApexFluxGenre.RacingSim => Array.Empty<string>(),
                ApexFluxGenre.ActionRpgMelee => new[] { "base-lw", "base-hw" },
                ApexFluxGenre.FpsShooter => new[] { "base-rifle", "base-pistol" },
                ApexFluxGenre.Platformer2D => new[] { "base-lw", "base-skills" },
                _ => new[] { "base-lw", "base-bow" },
            };
        }

        private static bool TryMatchByTitle(string text, out ApexFluxPreset preset)
        {
            preset = null;
            if (string.IsNullOrWhiteSpace(text)) return false;
            string norm = text.ToLowerInvariant().Replace('_', ' ').Replace('-', ' ');
            for (int i = 0; i < CuratedGames.Count; i++)
            {
                var kw = CuratedGames[i].TitleKeywords;
                for (int k = 0; k < kw.Length; k++)
                {
                    if (norm.Contains(kw[k], StringComparison.Ordinal))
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
