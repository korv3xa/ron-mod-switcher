using System.Collections.Concurrent;
using RoNModSwitcher.Core.Models;

namespace RoNModSwitcher.Core.Services;

public sealed record BreakingPatchThreshold(DateTime DateUtc, string Name);

public sealed class ModUpdateService
{
    public static readonly IReadOnlyList<BreakingPatchThreshold> BreakingPatches =
    [
        new(new DateTime(2024, 7, 23, 0, 0, 0, DateTimeKind.Utc), "UE 5.3 / Home Invasion DLC"),
        new(new DateTime(2024, 12, 10, 0, 0, 0, DateTimeKind.Utc), "Dark Waters DLC"),
        new(new DateTime(2026, 11, 15, 0, 0, 0, DateTimeKind.Utc), "Ready or Not v1.6 Update")
    ];

    private readonly NexusApiService _api;
    private readonly ModMetadataService _metadataService;
    private readonly ConcurrentDictionary<string, ModUpdateInfo> _updateCache = new(StringComparer.OrdinalIgnoreCase);

    public ModUpdateService(NexusApiService api, ModMetadataService metadataService)
    {
        _api = api;
        _metadataService = metadataService;
    }

    public ModUpdateInfo? GetCachedUpdateInfo(string modId)
        => _updateCache.TryGetValue(modId, out var info) ? info : null;

    public void ClearCacheForMod(string modId) => _updateCache.TryRemove(modId, out _);

    public static (ModCompatibilityStatus Status, string? Reason) EvaluateCompatibility(ModUnit unit, ModMetadataEntry? meta)
    {
        DateTime? localLastWriteUtc = null;
        if (!string.IsNullOrWhiteSpace(unit.PrimaryPath))
        {
            try
            {
                if (File.Exists(unit.PrimaryPath))
                {
                    localLastWriteUtc = File.GetLastWriteTimeUtc(unit.PrimaryPath);
                }
                else if (Directory.Exists(unit.PrimaryPath))
                {
                    localLastWriteUtc = Directory.GetLastWriteTimeUtc(unit.PrimaryPath);
                }
            }
            catch { }
        }

        if (!localLastWriteUtc.HasValue && unit.LastModifiedUtc.HasValue && unit.LastModifiedUtc.Value != default)
        {
            var lm = unit.LastModifiedUtc.Value;
            localLastWriteUtc = lm.Kind == DateTimeKind.Utc ? lm : lm.ToUniversalTime();
        }

        DateTime? nexusUpdateUtc = meta?.UploadedAtUtc;
        DateTime? effectiveDateUtc = (localLastWriteUtc, nexusUpdateUtc) switch
        {
            (DateTime a, DateTime b) => a >= b ? a : b,
            (DateTime a, null) => a,
            (null, DateTime b) => b,
            _ => null
        };

        if (!effectiveDateUtc.HasValue)
        {
            return (ModCompatibilityStatus.Unknown, null);
        }

        var latestBreaking = BreakingPatches[^1];
        if (effectiveDateUtc.Value < latestBreaking.DateUtc)
        {
            var matched = BreakingPatches.LastOrDefault(p => effectiveDateUtc.Value < p.DateUtc) ?? latestBreaking;
            return (
                ModCompatibilityStatus.PotentiallyOutdated,
                $"Dated {effectiveDateUtc.Value:yyyy-MM-dd} (before {matched.Name} on {matched.DateUtc:yyyy-MM-dd})");
        }

        return (ModCompatibilityStatus.Compatible, null);
    }

