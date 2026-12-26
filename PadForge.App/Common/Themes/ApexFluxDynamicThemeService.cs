using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PadForge.Engine.ApexFlux;
using PadForge.SteamWorkshop.Cache;

namespace PadForge.Common.Themes
{
    /// <summary>
    /// Dynamically applies a running game's composed banner and 4-colour palette
    /// via <see cref="ThemeManager.SetGameLook(ThemeDefinition)"/>, cleanly falling back
    /// to the user's selected theme when no game is running or when disabled.
    /// Priority: User Custom Banner -> Cached Art -> Local Steam Library Cache -> Steam CDN.
    /// </summary>
    internal static class ApexFluxDynamicThemeService
    {
        private sealed class CachedPaletteMeta
        {
            public string PresetId { get; set; }
            public int SteamAppId { get; set; }
            public string GameName { get; set; }
            public string Background { get; set; }
            public string Accent { get; set; }
            public string Secondary { get; set; }
            public string Attention { get; set; }
        }

        // Known Steam AppIds + proper titles for curated / Epic / delisted titles (so Epic Rocket League etc. still resolve cleanly).
        private static readonly (int AppId, string Title, string[] Keys)[] s_knownGames =
        {
            (252950, "Rocket League", new[] { "game:rocket-league", "rocket league" }),
            (1091500, "Cyberpunk 2077", new[] { "game:cyberpunk-2077", "cyberpunk 2077" }),
            (2246340, "Monster Hunter Wilds", new[] { "game:monster-hunter-wilds", "monster hunter wilds" }),
            (3564740, "Where Winds Meet", new[] { "game:where-winds-meet", "where winds meet" }),
            (1030300, "Hollow Knight: Silksong", new[] { "game:silksong", "hollow knight: silksong" }),
            (3321460, "Crimson Desert", new[] { "game:crimson-desert", "crimson desert" }),
            (1245620, "ELDEN RING", new[] { "elden ring" }),
            (2358720, "Black Myth: Wukong", new[] { "black myth: wukong" }),
            (2215430, "Ghost of Tsushima", new[] { "ghost of tsushima" }),
            (2420110, "Horizon Forbidden West", new[] { "horizon forbidden west" }),
            (1817070, "Marvel's Spider-Man Remastered", new[] { "marvel's spider-man remastered" }),
            (1097150, "Fall Guys", new[] { "fall guys" }),
            (1293830, "Forza Horizon 4", new[] { "forza horizon 4" }),
            (50300, "Spec Ops: The Line", new[] { "spec ops: the line" }),
            (997070, "Marvel's Avengers", new[] { "marvel's avengers" }),
            (211420, "Dark Souls: Prepare to Die Edition", new[] { "dark souls: prepare to die" }),
        };

        internal static volatile bool DynamicThemeOptInActive;

        private static readonly object s_gate = new();
        private static int s_generation;
        private static CancellationTokenSource s_cts;
        private static string s_activePresetKey;
        private static volatile bool s_hasActiveTheme;

        private static string BaseFolder => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PadForge",
            "apexflux_banners");

        private static string CustomFolder => Path.Combine(BaseFolder, "custom");
        private static string CacheFolder => Path.Combine(BaseFolder, "cache");

        internal static bool TryResolveKnownSteamAppId(string presetId, string gameName, out int appId)
        {
            if (!string.IsNullOrWhiteSpace(presetId))
            {
                string pid = presetId.Trim();
                foreach (var entry in s_knownGames)
                    if (entry.Keys.Any(k => string.Equals(k, pid, StringComparison.OrdinalIgnoreCase)))
                    { appId = entry.AppId; return true; }
            }
            if (!string.IsNullOrWhiteSpace(gameName))
            {
                string clean = gameName.Trim();
                foreach (var entry in s_knownGames)
                {
                    if (string.Equals(entry.Title, clean, StringComparison.OrdinalIgnoreCase)
                        || entry.Keys.Any(k => !k.StartsWith("game:", StringComparison.OrdinalIgnoreCase)
                                            && clean.Contains(k, StringComparison.OrdinalIgnoreCase)))
                    {
                        appId = entry.AppId;
                        return true;
                    }
                }
            }
            appId = 0;
            return false;
        }

