using System.Globalization;
using RoNModSwitcher.Core.Models;

namespace RoNModSwitcher.Core.Services;

public sealed class AppController : IDisposable
{
    private readonly PlatformDetector _detector;
    private readonly IniSettingsService _iniService;
    private readonly GameProcessService _processService;
    private readonly ModEngine _modEngine;
    private readonly ProfileService _profileService;
    private readonly ProfileShareService _shareService;
    private readonly VosienModsConfigService _vosienModsService;
    private readonly ConflictAnalyzerService _conflictAnalyzer;
    private readonly ModMetadataService _metadataService;
    private readonly NxmProtocolService _nxmService;
    private readonly NexusApiService _nexusApi;
    private readonly ModUpdateService _modUpdateService;
    private readonly NexusDownloadService _nexusDownloadService;
    private readonly CrashAnalyzerService _crashAnalyzer;
    private readonly IDiscordPresenceService _discordPresence;
    private readonly AppUpdateService _appUpdateService;
    private readonly IntroSkipService _introSkipService;
    private readonly DetectionEnvironment? _detectionEnv;
    private readonly string? _publicModIoRootOverride;

    private readonly object _nxmLock = new();
    private readonly List<NxmLinkInfo> _pendingNxmLinks = new();

    private readonly object _watcherLock = new();
    private readonly List<FileSystemWatcher> _watchers = new();
    private Timer? _debounceTimer;
    private string? _watchedInstallKey;
    private string? _lastActiveInstallPath;
    private int _workspaceDirty;
    private long _suppressWatcherUntilUtcTicks;
    private int _watcherSuppressDepth;
    private readonly SemaphoreSlim _workspaceLock = new(1, 1);
    private bool _disposed;

    private string? _lastLegacyMigrationNotice;
    private bool _legacyMigrationChecked;

    public AppController(
        PlatformDetector? detector = null,
        IniSettingsService? iniService = null,
        GameProcessService? processService = null,
        ModEngine? modEngine = null,
        ProfileService? profileService = null,
        ProfileShareService? shareService = null,
        DetectionEnvironment? detectionEnv = null,
        string? publicModIoRootOverride = null,
        VosienModsConfigService? vosienModsService = null,
        ConflictAnalyzerService? conflictAnalyzer = null,
        ModMetadataService? metadataService = null,
        NxmProtocolService? nxmService = null,
        NexusApiService? nexusApiService = null,
        ModUpdateService? modUpdateService = null,
        NexusDownloadService? nexusDownloadService = null,
        CrashAnalyzerService? crashAnalyzer = null,
        IDiscordPresenceService? discordPresence = null,
        AppUpdateService? appUpdateService = null,
        IntroSkipService? introSkipService = null)
    {
        _detector = detector ?? new PlatformDetector();
        _iniService = iniService ?? new IniSettingsService();
        _processService = processService ?? new GameProcessService();
        _profileService = profileService ?? new ProfileService();
        _metadataService = metadataService ?? new ModMetadataService(_profileService.StorageDirectory);
        _modEngine = modEngine ?? new ModEngine(_metadataService);
        _shareService = shareService ?? new ProfileShareService();
        _vosienModsService = vosienModsService ?? new VosienModsConfigService();
        _conflictAnalyzer = conflictAnalyzer ?? new ConflictAnalyzerService();
        _nxmService = nxmService ?? new NxmProtocolService();
        _nexusApi = nexusApiService ?? new NexusApiService(storageDirOverride: _profileService.StorageDirectory);
        _modUpdateService = modUpdateService ?? new ModUpdateService(_nexusApi, _metadataService);
        _nexusDownloadService = nexusDownloadService ?? new NexusDownloadService(_nexusApi, _modEngine, _metadataService, _processService, vosienModsService: _vosienModsService);
        _nexusDownloadService.SetWorkspaceLock(_workspaceLock);
        _crashAnalyzer = crashAnalyzer ?? new CrashAnalyzerService();
        _discordPresence = discordPresence ?? new NullDiscordPresenceService();
        _appUpdateService = appUpdateService ?? new AppUpdateService();
        _introSkipService = introSkipService ?? new IntroSkipService();
        _detectionEnv = detectionEnv;
        _publicModIoRootOverride = publicModIoRootOverride;
    }

    public WorkspaceSnapshot GetSnapshot()
    {
        var settings = _profileService.LoadSettings();
        var detected = _detector.DetectAll(_detectionEnv).ToList();
        var activeInstall = ResolveActiveInstallation(settings, detected);

        ModScanSummary? modSummary = null;
        ChecksumSettings? checksum = null;

        if (activeInstall is not null)
        {
            _lastActiveInstallPath = activeInstall.InstallPath;
            var paths = ModWorkspacePaths.FromInstallation(activeInstall, _publicModIoRootOverride);

            if (!_legacyMigrationChecked)
            {
                _legacyMigrationChecked = true;
                var migration = _modEngine.DetectAndMigrateLegacy(paths);
                if (migration.Migrated)
                {
                    SuppressWatcherBriefly();
                    _lastLegacyMigrationNotice = $"Migrated {migration.MovedItems} legacy mod item(s) to the new Vosien Mod Manager storage.";
                }
            }

            EnsureWatchersForInstallation(activeInstall, paths);
            Interlocked.Exchange(ref _workspaceDirty, 0);

            modSummary = _modEngine.Scan(paths);
            var (_, conflictSummary, perModCounts, perModCategories) = _conflictAnalyzer.Analyze(modSummary);
            var metaMap = _metadataService.LoadAll();

            modSummary = modSummary with
            {
                Mods = modSummary.Mods
                    .Select(m =>
                    {
                        perModCounts.TryGetValue(m.Id, out var c);
                        metaMap.TryGetValue(m.Id, out var meta);
                        perModCategories.TryGetValue(m.Id, out var cats);
                        var upd = _modUpdateService.GetCachedUpdateInfo(m.Id);
                        var (compat, reason) = ModUpdateService.EvaluateCompatibility(m, meta);
                        return m with
                        {
                            ConflictCount = c,
                            Metadata = meta,
                            UpdateInfo = upd,
                            CompatibilityStatus = compat,
                            OutdatedReason = reason,
                            Categories = cats ?? new[] { ModCategory.Unknown }
                        };
                    })
                    .ToList(),
                Conflicts = conflictSummary
            };

            checksum = _iniService.ReadChecksumSettings(activeInstall.ConfigIniPath);
        }
        else
        {
            _lastActiveInstallPath = null;
            ClearWatchers();
            Interlocked.Exchange(ref _workspaceDirty, 0);
        }

        var (profiles, isFirstRun) = _profileService.LoadProfiles();
        if (isFirstRun)
        {
            var seedIds = modSummary?.Mods
                .Where(m => m.IsEnabled)
                .Select(m => m.Id)
                .ToList() ?? new List<string>();
            var seedDisabledIds = modSummary?.Mods
                .Where(m => !m.IsEnabled)
                .Select(m => m.Id)
                .ToList() ?? new List<string>();
            profiles = ProfileService.CreateDefaultProfiles(seedIds, seedDisabledIds);
            _profileService.SaveProfiles(profiles);

            // Detect current real state to pick initial active profile badge
            if (modSummary is not null)
            {
                if (modSummary.WorkspaceMode == WorkspaceMode.Vanilla)
                    settings.ActiveProfileId = "vanilla";
                else if (checksum is { IsCoopModFriendly: true })
                    settings.ActiveProfileId = "coop";
                else
                    settings.ActiveProfileId = "solo";

                _profileService.SaveSettings(settings);
            }
        }

        bool gameRunning = _processService.IsGameRunning(activeInstall?.InstallPath);
        string resolvedLang = ResolveLanguage(settings.Language);
        _ = _vosienModsService.RefreshRemoteCatalogIfStaleAsync();
        var vosienMods = _vosienModsService.ScanMods(activeInstall?.InstallPath);

        var snap = new WorkspaceSnapshot
        {
            ResolvedLanguage = resolvedLang,
            GameRunning = gameRunning,
            ActiveInstallation = activeInstall,
            DetectedInstallations = detected,
            ModSummary = modSummary,
            Checksum = checksum,
            Profiles = profiles,
            VosienMods = vosienMods,
            Settings = settings,
            LegacyMigrationNotice = _lastLegacyMigrationNotice,
            NxmStatus = _nxmService.GetRegistrationStatus(),
            PendingNxmLinks = GetPendingNxmLinksSnapshot(),
            NexusAccount = _nexusApi.GetAccountStatus(),
            DownloadProgress = _nexusDownloadService.GetProgress(),
            Ue4ssLoaderState = _vosienModsService.GetUe4ssLoaderState(activeInstall?.InstallPath),
            IntroSkip = _introSkipService.GetStatus(activeInstall?.InstallPath)
        };
        _discordPresence.UpdateFromSnapshot(snap);
        return snap;
    }

    public PollStatusResult PollStatus()
    {
        bool gameRunning = _processService.IsGameRunning(_lastActiveInstallPath);
        bool workspaceDirty = Volatile.Read(ref _workspaceDirty) != 0;
        _discordPresence.EnsureConnectedAndSynced();
        return new PollStatusResult(gameRunning, workspaceDirty, _nexusDownloadService.GetProgress());
    }

    public OperationResult GetConflictReport()
    {
        var active = ResolveActiveInstallation();
        if (active is null)
        {
            return OperationResult.Fail("NO_INSTALLATION", "Ready or Not installation folder is not configured.");
        }

        var paths = ModWorkspacePaths.FromInstallation(active, _publicModIoRootOverride);
        var scan = _modEngine.Scan(paths);
        var (report, _, _, _) = _conflictAnalyzer.Analyze(scan);
        return OperationResult.Ok("CONFLICT_REPORT_READY", "Conflict analysis complete.", data: report);
    }