    public async Task<OperationResult> MatchModsByMd5Async(IReadOnlyList<ModUnit> mods, CancellationToken ct = default)
    {
        var acc = _api.GetAccountStatus();
        if (!acc.IsAuthenticated)
        {
            return OperationResult.Fail("NEXUS_NOT_SIGNED_IN", "Sign in with Nexus Mods (OAuth 2.0) first.");
        }

        var metaMap = _metadataService.LoadAll();
        var candidates = new List<(ModUnit Unit, string PrimaryMd5, string? FallbackMd5, ModMetadataEntry? Existing)>();

        foreach (var unit in mods)
        {
            metaMap.TryGetValue(unit.Id, out var existing);
            if (existing?.NexusModId is > 0) continue;

            var archiveMd5 = existing?.ArchiveMd5;
            string? pakMd5 = !unit.IsDirectory && !string.IsNullOrWhiteSpace(unit.PrimaryPath)
                ? ModMetadataService.ComputeFileMd5Hex(unit.PrimaryPath)
                : null;

            if (!string.IsNullOrWhiteSpace(archiveMd5))
            {
                var fallback = !string.Equals(archiveMd5, pakMd5, StringComparison.OrdinalIgnoreCase) ? pakMd5 : null;
                candidates.Add((unit, archiveMd5, fallback, existing));
            }
            else if (!string.IsNullOrWhiteSpace(pakMd5))
            {
                candidates.Add((unit, pakMd5, null, existing));
            }
        }

        if (candidates.Count == 0)
        {
            return OperationResult.Ok("MD5_NO_CANDIDATES", "No unlinked local mods with MD5 hashes found.");
        }

        int matched = 0;
        int rateLimited = 0;
        using var sem = new SemaphoreSlim(4, 4);
        using var loopCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        var tasks = candidates.Select(async item =>
        {
            await sem.WaitAsync(loopCts.Token).ConfigureAwait(false);
            try
            {
                if (loopCts.IsCancellationRequested) return;
                var usedMd5 = item.PrimaryMd5;
                var res = await _api.SearchByMd5Async(usedMd5, loopCts.Token).ConfigureAwait(false);
                if (!res.Success && res.Code == "NEXUS_RATE_LIMITED")
                {
                    Interlocked.Exchange(ref rateLimited, 1);
                    loopCts.Cancel();
                    return;
                }

                var best = res.Success ? res.Data?.FirstOrDefault() : null;
                if ((best is null || best.ModId <= 0) && !string.IsNullOrWhiteSpace(item.FallbackMd5) && !loopCts.IsCancellationRequested)
                {
                    usedMd5 = item.FallbackMd5;
                    var fbRes = await _api.SearchByMd5Async(usedMd5, loopCts.Token).ConfigureAwait(false);
                    if (!fbRes.Success && fbRes.Code == "NEXUS_RATE_LIMITED")
                    {
                        Interlocked.Exchange(ref rateLimited, 1);
                        loopCts.Cancel();
                        return;
                    }
                    best = fbRes.Success ? fbRes.Data?.FirstOrDefault() : null;
                }

                if (best is not null && best.ModId > 0)
                {
                    _metadataService.Upsert(new ModMetadataEntry
                    {
                        ModId = item.Unit.Id,
                        Source = ModSource.Nexus,
                        NexusGameDomain = NxmProtocolService.TargetGameDomain,
                        NexusModId = best.ModId,
                        NexusFileId = best.FileId > 0 ? best.FileId : item.Existing?.NexusFileId,
                        Version = best.Version ?? item.Existing?.Version,
                        ArchiveFileName = best.FileName ?? item.Existing?.ArchiveFileName ?? item.Unit.RawName,
                        ArchiveMd5 = item.Existing?.ArchiveMd5 ?? usedMd5,
                        InstalledAtUtc = item.Existing?.InstalledAtUtc ?? DateTime.UtcNow,
                        UploadedAtUtc = best.UploadedAtUtc ?? item.Existing?.UploadedAtUtc
                    });
                    Interlocked.Increment(ref matched);
                }
            }
            catch (OperationCanceledException) { }
            finally
            {
                sem.Release();
            }
        }).ToList();

        await Task.WhenAll(tasks).ConfigureAwait(false);

        if (rateLimited == 1)
        {
            return OperationResult.Ok("MD5_PARTIAL_RATE_LIMIT", $"Matched {matched} mod(s) before hitting Nexus API rate limit.");
        }

        return OperationResult.Ok("MD5_MATCH_COMPLETE", $"Matched {matched} of {candidates.Count} local mod(s) on Nexus Mods.");
    }

