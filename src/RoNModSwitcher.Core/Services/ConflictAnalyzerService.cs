using System.Collections.Concurrent;
using RoNModSwitcher.Core.Models;

namespace RoNModSwitcher.Core.Services;

public sealed class ConflictAnalyzerService
{
    public const int MaxSamplePathsPerPair = 100;

    private readonly record struct PakCacheKey(string FullPath, long FileSize, long LastWriteTimeUtcTicks);

    private readonly ConcurrentDictionary<PakCacheKey, PakReadResult> _indexCache = new();

    public int CachedFileCount => _indexCache.Count;

    public (ConflictReport Report, ConflictSummary Summary, IReadOnlyDictionary<string, int> PerModConflictCounts, IReadOnlyDictionary<string, IReadOnlyList<ModCategory>> PerModCategories) Analyze(ModScanSummary? scanSummary)
    {
        if (scanSummary is null)
        {
            var emptyReport = new ConflictReport();
            var emptySummary = new ConflictSummary();
            return (
                emptyReport,
                emptySummary,
                new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase),
                new Dictionary<string, IReadOnlyList<ModCategory>>(StringComparer.OrdinalIgnoreCase));
        }

        var activeUnits = scanSummary.Mods
            .Where(m => m.Bucket == ModBucket.ActivePaks)
            .Concat(scanSummary.ModIoEntries.Where(m => m.Bucket == ModBucket.ModIoPaksActive))
            .ToList();

        var assetOwners = new Dictionary<string, List<ModUnit>>(StringComparer.OrdinalIgnoreCase);
        var perModCategories = new Dictionary<string, IReadOnlyList<ModCategory>>(StringComparer.OrdinalIgnoreCase);
        var unreadable = new List<UnreadablePakEntry>();

        foreach (var unit in activeUnits)
        {
            var indexFiles = GetIndexableFilesForUnit(unit);
            if (indexFiles.Count == 0)
            {
                perModCategories[unit.Id] = new[] { ModCategory.Unknown };
                continue;
            }

            var unitAssets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var rawPathsForClassifier = new List<string>();
            foreach (var file in indexFiles)
            {
                var readResult = ReadWithCache(file);
                if (readResult.Status != PakReadStatus.Parsed)
                {
                    unreadable.Add(new UnreadablePakEntry
                    {
                        ModId = unit.Id,
                        ModName = unit.DisplayName,
                        FileName = Path.GetFileName(file),
                        Status = readResult.Status.ToString().ToLowerInvariant()
                    });
                    continue;
                }

                foreach (var rawPath in readResult.NormalizedPaths)
                {
                    rawPathsForClassifier.Add(rawPath);
                    var assetKey = NormalizeLogicalAssetKey(rawPath);
                    if (!string.IsNullOrEmpty(assetKey))
                    {
                        unitAssets.Add(assetKey);
                    }
                }
            }

            perModCategories[unit.Id] = ModCategoryClassifier.Classify(rawPathsForClassifier);

            foreach (var asset in unitAssets)
            {
                if (!assetOwners.TryGetValue(asset, out var list))
                {
                    list = new List<ModUnit>(2);
                    assetOwners[asset] = list;
                }
                list.Add(unit);
            }
        }

        // Also classify disabled/stashed mods so category filters work identically when mods are off
        var inactiveUnits = scanSummary.Mods
            .Where(m => m.Bucket != ModBucket.ActivePaks)
            .Concat(scanSummary.ModIoEntries.Where(m => m.Bucket != ModBucket.ModIoPaksActive));

        foreach (var unit in inactiveUnits)
        {
            if (perModCategories.ContainsKey(unit.Id)) continue;
            var indexFiles = GetIndexableFilesForUnit(unit);
            if (indexFiles.Count == 0)
            {
                perModCategories[unit.Id] = new[] { ModCategory.Unknown };
                continue;
            }

            var rawPathsForClassifier = new List<string>();
            foreach (var file in indexFiles)
            {
                var readResult = ReadWithCache(file);
                if (readResult.Status == PakReadStatus.Parsed)
                {
                    rawPathsForClassifier.AddRange(readResult.NormalizedPaths);
                }
            }

            perModCategories[unit.Id] = ModCategoryClassifier.Classify(rawPathsForClassifier);
        }

        var pairAssets = new Dictionary<(string WinnerId, string OverriddenId), (ModUnit Winner, ModUnit Overridden, List<string> Paths)>();
        var perModCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int overlappingAssets = 0;