    public OperationResult PrioritizeModOver(string winnerModId, string loserModId)
    {
        var active = ResolveActiveInstallation();
        if (active is null)
        {
            return OperationResult.Fail("NO_INSTALLATION", "Ready or Not installation folder is not configured.");
        }

        if (_processService.IsGameRunning(active.InstallPath))
        {
            return OperationResult.Fail("GAME_RUNNING", "Ready or Not is currently running. Close the game before changing load order.");
        }

        var paths = ModWorkspacePaths.FromInstallation(active, _publicModIoRootOverride);
        var scan = _modEngine.Scan(paths);

        var winner = scan.Mods.FirstOrDefault(m => m.Id.Equals(winnerModId, StringComparison.OrdinalIgnoreCase));
        var loser = scan.Mods.FirstOrDefault(m => m.Id.Equals(loserModId, StringComparison.OrdinalIgnoreCase));

        if (winner is null || loser is null)
        {
            return OperationResult.Fail("MOD_NOT_FOUND", "Target mod was not found.");
        }

        if (string.Equals(winner.Id, loser.Id, StringComparison.OrdinalIgnoreCase))
        {
            return OperationResult.Fail("SAME_MOD", "Cannot prioritize a mod over itself.");
        }

        var existingMeta = _metadataService.Get(winner.Id);
        var rawStem = winner.IsDirectory ? winner.RawName : Path.GetFileNameWithoutExtension(winner.RawName);
        var baseOriginalStem = (existingMeta?.IsLoadOrderOverridden == true && !string.IsNullOrWhiteSpace(existingMeta.OriginalName))
            ? existingMeta.OriginalName!
            : rawStem;

        var targetDir = Path.GetDirectoryName(winner.PrimaryPath)!;
        var newStem = ComputeWinningStem(baseOriginalStem, winner, loser, targetDir);

        SuppressWatcherBriefly();
        var (renameRes, oldId, newId, _) = _modEngine.RenameModUnit(winner, newStem);
        if (!renameRes.Success || string.IsNullOrWhiteSpace(oldId) || string.IsNullOrWhiteSpace(newId))
        {
            return renameRes;
        }

        SyncModIdAcrossStores(
            oldId,
            newId,
            existingMeta,
            originalName: baseOriginalStem,
            isLoadOrderOverridden: true);

        var updatedScan = _modEngine.Scan(paths);
        var (report, _, _, _) = _conflictAnalyzer.Analyze(updatedScan);
        return OperationResult.Ok("MOD_PRIORITIZED", $"Prioritized '{winner.DisplayName}' over '{loser.DisplayName}'.", data: report);
    }

    public OperationResult ResetModPriority(string modId)
    {
        var active = ResolveActiveInstallation();
        if (active is null)
        {
            return OperationResult.Fail("NO_INSTALLATION", "Ready or Not installation folder is not configured.");
        }

        if (_processService.IsGameRunning(active.InstallPath))
        {
            return OperationResult.Fail("GAME_RUNNING", "Ready or Not is currently running. Close the game before changing load order.");
        }

        var paths = ModWorkspacePaths.FromInstallation(active, _publicModIoRootOverride);
        var scan = _modEngine.Scan(paths);
        var mod = scan.Mods.FirstOrDefault(m => m.Id.Equals(modId, StringComparison.OrdinalIgnoreCase));
        if (mod is null)
        {
            return OperationResult.Fail("MOD_NOT_FOUND", $"Mod '{modId}' was not found.");
        }

        var existingMeta = _metadataService.Get(mod.Id);
        if (existingMeta is null || !existingMeta.IsLoadOrderOverridden || string.IsNullOrWhiteSpace(existingMeta.OriginalName))
        {
            return OperationResult.Fail("NOT_OVERRIDDEN", "This mod does not have a custom load order override.");
        }

        SuppressWatcherBriefly();
        var (renameRes, oldId, newId, _) = _modEngine.RenameModUnit(mod, existingMeta.OriginalName!);
        if (!renameRes.Success || string.IsNullOrWhiteSpace(oldId) || string.IsNullOrWhiteSpace(newId))
        {
            return renameRes;
        }

        SyncModIdAcrossStores(
            oldId,
            newId,
            existingMeta,
            originalName: null,
            isLoadOrderOverridden: false);

        return OperationResult.Ok("MOD_PRIORITY_RESET", $"Restored original load order for '{mod.DisplayName}'.");
    }

    private void SyncModIdAcrossStores(
        string oldId,
        string newId,
        ModMetadataEntry? existingMeta,
        string? originalName,
        bool isLoadOrderOverridden)
    {
        _modUpdateService.ClearCacheForMod(oldId);

        if (!string.Equals(oldId, newId, StringComparison.OrdinalIgnoreCase))
        {
            _metadataService.Remove(oldId);
        }

        _metadataService.Upsert(new ModMetadataEntry
        {
            ModId = newId,
            Source = existingMeta?.Source ?? ModSource.Local,
            NexusGameDomain = existingMeta?.NexusGameDomain ?? NxmProtocolService.TargetGameDomain,
            NexusModId = existingMeta?.NexusModId,
            NexusFileId = existingMeta?.NexusFileId,
            Version = existingMeta?.Version,
            ArchiveFileName = existingMeta?.ArchiveFileName,
            ArchiveMd5 = existingMeta?.ArchiveMd5,
            InstalledAtUtc = existingMeta?.InstalledAtUtc ?? DateTime.UtcNow,
            UploadedAtUtc = existingMeta?.UploadedAtUtc,
            OriginalName = originalName,
            IsLoadOrderOverridden = isLoadOrderOverridden
        });

        var (profiles, _) = _profileService.LoadProfiles();
        bool profilesChanged = false;
        foreach (var profile in profiles)
        {
            if (ReplaceIdInList(profile.EnabledModIds, oldId, newId)) profilesChanged = true;
            if (ReplaceIdInList(profile.DisabledModIds, oldId, newId)) profilesChanged = true;
        }
        if (profilesChanged)
        {
            _profileService.SaveProfiles(profiles);
        }
    }