        internal static IReadOnlyList<(int AppId, string Name)> SearchKnownGames(string query)
        {
            if (string.IsNullOrWhiteSpace(query)) return Array.Empty<(int, string)>();
            string clean = query.Trim();
            var list = new List<(int AppId, string Name)>();

            if (int.TryParse(clean, out int directId) && directId > 0)
            {
                var known = s_knownGames.FirstOrDefault(g => g.AppId == directId);
                list.Add((directId, known.Title ?? $"Steam App {directId}"));
            }

            foreach (var g in s_knownGames)
            {
                if (g.Title.Contains(clean, StringComparison.OrdinalIgnoreCase)
                    || g.Keys.Any(k => !k.StartsWith("game:", StringComparison.OrdinalIgnoreCase)
                                    && k.Contains(clean, StringComparison.OrdinalIgnoreCase)))
                {
                    if (!list.Any(x => x.AppId == g.AppId))
                        list.Add((g.AppId, g.Title));
                }
            }
            return list;
        }

        private static string SanitizeFileKey(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "default";
            var invalid = Path.GetInvalidFileNameChars();
            char[] buf = raw.Trim().ToLowerInvariant().ToCharArray();
            for (int i = 0; i < buf.Length; i++)
            {
                if (Array.IndexOf(invalid, buf[i]) >= 0 || buf[i] == ':' || buf[i] == ' ' || buf[i] == '\\' || buf[i] == '/')
                    buf[i] = '_';
            }
            return new string(buf);
        }

        private static string GetCustomBannerSourcePath(string presetId)
            => Path.Combine(CustomFolder, SanitizeFileKey(presetId) + ".img");

        private static string GetCachePngPath(string key)
            => Path.Combine(CacheFolder, SanitizeFileKey(key) + ".png");

        private static string GetCacheMetaPath(string key)
            => Path.Combine(CacheFolder, SanitizeFileKey(key) + ".json");

        public static bool HasCustomBanner(string presetId)
        {
            if (string.IsNullOrWhiteSpace(presetId)) return false;
            try { return File.Exists(GetCustomBannerSourcePath(presetId)); }
            catch { return false; }
        }

