using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace PadForge.Engine.ApexFlux
{
    public sealed record DiscoveredGame(
        string DisplayName,
        string ExecutablePath,
        string StoreSource,
        string LibraryFolder,
        string MatchedPresetId,
        int? SteamAppId = null);

    /// <summary>
    /// Scans Steam (<c>libraryfolders.vdf</c> and <c>appmanifest_*.acf</c>), Epic Games
    /// (<c>Manifests/*.item</c>), and user-added folders for installed game executables.
    /// Read-only filesystem and registry checks only.
    /// </summary>
    public static class ApexFluxGameLibraryScanner
    {
        private static readonly Regex s_vdfPathRegex = new(
            "\"path\"\\s+\"([^\"]+)\"",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex s_acfNameRegex = new(
            "\"name\"\\s+\"([^\"]+)\"",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex s_acfInstallDirRegex = new(
            "\"installdir\"\\s+\"([^\"]+)\"",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly string[] s_ignoredExePrefixes =
        {
            "unins", "setup", "vcredist", "vc_redist", "dxsetup", "ueprereq",
            "unitycrashhandler", "crashreport", "crashhandler", "eac_", "easyanticheat",
            "battleye", "beclient", "beservice", "redist", "dotnet", "ndp", "physx",
            "directx", "openal", "uninstall", "updater", "patcher", "bootstrapper",
            "vbsp", "vvis", "vrad", "hammer", "hlmv", "scarab", "lumafly",
        };

        private static readonly HashSet<string> s_ignoredFolderNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "content", "assets", "mods", "mod", "logs", "saves", "savegames",
            "movies", "videos", "shaders", "shadercache", "localization", "locales",
            "textures", "audio", "sound", "sounds", "music", "redist", "_commonredist",
            "directx", "vcredist", "dotnet", "support", "crashpad", "sdk", "workshop",
            "node_modules", "__pycache__", ".git",
        };

        private static readonly ConcurrentDictionary<string, DiscoveredGame> s_scannedByExe =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Looks up a previously scanned game by its running executable path.</summary>
        public static bool TryLookupScannedGame(string exePath, out DiscoveredGame game)
        {
            game = null;
            if (string.IsNullOrWhiteSpace(exePath)) return false;
            return s_scannedByExe.TryGetValue(exePath, out game);
        }

        /// <summary>
        /// Scans Steam, Epic Games Store, and optional semicolon-separated user folders,
        /// refreshing the live runtime lookup cache.
        /// </summary>
        public static IReadOnlyList<DiscoveredGame> ScanAll(string customFoldersSemicolonSeparated = null)
        {
            var results = new List<DiscoveredGame>();
            var seenExe = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            TryScanSteam(results, seenExe);
            TryScanEpic(results, seenExe);

            if (!string.IsNullOrWhiteSpace(customFoldersSemicolonSeparated))
            {
                var dirs = customFoldersSemicolonSeparated.Split(
                    new[] { ';', '\r', '\n' },
                    StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                foreach (string dir in dirs)
                {
                    if (Directory.Exists(dir))
                        ScanCustomRootFolder(dir, "User Libraries", results, seenExe);
                }
            }

            results.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));

            s_scannedByExe.Clear();
            foreach (var g in results)
                s_scannedByExe[g.ExecutablePath] = g;

            // Populate cached Steam Store genres asynchronously in the background.
            ApexFluxGenreLookupService.Default.EnqueueGames(results);

            return results;
        }

        /// <summary>Parses Steam <c>libraryfolders.vdf</c> text and returns normalized library root paths.</summary>
        public static IReadOnlyList<string> ParseSteamLibraryPaths(string vdfText)
        {
            var paths = new List<string>();
            if (string.IsNullOrWhiteSpace(vdfText)) return paths;

            foreach (Match m in s_vdfPathRegex.Matches(vdfText))
            {
                string raw = m.Groups[1].Value.Replace("\\\\", "\\").Trim();
                if (!string.IsNullOrEmpty(raw))
                    paths.Add(raw);
            }
            return paths;
        }

        /// <summary>Parses a single Epic Games Launcher <c>.item</c> JSON manifest.</summary>
        public static bool TryParseEpicManifestJson(string json, out string displayName, out string fullExePath, out string installLocation)
        {
            displayName = null;
            fullExePath = null;
            installLocation = null;
            if (string.IsNullOrWhiteSpace(json)) return false;

            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (!root.TryGetProperty("DisplayName", out var nameEl)
                    || !root.TryGetProperty("InstallLocation", out var locEl)
                    || !root.TryGetProperty("LaunchExecutable", out var exeEl))
                    return false;

                string name = nameEl.GetString();
                string loc = locEl.GetString();
                string exe = exeEl.GetString();
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(loc) || string.IsNullOrWhiteSpace(exe))
                    return false;

                displayName = name.Trim();
                installLocation = loc.Trim();
                fullExePath = Path.Combine(installLocation, exe.Trim().Replace('/', Path.DirectorySeparatorChar));
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static bool IsIgnoredUtilityExecutable(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return true;
            string lower = Path.GetFileNameWithoutExtension(fileName).ToLowerInvariant();
            for (int i = 0; i < s_ignoredExePrefixes.Length; i++)
            {
                if (lower.StartsWith(s_ignoredExePrefixes[i], StringComparison.Ordinal)
                    || lower.Contains("crashhandler", StringComparison.Ordinal)
                    || lower.Contains("crashreport", StringComparison.Ordinal)
                    || lower.Contains("unins", StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        private static IEnumerable<string> GetCandidateSteamVdfs()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Registry lookup first: finds Steam installed on ANY custom drive/path.
            TryAddRegistrySteamVdf(Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath", set);
            TryAddRegistrySteamVdf(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", set);
            TryAddRegistrySteamVdf(Registry.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath", set);

            set.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam", "steamapps", "libraryfolders.vdf"));
            set.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Steam", "steamapps", "libraryfolders.vdf"));
            set.Add(@"D:\Steam\steamapps\libraryfolders.vdf");
            set.Add(@"D:\SteamLibrary\steamapps\libraryfolders.vdf");
            return set;
        }

        private static void TryAddRegistrySteamVdf(RegistryKey hive, string subKey, string valueName, HashSet<string> set)
        {
            try
            {
                using var key = hive.OpenSubKey(subKey);
                if (key?.GetValue(valueName) is string steamRoot && !string.IsNullOrWhiteSpace(steamRoot))
                {
                    string normalized = steamRoot.Replace('/', Path.DirectorySeparatorChar).Trim();
                    set.Add(Path.Combine(normalized, "steamapps", "libraryfolders.vdf"));
                }
            }
            catch { }
        }

        private static void TryScanSteam(List<DiscoveredGame> results, HashSet<string> seenExe)
        {
            var libraryRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string vdf in GetCandidateSteamVdfs())
            {
                if (!File.Exists(vdf)) continue;
                try
                {
                    foreach (string p in ParseSteamLibraryPaths(File.ReadAllText(vdf)))
                        libraryRoots.Add(p);
                }
                catch { }
            }

            foreach (string root in libraryRoots)
            {
                string steamApps = Path.Combine(root, "steamapps");
                if (!Directory.Exists(steamApps)) continue;
                IEnumerable<string> manifests;
                try { manifests = Directory.EnumerateFiles(steamApps, "appmanifest_*.acf"); }
                catch { continue; }

                foreach (string acf in manifests)
                {
                    try
                    {
                        string text = File.ReadAllText(acf);
                        var nameM = s_acfNameRegex.Match(text);
                        var dirM = s_acfInstallDirRegex.Match(text);
                        if (!nameM.Success || !dirM.Success) continue;

                        string gameName = nameM.Groups[1].Value.Trim();
                        string installDirName = dirM.Groups[1].Value.Trim();
                        string installDir = Path.Combine(steamApps, "common", installDirName);
                        if (!Directory.Exists(installDir)) continue;

                        int? steamAppId = null;
                        string acfFile = Path.GetFileNameWithoutExtension(acf);
                        if (acfFile != null && acfFile.StartsWith("appmanifest_", StringComparison.OrdinalIgnoreCase)
                            && int.TryParse(acfFile.Substring("appmanifest_".Length), out int parsedId) && parsedId > 0)
                        {
                            steamAppId = parsedId;
                        }

                        string exe = PickBestGameExecutable(installDir);
                        if (exe != null)
                            AddIfNew(gameName, installDirName, exe, "Steam", root, results, seenExe, steamAppId);
                    }
                    catch { }
                }
            }
        }

        private static void TryScanEpic(List<DiscoveredGame> results, HashSet<string> seenExe)
        {
            string manifestDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "Epic", "EpicGamesLauncher", "Data", "Manifests");
            if (!Directory.Exists(manifestDir)) return;

            IEnumerable<string> items;
            try { items = Directory.EnumerateFiles(manifestDir, "*.item"); }
            catch { return; }

            foreach (string file in items)
            {
                try
                {
                    if (TryParseEpicManifestJson(File.ReadAllText(file), out string name, out string exe, out string installLoc)
                        && File.Exists(exe))
                    {
                        string parentFolder = Path.GetDirectoryName(installLoc) ?? installLoc;
                        string folderName = Path.GetFileName(installLoc.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                        AddIfNew(name, folderName, exe, "Epic Games", parentFolder, results, seenExe);
                    }
                }
                catch { }
            }
        }

        /// <summary>Scans a user-defined games folder (each immediate subfolder treated as a game).</summary>
        public static void ScanCustomRootFolder(
            string rootFolder,
            string storeSource,
            List<DiscoveredGame> results,
            HashSet<string> seenExe)
        {
            if (string.IsNullOrWhiteSpace(rootFolder) || !Directory.Exists(rootFolder)) return;

            string rootLabel = Path.GetFileName(rootFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrEmpty(rootLabel)) rootLabel = rootFolder;

            string directExe = PickBestGameExecutable(rootFolder, maxDepth: 0);
            if (directExe != null)
                AddIfNew(rootLabel, rootLabel, directExe, storeSource, rootFolder, results, seenExe);

            IEnumerable<string> subDirs;
            try { subDirs = Directory.EnumerateDirectories(rootFolder); }
            catch { return; }

            foreach (string sub in subDirs)
            {
                string gameFolderName = Path.GetFileName(sub);
                string exe = PickBestGameExecutable(sub, maxDepth: 6);
                if (exe != null)
                    AddIfNew(gameFolderName, gameFolderName, exe, storeSource, rootFolder, results, seenExe);
            }
        }

        /// <summary>
        /// Selects the most likely main game executable inside <paramref name="gameDir"/>
        /// (walks up to <paramref name="maxDepth"/> skipping asset/mod/redist folders; prefers
        /// curated preset hints first, then game-name-matching / root-level binaries, then largest .exe).
        /// </summary>
        public static string PickBestGameExecutable(string gameDir, int maxDepth = 6)
        {
            string bestExe = null;
            long bestScore = -1;
            string folderNorm = NormalizeAlphaNum(Path.GetFileName(
                gameDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));

            void Walk(string dir, int depth)
            {
                IEnumerable<string> files;
                try { files = Directory.EnumerateFiles(dir, "*.exe"); }
                catch { return; }

                foreach (string f in files)
                {
                    string name = Path.GetFileName(f);
                    if (IsIgnoredUtilityExecutable(name)) continue;

                    if (ApexFluxPresets.TryMatchExecutable(name, out _))
                    {
                        bestExe = f;
                        bestScore = long.MaxValue;
                        return;
                    }

                    try
                    {
                        long len = new FileInfo(f).Length;
                        long score = len;
                        string exeNorm = NormalizeAlphaNum(Path.GetFileNameWithoutExtension(name));
                        if (!string.IsNullOrEmpty(folderNorm) && !string.IsNullOrEmpty(exeNorm)
                            && (exeNorm.Equals(folderNorm, StringComparison.Ordinal)
                                || folderNorm.Contains(exeNorm, StringComparison.Ordinal)
                                || exeNorm.Contains(folderNorm, StringComparison.Ordinal)))
                        {
                            score += 500_000_000L; // Strong preference for executable matching game folder name
                        }
                        if (depth == 0)
                            score += 100_000_000L; // Prefer root-level game executable over nested helper tools

                        if (score > bestScore)
                        {
                            bestScore = score;
                            bestExe = f;
                        }
                    }
                    catch { }
                }

                if (depth >= maxDepth || bestScore == long.MaxValue) return;
                IEnumerable<string> subs;
                try { subs = Directory.EnumerateDirectories(dir); }
                catch { return; }
                foreach (string s in subs)
                {
                    string subName = Path.GetFileName(s);
                    if (s_ignoredFolderNames.Contains(subName)) continue;
                    Walk(s, depth + 1);
                    if (bestScore == long.MaxValue) return;
                }
            }

            Walk(gameDir, 0);
            return bestExe;
        }

        private static string NormalizeAlphaNum(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            Span<char> buf = stackalloc char[text.Length];
            int n = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (char.IsLetterOrDigit(c))
                    buf[n++] = char.ToLowerInvariant(c);
            }
            return new string(buf.Slice(0, n));
        }

        private static void AddIfNew(
            string displayName,
            string folderName,
            string exePath,
            string storeSource,
            string libraryFolder,
            List<DiscoveredGame> results,
            HashSet<string> seenExe,
            int? steamAppId = null)
        {
            if (string.IsNullOrWhiteSpace(exePath) || !seenExe.Add(exePath)) return;
            string matchedPresetId = ApexFluxPresets.TryMatchGame(displayName, folderName, exePath, out var preset)
                ? preset.Id
                : null;
            results.Add(new DiscoveredGame(displayName, exePath, storeSource, libraryFolder ?? string.Empty, matchedPresetId, steamAppId));
        }
    }
}
