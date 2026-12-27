using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Web.WebView2.Core;
using RoNModSwitcher.Core.Models;
using RoNModSwitcher.Core.Services;

namespace RoNModSwitcher.App.Bridge;

public sealed class AppBridge
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    private readonly AppController _controller;
    private readonly Func<string?> _pickGameFolder;
    private readonly Func<string[]> _pickModFiles;
    private readonly Action _minimizeWindow;
    private readonly Action<string> _copyToClipboard;
    private readonly Action<string>? _openFolderOverride;
    private readonly Action<string>? _openExternalUrlOverride;

    public AppBridge(
        AppController controller,
        Func<string?> pickGameFolder,
        Func<string[]> pickModFiles,
        Action minimizeWindow,
        Action<string> copyToClipboard,
        Action<string>? openFolderOverride = null,
        Action<string>? openExternalUrlOverride = null)
    {
        _controller = controller;
        _pickGameFolder = pickGameFolder;
        _pickModFiles = pickModFiles;
        _minimizeWindow = minimizeWindow;
        _copyToClipboard = copyToClipboard;
        _openFolderOverride = openFolderOverride;
        _openExternalUrlOverride = openExternalUrlOverride;
    }

    public string HandleMessage(
        string rawJson,
        CoreWebView2WebMessageReceivedEventArgs? args = null,
        IReadOnlyList<string>? preExtractedDroppedPaths = null)
    {
        string requestId = string.Empty;
        try
        {
            using var doc = JsonDocument.Parse(rawJson);
            var root = doc.RootElement;

            // If JS passed a string via postMessage(JSON.stringify(...)), WebMessageAsJson wraps it as a JSON string
            JsonDocument? innerDoc = null;
            if (root.ValueKind == JsonValueKind.String)
            {
                var innerJson = root.GetString();
                if (!string.IsNullOrWhiteSpace(innerJson))
                {
                    innerDoc = JsonDocument.Parse(innerJson);
                    root = innerDoc.RootElement;
                }
            }

            using (innerDoc)
            {
                requestId = root.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String
                    ? idEl.GetString() ?? string.Empty
                    : string.Empty;

                var action = root.TryGetProperty("action", out var actEl) && actEl.ValueKind == JsonValueKind.String
                    ? actEl.GetString() ?? string.Empty
                    : string.Empty;

                var payload = root.TryGetProperty("payload", out var payEl) ? payEl : default;

                var (opResult, includeSnapshot) = ExecuteAction(action, payload, args, preExtractedDroppedPaths);
                var snapshot = includeSnapshot ? _controller.GetSnapshot() : null;

                return JsonSerializer.Serialize(new
                {
                    id = requestId,
                    action,
                    result = opResult,
                    snapshot
                }, JsonOptions);
            }
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new
            {
                id = requestId,
                action = "error",
                result = OperationResult.Fail("BRIDGE_ERROR", ex.Message),
                snapshot = (WorkspaceSnapshot?)null
            }, JsonOptions);
        }
    }

    private (OperationResult Result, bool IncludeSnapshot) ExecuteAction(
        string action,
        JsonElement payload,
        CoreWebView2WebMessageReceivedEventArgs? args,
        IReadOnlyList<string>? preExtractedDroppedPaths = null)
    {
        switch (action)
        {
            case "getState":
                return (OperationResult.Ok("STATE_READY", "OK"), true);

            case "pollStatus":
                return (OperationResult.Ok("STATUS_POLLED", "OK", data: _controller.PollStatus()), false);

            case "getConflictReport":
                return (_controller.GetConflictReport(), false);

            case "getNxmStatus":
                return (_controller.GetNxmStatus(), false);

            case "registerNxmHandler":
                return (_controller.RegisterNxmHandler(), true);

            case "unregisterNxmHandler":
            {
                var force = GetBool(payload, "force", defaultValue: false);
                return (_controller.UnregisterNxmHandler(force), true);
            }

            case "handleNxmUri":
            {
                var uri = GetString(payload, "uri") ?? string.Empty;
                var res = _controller.HandleNxmUriAsync(uri).GetAwaiter().GetResult();
                return (res, true);
            }

            case "setAutoInstallNxm":
            {
                var enabled = GetBool(payload, "enabled", defaultValue: true);
                return (_controller.SetAutoInstallNxm(enabled), true);
            }

            case "setDiscordRpc":
            {
                var enabled = GetBool(payload, "enabled", defaultValue: true);
                return (_controller.SetDiscordRpc(enabled), true);
            }

            case "dismissPendingNxm":
            {
                var modId = GetInt(payload, "modId");
                var fileId = GetInt(payload, "fileId");
                return (_controller.DismissPendingNxm(modId, fileId), true);
            }

            case "updateModMetadata":
            {
                var modId = GetString(payload, "modId") ?? string.Empty;
                int? nexusModId = GetNullableInt(payload, "nexusModId");
                var version = GetString(payload, "version");
                return (_controller.UpdateModMetadata(modId, nexusModId, version), true);
            }

            case "startNexusOAuthLogin":
            {
                var res = Task.Run(() => _controller.StartNexusOAuthLoginAsync()).GetAwaiter().GetResult();
                return (res, true);
            }

            case "disconnectNexusAccount":
                return (_controller.DisconnectNexusAccount(), true);

            case "validateNexusAccount":
            {
                var res = Task.Run(() => _controller.ValidateNexusAccountAsync()).GetAwaiter().GetResult();
                return (res, true);
            }

            case "matchModsByMd5":
            {
                var res = Task.Run(() => _controller.MatchModsByMd5Async()).GetAwaiter().GetResult();
                return (res, true);
            }

            case "checkModUpdates":
            {
                var res = Task.Run(() => _controller.CheckModUpdatesAsync()).GetAwaiter().GetResult();
                return (res, true);
            }

            case "smartCheckModUpdates":
            {
                var res = Task.Run(() => _controller.SmartCheckAndMatchUpdatesAsync()).GetAwaiter().GetResult();
                return (res, true);
            }

            case "updateSingleMod":
            {
                var modId = GetString(payload, "modId") ?? string.Empty;
                var nexusModId = GetInt(payload, "nexusModId");
                var fileId = GetInt(payload, "fileId");
                var res = Task.Run(() => _controller.UpdateSingleModFromNexusAsync(modId, nexusModId, fileId > 0 ? fileId : null)).GetAwaiter().GetResult();
                if (res.Success && res.Code == "OPEN_NEXUS_FILES_PAGE" && res.Data is not null)
                {
                    var urlProp = res.Data.GetType().GetProperty("url")?.GetValue(res.Data)?.ToString();
                    if (!string.IsNullOrWhiteSpace(urlProp) &&
                        Uri.TryCreate(urlProp, UriKind.Absolute, out var parsedUrl) &&
                        parsedUrl.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                    {
                        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(parsedUrl.AbsoluteUri) { UseShellExecute = true }); } catch { }
                    }
                }
                return (res, true);
            }

            case "checkAppUpdate":
            {
                var manual = GetBool(payload, "manual", false);
                var res = Task.Run(() => _controller.CheckAppUpdateAsync(manual)).GetAwaiter().GetResult();
                return (res, false);
            }

            case "dismissAppUpdate":
            {
                var version = GetString(payload, "version");
                return (_controller.DismissAppUpdate(version), true);
            }

            case "openAppUpdateDownload":
            {
                var url = AppUpdateService.ValidateDownloadUrl(GetString(payload, "url"));
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
                    return (OperationResult.Ok("APP_UPDATE_DOWNLOAD_OPENED", "Opened download page.", data: new { url }), false);
                }
                catch (Exception ex)
                {
                    return (OperationResult.Fail("APP_UPDATE_DOWNLOAD_OPEN_FAILED", ex.Message), false);
                }
            }

            case "installNxmLink":
            {
                var modId = GetInt(payload, "modId");
                var fileId = GetInt(payload, "fileId");
                return (_controller.StartInstallNxmLink(modId, fileId), true);
            }

            case "updateModFromNexus":
            {
                var modId = GetString(payload, "modId") ?? string.Empty;
                return (_controller.StartUpdateModFromNexus(modId, OpenExternalUrlSafe), true);
            }

            case "cancelDownload":
                return (_controller.CancelDownload(), true);

            case "prioritizeModOver":
            {
                var winnerModId = GetString(payload, "winnerModId") ?? string.Empty;
                var loserModId = GetString(payload, "loserModId") ?? string.Empty;
                return (_controller.PrioritizeModOver(winnerModId, loserModId), true);
            }

            case "resetModPriority":
            {
                var modId = GetString(payload, "modId") ?? string.Empty;
                return (_controller.ResetModPriority(modId), true);
            }

            case "downloadMissingSharedMods":
            {
                var rawText = GetString(payload, "rawText");
                var list = new List<MissingSharedModDto>();
                if (payload.ValueKind == JsonValueKind.Object &&
                    payload.TryGetProperty("missingMods", out var arr) &&
                    arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in arr.EnumerateArray())
                    {
                        var dto = JsonSerializer.Deserialize<MissingSharedModDto>(item.GetRawText(), JsonOptions);
                        if (dto is not null) list.Add(dto);
                    }
                }
                return (_controller.StartDownloadMissingCoopMods(list, rawText), true);
            }

            case "analyzeLatestCrash":
                return (_controller.AnalyzeLatestCrash(), false);

            case "openCrashFolder":
            {
                var folder = _controller.GetCrashOrLogsFolder();
                if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
                {
                    return (OperationResult.Fail("CRASH_FOLDER_MISSING", "No Saved\\Crashes or Saved\\Logs folder found yet."), false);
                }
                OpenFolder(folder);
                return (OperationResult.Ok("OPENED", "Opened crash/logs folder."), false);
            }

            case "dismissNotice":
                return (_controller.DismissMigrationNotice(), true);

            case "setLanguage":
            {
                var lang = GetString(payload, "language") ?? "auto";
                return (_controller.SetLanguage(lang), true);
            }

            case "selectPlatform":
            {
                var pStr = GetString(payload, "platform");
                if (!Enum.TryParse<GamePlatform>(pStr, ignoreCase: true, out var platform))
                {
                    return (OperationResult.Fail("INVALID_PLATFORM", "Invalid platform value."), false);
                }
                return (_controller.SelectPlatform(platform), true);
            }

            case "browseGameFolder":
            {
                var picked = _pickGameFolder();
                if (string.IsNullOrWhiteSpace(picked))
                {
                    return (OperationResult.Ok("CANCELLED", "Folder selection cancelled."), false);
                }
                return (_controller.SetCustomGamePath(picked), true);
            }

            case "applyProfile":
            {
                var profileId = GetString(payload, "profileId") ?? string.Empty;
                var launch = GetBool(payload, "launchAfter");
                var res = _controller.ApplyProfile(profileId, launch);
                if (res.Success && launch)
                {
                    MaybeMinimizeOnLaunch();
                }
                return (res, true);
            }

            case "createProfile":
            {
                var name = GetString(payload, "name") ?? string.Empty;
                var desc = GetString(payload, "description") ?? string.Empty;
                var disableChecksum = GetBool(payload, "disableChecksum", defaultValue: true);
                var enableModIo = GetBool(payload, "enableModIo", defaultValue: true);
                return (_controller.CreateCustomProfile(name, desc, disableChecksum, enableModIo), true);
            }

            case "deleteProfile":
            {
                var profileId = GetString(payload, "profileId") ?? string.Empty;
                return (_controller.DeleteProfile(profileId), true);
            }

            case "saveProfileSelection":
            {
                var profileId = GetString(payload, "profileId") ?? string.Empty;
                return (_controller.SaveCurrentSelectionToProfile(profileId), true);
            }

            case "toggleWorkspace":
            {
                var enableModded = GetBool(payload, "enableModded");
                return (_controller.ToggleWorkspaceModded(enableModded), true);
            }

            case "toggleMod":
            {
                var modId = GetString(payload, "modId") ?? string.Empty;
                var enable = GetBool(payload, "enable");
                return (_controller.ToggleMod(modId, enable), true);
            }

            case "setBulkMods":
            {
                var ids = new List<string>();
                if (payload.ValueKind == JsonValueKind.Object &&
                    payload.TryGetProperty("modIds", out var arr) &&
                    arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in arr.EnumerateArray())
                    {
                        var val = item.GetString();
                        if (!string.IsNullOrWhiteSpace(val)) ids.Add(val);
                    }
                }
                var enable = GetBool(payload, "enable");
                return (_controller.SetBulkModsEnabled(ids, enable), true);
            }

            case "restoreIniBackup":
                return (_controller.RestoreIniBackup(), true);

            case "setLaunchModeQuick":
            {
                var modeStr = GetString(payload, "launchMode");
                if (!Enum.TryParse<LaunchMode>(modeStr, ignoreCase: true, out var mode))
                {
                    return (OperationResult.Fail("INVALID_LAUNCH_MODE", "Invalid launch mode."), false);
                }
                return (_controller.SetLaunchModeQuick(mode), true);
            }

            case "exportProfile":
            {
                var profileId = GetString(payload, "profileId") ?? string.Empty;
                var copy = GetBool(payload, "copy", defaultValue: false);
                var res = _controller.ExportProfileShareText(profileId);
                if (res.Success && copy && res.Data is string text)
                {
                    _copyToClipboard(text);
                    res = res with { Code = "COPIED" };
                }
                return (res, false);
            }

            case "compareSharedProfile":
            {
                var rawText = GetString(payload, "rawText") ?? string.Empty;
                return (_controller.CompareSharedProfile(rawText), false);
            }

            case "applySharedToCoop":
            {
                var rawText = GetString(payload, "rawText") ?? string.Empty;
                return (_controller.ApplySharedToCoop(rawText), true);
            }

            case "copyToClipboard":
            {
                var text = GetString(payload, "text") ?? string.Empty;
                if (string.IsNullOrWhiteSpace(text))
                {
                    return (OperationResult.Fail("EMPTY_TEXT", "Nothing to copy."), false);
                }
                _copyToClipboard(text);
                return (OperationResult.Ok("COPIED", "Copied to clipboard."), false);
            }

            case "setChecksumDisabled":
            {
                var disable = GetBool(payload, "disable");
                return (_controller.SetChecksumDisabled(disable), true);
            }

            case "getIntroSkipStatus":
                return (_controller.GetIntroSkipStatus(), false);

            case "setIntroSkipEnabled":
            {
                var enabled = GetBool(payload, "enabled");
                return (_controller.SetIntroSkipEnabled(enabled), true);
            }

            case "deleteMod":
            {
                var modId = GetString(payload, "modId") ?? string.Empty;
                return (_controller.DeleteMod(modId, sendToRecycleBin: true), true);
            }

            case "browseAndInstallMods":
            {
                var files = _pickModFiles();
                if (files.Length == 0)
                {
                    return (OperationResult.Ok("CANCELLED", "No files selected."), false);
                }
                return (_controller.InstallModFiles(files), true);
            }

            case "filesDropped":
            {
                var droppedPaths = preExtractedDroppedPaths is not null
                    ? preExtractedDroppedPaths.ToList()
                    : ExtractDroppedPaths(args);
                if (droppedPaths.Count == 0)
                {
                    return (OperationResult.Fail("NO_DROPPED_PATHS", "Could not read dropped file paths from Windows Explorer."), false);
                }
                return (_controller.InstallModFiles(droppedPaths), true);
            }

            case "updatePreferences":
            {
                var modeStr = GetString(payload, "launchMode");
                if (!Enum.TryParse<LaunchMode>(modeStr, ignoreCase: true, out var launchMode))
                {
                    launchMode = LaunchMode.PlatformUri;
                }
                var minimize = GetBool(payload, "minimizeOnLaunch");
                var includeModIo = GetBool(payload, "includeModIoInSwitch", defaultValue: true);
                return (_controller.UpdatePreferences(launchMode, minimize, includeModIo), true);
            }

            case "launchGame":
            {
                var res = _controller.LaunchGame();
                if (res.Success)
                {
                    MaybeMinimizeOnLaunch();
                }
                return (res, true);
            }

            case "openModsFolder":
            {
                var snap = _controller.GetSnapshot();
                if (snap.ModSummary is null || string.IsNullOrWhiteSpace(snap.ModSummary.ActiveModsPath))
                {
                    return (OperationResult.Fail("NO_INSTALLATION", "No active mods folder found."), false);
                }
                Directory.CreateDirectory(snap.ModSummary.ActiveModsPath);
                OpenFolder(snap.ModSummary.ActiveModsPath);
                return (OperationResult.Ok("OPENED", "Opened ~mods folder."), false);
            }

            case "openDisabledFolder":
            {
                var snap = _controller.GetSnapshot();
                if (snap.ModSummary is null || string.IsNullOrWhiteSpace(snap.ModSummary.DisabledModsPath))
                {
                    return (OperationResult.Fail("NO_INSTALLATION", "No disabled mods folder found."), false);
                }
                Directory.CreateDirectory(snap.ModSummary.DisabledModsPath);
                OpenFolder(snap.ModSummary.DisabledModsPath);
                return (OperationResult.Ok("OPENED", "Opened disabled mods folder."), false);
            }

            case "openIniFolder":
            {
                var snap = _controller.GetSnapshot();
                if (snap.ActiveInstallation is null)
                {
                    return (OperationResult.Fail("NO_INSTALLATION", "No active installation."), false);
                }
                var dir = Path.GetDirectoryName(snap.ActiveInstallation.ConfigIniPath);
                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
                {
                    return (OperationResult.Fail("INI_FOLDER_MISSING", "Config folder does not exist yet. Launch the game once."), false);
                }
                OpenFolder(dir);
                return (OperationResult.Ok("OPENED", "Opened config folder."), false);
            }

            case "openExternalUrl":
            {
                var url = GetString(payload, "url");
                if (string.IsNullOrWhiteSpace(url) ||
                    !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                    uri.Scheme != Uri.UriSchemeHttps)
                {
                    return (OperationResult.Fail("INVALID_URL", "Only HTTPS URLs can be opened."), false);
                }

                if (_openExternalUrlOverride is not null)
                {
                    _openExternalUrlOverride(uri.ToString());
                }
                else
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = uri.ToString(),
                        UseShellExecute = true
                    });
                }
                return (OperationResult.Ok("OPENED_URL", "Opened external link."), false);
            }

            case "setVosienModEnabled":
            {
                var modId = GetString(payload, "modId") ?? string.Empty;
                var enabled = GetBool(payload, "enabled");
                return (_controller.SetVosienModEnabled(modId, enabled), true);
            }

            case "saveVosienModConfig":
            {
                var modId = GetString(payload, "modId") ?? string.Empty;
                var updates = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (payload.ValueKind == JsonValueKind.Object &&
                    payload.TryGetProperty("updates", out var updEl) &&
                    updEl.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in updEl.EnumerateObject())
                    {
                        updates[prop.Name] = prop.Value.ValueKind switch
                        {
                            JsonValueKind.True => "true",
                            JsonValueKind.False => "false",
                            JsonValueKind.Number => prop.Value.GetRawText(),
                            JsonValueKind.String => prop.Value.GetString() ?? string.Empty,
                            _ => prop.Value.ToString()
                        };
                    }
                }
                return (_controller.SaveVosienModConfig(modId, updates), true);
            }

            case "installVosienModFromNexus":
            {
                var modId = GetString(payload, "modId") ?? string.Empty;
                var res = _controller.InstallVosienModFromNexusAsync(modId).GetAwaiter().GetResult();
                if (res.Success && res.Code == "OPEN_NEXUS_FILES_PAGE" && res.Data is not null)
                {
                    var urlProp = res.Data.GetType().GetProperty("url")?.GetValue(res.Data)?.ToString();
                    if (!string.IsNullOrWhiteSpace(urlProp))
                    {
                        try
                        {
                            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(urlProp) { UseShellExecute = true });
                        }
                        catch { /* Ignore browser launch failure in headless/test */ }
                    }
                }
                return (res, true);
            }

            default:
                return (OperationResult.Fail("UNKNOWN_ACTION", $"Unknown action '{action}'."), false);
        }
    }

    private void MaybeMinimizeOnLaunch()
    {
        var snap = _controller.GetSnapshot();
        if (snap.Settings.MinimizeOnLaunch)
        {
            _minimizeWindow();
        }
    }

    public static List<string> ExtractDroppedPaths(CoreWebView2WebMessageReceivedEventArgs? args)
    {
        var paths = new List<string>();
        if (args is null) return paths;
        try
        {
            var additional = args.AdditionalObjects;
            if (additional is null) return paths;

            foreach (var obj in additional)
            {
                if (obj is CoreWebView2File file && !string.IsNullOrWhiteSpace(file.Path))
                {
                    paths.Add(file.Path);
                }
            }
        }
        catch
        {
            // Ignore restricted additional objects
        }
        return paths;
    }

    private void OpenExternalUrlSafe(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            return;

        if (_openExternalUrlOverride is not null)
        {
            _openExternalUrlOverride(uri.ToString());
        }
        else
        {
            Process.Start(new ProcessStartInfo { FileName = uri.ToString(), UseShellExecute = true });
        }
    }

    private void OpenFolder(string path)
    {
        if (_openFolderOverride is not null)
        {
            _openFolderOverride(path);
            return;
        }

        Process.Start(new ProcessStartInfo
        {
            FileName = "explorer.exe",
            Arguments = $"\"{path}\"",
            UseShellExecute = true
        });
    }

    private static string? GetString(JsonElement el, string name)
    {
        if (el.ValueKind != JsonValueKind.Object) return null;
        return el.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;
    }

    private static bool GetBool(JsonElement el, string name, bool defaultValue = false)
    {
        if (el.ValueKind != JsonValueKind.Object) return defaultValue;
        if (!el.TryGetProperty(name, out var prop)) return defaultValue;
        return prop.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => defaultValue
        };
    }

    private static int GetInt(JsonElement el, string name, int defaultValue = 0)
    {
        if (el.ValueKind != JsonValueKind.Object) return defaultValue;
        if (!el.TryGetProperty(name, out var prop)) return defaultValue;
        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out int v)) return v;
        if (prop.ValueKind == JsonValueKind.String && int.TryParse(prop.GetString(), out int sv)) return sv;
        return defaultValue;
    }

    private static int? GetNullableInt(JsonElement el, string name)
    {
        if (el.ValueKind != JsonValueKind.Object) return null;
        if (!el.TryGetProperty(name, out var prop) || prop.ValueKind == JsonValueKind.Null) return null;
        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out int v) && v > 0) return v;
        if (prop.ValueKind == JsonValueKind.String && int.TryParse(prop.GetString(), out int sv) && sv > 0) return sv;
        return null;
    }
}