        public static bool SetCustomBanner(string presetId, string sourceFilePath)
        {
            if (string.IsNullOrWhiteSpace(presetId) || string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
                return false;
            try
            {
                byte[] bytes = File.ReadAllBytes(sourceFilePath);
                if (ThemePicture.DecodeSource(bytes) == null) return false;
                Directory.CreateDirectory(CustomFolder);
                File.WriteAllBytes(GetCustomBannerSourcePath(presetId), bytes);

                // Invalidate cached composed art for this preset so next apply uses the new custom image.
                string cachePng = GetCachePngPath("preset_" + presetId);
                string cacheMeta = GetCacheMetaPath("preset_" + presetId);
                if (File.Exists(cachePng)) File.Delete(cachePng);
                if (File.Exists(cacheMeta)) File.Delete(cacheMeta);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static void ClearCustomBanner(string presetId)
        {
            if (string.IsNullOrWhiteSpace(presetId)) return;
            try
            {
                string src = GetCustomBannerSourcePath(presetId);
                if (File.Exists(src)) File.Delete(src);
                string cachePng = GetCachePngPath("preset_" + presetId);
                string cacheMeta = GetCacheMetaPath("preset_" + presetId);
                if (File.Exists(cachePng)) File.Delete(cachePng);
                if (File.Exists(cacheMeta)) File.Delete(cacheMeta);
            }
            catch { }
        }

        public static void ClearGameTheme()
        {
            lock (s_gate)
            {
                s_generation++;
                try { s_cts?.Cancel(); s_cts?.Dispose(); } catch { }
                s_cts = null;
                s_activePresetKey = null;
            }
            if (!s_hasActiveTheme) return;
            s_hasActiveTheme = false;

            var app = Application.Current;
            if (app == null || app.Dispatcher.HasShutdownStarted) return;
            if (app.Dispatcher.CheckAccess())
                ThemeManager.SetGameLook(null);
            else
                app.Dispatcher.BeginInvoke(() => ThemeManager.SetGameLook(null));
        }

        public static void ApplyForDetectedGame(
            string presetId,
            string gameName,
            int? steamAppId,
            bool enabled)
        {
            if (!enabled)
            {
                ClearGameTheme();
                return;
            }

            string key = $"{presetId}|{steamAppId?.ToString() ?? string.Empty}|{gameName}";
            int gen;
            CancellationToken ct;
            lock (s_gate)
            {
                if (s_hasActiveTheme && string.Equals(s_activePresetKey, key, StringComparison.OrdinalIgnoreCase))
                    return;
                s_activePresetKey = key;
                gen = ++s_generation;
                try { s_cts?.Cancel(); s_cts?.Dispose(); } catch { }
                s_cts = new CancellationTokenSource();
                ct = s_cts.Token;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    await ResolveAndApplyAsync(gen, presetId, gameName, steamAppId, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { }
                catch { }
            }, ct);
        }

        private static async Task ResolveAndApplyAsync(
            int gen,
            string presetId,
            string gameName,
            int? explicitAppId,
            CancellationToken ct)
        {
            if (ct.IsCancellationRequested || gen != s_generation) return;

            int appId = explicitAppId.GetValueOrDefault();
            if (appId <= 0 && TryResolveKnownSteamAppId(presetId, gameName, out int knownId))
                appId = knownId;

            // 1. User custom uploaded banner ALWAYS wins (no network needed)
            if (!string.IsNullOrWhiteSpace(presetId) && File.Exists(GetCustomBannerSourcePath(presetId)))
            {
                byte[] customBytes = File.ReadAllBytes(GetCustomBannerSourcePath(presetId));
                await ComposeAndApplyOnDispatcherAsync(gen, "custom_" + presetId, gameName ?? presetId, customBytes, null, appId, presetId, saveToCache: false, ct).ConfigureAwait(false);
                return;
            }

            // 2. Local composed cache hit (instant & works offline even for delisted/Epic games once fetched once)
            string cacheKey = !string.IsNullOrWhiteSpace(presetId) && !presetId.StartsWith("genre:", StringComparison.OrdinalIgnoreCase)
                ? "preset_" + presetId
                : (appId > 0 ? "app_" + appId : "name_" + (gameName ?? "game"));

            if (TryLoadCached(cacheKey, out byte[] cachedPng, out CachedPaletteMeta cachedMeta))
            {
                ApplyThemeOnDispatcher(gen, cachedMeta, cachedPng);
                return;
            }

            // 3. Resolve Steam AppId if still unknown via Steam store search (opt-in is already ON)
            SteamGameArt artClient = null;
            if (appId <= 0 && !string.IsNullOrWhiteSpace(gameName))
            {
                artClient = new SteamGameArt(() => true, new SteamWorkshopCache());
                var hits = await artClient.SearchAsync(gameName, ct).ConfigureAwait(false);
                if (hits != null && hits.Count > 0)
                {
                    var exact = hits.FirstOrDefault(h => string.Equals(h.Name, gameName, StringComparison.OrdinalIgnoreCase));
                    appId = exact.AppId > 0 ? exact.AppId : hits[0].AppId;
                }
            }
            if (ct.IsCancellationRequested || gen != s_generation) return;

            // 4. Local Steam disk cache (appcache/librarycache) before hitting network
            byte[] heroBytes = null;
            byte[] logoBytes = null;
            if (appId > 0)
                TryReadLocalSteamLibraryCache(appId, out heroBytes, out logoBytes);

            // 5. Fetch from Steam CDN if local disk cache didn't have the hero banner
            if (heroBytes == null && appId > 0)
            {
                artClient ??= new SteamGameArt(() => true, new SteamWorkshopCache());
                var (fetchedHero, fetchedLogo, _) = await artClient.FetchAsync(appId, ct).ConfigureAwait(false);
                heroBytes = fetchedHero;
                logoBytes ??= fetchedLogo;
            }
            if (ct.IsCancellationRequested || gen != s_generation) return;

            if (heroBytes == null)
            {
                // No banner available for this title -> cleanly fall back to user's base theme.
                var app = Application.Current;
                if (app != null && !app.Dispatcher.HasShutdownStarted)
                {
                    s_hasActiveTheme = false;
                    await app.Dispatcher.InvokeAsync(() =>
                    {
                        if (gen == s_generation) ThemeManager.SetGameLook(null);
                    });
                }
                return;
            }

            string displayTitle = !string.IsNullOrWhiteSpace(gameName)
                ? gameName
                : (ApexFluxPresets.FindById(presetId)?.DisplayName ?? "Game");
            await ComposeAndApplyOnDispatcherAsync(gen, cacheKey, displayTitle, heroBytes, logoBytes, appId, presetId, saveToCache: true, ct).ConfigureAwait(false);
        }

        private static async Task ComposeAndApplyOnDispatcherAsync(
            int gen,
            string cacheKey,
            string gameTitle,
            byte[] heroBytes,
            byte[] logoBytes,
            int appId,
            string presetId,
            bool saveToCache,
            CancellationToken ct)
        {
            var app = Application.Current;
            if (app == null || app.Dispatcher.HasShutdownStarted) return;

            await app.Dispatcher.InvokeAsync(() =>
            {
                if (ct.IsCancellationRequested || gen != s_generation) return;
                BitmapSource photo = ThemePicture.DecodeSource(heroBytes);
                if (photo == null) return;
                BitmapSource logo = logoBytes != null ? BoundedBitmap.FromBytes(logoBytes, 1280, 720, scaleUp: false) : null;

                var colors = ThemePalette.Suggest(photo, dark: true);
                BitmapSource composed = ThemePicture.Compose(photo, logo, colors.Background, dark: true, focus: 0.5);
                byte[] png = ThemePicture.EncodePng(composed);
                if (png == null || png.Length == 0) return;

                var meta = new CachedPaletteMeta
                {
                    PresetId = presetId ?? string.Empty,
                    SteamAppId = appId,
                    GameName = gameTitle ?? string.Empty,
                    Background = ThemeColor.Format(colors.Background),
                    Accent = ThemeColor.Format(colors.Accent),
                    Secondary = ThemeColor.Format(colors.Secondary),
                    Attention = ThemeColor.Format(colors.Attention),
                };

                if (saveToCache)
                    SaveToCache(cacheKey, meta, png);

                ApplyBuiltTheme(gen, meta, png);
            });
        }

        private static void ApplyThemeOnDispatcher(int gen, CachedPaletteMeta meta, byte[] png)
        {
            var app = Application.Current;
            if (app == null || app.Dispatcher.HasShutdownStarted) return;
            app.Dispatcher.BeginInvoke(() => ApplyBuiltTheme(gen, meta, png));
        }

        private static void ApplyBuiltTheme(int gen, CachedPaletteMeta meta, byte[] png)
        {
            if (gen != s_generation || meta == null) return;
            static Color? Shade(string text) => ThemeColor.TryParse(text, out Color parsed) ? parsed : null;
            var def = new ThemeDefinition
            {
                Kind = ThemeKind.GameLook,
                Id = ThemeManager.GamePrefix + SanitizeFileKey(!string.IsNullOrEmpty(meta.PresetId) ? meta.PresetId : meta.GameName),
                Name = meta.GameName ?? string.Empty,
                Dark = true,
                Background = Shade(meta.Background),
                Accent = Shade(meta.Accent),
                Secondary = Shade(meta.Secondary),
                Attention = Shade(meta.Attention),
                PictureBytes = png,
                PictureName = png != null ? "picture.png" : null,
                TileAt = GameLooks.TileAt,
            };
            s_hasActiveTheme = true;
            ThemeManager.SetGameLook(def);
        }

        private static bool TryLoadCached(string cacheKey, out byte[] png, out CachedPaletteMeta meta)
        {
            png = null;
            meta = null;
            try
            {
                string pngPath = GetCachePngPath(cacheKey);
                string metaPath = GetCacheMetaPath(cacheKey);
                if (!File.Exists(pngPath) || !File.Exists(metaPath)) return false;
                var info = new FileInfo(pngPath);
                if (info.Length == 0 || info.Length > ThemeFile.MaxPictureBytes) return false;
                meta = JsonSerializer.Deserialize<CachedPaletteMeta>(File.ReadAllText(metaPath));
                if (meta == null) return false;
                png = File.ReadAllBytes(pngPath);
                return png.Length > 0;
            }
            catch
            {
                png = null;
                meta = null;
                return false;
            }
        }

        private static void SaveToCache(string cacheKey, CachedPaletteMeta meta, byte[] png)
        {
            try
            {
                Directory.CreateDirectory(CacheFolder);
                File.WriteAllBytes(GetCachePngPath(cacheKey), png);
                File.WriteAllText(GetCacheMetaPath(cacheKey), JsonSerializer.Serialize(meta));
            }
            catch { }
        }

        private static void TryReadLocalSteamLibraryCache(int appId, out byte[] heroBytes, out byte[] logoBytes)
        {
            heroBytes = null;
            logoBytes = null;
            try
            {
                foreach (string root in GetSteamInstallRoots())
                {
                    string libCache = Path.Combine(root, "appcache", "librarycache");
                    if (!Directory.Exists(libCache)) continue;

                    // Classic flat layout: <appId>_library_hero.jpg / <appId>_header.jpg / <appId>_logo.png
                    string flatHero = Path.Combine(libCache, appId + "_library_hero.jpg");
                    string flatHeader = Path.Combine(libCache, appId + "_header.jpg");
                    string flatLogo = Path.Combine(libCache, appId + "_logo.png");
                    if (File.Exists(flatHero)) heroBytes = File.ReadAllBytes(flatHero);
                    else if (File.Exists(flatHeader)) heroBytes = File.ReadAllBytes(flatHeader);
                    if (File.Exists(flatLogo)) logoBytes = File.ReadAllBytes(flatLogo);
                    if (heroBytes != null) return;

                    // Modern Steam nested layout: librarycache/<appId>/library_hero.jpg or <appId>/<hash>/library_hero.jpg
                    string appDir = Path.Combine(libCache, appId.ToString());
                    if (Directory.Exists(appDir))
                    {
                        string heroMatch = Directory.EnumerateFiles(appDir, "library_hero.jpg", SearchOption.AllDirectories).FirstOrDefault()
                            ?? Directory.EnumerateFiles(appDir, "header.jpg", SearchOption.AllDirectories).FirstOrDefault();
                        string logoMatch = Directory.EnumerateFiles(appDir, "logo.png", SearchOption.AllDirectories).FirstOrDefault();
                        if (heroMatch != null) heroBytes = File.ReadAllBytes(heroMatch);
                        if (logoMatch != null) logoBytes = File.ReadAllBytes(logoMatch);
                        if (heroBytes != null) return;
                    }
                }
            }
            catch { }
        }

        private static IEnumerable<string> GetSteamInstallRoots()
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void TryReg(Microsoft.Win32.RegistryKey hive, string subKey, string valueName)
            {
                try
                {
                    using var k = hive.OpenSubKey(subKey);
                    string p = k?.GetValue(valueName) as string;
                    if (!string.IsNullOrWhiteSpace(p) && Directory.Exists(p))
                        seen.Add(p);
                }
                catch { }
            }
            TryReg(Microsoft.Win32.Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath");
            TryReg(Microsoft.Win32.Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath");
            TryReg(Microsoft.Win32.Registry.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath");

            foreach (string s in seen)
                yield return s;

            string pf86 = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam");
            if (Directory.Exists(pf86) && seen.Add(pf86)) yield return pf86;
            string pf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Steam");
            if (Directory.Exists(pf) && seen.Add(pf)) yield return pf;
        }
    }
}