        foreach (var (assetPath, owners) in assetOwners)
        {
            if (owners.Count < 2)
            {
                continue;
            }

            overlappingAssets++;
            owners.Sort(CompareModPriorityDescending);
            var winner = owners[0];

            for (int i = 1; i < owners.Count; i++)
            {
                var overridden = owners[i];
                var pairKey = (winner.Id, overridden.Id);
                if (!pairAssets.TryGetValue(pairKey, out var entry))
                {
                    entry = (winner, overridden, new List<string>());
                    pairAssets[pairKey] = entry;
                }
                entry.Paths.Add(assetPath);
            }
        }

        var conflictItems = new List<ModConflictItem>(pairAssets.Count);
        var conflictingModIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var criticalConflictingModIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var modsWithUmap = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (assetPath, owners) in assetOwners)
        {
            if (assetPath.EndsWith(".umap", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var owner in owners)
                    modsWithUmap.Add(owner.Id);
            }
        }
        int lowSeverityPairs = 0;

        foreach (var (_, entry) in pairAssets)
        {
            entry.Paths.Sort(StringComparer.OrdinalIgnoreCase);
            conflictingModIds.Add(entry.Winner.Id);
            conflictingModIds.Add(entry.Overridden.Id);

            var severity = ClassifyConflictSeverity(entry.Winner, entry.Overridden, entry.Paths, perModCategories, modsWithUmap);
            if (severity == ConflictSeverity.High)
            {
                criticalConflictingModIds.Add(entry.Winner.Id);
                criticalConflictingModIds.Add(entry.Overridden.Id);
                perModCounts[entry.Winner.Id] = perModCounts.GetValueOrDefault(entry.Winner.Id) + 1;
                perModCounts[entry.Overridden.Id] = perModCounts.GetValueOrDefault(entry.Overridden.Id) + 1;
            }
            else
            {
                lowSeverityPairs++;
            }

            conflictItems.Add(new ModConflictItem
            {
                Winner = ToModRef(entry.Winner),
                Overridden = ToModRef(entry.Overridden),
                TotalOverlappingFiles = entry.Paths.Count,
                Severity = severity,
                SampleOverlappingPaths = entry.Paths.Take(MaxSamplePathsPerPair).ToList()
            });
        }

        conflictItems = conflictItems
            .OrderByDescending(c => c.Severity == ConflictSeverity.High)
            .ThenByDescending(c => c.TotalOverlappingFiles)
            .ThenBy(c => c.Winner.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var report = new ConflictReport
        {
            TotalConflictPairs = conflictItems.Count,
            TotalOverlappingAssets = overlappingAssets,
            Conflicts = conflictItems,
            UnreadableFiles = unreadable
        };

        var summary = new ConflictSummary
        {
            TotalConflictPairs = conflictItems.Count,
            TotalOverlappingAssets = overlappingAssets,
            ConflictingModIds = conflictingModIds.OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToList(),
            CriticalConflictingModIds = criticalConflictingModIds.OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToList(),
            HighSeverityPairCount = conflictItems.Count - lowSeverityPairs,
            LowSeverityPairCount = lowSeverityPairs,
            UnreadableFilesCount = unreadable.Count,
            EncryptedFilesCount = unreadable.Count(u => string.Equals(u.Status, "encrypted", StringComparison.OrdinalIgnoreCase))
        };

        return (report, summary, perModCounts, perModCategories);
    }

    private PakReadResult ReadWithCache(string filePath)
    {
        try
        {
            var fi = new FileInfo(filePath);
            if (!fi.Exists)
            {
                return new PakReadResult(PakReadStatus.Corrupt, Array.Empty<string>());
            }

            var key = new PakCacheKey(fi.FullName, fi.Length, fi.LastWriteTimeUtc.Ticks);
            return _indexCache.GetOrAdd(key, static k => PakIndexReader.ReadIndex(k.FullPath));
        }
        catch
        {
            return new PakReadResult(PakReadStatus.Corrupt, Array.Empty<string>());
        }
    }

    private static List<string> GetIndexableFilesForUnit(ModUnit unit)
    {
        var files = new List<string>();
        foreach (var f in unit.Files)
        {
            var ext = Path.GetExtension(f);
            if (ext.Equals(".pak", StringComparison.OrdinalIgnoreCase) ||
                ext.Equals(".utoc", StringComparison.OrdinalIgnoreCase))
            {
                files.Add(f);
            }
        }
        return files;
    }

    private static string NormalizeLogicalAssetKey(string normalizedPath)
    {
        if (normalizedPath.EndsWith(".uexp", StringComparison.OrdinalIgnoreCase))
        {
            return normalizedPath[..^5] + ".uasset";
        }
        if (normalizedPath.EndsWith(".ubulk", StringComparison.OrdinalIgnoreCase))
        {
            return normalizedPath[..^6] + ".uasset";
        }
        return normalizedPath;
    }

    public static int CompareModPriorityDescending(ModUnit a, ModUnit b)
    {
        // Higher priority comes first (negative return means 'a' wins over 'b')
        int chunkA = a.PakChunkOrder ?? int.MinValue;
        int chunkB = b.PakChunkOrder ?? int.MinValue;
        int cmp = chunkB.CompareTo(chunkA);
        if (cmp != 0) return cmp;

        bool patchA = HasPatchSuffix(a.RawName);
        bool patchB = HasPatchSuffix(b.RawName);
        cmp = patchB.CompareTo(patchA);
        if (cmp != 0) return cmp;

        // Later-loaded alphabetically in ASCII/Ordinal wins in UE ~mods
        cmp = string.Compare(b.RawName, a.RawName, StringComparison.Ordinal);
        if (cmp != 0) return cmp;

        return string.Compare(b.Id, a.Id, StringComparison.Ordinal);
    }

    private static bool HasPatchSuffix(string rawName)
    {
        var stem = Path.GetFileNameWithoutExtension(rawName);
        return stem.EndsWith("_P", StringComparison.OrdinalIgnoreCase);
    }

    private static ConflictSeverity ClassifyConflictSeverity(
        ModUnit winner,
        ModUnit overridden,
        IReadOnlyList<string> overlappingPaths,
        IReadOnlyDictionary<string, IReadOnlyList<ModCategory>> categories,
        IReadOnlySet<string> modsWithUmap)
    {
        bool winnerIsMap = (categories.TryGetValue(winner.Id, out var wCats) && wCats.Contains(ModCategory.Maps)) || modsWithUmap.Contains(winner.Id);
        bool overriddenIsMap = (categories.TryGetValue(overridden.Id, out var oCats) && oCats.Contains(ModCategory.Maps)) || modsWithUmap.Contains(overridden.Id);
        bool bothMaps = winnerIsMap && overriddenIsMap;

        if (bothMaps)
        {
            // Two map mods sharing SDK templates, props, textures, audio, UI or template Blueprints are harmless
            // unless they overwrite an actual .umap level file.
            foreach (var path in overlappingPaths)
            {
                if (path.EndsWith(".umap", StringComparison.OrdinalIgnoreCase))
                    return ConflictSeverity.High;
            }
            return ConflictSeverity.Low;
        }

        foreach (var path in overlappingPaths)
        {
            if (IsCriticalGameplayPath(path))
                return ConflictSeverity.High;

            if (!IsHarmlessSharedAssetPath(path))
                return ConflictSeverity.High;
        }

        return ConflictSeverity.Low;
    }

    private static bool IsCriticalGameplayPath(string p)
    {
        return p.Contains("/weapons/", StringComparison.OrdinalIgnoreCase) ||
               p.Contains("/ai/", StringComparison.OrdinalIgnoreCase) ||
               p.Contains("/gameplay/", StringComparison.OrdinalIgnoreCase) ||
               p.Contains("/blueprints/", StringComparison.OrdinalIgnoreCase) ||
               p.Contains("/datatables/", StringComparison.OrdinalIgnoreCase) ||
               p.Contains("/config/", StringComparison.OrdinalIgnoreCase) ||
               p.EndsWith(".ini", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsHarmlessSharedAssetPath(string p)
    {
        return p.StartsWith("engine/", StringComparison.OrdinalIgnoreCase) ||
               p.Contains("/shared/", StringComparison.OrdinalIgnoreCase) ||
               p.Contains("/common/", StringComparison.OrdinalIgnoreCase) ||
               p.Contains("/materials/", StringComparison.OrdinalIgnoreCase) ||
               p.Contains("/textures/", StringComparison.OrdinalIgnoreCase) ||
               p.Contains("/meshes/", StringComparison.OrdinalIgnoreCase) ||
               p.Contains("/shaders/", StringComparison.OrdinalIgnoreCase) ||
               p.Contains("assetregistry", StringComparison.OrdinalIgnoreCase) ||
               p.Contains("globalshadercache", StringComparison.OrdinalIgnoreCase);
    }

    private static ConflictModRef ToModRef(ModUnit u) => new()
    {
        ModId = u.Id,
        DisplayName = u.DisplayName,
        RawName = u.RawName,
        PakChunkOrder = u.PakChunkOrder,
        Bucket = u.Bucket
    };
}
