using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PadForge.Engine.ApexFlux
{
    public sealed record DiscoveredGame(
        string DisplayName,
        string ExecutablePath,
        string StoreSource,
        string MatchedPresetId);

    /// <summary>
    /// Read-only multi-store &amp; custom-folder game executable scanner (Phase 5).
    /// Supports Steam (<c>libraryfolders.vdf</c> + <c>appmanifest_*.acf</c>),
    /// Epic Games Store (<c>Manifests/*.item</c>), and user-defined library folders
    /// (GOG, Xbox, standalone installs). Never injects DLLs or reads process memory.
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
        };

        /// <summary>
        /// Scans Steam, Epic Games Store, and optional semicolon-separated user folders.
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
                        ScanCustomRootFolder(dir, "Custom Folder", results, seenExe);
                }
            }

            results.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));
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
        public static bool TryParseEpicManifestJson(string json, out string displayName, out string fullExePath)
        {
            displayName = null;
            fullExePath = null;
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
                fullExePath = Path.Combine(loc.Trim(), exe.Trim().Replace('/', Path.DirectorySeparatorChar));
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

        private static void TryScanSteam(List<DiscoveredGame> results, HashSet<string> seenExe)
        {
            var candidateVdfs = new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam", "steamapps", "libraryfolders.vdf"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Steam", "steamapps", "libraryfolders.vdf"),
                @"D:\Steam\steamapps\libraryfolders.vdf",
                @"D:\SteamLibrary\steamapps\libraryfolders.vdf",
            };

            var libraryRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string vdf in candidateVdfs)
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
                        string installDir = Path.Combine(steamApps, "common", dirM.Groups[1].Value.Trim());
                        if (!Directory.Exists(installDir)) continue;

                        string exe = PickBestGameExecutable(installDir);
                        if (exe != null)
                            AddIfNew(gameName, exe, "Steam", results, seenExe);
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
                    if (TryParseEpicManifestJson(File.ReadAllText(file), out string name, out string exe)
                        && File.Exists(exe))
                    {
                        AddIfNew(name, exe, "Epic Games", results, seenExe);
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

            // Check if rootFolder itself directly contains a game exe.
            string directExe = PickBestGameExecutable(rootFolder, maxDepth: 0);
            if (directExe != null)
                AddIfNew(Path.GetFileName(rootFolder), directExe, storeSource, results, seenExe);

            IEnumerable<string> subDirs;
            try { subDirs = Directory.EnumerateDirectories(rootFolder); }
            catch { return; }

            foreach (string sub in subDirs)
            {
                string exe = PickBestGameExecutable(sub, maxDepth: 2);
                if (exe != null)
                    AddIfNew(Path.GetFileName(sub), exe, storeSource, results, seenExe);
            }
        }

        /// <summary>
        /// Selects the most likely main game executable inside <paramref name="gameDir"/>
        /// (prefers curated preset hints first, then largest non-utility .exe within depth limit).
        /// </summary>
        public static string PickBestGameExecutable(string gameDir, int maxDepth = 2)
        {
            string bestExe = null;
            long bestSize = -1;

            void Walk(string dir, int depth)
            {
                IEnumerable<string> files;
                try { files = Directory.EnumerateFiles(dir, "*.exe"); }
                catch { return; }

                foreach (string f in files)
                {
                    string name = Path.GetFileName(f);
                    if (IsIgnoredUtilityExecutable(name)) continue;

                    // Immediate match if it matches a curated game preset hint.
                    if (ApexFluxPresets.TryMatchExecutable(name, out _))
                    {
                        bestExe = f;
                        bestSize = long.MaxValue;
                        return;
                    }

                    try
                    {
                        long len = new FileInfo(f).Length;
                        if (len > bestSize)
                        {
                            bestSize = len;
                            bestExe = f;
                        }
                    }
                    catch { }
                }

                if (depth >= maxDepth || bestSize == long.MaxValue) return;
                IEnumerable<string> subs;
                try { subs = Directory.EnumerateDirectories(dir); }
                catch { return; }
                foreach (string s in subs)
                {
                    Walk(s, depth + 1);
                    if (bestSize == long.MaxValue) return;
                }
            }

            Walk(gameDir, 0);
            return bestExe;
        }

        private static void AddIfNew(
            string displayName,
            string exePath,
            string storeSource,
            List<DiscoveredGame> results,
            HashSet<string> seenExe)
        {
            if (string.IsNullOrWhiteSpace(exePath) || !seenExe.Add(exePath)) return;
            string matchedPresetId = ApexFluxPresets.TryMatchExecutable(exePath, out var preset)
                ? preset.Id
                : null;
            results.Add(new DiscoveredGame(displayName, exePath, storeSource, matchedPresetId));
        }
    }
}