    public async Task<OperationResult> CheckUpdatesAsync(IReadOnlyList<ModUnit> mods, CancellationToken ct = default)
    {
        var acc = _api.GetAccountStatus();
        if (!acc.IsAuthenticated)
        {
            return OperationResult.Fail("NEXUS_NOT_SIGNED_IN", "Sign in with Nexus Mods (OAuth 2.0) first.");
        }

        var metaMap = _metadataService.LoadAll();
        var linked = mods
            .Select(m => (Unit: m, Meta: metaMap.TryGetValue(m.Id, out var meta) ? meta : null))
            .Where(x => x.Meta?.NexusModId is > 0)
            .ToList();

        if (linked.Count == 0)
        {
            return OperationResult.Ok("UPDATES_NO_LINKED", "No mods are linked to a Nexus Mod ID yet.");
        }

        int updatesFound = 0;
        int rateLimited = 0;
        using var sem = new SemaphoreSlim(4, 4);
        using var loopCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        var tasks = linked.Select(async item =>
        {
            await sem.WaitAsync(loopCts.Token).ConfigureAwait(false);
            try
            {
                if (loopCts.IsCancellationRequested) return;
                int nexusModId = item.Meta!.NexusModId!.Value;
                var res = await _api.GetModFilesAsync(nexusModId, loopCts.Token).ConfigureAwait(false);

                if (!res.Success)
                {
                    if (res.Code == "NEXUS_RATE_LIMITED")
                    {
                        Interlocked.Exchange(ref rateLimited, 1);
                        loopCts.Cancel();
                    }

                    _updateCache[item.Unit.Id] = new ModUpdateInfo
                    {
                        Status = ModUpdateStatus.CheckFailed,
                        NexusPageUrl = $"https://www.nexusmods.com/readyornot/mods/{nexusModId}",
                        ErrorMessage = res.Message,
                        CheckedAtUtc = DateTime.UtcNow
                    };
                    return;
                }

                var files = res.Data ?? Array.Empty<NexusModFileInfo>();
                var latest = files
                    .Where(f => string.Equals(f.CategoryName, "MAIN", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(f => f.IsPrimary)
                    .ThenByDescending(f => f.UploadedAtUtc ?? DateTime.MinValue)
                    .ThenByDescending(f => f.FileId)
                    .FirstOrDefault()
                    ?? files
                        .OrderByDescending(f => f.UploadedAtUtc ?? DateTime.MinValue)
                        .ThenByDescending(f => f.FileId)
                        .FirstOrDefault();

                if (latest is null)
                {
                    _updateCache[item.Unit.Id] = new ModUpdateInfo
                    {
                        Status = ModUpdateStatus.UpToDate,
                        NexusPageUrl = $"https://www.nexusmods.com/readyornot/mods/{nexusModId}",
                        CheckedAtUtc = DateTime.UtcNow
                    };
                    return;
                }

                bool hasNewerFileId = item.Meta.NexusFileId.HasValue && latest.FileId > item.Meta.NexusFileId.Value;
                bool hasDifferentVersion = !string.IsNullOrWhiteSpace(latest.Version) &&
                                           !string.IsNullOrWhiteSpace(item.Meta.Version) &&
                                           !string.Equals(latest.Version.Trim(), item.Meta.Version.Trim(), StringComparison.OrdinalIgnoreCase);

                bool isUpdateAvailable = hasNewerFileId || (!item.Meta.NexusFileId.HasValue && hasDifferentVersion);
                if (isUpdateAvailable)
                {
                    Interlocked.Increment(ref updatesFound);
                }

                _updateCache[item.Unit.Id] = new ModUpdateInfo
                {
                    Status = isUpdateAvailable ? ModUpdateStatus.UpdateAvailable : ModUpdateStatus.UpToDate,
                    LatestVersion = latest.Version,
                    LatestFileId = latest.FileId,
                    LatestFileName = latest.FileName,
                    LatestUploadedAtUtc = latest.UploadedAtUtc,
                    NexusPageUrl = $"https://www.nexusmods.com/readyornot/mods/{nexusModId}",
                    CheckedAtUtc = DateTime.UtcNow
                };
            }
            catch (OperationCanceledException) { }
            finally
            {
                sem.Release();
            }
        }).ToList();

        await Task.WhenAll(tasks).ConfigureAwait(false);

        if (rateLimited == 1)
        {
            return OperationResult.Ok("UPDATES_PARTIAL_RATE_LIMIT", $"Found {updatesFound} update(s) before hitting Nexus API rate limit.", data: new { checkedCount = linked.Count, updatesFound });
        }

        return OperationResult.Ok("UPDATES_CHECKED", $"Checked {linked.Count} mod(s): {updatesFound} update(s) available.", data: new { checkedCount = linked.Count, updatesFound });
    }
}
