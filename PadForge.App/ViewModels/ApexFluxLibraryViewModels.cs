using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PadForge.Engine.ApexFlux;

namespace PadForge.ViewModels
{
    public sealed class ApexFluxPresetMenuItem
    {
        public string Id { get; init; }
        public string DisplayName { get; init; }
        public bool IsHeader { get; init; }
        public bool IsSelectable => !IsHeader;

        public static IReadOnlyList<ApexFluxPresetMenuItem> BuildMenu()
        {
            var list = new List<ApexFluxPresetMenuItem>();
            list.Add(new ApexFluxPresetMenuItem { Id = "__hdr:genre", DisplayName = "── Genre Starter Presets ──", IsHeader = true });
            foreach (var p in ApexFluxPresets.GenreStarters)
                list.Add(new ApexFluxPresetMenuItem { Id = p.Id, DisplayName = p.DisplayName });

            list.Add(new ApexFluxPresetMenuItem { Id = "__hdr:curated", DisplayName = "── Curated Game Presets ──", IsHeader = true });
            foreach (var p in ApexFluxPresets.CuratedGames)
                list.Add(new ApexFluxPresetMenuItem { Id = p.Id, DisplayName = p.DisplayName });

            list.Add(new ApexFluxPresetMenuItem { Id = "__hdr:user", DisplayName = "── User Custom Profiles ──", IsHeader = true });
            list.Add(new ApexFluxPresetMenuItem { Id = ApexFluxCustomPresetStore.DefaultCustomId, DisplayName = "Custom / Manual Tuning" });
            foreach (var custom in ApexFluxCustomPresetStore.Default.GetAll())
            {
                if (string.Equals(custom.Id, ApexFluxCustomPresetStore.DefaultCustomId, StringComparison.OrdinalIgnoreCase))
                    continue;
                string label = string.IsNullOrWhiteSpace(custom.ExecutableHint)
                    ? custom.DisplayName
                    : $"{custom.DisplayName} ({Path.GetFileName(custom.ExecutableHint)})";
                list.Add(new ApexFluxPresetMenuItem { Id = custom.Id, DisplayName = label });
            }
            return list;
        }
    }

    public sealed class ApexFluxLibraryGameItem
    {
        public string DisplayName { get; init; }
        public string ExecutableName { get; init; }
        public string ExecutablePath { get; init; }
        public string PresetBadge { get; init; }
    }

    public sealed class ApexFluxLibraryFolderGroup
    {
        public string FolderHeader { get; init; }
        public string FullPath { get; init; }
        public IReadOnlyList<ApexFluxLibraryGameItem> Games { get; init; }
    }

    public sealed class ApexFluxLibraryStoreGroup
    {
        public string StoreHeader { get; init; }
        public IReadOnlyList<ApexFluxLibraryFolderGroup> Folders { get; init; }

        public static IReadOnlyList<ApexFluxLibraryStoreGroup> BuildFromScan(
            IReadOnlyList<DiscoveredGame> games,
            string customFoldersSemicolonSeparated)
        {
            var storeOrder = new[] { "Steam", "Epic Games", "User Libraries" };
            var byStore = new Dictionary<string, List<DiscoveredGame>>(StringComparer.OrdinalIgnoreCase);
            foreach (var g in games)
            {
                if (!byStore.TryGetValue(g.StoreSource, out var list))
                    byStore[g.StoreSource] = list = new List<DiscoveredGame>();
                list.Add(g);
            }

            // Ensure User Libraries shows configured folders even if currently empty.
            var userFolders = (customFoldersSemicolonSeparated ?? string.Empty)
                .Split(new[] { ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            var groups = new List<ApexFluxLibraryStoreGroup>();
            foreach (string store in storeOrder)
            {
                byStore.TryGetValue(store, out var storeGames);
                storeGames ??= new List<DiscoveredGame>();

                if (storeGames.Count == 0 && !(store == "User Libraries" && userFolders.Length > 0))
                    continue;

                var byFolder = new Dictionary<string, List<ApexFluxLibraryGameItem>>(StringComparer.OrdinalIgnoreCase);
                if (store == "User Libraries")
                {
                    foreach (string uf in userFolders)
                        if (!byFolder.ContainsKey(uf))
                            byFolder[uf] = new List<ApexFluxLibraryGameItem>();
                }

                foreach (var g in storeGames)
                {
                    string folderKey = string.IsNullOrWhiteSpace(g.LibraryFolder) ? store : g.LibraryFolder;
                    if (!byFolder.TryGetValue(folderKey, out var items))
                        byFolder[folderKey] = items = new List<ApexFluxLibraryGameItem>();

                    string badge = string.IsNullOrEmpty(g.MatchedPresetId)
                        ? string.Empty
                        : $" [{ApexFluxPresets.FindById(g.MatchedPresetId)?.DisplayName ?? g.MatchedPresetId}]";

                    items.Add(new ApexFluxLibraryGameItem
                    {
                        DisplayName = g.DisplayName,
                        ExecutableName = Path.GetFileName(g.ExecutablePath),
                        ExecutablePath = g.ExecutablePath,
                        PresetBadge = badge,
                    });
                }

                var folderGroups = new List<ApexFluxLibraryFolderGroup>();
                foreach (var kv in byFolder.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                {
                    string shortName = Path.GetFileName(kv.Key.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                    string label = string.IsNullOrEmpty(shortName) ? kv.Key : $"{shortName}  ({kv.Key})";
                    folderGroups.Add(new ApexFluxLibraryFolderGroup
                    {
                        FolderHeader = $"{label} — {kv.Value.Count} game{(kv.Value.Count == 1 ? "" : "s")}",
                        FullPath = kv.Key,
                        Games = kv.Value,
                    });
                }

                groups.Add(new ApexFluxLibraryStoreGroup
                {
                    StoreHeader = $"{store} ({storeGames.Count} game{(storeGames.Count == 1 ? "" : "s")})",
                    Folders = folderGroups,
                });
            }
            return groups;
        }
    }
}
