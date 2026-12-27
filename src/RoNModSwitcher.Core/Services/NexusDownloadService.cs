using RoNModSwitcher.Core.Models;

namespace RoNModSwitcher.Core.Services;

public sealed class NexusDownloadService
{
    private readonly NexusApiService _api;
    private readonly ModEngine _modEngine;
    private readonly ModMetadataService _metadataService;
    private readonly GameProcessService _processService;
    private readonly VosienModsConfigService _vosienModsService;
    private readonly HttpClient _downloadHttp;
    private readonly string _tempDownloadsDir;

    private readonly object _stateLock = new();
    private DownloadProgressSnapshot _progress = new();
    private CancellationTokenSource? _activeCts;
    private SemaphoreSlim? _workspaceLock;

    public void SetWorkspaceLock(SemaphoreSlim workspaceLock)
    {
        _workspaceLock = workspaceLock;
    }

    public NexusDownloadService(
        NexusApiService api,
        ModEngine modEngine,
        ModMetadataService metadataService,
        GameProcessService processService,
        HttpClient? downloadHttpClient = null,
        string? tempDownloadsDirOverride = null,
        VosienModsConfigService? vosienModsService = null)
    {
        _api = api;
        _modEngine = modEngine;
        _metadataService = metadataService;
        _processService = processService;
        _vosienModsService = vosienModsService ?? new VosienModsConfigService();
        _downloadHttp = downloadHttpClient ?? new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
        _tempDownloadsDir = string.IsNullOrWhiteSpace(tempDownloadsDirOverride)
            ? Path.Combine(Path.GetTempPath(), "RoNModSwitcher", "Downloads")
            : tempDownloadsDirOverride;
    }

    public DownloadProgressSnapshot GetProgress()
    {
        lock (_stateLock)
        {
            return _progress;
        }
    }

    public OperationResult CancelActiveDownload()
    {
        lock (_stateLock)
        {
            if (_activeCts is null || _progress.State is not (DownloadState.Downloading or DownloadState.Installing))
            {
                return OperationResult.Ok("NO_ACTIVE_DOWNLOAD", "No active download to cancel.");
            }
            _activeCts.Cancel();
        }
        return OperationResult.Ok("DOWNLOAD_CANCELLING", "Cancelling download...");
    }

