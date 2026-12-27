using System.Globalization;
using System.IO;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using RoNModSwitcher.Core.Models;

namespace RoNModSwitcher.Core.Services;

public sealed class VosienModsConfigService
{
    public const string DefaultCatalogUrl = "https://raw.githubusercontent.com/korv3xa/ron-mod-switcher/main/vosien-catalog.json";
    private static readonly TimeSpan CatalogCacheTtl = TimeSpan.FromHours(6);

    private sealed record FieldSchema(
        string Key,
        string Label,
        string ValueType,
        string DefaultValue,
        string[]? Options = null,
        double? Min = null,
        double? Max = null,
        double? Step = null,
        bool Advanced = false,
        IReadOnlyDictionary<string, string>? LabelTranslations = null,
        string? Description = null,
        IReadOnlyDictionary<string, string>? DescriptionTranslations = null);

    private sealed record ModSchema(
        string Id,
        string DisplayName,
        string Description,
        FieldSchema[] Fields,
        bool UseOverrideFile = true,
        int? NexusModId = null,
        string? NexusUrl = null,
        string? Version = null,
        string ConfigRelativePath = "scripts/config.lua",
        IReadOnlyDictionary<string, string>? DescriptionTranslations = null);

    private readonly string _cacheDir;
    private readonly HttpClient _http;
    private readonly string _catalogUrl;
    private readonly object _remoteLock = new();
    private IReadOnlyList<ModSchema> _remoteSchemas = Array.Empty<ModSchema>();
    private DateTime _lastRemoteAttemptUtc = DateTime.MinValue;

