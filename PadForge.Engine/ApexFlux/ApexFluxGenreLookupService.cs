using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace PadForge.Engine.ApexFlux
{
    public sealed record CachedGenreEntry(
        string Key,
        int? SteamAppId,
        ApexFluxGenre Genre,
        string RawGenres,
        string UpdatedUtc);

    /// <summary>
    /// Background Steam Store genre lookup with permanent local JSON cache.
    /// Uses Steam's public Store API (no API key required): direct <c>appdetails</c> for
    /// Steam AppIDs, and <c>storesearch</c> + <c>appdetails</c> for Epic, GOG, and custom folders.
    /// </summary>
    public sealed class ApexFluxGenreLookupService
    {
        private static readonly JsonSerializerOptions s_jsonOptions = new() { WriteIndented = true };
        private static readonly Lazy<HttpClient> s_http = new(CreateHttpClient);

        private readonly object _gate = new();
        private readonly string _cachePath;
        private readonly ConcurrentDictionary<string, CachedGenreEntry> _cache = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentQueue<(string DisplayName, int? SteamAppId)> _queue = new();
        private readonly ConcurrentDictionary<string, byte> _inFlight = new(StringComparer.OrdinalIgnoreCase);
        private bool _loaded;
        private int _workerRunning;

        public static ApexFluxGenreLookupService Default { get; } = new(
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PadForge",
                "apexflux_genres.json"));

        public ApexFluxGenreLookupService(string cachePath)
        {
            _cachePath = cachePath;
        }

        private static HttpClient CreateHttpClient()
        {
            var client = PadForge.Engine.Common.OutboundNetworkGate.NewHttpClient();
            client.Timeout = TimeSpan.FromSeconds(6);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("ApexFlux/1.0");
            return client;
        }

        public bool TryGetCachedGenre(string displayName, int? steamAppId, out ApexFluxGenre genre)
        {
            EnsureLoaded();
            if (steamAppId.HasValue && steamAppId.Value > 0
                && _cache.TryGetValue("appid:" + steamAppId.Value, out var byId))
            {
                genre = byId.Genre;
                return true;
            }
            if (!string.IsNullOrWhiteSpace(displayName)
                && _cache.TryGetValue(displayName.Trim(), out var byName))
            {
                genre = byName.Genre;
                return true;
            }
            genre = ApexFluxGenre.Balanced;
            return false;
        }

        public void EnqueueGames(IEnumerable<DiscoveredGame> games)
        {
            if (games == null) return;
            EnsureLoaded();

            bool anyQueued = false;
            foreach (var g in games)
            {
                if (string.IsNullOrWhiteSpace(g.DisplayName)) continue;
                if (TryGetCachedGenre(g.DisplayName, g.SteamAppId, out _)) continue;
                string key = g.SteamAppId.HasValue && g.SteamAppId.Value > 0
                    ? "appid:" + g.SteamAppId.Value
                    : g.DisplayName.Trim();
                if (_inFlight.TryAdd(key, 0))
                {
                    _queue.Enqueue((g.DisplayName.Trim(), g.SteamAppId));
                    anyQueued = true;
                }
            }

            if (anyQueued && Interlocked.CompareExchange(ref _workerRunning, 1, 0) == 0)
                _ = Task.Run(ProcessQueueAsync);
        }

        /// <summary>Maps Steam Store genre strings into an <see cref="ApexFluxGenre"/>.</summary>
        public static ApexFluxGenre MapSteamGenres(IEnumerable<string> genres, string displayName = null)
        {
            var set = new HashSet<string>(
                (genres ?? Array.Empty<string>()).Where(s => !string.IsNullOrWhiteSpace(s)),
                StringComparer.OrdinalIgnoreCase);

            if (set.Contains("Racing")) return ApexFluxGenre.RacingSim;

            string lowerName = (displayName ?? string.Empty).ToLowerInvariant();
            if (lowerName.Contains("shooter") || lowerName.Contains("fps") || lowerName.Contains("sniper")
                || lowerName.Contains("doom") || lowerName.Contains("halo") || lowerName.Contains("call of duty")
                || lowerName.Contains("battlefield") || lowerName.Contains("cyberpunk") || lowerName.Contains("007"))
                return ApexFluxGenre.FpsShooter;

            if (set.Contains("RPG") && set.Contains("Action"))
                return ApexFluxGenre.ActionRpgMelee;
            if (set.Contains("RPG"))
                return ApexFluxGenre.ActionRpgMelee;
            if (set.Contains("Indie") && (set.Contains("Adventure") || set.Contains("Action")))
            {
                if (lowerName.Contains("knight") || lowerName.Contains("ori") || lowerName.Contains("celeste")
                    || lowerName.Contains("sols") || lowerName.Contains("cells") || lowerName.Contains("metroid"))
                    return ApexFluxGenre.Platformer2D;
            }
            if (set.Contains("Simulation") && !set.Contains("Action"))
                return ApexFluxGenre.RacingSim;

            return ApexFluxGenre.Balanced;
        }

        private async Task ProcessQueueAsync()
        {
            bool dirty = false;
            try
            {
                while (_queue.TryDequeue(out var item))
                {
                    try
                    {
                        int? appId = item.SteamAppId;
                        if (!appId.HasValue || appId.Value <= 0)
                            appId = await ResolveSteamAppIdByNameAsync(item.DisplayName).ConfigureAwait(false);

                        if (appId.HasValue && appId.Value > 0)
                        {
                            var genres = await FetchSteamGenresAsync(appId.Value).ConfigureAwait(false);
                            if (genres != null && genres.Count > 0)
                            {
                                var mapped = MapSteamGenres(genres, item.DisplayName);
                                string raw = string.Join(", ", genres);
                                string now = DateTime.UtcNow.ToString("O");
                                _cache["appid:" + appId.Value] = new CachedGenreEntry("appid:" + appId.Value, appId, mapped, raw, now);
                                _cache[item.DisplayName] = new CachedGenreEntry(item.DisplayName, appId, mapped, raw, now);
                                dirty = true;
                            }
                        }
                    }
                    catch
                    {
                        // Network/rate-limit failures are non-fatal; offline keyword fallback stays active.
                    }

                    await Task.Delay(300).ConfigureAwait(false);
                }

                if (dirty) SaveCache();
            }
            finally
            {
                Interlocked.Exchange(ref _workerRunning, 0);
            }
        }

        private static async Task<int?> ResolveSteamAppIdByNameAsync(string displayName)
        {
            string url = $"https://store.steampowered.com/api/storesearch/?term={Uri.EscapeDataString(displayName)}&l=english&cc=US";
            using var resp = await s_http.Value.GetAsync(url).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            using var stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream).ConfigureAwait(false);
            if (!doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
                return null;
            foreach (var el in items.EnumerateArray())
            {
                if (el.TryGetProperty("id", out var idProp) && idProp.TryGetInt32(out int id) && id > 0)
                    return id;
            }
            return null;
        }

        private static async Task<List<string>> FetchSteamGenresAsync(int appId)
        {
            string url = $"https://store.steampowered.com/api/appdetails?appids={appId}&filters=genres";
            using var resp = await s_http.Value.GetAsync(url).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            using var stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream).ConfigureAwait(false);
            if (!doc.RootElement.TryGetProperty(appId.ToString(), out var appNode)) return null;
            if (!appNode.TryGetProperty("success", out var ok) || !ok.GetBoolean()) return null;
            if (!appNode.TryGetProperty("data", out var data)) return null;
            if (!data.TryGetProperty("genres", out var genresEl) || genresEl.ValueKind != JsonValueKind.Array) return null;

            var list = new List<string>();
            foreach (var g in genresEl.EnumerateArray())
            {
                if (g.TryGetProperty("description", out var desc))
                {
                    string s = desc.GetString();
                    if (!string.IsNullOrWhiteSpace(s)) list.Add(s);
                }
            }
            return list;
        }

        private void EnsureLoaded()
        {
            if (_loaded) return;
            lock (_gate)
            {
                if (_loaded) return;
                _loaded = true;
                try
                {
                    if (File.Exists(_cachePath))
                    {
                        var list = JsonSerializer.Deserialize<List<CachedGenreEntry>>(File.ReadAllText(_cachePath));
                        if (list != null)
                        {
                            foreach (var e in list)
                            {
                                if (!string.IsNullOrWhiteSpace(e?.Key))
                                    _cache[e.Key] = e;
                            }
                        }
                    }
                }
                catch { }
            }
        }

        private void SaveCache()
        {
            lock (_gate)
            {
                try
                {
                    string dir = Path.GetDirectoryName(_cachePath);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    File.WriteAllText(_cachePath, JsonSerializer.Serialize(_cache.Values.ToList(), s_jsonOptions));
                }
                catch { }
            }
        }
    }
}