    public async Task<OperationResult> DownloadAndInstallAsync(
        GameInstallation install,
        ModWorkspacePaths paths,
        int modId,
        int fileId,
        string? nxmKey = null,
        long? nxmExpires = null,
        string? expectedVersion = null,
        string? expectedFileName = null,
        DateTime? uploadedAtUtc = null,
        string? replaceModId = null,
        bool preferVanillaStash = false,
        Action<IReadOnlyList<string>>? onInstalledIds = null,
        CancellationToken externalCt = default,
        string? displayLabel = null)
    {
        if (_processService.IsGameRunning(install.InstallPath))
        {
            return OperationResult.Fail("GAME_RUNNING", "Ready or Not is currently running. Close the game before installing mods.");
        }

        CancellationTokenSource linkedCts;
        lock (_stateLock)
        {
            if (_progress.State is DownloadState.Downloading or DownloadState.Installing)
            {
                return OperationResult.Fail("DOWNLOAD_BUSY", "Another mod download is already in progress.");
            }

            _activeCts?.Dispose();
            _activeCts = CancellationTokenSource.CreateLinkedTokenSource(externalCt);
            linkedCts = _activeCts;
            _progress = new DownloadProgressSnapshot
            {
                State = DownloadState.Downloading,
                FileName = displayLabel ?? expectedFileName ?? $"nexus-{modId}-{fileId}.zip",
                ModId = modId,
                FileId = fileId,
                Percent = 0
            };
        }

        string? tempFilePath = null;
        try
        {
            var linksRes = await _api.GetDownloadLinksAsync(modId, fileId, nxmKey, nxmExpires, linkedCts.Token).ConfigureAwait(false);
            if (!linksRes.Success || linksRes.Data is null || linksRes.Data.Count == 0)
            {
                SetFailed(linksRes.Message);
                return OperationResult.Fail(linksRes.Code, linksRes.Message);
            }

            var cdnUrl = linksRes.Data[0];
            if (!Uri.TryCreate(cdnUrl, UriKind.Absolute, out var parsedCdnUri) ||
                !parsedCdnUri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                SetFailed("Rejected non-HTTPS Nexus download URL.");
                return OperationResult.Fail("INVALID_DOWNLOAD_URL", "Only HTTPS download links are allowed.");
            }

            var fileName = ResolveSafeFileName(expectedFileName, cdnUrl, modId, fileId);
            Directory.CreateDirectory(_tempDownloadsDir);
            tempFilePath = Path.Combine(_tempDownloadsDir, $"{Guid.NewGuid():N}_{fileName}");

            UpdateProgress(p => p with { FileName = displayLabel ?? fileName });

            using (var resp = await _downloadHttp.GetAsync(cdnUrl, HttpCompletionOption.ResponseHeadersRead, linkedCts.Token).ConfigureAwait(false))
            {
                resp.EnsureSuccessStatusCode();
                long? totalBytes = resp.Content.Headers.ContentLength;

                await using var netStream = await resp.Content.ReadAsStreamAsync(linkedCts.Token).ConfigureAwait(false);
                await using var fs = new FileStream(tempFilePath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

                var buffer = new byte[81920];
                long downloaded = 0;
                int bytesRead;
                while ((bytesRead = await netStream.ReadAsync(buffer, linkedCts.Token).ConfigureAwait(false)) > 0)
                {
                    await fs.WriteAsync(buffer.AsMemory(0, bytesRead), linkedCts.Token).ConfigureAwait(false);
                    downloaded += bytesRead;
                    double pct = totalBytes is > 0 ? Math.Round(downloaded * 100.0 / totalBytes.Value, 1) : 0;
                    UpdateProgress(p => p with { BytesDownloaded = downloaded, TotalBytes = totalBytes, Percent = pct });
                }
            }

            if (_processService.IsGameRunning(install.InstallPath))
            {
                SetFailed("Ready or Not was started during download. Installation aborted.");
                return OperationResult.Fail("GAME_RUNNING", "Ready or Not is currently running. Close the game before installing mods.");
            }

            UpdateProgress(p => p with { State = DownloadState.Installing, Percent = 100 });

            bool lockAcquired = false;
            var activeLock = _workspaceLock;
            if (activeLock is not null)
            {
                await activeLock.WaitAsync(linkedCts.Token).ConfigureAwait(false);
                lockAcquired = true;
            }

            try
            {
                if (_processService.IsGameRunning(install.InstallPath))
                {
                    SetFailed("Ready or Not was started during download. Installation aborted.");
                    return OperationResult.Fail("GAME_RUNNING", "Ready or Not is currently running. Close the game before installing mods.");
                }

                var archiveMd5 = ModMetadataService.ComputeFileMd5Hex(tempFilePath);
                OperationResult installRes;
                List<string> targetUnitIds;

                var archiveType = Path.GetExtension(tempFilePath).Equals(".zip", StringComparison.OrdinalIgnoreCase)
                    ? ModEngine.DetectArchiveType(tempFilePath)
                    : ModEngine.ModArchiveType.Pak;

                if (archiveType == ModEngine.ModArchiveType.Corrupt)
                {
                    SetFailed("Downloaded archive is corrupted or unreadable.");
                    return OperationResult.Fail("CORRUPT_ARCHIVE", "Downloaded zip archive is corrupted or invalid.");
                }

                if (archiveType == ModEngine.ModArchiveType.Ue4ssLua)
                {
                    var (ueRes, ueModId) = _vosienModsService.InstallUe4ssModArchive(
                        install.InstallPath,
                        tempFilePath,
                        nexusModId: modId,
                        isGameRunning: false);
                    installRes = ueRes;
                    targetUnitIds = !string.IsNullOrWhiteSpace(ueModId)
                        ? [$"ue4ss:{ueModId}"]
                        : [];
                }
                else
                {
                    var (pakRes, addedIds) = _modEngine.InstallModFiles(paths, new[] { tempFilePath }, preferVanillaStash);
                    installRes = pakRes;
                    targetUnitIds = addedIds.ToList();
                }

                if (!installRes.Success)
                {
                    SetFailed(installRes.Message);
                    return installRes;
                }

                if (targetUnitIds.Count == 0 && !string.IsNullOrWhiteSpace(replaceModId))
                {
                    targetUnitIds.Add(replaceModId);
                }

                foreach (var uid in targetUnitIds)
                {
                    _metadataService.Upsert(new ModMetadataEntry
                    {
                        ModId = uid,
                        Source = ModSource.Nexus,
                        NexusGameDomain = NxmProtocolService.TargetGameDomain,
                        NexusModId = modId,
                        NexusFileId = fileId,
                        Version = expectedVersion,
                        ArchiveFileName = fileName,
                        ArchiveMd5 = archiveMd5,
                        InstalledAtUtc = DateTime.UtcNow,
                        UploadedAtUtc = uploadedAtUtc ?? DateTime.UtcNow
                    });
                }

                if (!string.IsNullOrWhiteSpace(replaceModId) &&
                    !targetUnitIds.Contains(replaceModId, StringComparer.OrdinalIgnoreCase))
                {
                    _modEngine.DeleteMod(paths, replaceModId, sendToRecycleBin: true);
                }

                onInstalledIds?.Invoke(targetUnitIds);

                UpdateProgress(p => p with { State = DownloadState.Completed, Percent = 100 });
                return OperationResult.Ok("NEXUS_MOD_INSTALLED", $"Installed Nexus mod #{modId} ({fileName}).", data: targetUnitIds);
            }
            finally
            {
                if (lockAcquired) activeLock!.Release();
            }
        }
        catch (OperationCanceledException)
        {
            UpdateProgress(p => p with { State = DownloadState.Cancelled, ErrorMessage = "Download cancelled." });
            return OperationResult.Fail("DOWNLOAD_CANCELLED", "Download cancelled.");
        }
        catch (Exception ex)
        {
            SetFailed(ex.Message);
            return OperationResult.Fail("DOWNLOAD_FAILED", ex.Message);
        }
        finally
        {
            if (!string.IsNullOrWhiteSpace(tempFilePath))
            {
                try { if (File.Exists(tempFilePath)) File.Delete(tempFilePath); } catch { }
            }
        }
    }

    private void UpdateProgress(Func<DownloadProgressSnapshot, DownloadProgressSnapshot> updater)
    {
        lock (_stateLock)
        {
            _progress = updater(_progress);
        }
    }

    private void SetFailed(string error)
    {
        lock (_stateLock)
        {
            _progress = _progress with { State = DownloadState.Failed, ErrorMessage = error };
        }
    }

    private static string ResolveSafeFileName(string? expectedFileName, string cdnUrl, int modId, int fileId)
    {
        var candidate = expectedFileName;
        if (string.IsNullOrWhiteSpace(candidate) && Uri.TryCreate(cdnUrl, UriKind.Absolute, out var uri))
        {
            candidate = Path.GetFileName(uri.AbsolutePath);
        }

        if (string.IsNullOrWhiteSpace(candidate))
        {
            candidate = $"nexus_{modId}_{fileId}.zip";
        }

        foreach (var ch in Path.GetInvalidFileNameChars())
        {
            candidate = candidate.Replace(ch, '_');
        }
        return candidate;
    }
}