    public VosienModsConfigService(
        string? cacheDirectory = null,
        HttpClient? httpClient = null,
        string? catalogUrl = null)
    {
        _cacheDir = string.IsNullOrWhiteSpace(cacheDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RoNModSwitcher")
            : cacheDirectory;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
        _catalogUrl = string.IsNullOrWhiteSpace(catalogUrl) ? DefaultCatalogUrl : catalogUrl.Trim();
        LoadRemoteCatalogFromDiskCache();
    }

    private static readonly ModSchema[] Catalog =
    [
        new(
            "RoNNVGIRSync",
            "NVG & IR Laser Sync",
            "Auto-switches visible flashlight/laser and IR laser when toggling NVGs.",
            [
                new("ToggleKey", "Toggle Auto-Sync Key", "key", "F5"),
                new("EnabledByDefault", "Enabled by Default", "bool", "true"),
                new("ForceIRLaserOnNVG", "Force IR Laser on NVG", "bool", "true"),
                new("DisableVisibleLightOnNVG", "Disable Flashlight on NVG", "bool", "true"),
                new("DisableVisibleLaserOnNVG", "Disable Visible Laser on NVG", "bool", "true"),
                new("RestoreVisibleOnNVGOff", "Restore Light/Laser on NVG Off", "bool", "true"),
                new("SyncOnWeaponSwitch", "Sync on Weapon Switch", "bool", "true"),
                new("ShowToastNotifications", "HUD Notifications", "bool", "true"),
                new("Language", "Language", "enum", "auto", ["auto", "en", "tr", "de", "fr", "es", "it", "pt", "pl", "ru", "zh", "ja", "ko"], Advanced: true),
                new("DebugLog", "Debug Logging", "bool", "false", Advanced: true)
            ]),
        new(
            "RoNSmartMagRepack",
            "Smart Mag Repack",
            "Consolidates partial magazines with Low-Ready posture, animations & FMOD audio.",
            [
                new("RepackKey", "Repack Magazines Key", "key", "HOME"),
                new("InspectKey", "Inspect Magazines Key", "key", "END"),
                new("BaseDelayMs", "Base Repack Delay (ms)", "int", "2500", null, 0, 10000, 100),
                new("PerMagDelayMs", "Per-Mag Delay (ms)", "int", "1400", null, 0, 5000, 100),
                new("SlowWalkMultiplier", "Walk Speed Multiplier", "float", "0.16", null, 0.05, 1.0, 0.05),
                new("SkipActiveMag", "Skip Active Magazine", "bool", "false"),
                new("ForceLowReady", "Lower Weapon (Low Ready)", "bool", "true"),
                new("PlayMagCheckAnim", "Play MagCheck Animation", "bool", "true"),
                new("PlayMagSounds", "Play Mag/Bullet Sounds", "bool", "true"),
                new("ShowToastNotifications", "HUD Notifications", "bool", "true"),
                new("StepByStepTransfer", "Step-by-Step Transfer", "bool", "true"),
                new("InterruptOnCombatAction", "Interrupt on Combat Action", "bool", "true"),
                new("InterruptOnDamage", "Interrupt on Damage", "bool", "true"),
                new("AllowManualCancel", "Allow Manual Cancel", "bool", "true"),
                new("SortMagsAfterRepack", "Sort Mags After Repack", "bool", "true"),
                new("AllowSecondaryWeapons", "Allow Secondary Weapons", "bool", "true"),
                new("WarnOnMultiplayerClient", "Warn on Co-Op Client", "bool", "true"),
                new("ShowProgressHud", "Show Live Progress HUD", "bool", "false"),
                new("ProgressHudPosition", "Progress HUD Position", "enum", "bottom-center", ["bottom-center", "top-center", "bottom-right"]),
                new("GroupInspectByAmmoType", "Group Inspect by Ammo Type", "bool", "true"),
                new("Language", "Language", "enum", "auto", ["auto", "en", "tr", "de", "fr", "es", "it", "pt", "pl", "ru", "zh", "ja", "ko"], Advanced: true),
                new("DebugLog", "Debug Logging", "bool", "false", Advanced: true)
            ]),
        new(
            "RoNSmartLoadout",
            "Smart Map Loadout",
            "Cycle/apply saved presets in HQ and bind presets directly to maps.",
            [
                new("CyclePresetKey", "Cycle Preset Key", "key", "PAGE_UP"),
                new("ApplyPresetKey", "Apply Preset Key", "key", "PAGE_DOWN"),
                new("BindMapKey", "Bind Map Key", "key", "INSERT"),
                new("AutoApplySavedMapBindings", "Auto-Apply Map Bindings", "bool", "true"),
                new("ShowToastNotifications", "HUD Notifications", "bool", "true"),
                new("Language", "Language", "enum", "auto", ["auto", "en", "tr", "de", "fr", "es", "it", "pt", "pl", "ru", "zh", "ja", "ko"], Advanced: true),
                new("DebugLog", "Debug Logging", "bool", "false", Advanced: true)
            ]),
        new(
            "RoNLiveRankHUD",
            "Live S-Rank HUD",
            "Real-time score, max projected rank & ROE penalty breakdown HUD.",
            [
                new("ToggleKey", "Toggle HUD Key", "key", "F10"),
                new("ModeKey", "Switch Mode Key", "key", "F11"),
                new("StartVisible", "Start Visible", "bool", "true"),
                new("DefaultMode", "Default Mode", "enum", "detailed", ["detailed", "compact", "minimal"]),
                new("Position", "HUD Position", "enum", "top-left", ["top-left", "top-right", "bottom-left", "bottom-right"]),
                new("ShowOnlyInMission", "Show Only in Mission", "bool", "true"),
                new("AlertOnSRankLost", "Alert on S-Rank Lost", "bool", "true"),
                new("AlertOnNewPenalty", "Alert on New Penalty", "bool", "true"),
                new("AlertOnSRankReady", "Alert on S-Rank Ready", "bool", "true"),
                new("HotReloadOnToggle", "Hot-Reload on Toggle", "bool", "true"),
                new("HudOpacity", "HUD Opacity", "float", "1.0", null, 0.3, 1.0, 0.05),
                new("TextShadow", "Text Shadow", "bool", "true"),
                new("FontSize", "Font Size", "int", "13", null, 10, 24, 1),
                new("OffsetX", "Horizontal Offset (X)", "int", "24", null, 0, 1000, 2),
                new("OffsetY", "Vertical Offset (Y)", "int", "20", null, 0, 1000, 2),
                new("RefreshMs", "Refresh Interval (ms)", "int", "350", null, 100, 2000, 50),
                new("Language", "Language", "enum", "auto", ["auto", "en", "tr", "de", "fr", "es", "it", "pt", "pl", "ru", "zh", "ja", "ko"]),
                new("DebugLog", "Debug Logging", "bool", "false")
            ],
            UseOverrideFile: true),
        new(
            "RoNClearShield",
            "Clear Tactical Shield",
            "Makes tactical/ballistic shield glass clear at runtime without editing .pak files.",
            [
                new("Enabled", "Enable Mod", "bool", "true"),
                new("Preset", "Preset", "enum", "realistic", ["realistic", "ultra_clear", "custom"]),
                new("GlassOpacity", "Glass Opacity", "float", "0.28", null, 0.12, 1.0, 0.01),
                new("CrackIntensity", "Crack Intensity", "float", "0.25", null, 0.0, 1.0, 0.05),
                new("DirtIntensity", "Dirt Intensity", "float", "0.15", null, 0.0, 1.0, 0.05),
                new("ReduceFirstPersonOverlay", "Reduce 1P Overlay", "bool", "true"),
                new("ApplyInHQ", "Apply in HQ", "bool", "true"),
                new("ShowToastNotifications", "HUD Notifications", "bool", "true"),
                new("Language", "Language", "enum", "auto", ["auto", "en", "tr", "de", "fr", "es", "it", "pt", "pl", "ru", "zh", "ja", "ko"]),
                new("DebugLog", "Debug Logging", "bool", "false")
            ],
            UseOverrideFile: true),
        new(
            "RoNRescueUnstuck",
            "Evidence Rescue",
            "Recovers floor-clipped or unreachable weapons/evidence safely without breaking S-Rank.",
            [
                new("Enabled", "Enable Mod", "bool", "true"),
                new("EnableEvidenceRescue", "Enable Evidence Rescue", "bool", "true"),
                new("RescueEvidenceKey", "Rescue Evidence Key", "key", "UP"),
                new("ScanStuckKey", "Scan Evidence Key", "key", "RIGHT"),
                new("OnlyRescueNormalAfterChaosCleared", "Only Rescue Normal After Chaos", "bool", "true"),
                new("CooldownSeconds", "Cooldown (sec)", "float", "2.0", null, 0.5, 10.0, 0.5),
                new("WarnOnMultiplayerClient", "Warn on Co-Op Client", "bool", "true"),
                new("ShowToastNotifications", "HUD Notifications", "bool", "true"),
                new("ToastDurationSeconds", "Toast Duration (sec)", "float", "4.0", null, 1.0, 10.0, 0.5),
                new("EvidenceBuriedZThreshold", "Buried Z Threshold (cm)", "float", "-45.0", null, -200.0, 0.0, 5.0),
                new("EvidenceMaxScanDistance", "Evidence Max Scan Dist (cm)", "float", "15000.0", null, 1000.0, 50000.0, 500.0),
                new("EvidencePlaceForwardDistance", "Evidence Forward Offset (cm)", "float", "85.0", null, 50.0, 200.0, 5.0),
                new("EvidencePlaceHeightOffset", "Evidence Height Offset (cm)", "float", "35.0", null, 0.0, 100.0, 5.0),
                new("EvidenceBatchLimit", "Evidence Batch Limit", "int", "1", null, 1, 10, 1),
                new("Language", "Language", "enum", "auto", ["auto", "en", "tr", "de", "fr", "es", "it", "pt", "pl", "ru", "zh", "ja", "ko"]),
                new("DebugLog", "Debug Logging", "bool", "false")
            ],
            UseOverrideFile: true),
        new(
            "RoNGen12ExtendedMag",
            "Gen-12 Extended Mag",
            "Upgrades Genesis Arms Gen-12 shotgun magazine capacity (default 10) with anti-refill protection and optional visual mag extension.",
            [
                new("Enabled", "Mod Enabled", "bool", "true"),
                new("TargetMagCapacity", "Target Magazine Capacity", "int", "10", ["5", "8", "10", "12", "15"], 5, 20, 1),
                new("ApplyToReserveMags", "Apply to Reserve Mags", "bool", "true"),
                new("ApplyInHQ", "Active in HQ Firing Range", "bool", "true"),
                new("EnableVisualMagExtension", "Visual Magazine Extension", "bool", "true"),
                new("VisualScaleZ", "Magazine Vertical Scale (Z)", "float", "1.55", null, 0.5, 2.5, 0.05),
                new("VisualOffsetZ", "Magazine Vertical Offset (cm)", "float", "-2.5", null, -15.0, 15.0, 0.5),
                new("WarnOnMultiplayerClient", "Warn on Co-Op Client", "bool", "true"),
                new("ShowToastNotifications", "HUD Notifications", "bool", "true"),
                new("Language", "Language", "enum", "auto", ["auto", "en", "tr", "de", "fr", "es", "it", "pt", "pl", "ru", "zh", "ja", "ko"]),
                new("DebugLog", "Debug Logging & F2 Dump", "bool", "false")
            ],
            UseOverrideFile: true)
    ];

    public static string GetUe4ssModsRoot(string installPath)
        => Path.Combine(installPath, "ReadyOrNot", "Binaries", "Win64", "ue4ss", "Mods");

    public static string GetLegacyUe4ssModsRoot(string installPath)
        => Path.Combine(installPath, "ReadyOrNot", "Binaries", "Win64", "Mods");

    public static bool IsSafeModId(string? modId)
    {
        if (string.IsNullOrWhiteSpace(modId)) return false;
        if (modId is "." or "..") return false;
        if (modId.Contains("..", StringComparison.Ordinal)) return false;
        return Regex.IsMatch(modId, @"^[A-Za-z0-9._-]+$");
    }

    private static (string? ModsRoot, string? ModDir) ResolveModDirectory(string installPath, string modId)
    {
        if (!IsSafeModId(modId))
            return (null, null);

        var primaryRoot = GetUe4ssModsRoot(installPath);
        var primaryRootFull = Path.GetFullPath(primaryRoot + Path.DirectorySeparatorChar);
        var primaryDir = Path.GetFullPath(Path.Combine(primaryRoot, modId));
        if (primaryDir.StartsWith(primaryRootFull, StringComparison.OrdinalIgnoreCase) && Directory.Exists(primaryDir))
            return (primaryRoot, primaryDir);

        var fallbackRoot = GetLegacyUe4ssModsRoot(installPath);
        var fallbackRootFull = Path.GetFullPath(fallbackRoot + Path.DirectorySeparatorChar);
        var fallbackDir = Path.GetFullPath(Path.Combine(fallbackRoot, modId));
        if (fallbackDir.StartsWith(fallbackRootFull, StringComparison.OrdinalIgnoreCase) && Directory.Exists(fallbackDir))
            return (fallbackRoot, fallbackDir);

        return (null, null);
    }

    public static IReadOnlyDictionary<string, bool> GetCatalogOverrideFlags()
        => Catalog.ToDictionary(m => m.Id, m => m.UseOverrideFile, StringComparer.OrdinalIgnoreCase);

    public (int? NexusModId, string? NexusUrl) GetModNexusInfo(string? installPath, string modId)
    {
        var schema = GetMergedSchemas(installPath).FirstOrDefault(m => string.Equals(m.Id, modId, StringComparison.OrdinalIgnoreCase));
        if (schema is null) return GetCatalogNexusInfo(modId);
        var url = schema.NexusUrl ?? (schema.NexusModId.HasValue
            ? $"https://www.nexusmods.com/readyornot/mods/{schema.NexusModId.Value}"
            : null);
        return (schema.NexusModId, url);
    }

    public static (int? NexusModId, string? NexusUrl) GetCatalogNexusInfo(string modId)
    {
        var schema = Catalog.FirstOrDefault(m => string.Equals(m.Id, modId, StringComparison.OrdinalIgnoreCase));
        if (schema is null) return (null, null);
        var url = schema.NexusUrl ?? (schema.NexusModId.HasValue
            ? $"https://www.nexusmods.com/readyornot/mods/{schema.NexusModId.Value}"
            : null);
        return (schema.NexusModId, url);
    }

    public (OperationResult Result, string? ModId) InstallUe4ssModArchive(
        string installPath,
        string zipPath,
        int? nexusModId = null,
        bool isGameRunning = false)
    {
        if (isGameRunning)
            return (OperationResult.Fail("GAME_RUNNING", "Ready or Not is currently running. Close the game before installing UE4SS mods."), null);

        if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath))
            return (OperationResult.Fail("ARCHIVE_NOT_FOUND", "Mod archive file was not found."), null);