    private static bool ReplaceIdInList(List<string> list, string oldId, string newId)
    {
        bool changed = false;
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Equals(oldId, StringComparison.OrdinalIgnoreCase))
            {
                list[i] = newId;
                changed = true;
            }
        }
        return changed;
    }

    private static string ComputeWinningStem(string baseOriginalStem, ModUnit winner, ModUnit loser, string targetDir)
    {
        var cleanBase = baseOriginalStem;
        var loserRawStem = loser.IsDirectory ? loser.RawName : Path.GetFileNameWithoutExtension(loser.RawName);
        bool loserHasPatch = loserRawStem.EndsWith("_P", StringComparison.OrdinalIgnoreCase);

        if (loserHasPatch && !cleanBase.EndsWith("_P", StringComparison.OrdinalIgnoreCase))
        {
            cleanBase += "_P";
        }

        int? loserChunk = loser.PakChunkOrder;
        for (int idx = 1; idx < 1000; idx++)
        {
            string candidateStem = loserChunk.HasValue
                ? $"pakchunk{loserChunk.Value}-zzz_{idx:00}_{StripPakChunkPrefix(cleanBase)}"
                : $"zzz_{idx:00}_{cleanBase}";

            var candidateRawName = winner.IsDirectory ? candidateStem : candidateStem + Path.GetExtension(winner.RawName);
            var candidateUnit = winner with
            {
                RawName = candidateRawName,
                PakChunkOrder = ModEngine.ExtractPakChunkOrder(candidateStem)
            };

            if (ConflictAnalyzerService.CompareModPriorityDescending(candidateUnit, loser) >= 0)
            {
                continue;
            }

            if (winner.IsDirectory)
            {
                if (!Directory.Exists(Path.Combine(targetDir, candidateStem)))
                    return candidateStem;
            }
            else
            {
                bool collision = winner.Files.Any(f =>
                {
                    var dst = Path.Combine(targetDir, candidateStem + Path.GetExtension(f));
                    return File.Exists(dst);
                });
                if (!collision)
                    return candidateStem;
            }
        }

        return $"zzz_999_{Guid.NewGuid().ToString("N")[..4]}_{cleanBase}";
    }

    private static string StripPakChunkPrefix(string stem)
    {
        var idx = stem.IndexOf("pakchunk", StringComparison.OrdinalIgnoreCase);
        if (idx != 0) return stem;
        var dash = stem.IndexOfAny(new[] { '-', '_' });
        return dash > 0 && dash + 1 < stem.Length ? stem[(dash + 1)..] : stem;
    }

    public OperationResult GetNxmStatus()
    {
        var data = new
        {
            status = _nxmService.GetRegistrationStatus(),
            pendingLinks = GetPendingNxmLinksSnapshot()
        };
        return OperationResult.Ok("NXM_STATUS_READY", "OK", data: data);
    }

    public OperationResult RegisterNxmHandler() => _nxmService.Register();

    public OperationResult UnregisterNxmHandler(bool force = false) => _nxmService.Unregister(force);

    public OperationResult HandleNxmUri(string rawUri)
    {
        var (success, code, message, link) = NxmProtocolService.ParseNxmUri(rawUri);
        if (!success || link is null)
        {
            return OperationResult.Fail(code, message);
        }

        lock (_nxmLock)
        {
            _pendingNxmLinks.RemoveAll(l => l.ModId == link.ModId && l.FileId == link.FileId);
            _pendingNxmLinks.Insert(0, link);
        }

        return OperationResult.Ok(code, message, data: link);
    }

    public OperationResult SetAutoInstallNxm(bool enabled)
    {
        var settings = _profileService.LoadSettings();
        settings.AutoInstallNxm = enabled;
        _profileService.SaveSettings(settings);
        return OperationResult.Ok("SETTINGS_SAVED", enabled ? "Auto-install for nxm:// links enabled." : "Auto-install for nxm:// links disabled.");
    }

    public OperationResult SetDiscordRpc(bool enabled)
    {
        var settings = _profileService.LoadSettings();
        settings.EnableDiscordRpc = enabled;
        _profileService.SaveSettings(settings);
        if (!enabled)
        {
            _discordPresence.ClearPresence();
        }
        return OperationResult.Ok("SETTINGS_SAVED", enabled ? "Discord Rich Presence enabled." : "Discord Rich Presence disabled.");
    }

    public async Task<OperationResult> HandleNxmUriAsync(string rawUri, CancellationToken cancellationToken = default)
    {
        var queueRes = HandleNxmUri(rawUri);
        if (!queueRes.Success || queueRes.Data is not NxmLinkInfo link)
            return queueRes;

        var settings = _profileService.LoadSettings();
        var install = ResolveActiveInstallation();
        bool hasNxmAuth = (!string.IsNullOrWhiteSpace(link.Key) && link.Expires.HasValue) || _nexusApi.GetAccountStatus().IsAuthenticated;
        var dlState = _nexusDownloadService.GetProgress().State;
        bool isDownloading = dlState is DownloadState.Downloading or DownloadState.Installing;

        if (!settings.AutoInstallNxm ||
            install is null ||
            _processService.IsGameRunning(install.InstallPath) ||
            isDownloading ||
            !hasNxmAuth)
        {
            return queueRes;
        }

        var paths = ModWorkspacePaths.FromInstallation(install, _publicModIoRootOverride);
        var dlRes = await _nexusDownloadService.DownloadAndInstallAsync(
            install,
            paths,
            link.ModId,
            link.FileId,
            nxmKey: link.Key,
            nxmExpires: link.Expires,
            externalCt: cancellationToken).ConfigureAwait(false);

        if (dlRes.Success)
        {
            DismissPendingNxm(link.ModId, link.FileId);
            return dlRes;
        }

        return queueRes;
    }

    public async Task<OperationResult> InstallVosienModFromNexusAsync(string modId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(modId))
            return OperationResult.Fail("MOD_ID_REQUIRED", "Mod ID is required.");

        var install = ResolveActiveInstallation();
        var (nexusModId, _) = _vosienModsService.GetModNexusInfo(install?.InstallPath, modId);
        if (!nexusModId.HasValue)
            return OperationResult.Fail("VOSIEN_NEXUS_COMING_SOON", $"{modId} is coming soon to Nexus Mods.");

        if (install is null)
            return OperationResult.Fail("NO_INSTALL", "No active Ready or Not installation selected.");

        if (_processService.IsGameRunning(install.InstallPath))
            return OperationResult.Fail("GAME_RUNNING", "Ready or Not is currently running. Close the game first.");

        if (_nexusApi.GetAccountStatus().IsAuthenticated)
        {
            await _nexusApi.ValidateAccountAsync(cancellationToken).ConfigureAwait(false);
            if (_nexusApi.GetAccountStatus().IsPremium)
            {
                var filesResp = await _nexusApi.GetModFilesAsync(nexusModId.Value, cancellationToken).ConfigureAwait(false);
                if (!filesResp.Success || filesResp.Data is null)
                    return OperationResult.Fail(filesResp.Code, filesResp.Message);

                var files = filesResp.Data;
                var latest = files
                    .Where(f => !string.Equals(f.CategoryName, "ARCHIVED", StringComparison.OrdinalIgnoreCase) &&
                                !string.Equals(f.CategoryName, "OLD_VERSION", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(f => string.Equals(f.CategoryName, "MAIN", StringComparison.OrdinalIgnoreCase))
                    .ThenByDescending(f => f.UploadedAtUtc ?? DateTime.MinValue)
                    .FirstOrDefault()
                    ?? files.OrderByDescending(f => f.UploadedAtUtc ?? DateTime.MinValue).FirstOrDefault();

                if (latest is null)
                    return OperationResult.Fail("NO_NEXUS_FILES", "No downloadable files found on Nexus Mods.");

                var paths = ModWorkspacePaths.FromInstallation(install, _publicModIoRootOverride);
                return await _nexusDownloadService.DownloadAndInstallAsync(
                    install,
                    paths,
                    nexusModId.Value,
                    latest.FileId,
                    expectedVersion: latest.Version,
                    uploadedAtUtc: latest.UploadedAtUtc,
                    externalCt: cancellationToken).ConfigureAwait(false);
            }
        }

        var filesUrl = $"https://www.nexusmods.com/readyornot/mods/{nexusModId.Value}?tab=files";
        return OperationResult.Ok(
            "OPEN_NEXUS_FILES_PAGE",
            "Opening Nexus Mods files page. Click 'Mod Manager Download' to auto-install.",
            data: new { url = filesUrl, modId = nexusModId.Value });
    }

    public OperationResult DismissPendingNxm(int modId, int fileId)
    {
        lock (_nxmLock)
        {
            _pendingNxmLinks.RemoveAll(l => l.ModId == modId && l.FileId == fileId);
        }
        return OperationResult.Ok("NXM_DISMISSED", "Pending NXM link dismissed.");
    }

    public OperationResult UpdateModMetadata(string modId, int? nexusModId, string? version)
    {
        if (string.IsNullOrWhiteSpace(modId))
        {
            return OperationResult.Fail("MOD_ID_REQUIRED", "Mod ID cannot be empty.");
        }

        var existing = _metadataService.Get(modId);
        var updated = new ModMetadataEntry
        {
            ModId = modId,
            Source = nexusModId.HasValue ? ModSource.Nexus : (existing?.Source ?? ModSource.Local),
            NexusGameDomain = existing?.NexusGameDomain ?? NxmProtocolService.TargetGameDomain,
            NexusModId = nexusModId,
            NexusFileId = existing?.NexusFileId,
            Version = string.IsNullOrWhiteSpace(version) ? null : version.Trim(),
            ArchiveFileName = existing?.ArchiveFileName,
            ArchiveMd5 = existing?.ArchiveMd5,
            InstalledAtUtc = existing?.InstalledAtUtc ?? DateTime.UtcNow,
            UploadedAtUtc = existing?.UploadedAtUtc
        };

        _metadataService.Upsert(updated);
        return OperationResult.Ok("METADATA_UPDATED", "Mod metadata updated.", data: updated);
    }

    private IReadOnlyList<NxmLinkInfo> GetPendingNxmLinksSnapshot()
    {
        lock (_nxmLock)
        {
            return _pendingNxmLinks.ToList();
        }
    }

    public Task<OperationResult> StartNexusOAuthLoginAsync(Action<string>? openBrowserAction = null, CancellationToken ct = default)
        => _nexusApi.StartOAuthLoginAsync(openBrowserAction, ct: ct);

    public OperationResult DisconnectNexusAccount() => _nexusApi.DisconnectAccount();

    public Task<OperationResult> ValidateNexusAccountAsync(CancellationToken ct = default)
        => _nexusApi.ValidateAccountAsync(ct);

    public async Task<OperationResult> MatchModsByMd5Async(CancellationToken ct = default)
    {
        var active = ResolveActiveInstallation();
        if (active is null)
        {
            return OperationResult.Fail("NO_INSTALLATION", "Ready or Not installation folder is not configured.");
        }
        var paths = ModWorkspacePaths.FromInstallation(active, _publicModIoRootOverride);
        var mods = _modEngine.Scan(paths).Mods;
        return await _modUpdateService.MatchModsByMd5Async(mods, ct).ConfigureAwait(false);
    }

    public async Task<OperationResult> CheckModUpdatesAsync(CancellationToken ct = default)
    {
        var active = ResolveActiveInstallation();
        if (active is null)
        {
            return OperationResult.Fail("NO_INSTALLATION", "Ready or Not installation folder is not configured.");
        }
        var paths = ModWorkspacePaths.FromInstallation(active, _publicModIoRootOverride);
        var mods = _modEngine.Scan(paths).Mods;
        return await _modUpdateService.CheckUpdatesAsync(mods, ct).ConfigureAwait(false);
    }

    public async Task<OperationResult> SmartCheckAndMatchUpdatesAsync(CancellationToken ct = default)
    {
        if (!_nexusApi.GetAccountStatus().IsAuthenticated)
        {
            return OperationResult.Fail("NEXUS_NOT_SIGNED_IN", "Sign in with Nexus Mods (OAuth 2.0) in Settings to check for mod updates.");
        }

        var active = ResolveActiveInstallation();
        if (active is null)
        {
            return OperationResult.Fail("NO_INSTALLATION", "Ready or Not installation folder is not configured.");
        }

        var paths = ModWorkspacePaths.FromInstallation(active, _publicModIoRootOverride);
        var mods = _modEngine.Scan(paths).Mods;
        if (mods.Count == 0)
        {
            return OperationResult.Ok("SMART_UPDATES_CHECKED", "No mods found to check.", data: new SmartModUpdateSummary());
        }

        try
        {
            await _modUpdateService.MatchModsByMd5Async(mods, ct).ConfigureAwait(false);
            var updRes = await _modUpdateService.CheckUpdatesAsync(mods, ct).ConfigureAwait(false);
            if (!updRes.Success)
            {
                return updRes;
            }

            int updatesFound = 0;
            int checkedCount = 0;
            if (updRes.Data is not null)
            {
                var dt = updRes.Data.GetType();
                updatesFound = Convert.ToInt32(dt.GetProperty("updatesFound")?.GetValue(updRes.Data) ?? 0);
                checkedCount = Convert.ToInt32(dt.GetProperty("checkedCount")?.GetValue(updRes.Data) ?? 0);
            }

            int unlinkedCount = Math.Max(0, mods.Count - checkedCount);
            var summary = new SmartModUpdateSummary
            {
                TotalMods = mods.Count,
                CheckedCount = checkedCount,
                UnlinkedCount = unlinkedCount,
                UpdatesFoundCount = updatesFound
            };

            return OperationResult.Ok(
                "SMART_UPDATES_CHECKED",
                $"{checkedCount} linked mod(s) checked: {updatesFound} update(s) available ({unlinkedCount} unlinked).",
                data: summary);
        }
        catch (Exception ex)
        {
            return OperationResult.Fail("NEXUS_UPDATE_CHECK_FAILED", ex.Message);
        }
    }

    public async Task<OperationResult> UpdateSingleModFromNexusAsync(string modId, int nexusModId, int? fileId = null, CancellationToken ct = default)
    {
        var active = ResolveActiveInstallation();
        if (active is null)
            return OperationResult.Fail("NO_INSTALLATION", "Ready or Not installation folder is not configured.");

        if (_processService.IsGameRunning(active.InstallPath))
            return OperationResult.Fail("GAME_RUNNING", "Ready or Not is currently running. Close the game first.");

        if (!_nexusApi.GetAccountStatus().IsAuthenticated || !_nexusApi.GetAccountStatus().IsPremium)
        {
            return OperationResult.Ok(
                "OPEN_NEXUS_FILES_PAGE",
                "Opening Nexus Mods files page.",
                data: new { url = $"https://www.nexusmods.com/readyornot/mods/{nexusModId}?tab=files", modId = nexusModId });
        }

        int targetFileId = fileId ?? 0;
        string? latestVersion = null;
        DateTime? uploadedAt = null;

        if (targetFileId <= 0)
        {
            var filesResp = await _nexusApi.GetModFilesAsync(nexusModId, ct).ConfigureAwait(false);
            if (!filesResp.Success || filesResp.Data is null)
                return OperationResult.Fail(filesResp.Code, filesResp.Message);

            var latest = filesResp.Data
                .Where(f => !string.Equals(f.CategoryName, "ARCHIVED", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(f => string.Equals(f.CategoryName, "MAIN", StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(f => f.UploadedAtUtc ?? DateTime.MinValue)
                .FirstOrDefault();
            if (latest is null)
                return OperationResult.Fail("NO_NEXUS_FILES", "No downloadable files found.");

            targetFileId = latest.FileId;
            latestVersion = latest.Version;
            uploadedAt = latest.UploadedAtUtc;
        }

        var paths = ModWorkspacePaths.FromInstallation(active, _publicModIoRootOverride);
        return await _nexusDownloadService.DownloadAndInstallAsync(
            active,
            paths,
            nexusModId,
            targetFileId,
            replaceModId: modId,
            expectedVersion: latestVersion,
            uploadedAtUtc: uploadedAt,
            externalCt: ct).ConfigureAwait(false);
    }

    public async Task<OperationResult> InstallNxmLinkAsync(int modId, int fileId, CancellationToken ct = default)
    {
        var active = ResolveActiveInstallation();
        if (active is null)
        {
            return OperationResult.Fail("NO_INSTALLATION", "Ready or Not installation folder is not configured.");
        }

        if (_processService.IsGameRunning(active.InstallPath))
        {
            return OperationResult.Fail("GAME_RUNNING", "Ready or Not is currently running. Close the game before installing mods.");
        }

        NxmLinkInfo? link;
        lock (_nxmLock)
        {
            link = _pendingNxmLinks.FirstOrDefault(l => l.ModId == modId && l.FileId == fileId);
        }
        if (link is null)
        {
            return OperationResult.Fail("NXM_NOT_FOUND", "Pending NXM link was not found.");
        }

        var settings = _profileService.LoadSettings();
        var (profiles, _) = _profileService.LoadProfiles();
        var activeProfile = profiles.FirstOrDefault(p => p.Id.Equals(settings.ActiveProfileId, StringComparison.OrdinalIgnoreCase));
        bool preferVanillaStash = activeProfile is not null && !activeProfile.IsModdedMode;
        var paths = ModWorkspacePaths.FromInstallation(active, _publicModIoRootOverride);

        SuppressWatcherBriefly(1200);
        var res = await _nexusDownloadService.DownloadAndInstallAsync(
            active,
            paths,
            link.ModId,
            link.FileId,
            link.Key,
            link.Expires,
            preferVanillaStash: preferVanillaStash,
            onInstalledIds: addedIds =>
            {
                if (addedIds.Count > 0 && activeProfile is not null && activeProfile.IsModdedMode)
                {
                    _profileService.SyncMultipleModsToProfile(activeProfile, addedIds, true);
                    _profileService.SaveProfiles(profiles);
                }
            },
            externalCt: ct).ConfigureAwait(false);

        if (res.Success)
        {
            DismissPendingNxm(modId, fileId);
            Interlocked.Exchange(ref _workspaceDirty, 1);
        }

        return res;
    }

    public OperationResult StartInstallNxmLink(int modId, int fileId)
    {
        var active = ResolveActiveInstallation();
        if (active is null)
        {
            return OperationResult.Fail("NO_INSTALLATION", "Ready or Not installation folder is not configured.");
        }
        if (_processService.IsGameRunning(active.InstallPath))
        {
            return OperationResult.Fail("GAME_RUNNING", "Ready or Not is currently running. Close the game before installing mods.");
        }

        var cur = _nexusDownloadService.GetProgress();
        if (cur.State is DownloadState.Downloading or DownloadState.Installing)
        {
            return OperationResult.Fail("DOWNLOAD_BUSY", "Another mod download is already in progress.");
        }

        _ = Task.Run(() => InstallNxmLinkAsync(modId, fileId));
        return OperationResult.Ok("DOWNLOAD_STARTED", $"Downloading Nexus mod #{modId}...");
    }

    public OperationResult StartUpdateModFromNexus(string modId, Action<string>? openExternalUrl = null)
    {
        var active = ResolveActiveInstallation();
        if (active is null)
        {
            return OperationResult.Fail("NO_INSTALLATION", "Ready or Not installation folder is not configured.");
        }
        if (_processService.IsGameRunning(active.InstallPath))
        {
            return OperationResult.Fail("GAME_RUNNING", "Ready or Not is currently running. Close the game before updating mods.");
        }

        var meta = _metadataService.Get(modId);
        if (meta?.NexusModId is not int nexusModId || nexusModId <= 0)
        {
            return OperationResult.Fail("NO_NEXUS_ID", "Mod is not linked to a Nexus Mod ID.");
        }

        var acc = _nexusApi.GetAccountStatus();
        if (!acc.IsPremium)
        {
            var url = $"https://www.nexusmods.com/{NxmProtocolService.TargetGameDomain}/mods/{nexusModId}?tab=files";
            openExternalUrl?.Invoke(url);
            return OperationResult.Ok("OPENED_NEXUS_FILES", "Opened Nexus Mods files page. Click 'Mod Manager Download' to install.");
        }

        var upd = _modUpdateService.GetCachedUpdateInfo(modId);
        if (upd?.LatestFileId is not int latestFileId || latestFileId <= 0)
        {
            return OperationResult.Fail("NO_UPDATE_INFO", "Run 'Check Updates' first to fetch the latest file ID.");
        }

        var cur = _nexusDownloadService.GetProgress();
        if (cur.State is DownloadState.Downloading or DownloadState.Installing)
        {
            return OperationResult.Fail("DOWNLOAD_BUSY", "Another mod download is already in progress.");
        }

        var settings = _profileService.LoadSettings();
        var (profiles, _) = _profileService.LoadProfiles();
        var activeProfile = profiles.FirstOrDefault(p => p.Id.Equals(settings.ActiveProfileId, StringComparison.OrdinalIgnoreCase));
        bool preferVanillaStash = activeProfile is not null && !activeProfile.IsModdedMode;
        var paths = ModWorkspacePaths.FromInstallation(active, _publicModIoRootOverride);

        _ = Task.Run(async () =>
        {
            SuppressWatcherBriefly(1200);
            var res = await _nexusDownloadService.DownloadAndInstallAsync(
                active,
                paths,
                nexusModId,
                latestFileId,
                expectedVersion: upd.LatestVersion,
                expectedFileName: upd.LatestFileName,
                uploadedAtUtc: upd.LatestUploadedAtUtc,
                replaceModId: modId,
                preferVanillaStash: preferVanillaStash,
                onInstalledIds: addedIds =>
                {
                    if (addedIds.Count > 0 && activeProfile is not null && activeProfile.IsModdedMode)
                    {
                        _profileService.SyncMultipleModsToProfile(activeProfile, addedIds, true);
                        _profileService.SaveProfiles(profiles);
                    }
                }).ConfigureAwait(false);

            if (res.Success)
            {
                _modUpdateService.ClearCacheForMod(modId);
                Interlocked.Exchange(ref _workspaceDirty, 1);
            }
        });

        return OperationResult.Ok("DOWNLOAD_STARTED", $"Updating mod #{nexusModId}...");
    }

    public OperationResult CancelDownload() => _nexusDownloadService.CancelActiveDownload();

    public async Task<OperationResult> DownloadMissingCoopModsAsync(
        IReadOnlyList<MissingSharedModDto> missingMods,
        string? rawShareText = null,
        CancellationToken ct = default)
    {
        var active = ResolveActiveInstallation();
        if (active is null)
        {
            return OperationResult.Fail("NO_INSTALLATION", "Ready or Not installation folder is not configured.");
        }

        if (_processService.IsGameRunning(active.InstallPath))
        {
            return OperationResult.Fail("GAME_RUNNING", "Ready or Not is currently running. Close the game before downloading mods.");
        }

        var acc = _nexusApi.GetAccountStatus();
        if (!acc.IsPremium)
        {
            return OperationResult.Fail(
                "PREMIUM_REQUIRED",
                "Batch auto-download requires Nexus Mods Premium. Open each Nexus link and click 'Mod Manager Download'.");
        }

        var targets = missingMods.Where(m => m.NexusModId is > 0).ToList();
        if (targets.Count == 0)
        {
            return OperationResult.Fail("NO_DOWNLOADABLE_MODS", "None of the missing mods have a linked Nexus Mod ID.");
        }

        var paths = ModWorkspacePaths.FromInstallation(active, _publicModIoRootOverride);
        int installedCount = 0;
        var allAddedIds = new List<string>();

        for (int i = 0; i < targets.Count; i++)
        {
            if (ct.IsCancellationRequested) break;
            var item = targets[i];
            int nexusModId = item.NexusModId!.Value;
            int fileId = item.NexusFileId ?? 0;
            string? version = item.Version;
            DateTime? uploadedAt = null;

            if (fileId <= 0)
            {
                var filesRes = await _nexusApi.GetModFilesAsync(nexusModId, ct).ConfigureAwait(false);
                if (!filesRes.Success || filesRes.Data is null || filesRes.Data.Count == 0)
                {
                    continue;
                }

                var bestFile = filesRes.Data
                    .Where(f => string.Equals(f.CategoryName, "MAIN", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(f => f.IsPrimary)
                    .ThenByDescending(f => f.FileId)
                    .FirstOrDefault() ?? filesRes.Data[0];

                fileId = bestFile.FileId;
                version ??= bestFile.Version;
                uploadedAt = bestFile.UploadedAtUtc;
            }

            SuppressWatcherBriefly(1200);
            var dlRes = await _nexusDownloadService.DownloadAndInstallAsync(
                active,
                paths,
                nexusModId,
                fileId,
                expectedVersion: version,
                uploadedAtUtc: uploadedAt,
                preferVanillaStash: false,
                onInstalledIds: ids => allAddedIds.AddRange(ids),
                externalCt: ct,
                displayLabel: $"[{i + 1}/{targets.Count}] {item.DisplayName}").ConfigureAwait(false);

            if (!dlRes.Success)
            {
                if (dlRes.Code == "DOWNLOAD_CANCELLED" || dlRes.Code == "GAME_RUNNING")
                {
                    return dlRes;
                }
                continue;
            }

            installedCount++;
        }

        if (!string.IsNullOrWhiteSpace(rawShareText) && !_processService.IsGameRunning(active.InstallPath))
        {
            ApplySharedToCoop(rawShareText);
        }
        else if (allAddedIds.Count > 0)
        {
            var (profiles, _) = _profileService.LoadProfiles();
            var coop = profiles.FirstOrDefault(p => p.Id.Equals("coop", StringComparison.OrdinalIgnoreCase));
            if (coop is not null)
            {
                _profileService.SyncMultipleModsToProfile(coop, allAddedIds, true);
                _profileService.SaveProfiles(profiles);
            }
        }

        Interlocked.Exchange(ref _workspaceDirty, 1);
        return OperationResult.Ok("COOP_MISSING_DOWNLOADED", $"Installed {installedCount} of {targets.Count} missing mod(s) and synced Co-Op.");
    }

    public OperationResult StartDownloadMissingCoopMods(IReadOnlyList<MissingSharedModDto> missingMods, string? rawShareText = null)
    {
        var active = ResolveActiveInstallation();
        if (active is null)
        {
            return OperationResult.Fail("NO_INSTALLATION", "Ready or Not installation folder is not configured.");
        }
        if (_processService.IsGameRunning(active.InstallPath))
        {
            return OperationResult.Fail("GAME_RUNNING", "Ready or Not is currently running. Close the game before downloading mods.");
        }
        if (!_nexusApi.GetAccountStatus().IsPremium)
        {
            return OperationResult.Fail(
                "PREMIUM_REQUIRED",
                "Batch auto-download requires Nexus Mods Premium.");
        }

        var cur = _nexusDownloadService.GetProgress();
        if (cur.State is DownloadState.Downloading or DownloadState.Installing)
        {
            return OperationResult.Fail("DOWNLOAD_BUSY", "Another mod download is already in progress.");
        }

        _ = Task.Run(() => DownloadMissingCoopModsAsync(missingMods, rawShareText));
        return OperationResult.Ok("DOWNLOAD_STARTED", $"Downloading {missingMods.Count(m => m.NexusModId is > 0)} missing Co-Op mod(s)...");
    }

    public OperationResult AnalyzeLatestCrash()
    {
        var active = ResolveActiveInstallation();
        if (active is null)
        {
            return OperationResult.Fail("NO_INSTALLATION", "Ready or Not installation folder is not configured.");
        }

        var paths = ModWorkspacePaths.FromInstallation(active, _publicModIoRootOverride);
        var metaMap = _metadataService.LoadAll();
        var mods = _modEngine.Scan(paths).Mods
            .Select(m => metaMap.TryGetValue(m.Id, out var meta) ? m with { Metadata = meta } : m)
            .ToList();
        var vosienMods = _vosienModsService.ScanMods(active.InstallPath);

        var report = _crashAnalyzer.AnalyzeLatest(active, mods, vosienMods);
        return OperationResult.Ok("CRASH_ANALYZED", "Crash analysis complete.", data: report);
    }

    public string? GetCrashOrLogsFolder()
    {
        var active = ResolveActiveInstallation();
        if (active is null) return null;

        var savedRoot = CrashAnalyzerService.ResolveSavedRoot(active, _detectionEnv?.LocalAppData);
        var crashesDir = Path.Combine(savedRoot, "Crashes");
        if (Directory.Exists(crashesDir))
        {
            var latest = new DirectoryInfo(crashesDir).GetDirectories().OrderByDescending(d => d.LastWriteTimeUtc).FirstOrDefault();
            return latest?.FullName ?? crashesDir;
        }

        var logsDir = Path.Combine(savedRoot, "Logs");
        if (Directory.Exists(logsDir)) return logsDir;
        return Directory.Exists(savedRoot) ? savedRoot : null;
    }

    public OperationResult SaveVosienModConfig(string modId, IDictionary<string, string> updates)
    {
        var active = ResolveActiveInstallation(_profileService.LoadSettings(), _detector.DetectAll(_detectionEnv).ToList());
        if (active is null)
            return OperationResult.Fail("NO_INSTALL", "No Ready or Not installation selected.");
        if (_processService.IsGameRunning(active.InstallPath))
            return OperationResult.Fail("GAME_RUNNING", "Ready or Not is currently running. Close the game before modifying UE4SS mods.");
        SuppressWatcherBriefly();
        return _vosienModsService.SaveModConfig(active.InstallPath, modId, updates);
    }

    public OperationResult SetVosienModEnabled(string modId, bool enabled)
    {
        var active = ResolveActiveInstallation(_profileService.LoadSettings(), _detector.DetectAll(_detectionEnv).ToList());
        if (active is null)
            return OperationResult.Fail("NO_INSTALL", "No Ready or Not installation selected.");
        if (_processService.IsGameRunning(active.InstallPath))
            return OperationResult.Fail("GAME_RUNNING", "Ready or Not is currently running. Close the game before modifying UE4SS mods.");
        SuppressWatcherBriefly();
        return _vosienModsService.SetModEnabled(active.InstallPath, modId, enabled);
    }

    public OperationResult DismissMigrationNotice()
    {
        _lastLegacyMigrationNotice = null;
        return OperationResult.Ok("NOTICE_DISMISSED", "Notice dismissed.");
    }

    public OperationResult SetLanguage(string languageCode)
    {
        var settings = _profileService.LoadSettings();
        var norm = (languageCode ?? "auto").Trim().ToLowerInvariant();
        settings.Language = (norm == "auto" || SupportedLanguages.Contains(norm)) ? norm : "auto";
        _profileService.SaveSettings(settings);
        return OperationResult.Ok("LANGUAGE_UPDATED", $"Language set to {settings.Language}.");
    }

    public OperationResult SelectPlatform(GamePlatform platform)
    {
        var settings = _profileService.LoadSettings();
        settings.PreferredPlatform = platform;
        _profileService.SaveSettings(settings);
        _legacyMigrationChecked = false;
        ClearWatchers();
        return OperationResult.Ok("PLATFORM_SELECTED", $"Platform switched to {platform}.");
    }

    public OperationResult SetCustomGamePath(string folderPath)
    {
        var resolved = _detector.ResolveCustomInstallation(folderPath, env: _detectionEnv);
        if (resolved is null)
        {
            return OperationResult.Fail("INVALID_GAME_PATH", "Could not find 'ReadyOrNot\\Content\\Paks' inside the selected folder.");
        }

        var settings = _profileService.LoadSettings();
        settings.CustomGamePath = resolved.InstallPath;
        settings.PreferredPlatform = GamePlatform.Custom;
        _profileService.SaveSettings(settings);
        _legacyMigrationChecked = false;
        ClearWatchers();
        return OperationResult.Ok("CUSTOM_PATH_SET", $"Game path set to {resolved.InstallPath}.");
    }

    public OperationResult UpdatePreferences(LaunchMode launchMode, bool minimizeOnLaunch, bool includeModIoInSwitch)
    {
        var settings = _profileService.LoadSettings();
        settings.LaunchMode = launchMode;
        settings.MinimizeOnLaunch = minimizeOnLaunch;
        settings.IncludeModIoInSwitch = includeModIoInSwitch;
        _profileService.SaveSettings(settings);
        return OperationResult.Ok("SETTINGS_SAVED", "Preferences saved.");
    }

    public OperationResult ApplyProfile(string profileId, bool launchGameAfter = false)
    {
        var install = ResolveActiveInstallation();
        if (install is null)
        {
            return OperationResult.Fail("NO_INSTALLATION", "Ready or Not installation folder is not configured.");
        }

        if (_processService.IsGameRunning(install.InstallPath))
        {
            return OperationResult.Fail("GAME_RUNNING", "Ready or Not is currently running. Close the game before switching mods.");
        }

        var (profiles, _) = _profileService.LoadProfiles();
        var profile = profiles.FirstOrDefault(p => p.Id.Equals(profileId, StringComparison.OrdinalIgnoreCase));
        if (profile is null)
        {
            return OperationResult.Fail("PROFILE_NOT_FOUND", $"Profile '{profileId}' not found.");
        }

        var settings = _profileService.LoadSettings();
        var paths = ModWorkspacePaths.FromInstallation(install, _publicModIoRootOverride);

        var curDownload = _nexusDownloadService.GetProgress();
        if (curDownload.State is DownloadState.Downloading or DownloadState.Installing)
        {
            return OperationResult.Fail("WORKSPACE_BUSY", "A mod download or installation is currently in progress. Wait until it finishes before switching profiles.");
        }

        if (!_workspaceLock.Wait(0))
        {
            return OperationResult.Fail("WORKSPACE_BUSY", "Another workspace operation is already in progress.");
        }

        try
        {
            using var watcherGuard = BeginWatcherSuppression();

            // Re-check game state right before touching files on disk
            if (_processService.IsGameRunning(install.InstallPath))
            {
                return OperationResult.Fail("GAME_RUNNING", "Ready or Not is currently running. Close the game before switching mods.");
            }

            var modResult = _modEngine.ApplyProfile(paths, profile, settings.IncludeModIoInSwitch);
            if (!modResult.Success)
            {
                return modResult;
            }

            var warnings = new List<string>(modResult.Warnings);
            if (install.ConfigExists || File.Exists(install.ConfigIniPath))
            {
                var iniRes = _iniService.WriteChecksumSettings(install.ConfigIniPath, profile.DisableChecksum);
                if (!iniRes.Success)
                {
                    warnings.Add(iniRes.Message);
                }
            }
            else
            {
                warnings.Add("GameUserSettings.ini was not found yet (launch the game once to generate it).");
            }

            var ueRes = _vosienModsService.SetUe4ssLoaderEnabled(install.InstallPath, profile.EnableUe4ss);
            if (!ueRes.Success)
            {
                if (!profile.EnableUe4ss)
                {
                    return OperationResult.Fail(
                        "UE4SS_DISABLE_FAILED",
                        $"Cannot complete Vanilla profile switch because RE-UE4SS could not be disabled: {ueRes.Message}");
                }
                warnings.Add(ueRes.Message);
            }

            settings.ActiveProfileId = profile.Id;
            _profileService.SaveSettings(settings);

            if (launchGameAfter)
            {
                var launchRes = _processService.LaunchGame(install, settings.LaunchMode);
                if (!launchRes.Success)
                {
                    warnings.Add(launchRes.Message);
                }
            }

            return OperationResult.Ok("PROFILE_APPLIED", modResult.Message, warnings);
        }
        finally
        {
            _workspaceLock.Release();
        }
    }

    public OperationResult ToggleWorkspaceModded(bool enableModded)
    {
        var install = ResolveActiveInstallation();
        if (install is null)
        {
            return OperationResult.Fail("NO_INSTALLATION", "Ready or Not installation folder is not configured.");
        }

        if (_processService.IsGameRunning(install.InstallPath))
        {
            return OperationResult.Fail("GAME_RUNNING", "Ready or Not is currently running. Close the game first.");
        }

        var settings = _profileService.LoadSettings();
        var paths = ModWorkspacePaths.FromInstallation(install, _publicModIoRootOverride);
        SuppressWatcherBriefly();
        var res = _modEngine.SetWorkspaceModded(paths, enableModded, settings.IncludeModIoInSwitch);

        if (res.Success)
        {
            _vosienModsService.SetUe4ssLoaderEnabled(install.InstallPath, enableModded);

            if (!enableModded)
            {
                settings.ActiveProfileId = "vanilla";
            }
            else if (settings.ActiveProfileId == "vanilla")
            {
                settings.ActiveProfileId = "solo";
            }
            _profileService.SaveSettings(settings);
        }

        return res;
    }

    public OperationResult ToggleMod(string modId, bool enable)
    {
        var install = ResolveActiveInstallation();
        if (install is null)
        {
            return OperationResult.Fail("NO_INSTALLATION", "Ready or Not installation folder is not configured.");
        }

        if (_processService.IsGameRunning(install.InstallPath))
        {
            return OperationResult.Fail("GAME_RUNNING", "Ready or Not is currently running. Close the game first.");
        }

        var settings = _profileService.LoadSettings();
        var (profiles, _) = _profileService.LoadProfiles();
        var activeProfile = profiles.FirstOrDefault(p => p.Id.Equals(settings.ActiveProfileId, StringComparison.OrdinalIgnoreCase));
        bool preferVanillaStash = activeProfile is not null && !activeProfile.IsModdedMode;

        var paths = ModWorkspacePaths.FromInstallation(install, _publicModIoRootOverride);
        SuppressWatcherBriefly();
        var res = _modEngine.SetModEnabled(paths, modId, enable, preferVanillaStash);
        if (!res.Success)
        {
            return res;
        }

        if (activeProfile is not null && activeProfile.IsModdedMode)
        {
            _profileService.SyncModStateToProfile(activeProfile, modId, enable);
            _profileService.SaveProfiles(profiles);
        }

        return res;
    }

    public OperationResult SetBulkModsEnabled(IEnumerable<string> modIds, bool enable)
    {
        var install = ResolveActiveInstallation();
        if (install is null)
        {
            return OperationResult.Fail("NO_INSTALLATION", "Ready or Not installation folder is not configured.");
        }

        if (_processService.IsGameRunning(install.InstallPath))
        {
            return OperationResult.Fail("GAME_RUNNING", "Ready or Not is currently running. Close the game first.");
        }

        var idList = modIds.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (idList.Count == 0)
        {
            return OperationResult.Ok("MODS_BULK_UNCHANGED", "No matching mods.");
        }

        var settings = _profileService.LoadSettings();
        var (profiles, _) = _profileService.LoadProfiles();
        var activeProfile = profiles.FirstOrDefault(p => p.Id.Equals(settings.ActiveProfileId, StringComparison.OrdinalIgnoreCase));
        bool preferVanillaStash = activeProfile is not null && !activeProfile.IsModdedMode;

        var paths = ModWorkspacePaths.FromInstallation(install, _publicModIoRootOverride);
        SuppressWatcherBriefly();
        var res = _modEngine.SetBulkModsEnabled(paths, idList, enable, preferVanillaStash);
        if (!res.Success)
        {
            return res;
        }

        if (activeProfile is not null && activeProfile.IsModdedMode)
        {
            _profileService.SyncMultipleModsToProfile(activeProfile, idList, enable);
            _profileService.SaveProfiles(profiles);
        }

        return res;
    }

    public OperationResult RestoreIniBackup()
    {
        var install = ResolveActiveInstallation();
        if (install is null)
        {
            return OperationResult.Fail("NO_INSTALLATION", "Ready or Not installation folder is not configured.");
        }

        if (_processService.IsGameRunning(install.InstallPath))
        {
            return OperationResult.Fail("GAME_RUNNING", "Ready or Not is currently running. Close the game first.");
        }

        return _iniService.RestoreBackup(install.ConfigIniPath);
    }

    public OperationResult SetLaunchModeQuick(LaunchMode mode)
    {
        var settings = _profileService.LoadSettings();
        settings.LaunchMode = mode;
        _profileService.SaveSettings(settings);
        return OperationResult.Ok("LAUNCH_MODE_UPDATED", $"Launch mode set to {mode}.");
    }

    public OperationResult ExportProfileShareText(string profileId)
    {
        var install = ResolveActiveInstallation();
        if (install is null)
        {
            return OperationResult.Fail("NO_INSTALLATION", "Ready or Not installation folder is not configured.");
        }

        var (profiles, _) = _profileService.LoadProfiles();
        var profile = profiles.FirstOrDefault(p => p.Id.Equals(profileId, StringComparison.OrdinalIgnoreCase));
        if (profile is null)
        {
            return OperationResult.Fail("PROFILE_NOT_FOUND", "Profile was not found.");
        }

        var paths = ModWorkspacePaths.FromInstallation(install, _publicModIoRootOverride);
        var metaMap = _metadataService.LoadAll();
        var mods = _modEngine.Scan(paths).Mods
            .Select(m => metaMap.TryGetValue(m.Id, out var meta) ? m with { Metadata = meta } : m)
            .ToList();
        var shareText = _shareService.ExportShareText(profile, mods);
        return OperationResult.Ok("SHARE_EXPORTED", "Loadout share text ready.", data: shareText);
    }

    public OperationResult CompareSharedProfile(string rawText)
    {
        var install = ResolveActiveInstallation();
        if (install is null)
        {
            return OperationResult.Fail("NO_INSTALLATION", "Ready or Not installation folder is not configured.");
        }

        var paths = ModWorkspacePaths.FromInstallation(install, _publicModIoRootOverride);
        var metaMap = _metadataService.LoadAll();
        var mods = _modEngine.Scan(paths).Mods
            .Select(m => metaMap.TryGetValue(m.Id, out var meta) ? m with { Metadata = meta } : m)
            .ToList();
        bool isPremium = _nexusApi.GetAccountStatus().IsPremium;
        return _shareService.CompareSharedText(rawText, mods, isPremium);
    }

    public OperationResult ApplySharedToCoop(string rawText)
    {
        var install = ResolveActiveInstallation();
        if (install is null)
        {
            return OperationResult.Fail("NO_INSTALLATION", "Ready or Not installation folder is not configured.");
        }

        if (_processService.IsGameRunning(install.InstallPath))
        {
            return OperationResult.Fail("GAME_RUNNING", "Ready or Not is currently running. Close the game first.");
        }

        var paths = ModWorkspacePaths.FromInstallation(install, _publicModIoRootOverride);
        var metaMap = _metadataService.LoadAll();
        var mods = _modEngine.Scan(paths).Mods
            .Select(m => metaMap.TryGetValue(m.Id, out var meta) ? m with { Metadata = meta } : m)
            .ToList();
        var cmpRes = _shareService.CompareSharedText(rawText, mods, _nexusApi.GetAccountStatus().IsPremium);
        if (!cmpRes.Success || cmpRes.Data is not ProfileCompareResult cmp)
        {
            return cmpRes;
        }

        var (profiles, _) = _profileService.LoadProfiles();
        var coop = profiles.FirstOrDefault(p => p.Id.Equals("coop", StringComparison.OrdinalIgnoreCase));
        if (coop is null)
        {
            return OperationResult.Fail("PROFILE_NOT_FOUND", "Co-Op profile not found.");
        }

        coop.EnabledModIds = cmp.MatchedLocalModIds.ToList();
        coop.DisableChecksum = cmp.DisableChecksum;
        coop.EnableModIo = cmp.EnableModIo;
        _profileService.SaveProfiles(profiles);

        return ApplyProfile("coop", launchGameAfter: false);
    }

    public OperationResult SetChecksumDisabled(bool disableChecksum)
    {
        var install = ResolveActiveInstallation();
        if (install is null)
        {
            return OperationResult.Fail("NO_INSTALLATION", "Ready or Not installation folder is not configured.");
        }

        if (_processService.IsGameRunning(install.InstallPath))
        {
            return OperationResult.Fail("GAME_RUNNING", "Ready or Not is currently running. Close the game first.");
        }

        var res = _iniService.WriteChecksumSettings(install.ConfigIniPath, disableChecksum);
        if (res.Success)
        {
            var settings = _profileService.LoadSettings();
            var (profiles, _) = _profileService.LoadProfiles();
            var activeProfile = profiles.FirstOrDefault(p => p.Id.Equals(settings.ActiveProfileId, StringComparison.OrdinalIgnoreCase));
            if (activeProfile is not null && activeProfile.IsModdedMode)
            {
                activeProfile.DisableChecksum = disableChecksum;
                _profileService.SaveProfiles(profiles);
            }
        }
        return res;
    }

    public OperationResult CreateCustomProfile(string name, string description, bool disableChecksum, bool enableModIo)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return OperationResult.Fail("PROFILE_NAME_REQUIRED", "Profile name cannot be empty.");
        }

        var install = ResolveActiveInstallation();
        var enabledIds = new List<string>();
        if (install is not null)
        {
            var paths = ModWorkspacePaths.FromInstallation(install, _publicModIoRootOverride);
            enabledIds = _modEngine.Scan(paths).Mods.Where(m => m.IsEnabled).Select(m => m.Id).ToList();
        }

        var (profiles, _) = _profileService.LoadProfiles();
        var slug = new string(name.Trim().ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
        if (string.IsNullOrWhiteSpace(slug)) slug = "custom";
        var id = $"{slug}-{Guid.NewGuid().ToString("N")[..6]}";

        var created = new ModProfile
        {
            Id = id,
            Name = name.Trim(),
            BuiltInType = BuiltInProfileType.Custom,
            Description = description.Trim(),
            IsModdedMode = true,
            EnableModIo = enableModIo,
            DisableChecksum = disableChecksum,
            TrackNewModsAsEnabled = false,
            EnabledModIds = enabledIds
        };

        profiles.Add(created);
        _profileService.SaveProfiles(profiles);

        var settings = _profileService.LoadSettings();
        settings.ActiveProfileId = created.Id;
        _profileService.SaveSettings(settings);

        return OperationResult.Ok("PROFILE_CREATED", $"Profile '{created.Name}' created.");
    }

    public OperationResult DeleteProfile(string profileId)
    {
        var (profiles, _) = _profileService.LoadProfiles();
        var target = profiles.FirstOrDefault(p => p.Id.Equals(profileId, StringComparison.OrdinalIgnoreCase));
        if (target is null)
        {
            return OperationResult.Fail("PROFILE_NOT_FOUND", "Profile was not found.");
        }

        if (target.IsBuiltIn)
        {
            return OperationResult.Fail("CANNOT_DELETE_BUILTIN", "Built-in profiles cannot be deleted.");
        }

        profiles.Remove(target);
        _profileService.SaveProfiles(profiles);

        var settings = _profileService.LoadSettings();
        if (string.Equals(settings.ActiveProfileId, profileId, StringComparison.OrdinalIgnoreCase))
        {
            settings.ActiveProfileId = "solo";
            _profileService.SaveSettings(settings);
        }

        return OperationResult.Ok("PROFILE_DELETED", $"Deleted profile '{target.Name}'.");
    }

    public OperationResult SaveCurrentSelectionToProfile(string profileId)
    {
        var install = ResolveActiveInstallation();
        if (install is null)
        {
            return OperationResult.Fail("NO_INSTALLATION", "Ready or Not installation folder is not configured.");
        }

        var (profiles, _) = _profileService.LoadProfiles();
        var profile = profiles.FirstOrDefault(p => p.Id.Equals(profileId, StringComparison.OrdinalIgnoreCase));
        if (profile is null)
        {
            return OperationResult.Fail("PROFILE_NOT_FOUND", "Profile was not found.");
        }

        if (!profile.IsModdedMode)
        {
            return OperationResult.Fail("PROFILE_READONLY", "Vanilla profile always keeps all mods disabled.");
        }

        var paths = ModWorkspacePaths.FromInstallation(install, _publicModIoRootOverride);
        var scan = _modEngine.Scan(paths);

        if (profile.TrackNewModsAsEnabled)
        {
            profile.DisabledModIds = scan.Mods.Where(m => !m.IsEnabled).Select(m => m.Id).ToList();
        }
        else
        {
            profile.EnabledModIds = scan.Mods.Where(m => m.IsEnabled).Select(m => m.Id).ToList();
        }

        _profileService.SaveProfiles(profiles);
        return OperationResult.Ok("PROFILE_SYNCED", $"Saved current mod selection to '{profile.Name}'.");
    }

    public OperationResult InstallModFiles(IEnumerable<string> inputPaths)
    {
        var install = ResolveActiveInstallation();
        if (install is null)
        {
            return OperationResult.Fail("NO_INSTALLATION", "Ready or Not installation folder is not configured.");
        }

        if (_processService.IsGameRunning(install.InstallPath))
        {
            return OperationResult.Fail("GAME_RUNNING", "Ready or Not is currently running. Close the game first.");
        }

        var settings = _profileService.LoadSettings();
        var (profiles, _) = _profileService.LoadProfiles();
        var activeProfile = profiles.FirstOrDefault(p => p.Id.Equals(settings.ActiveProfileId, StringComparison.OrdinalIgnoreCase));
        bool preferVanillaStash = activeProfile is not null && !activeProfile.IsModdedMode;

        var paths = ModWorkspacePaths.FromInstallation(install, _publicModIoRootOverride);
        SuppressWatcherBriefly();
        var (res, addedIds) = _modEngine.InstallModFiles(paths, inputPaths, preferVanillaStash);

        if (res.Success && addedIds.Count > 0)
        {
            if (activeProfile is not null && activeProfile.IsModdedMode)
            {
                _profileService.SyncMultipleModsToProfile(activeProfile, addedIds, true);
                _profileService.SaveProfiles(profiles);
            }
        }

        return res;
    }

    public OperationResult DeleteMod(string modId, bool sendToRecycleBin = true)
    {
        var install = ResolveActiveInstallation();
        if (install is null)
        {
            return OperationResult.Fail("NO_INSTALLATION", "Ready or Not installation folder is not configured.");
        }

        if (_processService.IsGameRunning(install.InstallPath))
        {
            return OperationResult.Fail("GAME_RUNNING", "Ready or Not is currently running. Close the game first.");
        }

        var paths = ModWorkspacePaths.FromInstallation(install, _publicModIoRootOverride);
        SuppressWatcherBriefly();
        var res = _modEngine.DeleteMod(paths, modId, sendToRecycleBin);

        if (res.Success)
        {
            var (profiles, _) = _profileService.LoadProfiles();
            foreach (var p in profiles)
            {
                p.EnabledModIds.RemoveAll(id => id.Equals(modId, StringComparison.OrdinalIgnoreCase));
                p.DisabledModIds.RemoveAll(id => id.Equals(modId, StringComparison.OrdinalIgnoreCase));
            }
            _profileService.SaveProfiles(profiles);
        }

        return res;
    }

    public OperationResult GetIntroSkipStatus()
    {
        var install = ResolveActiveInstallation();
        if (install is null)
        {
            return OperationResult.Fail("NO_INSTALLATION", "Ready or Not installation folder is not configured.");
        }

        return OperationResult.Ok("INTRO_SKIP_STATUS", "Intro skip status retrieved.", data: _introSkipService.GetStatus(install.InstallPath));
    }

    public OperationResult SetIntroSkipEnabled(bool enabled)
    {
        var install = ResolveActiveInstallation();
        if (install is null)
        {
            return OperationResult.Fail("NO_INSTALLATION", "Ready or Not installation folder is not configured.");
        }

        if (_processService.IsGameRunning(install.InstallPath))
        {
            return OperationResult.Fail("GAME_RUNNING", "Ready or Not is currently running. Close the game before modifying intro videos.");
        }

        SuppressWatcherBriefly();
        return _introSkipService.SetEnabled(install.InstallPath, enabled);
    }

    public OperationResult LaunchGame()
    {
        var install = ResolveActiveInstallation();
        if (install is null)
        {
            return OperationResult.Fail("NO_INSTALLATION", "Ready or Not installation folder is not configured.");
        }

        var settings = _profileService.LoadSettings();
        return _processService.LaunchGame(install, settings.LaunchMode);
    }

    private GameInstallation? ResolveActiveInstallation()
    {
        var settings = _profileService.LoadSettings();
        var detected = _detector.DetectAll(_detectionEnv).ToList();
        return ResolveActiveInstallation(settings, detected);
    }

    private GameInstallation? ResolveActiveInstallation(AppSettings settings, List<GameInstallation> detected)
    {
        if (settings.PreferredPlatform == GamePlatform.Custom && !string.IsNullOrWhiteSpace(settings.CustomGamePath))
        {
            var custom = _detector.ResolveCustomInstallation(settings.CustomGamePath, GamePlatform.Custom, _detectionEnv);
            if (custom is not null) return custom;
        }

        if (settings.PreferredPlatform is GamePlatform.Steam or GamePlatform.Epic)
        {
            var preferred = detected.FirstOrDefault(d => d.Platform == settings.PreferredPlatform);
            if (preferred is not null) return preferred;
        }

        if (!string.IsNullOrWhiteSpace(settings.CustomGamePath))
        {
            var customFallback = _detector.ResolveCustomInstallation(settings.CustomGamePath, env: _detectionEnv);
            if (customFallback is not null) return customFallback;
        }

        return detected.FirstOrDefault();
    }

    public static readonly IReadOnlySet<string> SupportedLanguages =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "en", "tr", "de", "fr", "es", "it", "pt", "pl", "ru", "zh", "ja", "ko"
        };

    public static string ResolveLanguage(string configured, CultureInfo? uiCulture = null)
    {
        if (!string.IsNullOrWhiteSpace(configured) && SupportedLanguages.Contains(configured.Trim()))
        {
            return configured.Trim().ToLowerInvariant();
        }

        var iso = (uiCulture ?? CultureInfo.CurrentUICulture).TwoLetterISOLanguageName.ToLowerInvariant();
        return SupportedLanguages.Contains(iso) ? iso : "en";
    }

    private void SuppressWatcherBriefly(int milliseconds = 450)
    {
        var untilTicks = DateTimeOffset.UtcNow.AddMilliseconds(milliseconds).UtcTicks;
        Interlocked.Exchange(ref _suppressWatcherUntilUtcTicks, untilTicks);
    }

    private IDisposable BeginWatcherSuppression(int trailingCooldownMs = 450)
    {
        Interlocked.Increment(ref _watcherSuppressDepth);
        return new WatcherSuppressionScope(this, trailingCooldownMs);
    }

    private sealed class WatcherSuppressionScope : IDisposable
    {
        private readonly AppController _owner;
        private readonly int _trailingMs;
        private int _disposed;

        public WatcherSuppressionScope(AppController owner, int trailingMs)
        {
            _owner = owner;
            _trailingMs = trailingMs;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _owner.SuppressWatcherBriefly(_trailingMs);
                Interlocked.Decrement(ref _owner._watcherSuppressDepth);
            }
        }
    }

    private void EnsureWatchersForInstallation(GameInstallation install, ModWorkspacePaths paths)
    {
        if (_disposed) return;

        var ue4ssMods = VosienModsConfigService.GetUe4ssModsRoot(install.InstallPath);
        var candidateDirs = new[]
        {
            paths.PaksDir,
            paths.ActiveModsDir,
            paths.SwitchRoot,
            paths.PublicModIoDir,
            ue4ssMods
        };

        var existingDirs = candidateDirs
            .Where(d => !string.IsNullOrWhiteSpace(d) && Directory.Exists(d))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(d => d, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var key = $"{install.InstallPath}|{string.Join("|", existingDirs)}";

        lock (_watcherLock)
        {
            if (_disposed || string.Equals(_watchedInstallKey, key, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            ClearWatchersLocked();
            _watchedInstallKey = key;

            foreach (var dir in existingDirs)
            {
                try
                {
                    var watcher = new FileSystemWatcher(dir)
                    {
                        IncludeSubdirectories = true,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                        EnableRaisingEvents = true
                    };
                    watcher.Created += OnWatcherChanged;
                    watcher.Deleted += OnWatcherChanged;
                    watcher.Renamed += OnWatcherRenamed;
                    watcher.Changed += OnWatcherChanged;
                    watcher.Error += OnWatcherError;
                    _watchers.Add(watcher);
                }
                catch
                {
                    // Tolerate inaccessible or transient directories
                }
            }
        }
    }

    private void OnWatcherChanged(object sender, FileSystemEventArgs e) => ScheduleDirtyFlag();

    private void OnWatcherRenamed(object sender, RenamedEventArgs e) => ScheduleDirtyFlag();

    private void OnWatcherError(object sender, ErrorEventArgs e) => ScheduleDirtyFlag();

    private void ScheduleDirtyFlag()
    {
        if (_disposed) return;
        if (Volatile.Read(ref _watcherSuppressDepth) > 0 ||
            DateTimeOffset.UtcNow.UtcTicks < Interlocked.Read(ref _suppressWatcherUntilUtcTicks))
        {
            return;
        }

        lock (_watcherLock)
        {
            if (_disposed) return;
            _debounceTimer ??= new Timer(_ =>
            {
                if (_disposed) return;
                if (DateTimeOffset.UtcNow.UtcTicks >= Interlocked.Read(ref _suppressWatcherUntilUtcTicks))
                {
                    Interlocked.Exchange(ref _workspaceDirty, 1);
                }
            }, null, Timeout.Infinite, Timeout.Infinite);

            try
            {
                _debounceTimer.Change(120, Timeout.Infinite);
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    private void ClearWatchers()
    {
        lock (_watcherLock)
        {
            ClearWatchersLocked();
        }
    }

    private void ClearWatchersLocked()
    {
        _watchedInstallKey = null;
        foreach (var w in _watchers)
        {
            try
            {
                w.EnableRaisingEvents = false;
                w.Created -= OnWatcherChanged;
                w.Deleted -= OnWatcherChanged;
                w.Renamed -= OnWatcherRenamed;
                w.Changed -= OnWatcherChanged;
                w.Error -= OnWatcherError;
                w.Dispose();
            }
            catch
            {
            }
        }
        _watchers.Clear();
    }

    public async Task<OperationResult> CheckAppUpdateAsync(
        bool manual,
        string? currentVersionOverride = null,
        CancellationToken cancellationToken = default)
    {
        var settings = _profileService.LoadSettings();
        var lang = settings.Language;
        if (string.IsNullOrWhiteSpace(lang) || string.Equals(lang, "auto", StringComparison.OrdinalIgnoreCase))
        {
            lang = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        }

        var currentVersion = string.IsNullOrWhiteSpace(currentVersionOverride) ? "2.0.3" : currentVersionOverride.Trim();
        var info = await _appUpdateService.CheckForUpdateAsync(
            currentVersion,
            lang,
            settings.DismissedUpdateVersion,
            cancellationToken).ConfigureAwait(false);

        if (info.CheckStatus == AppUpdateCheckStatus.Failed)
        {
            return OperationResult.Fail("APP_UPDATE_CHECK_FAILED", "Could not check for application updates.");
        }

        if (info.CheckStatus == AppUpdateCheckStatus.UpdateAvailable)
        {
            return OperationResult.Ok("APP_UPDATE_AVAILABLE", $"Version {info.LatestVersion} is available.", data: info);
        }

        return OperationResult.Ok("APP_UP_TO_DATE", "Application is up to date.", data: info);
    }

    public OperationResult DismissAppUpdate(string? version)
    {
        var normalized = AppUpdateService.NormalizeVersionString(version);
        if (string.IsNullOrEmpty(normalized))
        {
            return OperationResult.Fail("INVALID_ARGUMENT", "Version is required.");
        }

        var settings = _profileService.LoadSettings();
        settings.DismissedUpdateVersion = normalized;
        _profileService.SaveSettings(settings);
        return OperationResult.Ok("APP_UPDATE_DISMISSED", $"Dismissed update {normalized}.", data: new { dismissedVersion = normalized });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        lock (_watcherLock)
        {
            ClearWatchersLocked();
            try
            {
                _debounceTimer?.Dispose();
            }
            catch
            {
            }
            _debounceTimer = null;
        }
        _discordPresence.Dispose();
    }
}