        var ue4ssDir = Path.Combine(installPath, "ReadyOrNot", "Binaries", "Win64", "ue4ss");
        if (!Directory.Exists(ue4ssDir))
            return (OperationResult.Fail("UE4SS_NOT_INSTALLED", "RE-UE4SS is not installed in ReadyOrNot\\Binaries\\Win64\\ue4ss."), null);

        var modsRoot = GetUe4ssModsRoot(installPath);
        Directory.CreateDirectory(modsRoot);

        using var archive = System.IO.Compression.ZipFile.OpenRead(zipPath);
        var entries = new List<(System.IO.Compression.ZipArchiveEntry Entry, string RelPath)>();

        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name))
                continue;

            var normalized = entry.FullName.Replace('\\', '/').TrimStart('/');
            if (normalized.Contains("..", StringComparison.Ordinal))
                continue;

            // Strip known UE4SS prefixes (including accidental repeated Mods/ segments)
            string rel = normalized;
            foreach (var prefix in new[]
            {
                "ReadyOrNot/Binaries/Win64/ue4ss/Mods/",
                "Binaries/Win64/ue4ss/Mods/",
                "ue4ss/Mods/",
                "Mods/"
            })
            {
                var idx = rel.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
                if (idx >= 0)
                {
                    rel = rel[(idx + prefix.Length)..];
                    break;
                }
            }
            while (rel.StartsWith("Mods/", StringComparison.OrdinalIgnoreCase))
            {
                rel = rel["Mods/".Length..];
            }

            if (string.IsNullOrWhiteSpace(rel))
                continue;

            entries.Add((entry, rel));
        }

        if (entries.Count == 0)
            return (OperationResult.Fail("EMPTY_ARCHIVE", "No extractable UE4SS mod files were found in the archive."), null);

        // Determine ModId: check if Scripts/main.lua or enabled.txt sits directly at root or under <ModId>/
        bool hasRootScripts = entries.Any(e =>
            e.RelPath.Equals("Scripts/main.lua", StringComparison.OrdinalIgnoreCase) ||
            e.RelPath.Equals("enabled.txt", StringComparison.OrdinalIgnoreCase));

        string modId;
        if (!hasRootScripts)
        {
            var anchor = entries.FirstOrDefault(e =>
                e.RelPath.EndsWith("/Scripts/main.lua", StringComparison.OrdinalIgnoreCase) ||
                e.RelPath.EndsWith("/enabled.txt", StringComparison.OrdinalIgnoreCase));
            var anchorPath = !string.IsNullOrEmpty(anchor.RelPath)
                ? anchor.RelPath
                : entries.FirstOrDefault(e => e.RelPath.Contains('/')).RelPath ?? entries[0].RelPath;
            var firstSeg = anchorPath.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            modId = !string.IsNullOrWhiteSpace(firstSeg) ? firstSeg : Path.GetFileNameWithoutExtension(zipPath);
        }
        else
        {
            var catalogMatch = nexusModId.HasValue
                ? Catalog.FirstOrDefault(m => m.NexusModId == nexusModId.Value)?.Id
                : null;
            modId = !string.IsNullOrWhiteSpace(catalogMatch)
                ? catalogMatch
                : Path.GetFileNameWithoutExtension(zipPath);
        }

        if (!IsSafeModId(modId))
            return (OperationResult.Fail("INVALID_MOD_ID", $"Unsafe UE4SS mod folder name '{modId}' rejected."), null);

        var modsRootFull = Path.GetFullPath(modsRoot + Path.DirectorySeparatorChar);
        var modRootDir = Path.GetFullPath(Path.Combine(modsRoot, modId));
        if (!modRootDir.StartsWith(modsRootFull, StringComparison.OrdinalIgnoreCase))
            return (OperationResult.Fail("INVALID_MOD_ID", $"UE4SS mod target path escapes Mods root."), null);

        var modRootFull = Path.GetFullPath(modRootDir + Path.DirectorySeparatorChar);

        foreach (var (entry, rel) in entries)
        {
            if (!hasRootScripts && !rel.StartsWith(modId + "/", StringComparison.OrdinalIgnoreCase))
            {
                // Skip root-level archive docs like README.md / LICENSE when mod files live under <ModId>/
                continue;
            }

            var targetRel = hasRootScripts ? rel : StripLeadingSegment(rel, modId);
            if (string.IsNullOrWhiteSpace(targetRel))
                continue;

            var destPath = Path.GetFullPath(Path.Combine(modRootDir, targetRel.Replace('/', Path.DirectorySeparatorChar)));
            if (!destPath.StartsWith(modRootFull, StringComparison.OrdinalIgnoreCase))
                continue; // Zip-Slip guard

            Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);

            // Never overwrite or delete user's config.override.lua from an archive
            if (targetRel.Equals("Scripts/config.override.lua", StringComparison.OrdinalIgnoreCase))
                continue;

            // Preserve existing user config.lua before overwriting
            if (targetRel.Equals("Scripts/config.lua", StringComparison.OrdinalIgnoreCase) && File.Exists(destPath))
            {
                var bakPath = destPath + ".ronswitch.bak";
                File.Copy(destPath, bakPath, overwrite: true);
            }

            using var srcStream = entry.Open();
            using var dstStream = File.Create(destPath);
            srcStream.CopyTo(dstStream);
        }

        // Auto-activate in mods.txt and enabled.txt
        SetModEnabled(installPath, modId, true);

        return (OperationResult.Ok("UE4SS_MOD_INSTALLED", $"Installed UE4SS mod '{modId}'."), modId);
    }

    private static string StripLeadingSegment(string relPath, string segment)
    {
        var prefix = segment + "/";
        return relPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? relPath[prefix.Length..]
            : relPath;
    }

    public static string GetUe4ssLoaderDllPath(string installPath)
        => Path.Combine(installPath, "ReadyOrNot", "Binaries", "Win64", "dwmapi.dll");

    public static string GetUe4ssLoaderDisabledPath(string installPath)
        => Path.Combine(installPath, "ReadyOrNot", "Binaries", "Win64", "dwmapi.dll.ronswitch.disabled");

    public Ue4ssLoaderState GetUe4ssLoaderState(string? installPath)
    {
        if (string.IsNullOrWhiteSpace(installPath))
            return Ue4ssLoaderState.NotInstalled;

        var active = GetUe4ssLoaderDllPath(installPath);
        if (File.Exists(active))
            return Ue4ssLoaderState.Enabled;

        var disabled = GetUe4ssLoaderDisabledPath(installPath);
        if (File.Exists(disabled))
            return Ue4ssLoaderState.Disabled;

        return Ue4ssLoaderState.NotInstalled;
    }

    public OperationResult SetUe4ssLoaderEnabled(string installPath, bool enabled)
    {
        if (string.IsNullOrWhiteSpace(installPath))
            return OperationResult.Ok("UE4SS_NOT_INSTALLED", "No installation path.");

        var active = GetUe4ssLoaderDllPath(installPath);
        var disabled = GetUe4ssLoaderDisabledPath(installPath);

        if (!File.Exists(active) && !File.Exists(disabled))
        {
            return OperationResult.Ok("UE4SS_NOT_INSTALLED", "UE4SS loader not found; skipped.");
        }

        try
        {
            if (enabled)
            {
                if (File.Exists(disabled) && !File.Exists(active))
                {
                    File.Move(disabled, active);
                }
                return OperationResult.Ok("UE4SS_ENABLED", "UE4SS loader enabled.");
            }
            else
            {
                if (File.Exists(active))
                {
                    File.Move(active, disabled, overwrite: true);
                }
                return OperationResult.Ok("UE4SS_DISABLED", "UE4SS loader disabled for Vanilla mode.");
            }
        }
        catch (Exception ex)
        {
            return OperationResult.Fail("UE4SS_TOGGLE_FAILED", ex.Message);
        }
    }

    public IReadOnlyList<VosienModConfigInfo> ScanMods(string? installPath)
    {
        if (string.IsNullOrWhiteSpace(installPath))
            return Array.Empty<VosienModConfigInfo>();

        var primaryRoot = GetUe4ssModsRoot(installPath);
        var fallbackRoot = GetLegacyUe4ssModsRoot(installPath);
        if (!Directory.Exists(primaryRoot) && !Directory.Exists(fallbackRoot))
            return Array.Empty<VosienModConfigInfo>();

        var primaryModsTxt = ReadModsTxtStates(Path.Combine(primaryRoot, "mods.txt"));
        var fallbackModsTxt = ReadModsTxtStates(Path.Combine(fallbackRoot, "mods.txt"));
        var ue4ssState = GetUe4ssLoaderState(installPath) switch
        {
            Ue4ssLoaderState.Enabled => "Active",
            Ue4ssLoaderState.Disabled => "DisabledByProfile",
            _ => "Missing"
        };
        var mergedSchemas = GetMergedSchemas(installPath);
        var list = new List<VosienModConfigInfo>(mergedSchemas.Count);

        foreach (var schema in mergedSchemas)
        {
            var (modsRoot, modDir) = ResolveModDirectory(installPath, schema.Id);
            if (modsRoot is null || modDir is null)
            {
                // Include uninstalled mods only when they come from the remote catalog
                bool isFromRemote = _remoteSchemas.Any(r => string.Equals(r.Id, schema.Id, StringComparison.OrdinalIgnoreCase));
                if (isFromRemote)
                {
                    list.Add(new VosienModConfigInfo
                    {
                        Id = schema.Id,
                        DisplayName = schema.DisplayName,
                        Description = schema.Description,
                        Version = schema.Version,
                        NexusUrl = schema.NexusUrl,
                        DescriptionTranslations = schema.DescriptionTranslations,
                        IsInstalled = false,
                        IsEnabled = false,
                        HasConfigFile = false,
                        ConfigPath = string.Empty,
                        Ue4ssState = ue4ssState,
                        Settings = schema.Fields.Select(f => new VosienModSettingField
                        {
                            Key = f.Key,
                            Label = f.Label,
                            ValueType = f.ValueType,
                            Value = f.DefaultValue,
                            Options = f.Options ?? Array.Empty<string>(),
                            Min = f.Min,
                            Max = f.Max,
                            Step = f.Step,
                            Advanced = f.Advanced,
                            LabelTranslations = f.LabelTranslations,
                            Description = f.Description,
                            DescriptionTranslations = f.DescriptionTranslations
                        }).ToArray()
                    });
                }
                continue;
            }

            var modsTxtStates = string.Equals(modsRoot, primaryRoot, StringComparison.OrdinalIgnoreCase)
                ? primaryModsTxt
                : fallbackModsTxt;

            bool hasEnabledTxt = File.Exists(Path.Combine(modDir, "enabled.txt"));
            bool isEnabled = modsTxtStates.TryGetValue(schema.Id, out var txtOn)
                ? txtOn
                : hasEnabledTxt;

            var configPath = ResolveConfigPath(modDir, schema.ConfigRelativePath);
            var scriptsDir = Path.GetDirectoryName(configPath) ?? Path.Combine(modDir, "Scripts");
            var overridePath = Path.Combine(scriptsDir, "config.override.lua");
            bool hasConfig = File.Exists(configPath);
            bool hasOverride = schema.UseOverrideFile && File.Exists(overridePath);

            var parsed = hasConfig
                ? ParseLuaConfig(File.ReadAllText(configPath, Encoding.UTF8))
                : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            if (hasOverride)
            {
                var overrideParsed = ParseLuaConfig(File.ReadAllText(overridePath, Encoding.UTF8));
                foreach (var kv in overrideParsed)
                {
                    parsed[kv.Key] = kv.Value;
                }
            }

            var fields = new List<VosienModSettingField>(schema.Fields.Length);
            foreach (var f in schema.Fields)
            {
                var rawVal = parsed.TryGetValue(f.Key, out var found) ? found : f.DefaultValue;
                fields.Add(new VosienModSettingField
                {
                    Key = f.Key,
                    Label = f.Label,
                    ValueType = f.ValueType,
                    Value = rawVal,
                    Options = f.Options ?? Array.Empty<string>(),
                    Min = f.Min,
                    Max = f.Max,
                    Step = f.Step,
                    Advanced = f.Advanced,
                    LabelTranslations = f.LabelTranslations,
                    Description = f.Description,
                    DescriptionTranslations = f.DescriptionTranslations
                });
            }

            list.Add(new VosienModConfigInfo
            {
                Id = schema.Id,
                DisplayName = schema.DisplayName,
                Description = schema.Description,
                Version = schema.Version,
                NexusUrl = schema.NexusUrl,
                DescriptionTranslations = schema.DescriptionTranslations,
                IsInstalled = true,
                IsEnabled = isEnabled,
                HasConfigFile = hasConfig,
                ConfigPath = configPath,
                Ue4ssState = ue4ssState,
                Settings = fields
            });
        }

        return list;
    }

    public OperationResult SaveModConfig(string installPath, string modId, IDictionary<string, string> updates)
    {
        if (!IsSafeModId(modId))
            return OperationResult.Fail("INVALID_MOD_ID", $"Unsafe mod id: {modId}");

        var schema = GetMergedSchemas(installPath).FirstOrDefault(m => string.Equals(m.Id, modId, StringComparison.OrdinalIgnoreCase));
        if (schema is null)
            return OperationResult.Fail("UNKNOWN_VOSIEN_MOD", $"Unknown Vosien mod: {modId}");

        var (_, modDir) = ResolveModDirectory(installPath, schema.Id);
        if (modDir is null)
            return OperationResult.Fail("MOD_NOT_INSTALLED", $"{schema.DisplayName} is not installed.");

        if (!TryResolveConfigPath(modDir, schema.ConfigRelativePath, out var configPath))
            return OperationResult.Fail("INVALID_CONFIG_PATH", $"Config path '{schema.ConfigRelativePath}' escapes the mod directory.");

        var scriptsDir = Path.GetDirectoryName(configPath) ?? Path.Combine(modDir, "Scripts");

        if (schema.UseOverrideFile)
        {
            Directory.CreateDirectory(scriptsDir);
            var overridePath = Path.Combine(scriptsDir, "config.override.lua");
            var baseText = File.Exists(configPath) ? File.ReadAllText(configPath, Encoding.UTF8) : string.Empty;

            var merged = !string.IsNullOrEmpty(baseText)
                ? ParseLuaConfig(baseText)
                : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            if (File.Exists(overridePath))
            {
                foreach (var kv in ParseLuaConfig(File.ReadAllText(overridePath, Encoding.UTF8)))
                {
                    merged[kv.Key] = kv.Value;
                }
            }

            foreach (var (key, newValRaw) in updates)
            {
                merged[key] = newValRaw;
            }

            // Build top-level entries and grouped nested sections (e.g., VosienQoL SdkProbe.Enabled)
            var topEntries = new List<(string Key, string Formatted)>();
            var sections = new Dictionary<string, List<(string LeafKey, string Formatted)>>(StringComparer.OrdinalIgnoreCase);
            var sectionOrder = new List<string>();

            foreach (var field in schema.Fields)
            {
                var rawVal = merged.TryGetValue(field.Key, out var found) ? found : field.DefaultValue;
                var formatted = FormatLuaValue(field, rawVal, baseText);
                var dotIdx = field.Key.IndexOf('.');
                if (dotIdx > 0)
                {
                    var section = field.Key[..dotIdx];
                    var leafKey = field.Key[(dotIdx + 1)..];
                    if (!sections.TryGetValue(section, out var list))
                    {
                        list = new List<(string, string)>();
                        sections[section] = list;
                        sectionOrder.Add(section);
                    }
                    list.Add((leafKey, formatted));
                }
                else
                {
                    topEntries.Add((field.Key, formatted));
                }
            }

            var totalBlocks = topEntries.Count + sectionOrder.Count;
            int blockIndex = 0;
            var sb = new StringBuilder();
            sb.AppendLine("-- Auto-generated by Vosien Mod Manager. Do not edit config.lua directly.");
            sb.AppendLine("return {");

            foreach (var (key, formatted) in topEntries)
            {
                blockIndex++;
                var comma = blockIndex < totalBlocks ? "," : string.Empty;
                sb.AppendLine($"    {key} = {formatted}{comma}");
            }

            foreach (var section in sectionOrder)
            {
                blockIndex++;
                var secComma = blockIndex < totalBlocks ? "," : string.Empty;
                sb.AppendLine($"    {section} = {{");
                var leaves = sections[section];
                for (int j = 0; j < leaves.Count; j++)
                {
                    var leafComma = j < leaves.Count - 1 ? "," : string.Empty;
                    sb.AppendLine($"        {leaves[j].LeafKey} = {leaves[j].Formatted}{leafComma}");
                }
                sb.AppendLine($"    }}{secComma}");
            }

            sb.AppendLine("}");

            var tmpOverridePath = overridePath + ".tmp";
            File.WriteAllText(tmpOverridePath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tmpOverridePath, overridePath, overwrite: true);
            return OperationResult.Ok("VOSIEN_CONFIG_SAVED", $"Saved {updates.Count} setting(s) for {schema.DisplayName}.");
        }

        if (!File.Exists(configPath))
            return OperationResult.Fail("CONFIG_NOT_FOUND", $"Config file not found: {configPath}");

        var text = File.ReadAllText(configPath, Encoding.UTF8);
        int applied = 0;

        foreach (var (key, newValRaw) in updates)
        {
            var field = schema.Fields.FirstOrDefault(f => string.Equals(f.Key, key, StringComparison.OrdinalIgnoreCase));
            if (field is null)
                continue;

            var formatted = FormatLuaValue(field, newValRaw, text);
            var dotIdx = field.Key.IndexOf('.');
            if (dotIdx > 0)
            {
                var section = field.Key[..dotIdx];
                var leafKey = field.Key[(dotIdx + 1)..];
                var secPattern = new Regex(
                    $@"([ \t]*{Regex.Escape(section)}\s*=\s*\{{[\s\S]*?\n[ \t]*{Regex.Escape(leafKey)}\s*=\s*)([^\r\n,}}]+)([^\r\n]*)",
                    RegexOptions.Multiline);
                if (secPattern.IsMatch(text))
                {
                    text = secPattern.Replace(text, m => $"{m.Groups[1].Value}{formatted}{m.Groups[3].Value}", 1);
                    applied++;
                }
            }
            else
            {
                var pattern = new Regex($@"^([ \t]*{Regex.Escape(field.Key)}\s*=\s*)([^\r\n,}}]+)(.*)$", RegexOptions.Multiline);
                if (pattern.IsMatch(text))
                {
                    text = pattern.Replace(text, m => $"{m.Groups[1].Value}{formatted}{m.Groups[3].Value}", 1);
                    applied++;
                }
                else
                {
                    int closingBraceIdx = text.LastIndexOf('}');
                    if (closingBraceIdx >= 0)
                    {
                        var before = text[..closingBraceIdx].TrimEnd();
                        var after = text[closingBraceIdx..];
                        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
                        bool needsComma = before.Length > 0 && !before.EndsWith('{') && !before.EndsWith(',');
                        var comma = needsComma ? "," : string.Empty;
                        text = $"{before}{comma}{newline}    {field.Key} = {formatted}{newline}{after}";
                        applied++;
                    }
                }
            }
        }

        File.WriteAllText(configPath, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return OperationResult.Ok("VOSIEN_CONFIG_SAVED", $"Saved {applied} setting(s) for {schema.DisplayName}.");
    }

    public OperationResult ResetModConfig(string installPath, string modId)
    {
        if (!IsSafeModId(modId))
            return OperationResult.Fail("INVALID_MOD_ID", $"Unsafe mod id: {modId}");

        var schema = GetMergedSchemas(installPath).FirstOrDefault(m => string.Equals(m.Id, modId, StringComparison.OrdinalIgnoreCase));
        if (schema is null)
            return OperationResult.Fail("UNKNOWN_VOSIEN_MOD", $"Unknown Vosien mod: {modId}");

        var (_, modDir) = ResolveModDirectory(installPath, schema.Id);
        if (modDir is null)
            return OperationResult.Fail("MOD_NOT_INSTALLED", $"{schema.DisplayName} is not installed.");

        if (!TryResolveConfigPath(modDir, schema.ConfigRelativePath, out var configPath))
            return OperationResult.Fail("INVALID_CONFIG_PATH", $"Config path '{schema.ConfigRelativePath}' escapes the mod directory.");

        var scriptsDir = Path.GetDirectoryName(configPath) ?? Path.Combine(modDir, "Scripts");
        var overridePath = Path.Combine(scriptsDir, "config.override.lua");
        if (File.Exists(overridePath))
        {
            File.Delete(overridePath);
        }

        return OperationResult.Ok("VOSIEN_CONFIG_RESET", $"Reset {schema.DisplayName} to default config.lua settings.");
    }

    public OperationResult SetModEnabled(string installPath, string modId, bool enabled)
    {
        var schema = GetMergedSchemas(installPath).FirstOrDefault(m => string.Equals(m.Id, modId, StringComparison.OrdinalIgnoreCase));
        if (schema is null)
            return OperationResult.Fail("UNKNOWN_VOSIEN_MOD", $"Unknown Vosien mod: {modId}");

        var (modsRoot, modDir) = ResolveModDirectory(installPath, schema.Id);
        if (modsRoot is null || modDir is null)
            return OperationResult.Fail("MOD_NOT_INSTALLED", $"{schema.DisplayName} is not installed.");

        // Update mods.txt
        var modsTxtPath = Path.Combine(modsRoot, "mods.txt");
        if (File.Exists(modsTxtPath))
        {
            var lines = File.ReadAllLines(modsTxtPath, Encoding.UTF8).ToList();
            bool found = false;
            for (int i = 0; i < lines.Count; i++)
            {
                var m = Regex.Match(lines[i], $@"^\s*{Regex.Escape(schema.Id)}\s*:\s*[01]");
                if (m.Success)
                {
                    lines[i] = $"{schema.Id} : {(enabled ? "1" : "0")}";
                    found = true;
                    break;
                }
            }

            if (!found)
            {
                int keybindsIdx = lines.FindIndex(l => l.Contains("Keybinds", StringComparison.OrdinalIgnoreCase));
                int insertAt = keybindsIdx > 0 ? keybindsIdx : lines.Count;
                lines.Insert(insertAt, $"{schema.Id} : {(enabled ? "1" : "0")}");
            }

            File.WriteAllLines(modsTxtPath, lines, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }

        // Sync enabled.txt (UTF-8 without BOM) and remove stale enabled.txt.bak when re-enabling
        var enabledTxt = Path.Combine(modDir, "enabled.txt");
        var enabledBak = Path.Combine(modDir, "enabled.txt.bak");
        if (enabled)
        {
            if (!File.Exists(enabledTxt))
            {
                File.WriteAllText(enabledTxt, string.Empty, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }
            if (File.Exists(enabledBak))
            {
                File.Delete(enabledBak);
            }
        }
        else if (File.Exists(enabledTxt))
        {
            File.Delete(enabledTxt);
        }

        return OperationResult.Ok(
            enabled ? "VOSIEN_MOD_ENABLED" : "VOSIEN_MOD_DISABLED",
            $"{schema.DisplayName} {(enabled ? "enabled" : "disabled")}.");
    }

    private static Dictionary<string, bool> ReadModsTxtStates(string modsTxtPath)
    {
        var map = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(modsTxtPath))
            return map;

        foreach (var rawLine in File.ReadAllLines(modsTxtPath, Encoding.UTF8))
        {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line) || line.StartsWith(';'))
                continue;
            var m = Regex.Match(line, @"^([A-Za-z0-9_]+)\s*:\s*([01])");
            if (m.Success)
                map[m.Groups[1].Value] = m.Groups[2].Value == "1";
        }
        return map;
    }

    private static Dictionary<string, string> ParseLuaConfig(string luaText)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int braceDepth = 0;
        string? currentSection = null;

        foreach (var rawLine in luaText.Split(["\r\n", "\n"], StringSplitOptions.None))
        {
            var line = StripLuaComment(rawLine).Trim();
            if (string.IsNullOrEmpty(line))
                continue;

            int delta = CountBraceDeltaOutsideQuotes(line);

            if (braceDepth <= 1)
            {
                var m = Regex.Match(line, @"^([A-Za-z0-9_]+)\s*=\s*(.+?)\s*,?\s*$");
                if (m.Success)
                {
                    var key = m.Groups[1].Value;
                    var val = m.Groups[2].Value.Trim();

                    if (val.StartsWith('{'))
                    {
                        if (delta > 0)
                            currentSection = key;
                    }
                    else
                    {
                        if (val.StartsWith('"') && val.EndsWith('"') && val.Length >= 2)
                            val = val[1..^1];
                        else if (val.StartsWith("Key.", StringComparison.OrdinalIgnoreCase))
                            val = val[4..].ToUpperInvariant();

                        map[key] = val;
                    }
                }
            }
            else if (braceDepth == 2 && currentSection is not null)
            {
                var m = Regex.Match(line, @"^([A-Za-z0-9_]+)\s*=\s*(.+?)\s*,?\s*$");
                if (m.Success)
                {
                    var key = m.Groups[1].Value;
                    var val = m.Groups[2].Value.Trim();
                    if (!val.StartsWith('{'))
                    {
                        if (val.StartsWith('"') && val.EndsWith('"') && val.Length >= 2)
                            val = val[1..^1];
                        else if (val.StartsWith("Key.", StringComparison.OrdinalIgnoreCase))
                            val = val[4..].ToUpperInvariant();

                        map[$"{currentSection}.{key}"] = val;
                    }
                }
            }

            braceDepth = Math.Max(0, braceDepth + delta);
            if (braceDepth <= 1)
                currentSection = null;
        }
        return map;
    }

    private static string StripLuaComment(string line)
    {
        bool inQuotes = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '"' && (i == 0 || line[i - 1] != '\\'))
            {
                inQuotes = !inQuotes;
            }
            else if (!inQuotes && c == '-' && i + 1 < line.Length && line[i + 1] == '-')
            {
                return line[..i];
            }
        }
        return line;
    }

    private static int CountBraceDeltaOutsideQuotes(string line)
    {
        bool inQuotes = false;
        int delta = 0;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '"' && (i == 0 || line[i - 1] != '\\'))
            {
                inQuotes = !inQuotes;
            }
            else if (!inQuotes)
            {
                if (c == '{') delta++;
                else if (c == '}') delta--;
            }
        }
        return delta;
    }

    private static string FormatLuaValue(FieldSchema field, string raw, string existingText)
    {
        var v = (raw ?? string.Empty).Trim();
        switch (field.ValueType)
        {
            case "bool":
                return v.Equals("true", StringComparison.OrdinalIgnoreCase) || v == "1" ? "true" : "false";

            case "int":
                if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var iv))
                {
                    if (field.Min.HasValue) iv = Math.Max((int)field.Min.Value, iv);
                    if (field.Max.HasValue) iv = Math.Min((int)field.Max.Value, iv);
                    return iv.ToString(CultureInfo.InvariantCulture);
                }
                return field.DefaultValue;

            case "float":
                if (double.TryParse(v.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var fv))
                {
                    if (field.Min.HasValue) fv = Math.Max(field.Min.Value, fv);
                    if (field.Max.HasValue) fv = Math.Min(field.Max.Value, fv);
                    return fv.ToString("0.00", CultureInfo.InvariantCulture);
                }
                return field.DefaultValue;

            case "key":
                var cleanKey = v.Replace("Key.", "", StringComparison.OrdinalIgnoreCase).Trim().ToUpperInvariant();
                if (string.IsNullOrEmpty(cleanKey)) cleanKey = field.DefaultValue;
                // Preserve Key.XXX format if this file uses Key.XXX (e.g. RoNSmartLoadout)
                if (Regex.IsMatch(existingText, $@"{Regex.Escape(field.Key)}\s*=\s*Key\."))
                    return $"Key.{cleanKey}";
                return $"\"{cleanKey}\"";

            default:
                return $"\"{EscapeLuaString(v)}\"";
        }
    }

    private static string EscapeLuaString(string input)
        => input
            .Replace("\\", "\\\\")
            .Replace("\"", "\\\"")
            .Replace("\r", "\\r")
            .Replace("\n", "\\n")
            .Replace("\0", string.Empty);

    private static bool TryResolveConfigPath(string modDir, string? configRelativePath, out string resolvedPath)
    {
        var rel = string.IsNullOrWhiteSpace(configRelativePath) ? "scripts/config.lua" : configRelativePath.Trim();
        if (Path.IsPathRooted(rel))
        {
            resolvedPath = string.Empty;
            return false;
        }

        var parts = rel.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || parts.Any(p => p is "." or ".." || p.Contains(':')))
        {
            resolvedPath = string.Empty;
            return false;
        }

        var modDirFull = Path.GetFullPath(modDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar);
        var candidate = Path.GetFullPath(Path.Combine(new[] { modDir }.Concat(parts).ToArray()));
        if (!candidate.StartsWith(modDirFull, StringComparison.OrdinalIgnoreCase))
        {
            resolvedPath = string.Empty;
            return false;
        }

        if (File.Exists(candidate))
        {
            resolvedPath = candidate;
            return true;
        }

        var defaultCap = Path.GetFullPath(Path.Combine(modDir, "Scripts", "config.lua"));
        resolvedPath = defaultCap.StartsWith(modDirFull, StringComparison.OrdinalIgnoreCase) && File.Exists(defaultCap)
            ? defaultCap
            : candidate;
        return true;
    }

    private static string ResolveConfigPath(string modDir, string? configRelativePath)
    {
        if (TryResolveConfigPath(modDir, configRelativePath, out var safe))
            return safe;
        return Path.Combine(modDir, "Scripts", "config.lua");
    }

    private IReadOnlyList<ModSchema> GetMergedSchemas(string? installPath)
    {
        var byId = new Dictionary<string, ModSchema>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();

        void Upsert(ModSchema s)
        {
            if (!byId.TryGetValue(s.Id, out var existing))
            {
                order.Add(s.Id);
                byId[s.Id] = s;
                return;
            }

            // Preserve existing configurable fields when incoming metadata-only catalog entry omits "settings"
            var mergedFields = s.Fields.Length > 0 ? s.Fields : existing.Fields;
            byId[s.Id] = new ModSchema(
                Id: s.Id,
                DisplayName: !string.IsNullOrWhiteSpace(s.DisplayName) ? s.DisplayName : existing.DisplayName,
                Description: !string.IsNullOrWhiteSpace(s.Description) ? s.Description : existing.Description,
                Fields: mergedFields,
                UseOverrideFile: s.UseOverrideFile && existing.UseOverrideFile,
                NexusModId: s.NexusModId ?? existing.NexusModId,
                NexusUrl: !string.IsNullOrWhiteSpace(s.NexusUrl) ? s.NexusUrl : existing.NexusUrl,
                Version: !string.IsNullOrWhiteSpace(s.Version) ? s.Version : existing.Version,
                ConfigRelativePath: !string.IsNullOrWhiteSpace(s.ConfigRelativePath) ? s.ConfigRelativePath : existing.ConfigRelativePath,
                DescriptionTranslations: s.DescriptionTranslations ?? existing.DescriptionTranslations);
        }

        foreach (var s in Catalog) Upsert(s);

        IReadOnlyList<ModSchema> remoteSnapshot;
        lock (_remoteLock)
        {
            remoteSnapshot = _remoteSchemas;
        }
        foreach (var s in remoteSnapshot) Upsert(s);

        if (!string.IsNullOrWhiteSpace(installPath))
        {
            foreach (var root in new[] { GetUe4ssModsRoot(installPath), GetLegacyUe4ssModsRoot(installPath) })
            {
                if (!Directory.Exists(root)) continue;
                try
                {
                    foreach (var dir in Directory.EnumerateDirectories(root))
                    {
                        var schemaPath = Path.Combine(dir, "vosien_schema.json");
                        if (!File.Exists(schemaPath)) continue;
                        var folderName = Path.GetFileName(dir);
                        var parsed = TryParseSchemaFile(schemaPath, folderName);
                        if (parsed is not null)
                        {
                            Upsert(parsed);
                        }
                    }
                }
                catch
                {
                    // Never crash on unreadable mod directory
                }
            }
        }

        return order.Select(id => byId[id]).ToList();
    }

    public async Task<bool> RefreshRemoteCatalogIfStaleAsync(CancellationToken ct = default)
    {
        try
        {
            var cachePath = Path.Combine(_cacheDir, "catalog_cache.json");
            lock (_remoteLock)
            {
                if (_lastRemoteAttemptUtc != DateTime.MinValue && (DateTime.UtcNow - _lastRemoteAttemptUtc) < CatalogCacheTtl)
                    return false;
                if (File.Exists(cachePath) && (DateTime.UtcNow - File.GetLastWriteTimeUtc(cachePath)) < CatalogCacheTtl && _remoteSchemas.Count > 0)
                    return false;
                _lastRemoteAttemptUtc = DateTime.UtcNow;
            }

            using var req = new HttpRequestMessage(HttpMethod.Get, _catalogUrl);
            req.Headers.UserAgent.Clear();
            req.Headers.UserAgent.Add(new ProductInfoHeaderValue("VosienModManager", "2.0.3"));

            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return false;

            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var parsed = TryParseCatalogJson(json);
            if (parsed.Count == 0)
                return false;

            lock (_remoteLock)
            {
                _remoteSchemas = parsed;
            }

            try
            {
                Directory.CreateDirectory(_cacheDir);
                File.WriteAllText(cachePath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }
            catch
            {
                // Non-fatal if cache write fails
            }

            return true;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine($"[VosienModsConfigService] Remote catalog fetch skipped: {ex.Message}");
            return false;
        }
    }

    private void LoadRemoteCatalogFromDiskCache()
    {
        try
        {
            var cachePath = Path.Combine(_cacheDir, "catalog_cache.json");
            if (!File.Exists(cachePath)) return;
            var json = File.ReadAllText(cachePath, Encoding.UTF8);
            var parsed = TryParseCatalogJson(json);
            if (parsed.Count > 0)
            {
                lock (_remoteLock)
                {
                    _remoteSchemas = parsed;
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine($"[VosienModsConfigService] Ignored corrupt catalog cache: {ex.Message}");
        }
    }

    private static ModSchema? TryParseSchemaFile(string jsonPath, string? fallbackId)
    {
        try
        {
            var json = File.ReadAllText(jsonPath, Encoding.UTF8);
            using var doc = JsonDocument.Parse(json);
            return TryParseSchemaElement(doc.RootElement, fallbackId);
        }
        catch
        {
            return null;
        }
    }

    private static IReadOnlyList<ModSchema> TryParseCatalogJson(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            JsonElement modsEl;
            if (root.ValueKind == JsonValueKind.Array)
            {
                modsEl = root;
            }
            else if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("mods", out var m) && m.ValueKind == JsonValueKind.Array)
            {
                modsEl = m;
            }
            else
            {
                return Array.Empty<ModSchema>();
            }

            var list = new List<ModSchema>();
            foreach (var item in modsEl.EnumerateArray())
            {
                var parsed = TryParseSchemaElement(item, null);
                if (parsed is not null) list.Add(parsed);
            }
            return list;
        }
        catch
        {
            return Array.Empty<ModSchema>();
        }
    }

    private static ModSchema? TryParseSchemaElement(JsonElement el, string? fallbackId)
    {
        if (el.ValueKind != JsonValueKind.Object) return null;

        var id = GetJsonString(el, "id");
        if (string.IsNullOrWhiteSpace(id)) id = fallbackId;
        if (!IsSafeModId(id)) return null;

        var displayName = GetJsonString(el, "displayName");
        if (string.IsNullOrWhiteSpace(displayName)) displayName = id;

        var version = GetJsonString(el, "version");
        var nexusUrl = GetJsonString(el, "nexusUrl");
        var configRel = GetJsonString(el, "configRelativePath");
        if (string.IsNullOrWhiteSpace(configRel))
        {
            configRel = "scripts/config.lua";
        }
        else if (Path.IsPathRooted(configRel) ||
                 configRel.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries).Any(p => p is "." or ".." || p.Contains(':')))
        {
            return null;
        }

        var (descFallback, descDict) = ReadLocalizedText(el, "description");

        var fields = new List<FieldSchema>();
        if (el.TryGetProperty("settings", out var settingsEl) && settingsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var fEl in settingsEl.EnumerateArray())
            {
                if (fEl.ValueKind != JsonValueKind.Object) continue;
                var key = GetJsonString(fEl, "key");
                if (string.IsNullOrWhiteSpace(key)) continue;

                var rawType = (GetJsonString(fEl, "type") ?? "string").Trim().ToLowerInvariant();
                var valueType = rawType == "keybind" ? "key" : rawType;
                if (valueType is not ("bool" or "int" or "float" or "string" or "key" or "enum"))
                    valueType = "string";

                var (lblFallback, lblDict) = ReadLocalizedText(fEl, "label");
                if (string.IsNullOrWhiteSpace(lblFallback)) lblFallback = key;
                var (fDescFallback, fDescDict) = ReadLocalizedText(fEl, "description");

                var defVal = ReadDefaultAsString(fEl, "default", valueType);
                double? min = fEl.TryGetProperty("min", out var minEl) && minEl.ValueKind == JsonValueKind.Number ? minEl.GetDouble() : null;
                double? max = fEl.TryGetProperty("max", out var maxEl) && maxEl.ValueKind == JsonValueKind.Number ? maxEl.GetDouble() : null;
                double? step = fEl.TryGetProperty("step", out var stepEl) && stepEl.ValueKind == JsonValueKind.Number ? stepEl.GetDouble() : null;
                bool adv = fEl.TryGetProperty("advanced", out var advEl) && advEl.ValueKind == JsonValueKind.True;

                string[]? options = null;
                if (fEl.TryGetProperty("options", out var optEl) && optEl.ValueKind == JsonValueKind.Array)
                {
                    options = optEl.EnumerateArray()
                        .Where(o => o.ValueKind == JsonValueKind.String)
                        .Select(o => o.GetString() ?? string.Empty)
                        .Where(s => !string.IsNullOrEmpty(s))
                        .ToArray();
                }

                fields.Add(new FieldSchema(
                    key, lblFallback, valueType, defVal, options, min, max, step,
                    adv, lblDict, fDescFallback, fDescDict));
            }
        }

        return new ModSchema(
            id!.Trim(),
            displayName!.Trim(),
            descFallback ?? string.Empty,
            fields.ToArray(),
            UseOverrideFile: true,
            NexusUrl: nexusUrl,
            Version: version,
            ConfigRelativePath: configRel,
            DescriptionTranslations: descDict);
    }

    private static string? GetJsonString(JsonElement el, string prop)
        => el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static (string? Fallback, IReadOnlyDictionary<string, string>? Dict) ReadLocalizedText(JsonElement el, string prop)
    {
        if (!el.TryGetProperty(prop, out var v)) return (null, null);
        if (v.ValueKind == JsonValueKind.String) return (v.GetString(), null);
        if (v.ValueKind == JsonValueKind.Object)
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in v.EnumerateObject())
            {
                if (p.Value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(p.Value.GetString()))
                {
                    dict[p.Name] = p.Value.GetString()!;
                }
            }
            var fallback = dict.TryGetValue("en", out var en) ? en : dict.Values.FirstOrDefault();
            return (fallback, dict.Count > 0 ? dict : null);
        }
        return (null, null);
    }

    private static string ReadDefaultAsString(JsonElement el, string prop, string valueType)
    {
        if (!el.TryGetProperty(prop, out var v))
            return valueType == "bool" ? "false" : string.Empty;
        return v.ValueKind switch
        {
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Number => v.GetDouble().ToString(CultureInfo.InvariantCulture),
            JsonValueKind.String => v.GetString() ?? string.Empty,
            _ => string.Empty
        };
    }
}
