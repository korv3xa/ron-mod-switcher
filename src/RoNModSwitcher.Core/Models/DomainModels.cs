using System.Text.Json.Serialization;

namespace RoNModSwitcher.Core.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum GamePlatform
{
    Unknown = 0,
    Steam = 1,
    Epic = 2,
    Custom = 3
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum LaunchMode
{
    PlatformUri = 0,
    DirectExe = 1,
    DirectDx11 = 2,
    DirectDx12 = 3
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum WorkspaceMode
{
    Clean = 0,
    Modded = 1,
    Vanilla = 2,
    Mixed = 3
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BuiltInProfileType
{
    Custom = 0,
    Coop = 1,
    Solo = 2,
    Vanilla = 3
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ModBucket
{
    ActivePaks = 0,
    VanillaStashed = 1,
    SingleDisabled = 2,
    ModIoPaksActive = 3,
    ModIoPaksStashed = 4,
    ModIoPublicActive = 5,
    ModIoPublicStashed = 6
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ModSource
{
    Local = 0,
    Nexus = 1,
    ModIo = 2
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ModCategory
{
    Unknown = 0,
    Weapons = 1,
    Maps = 2,
    Audio = 3,
    AI = 4,
    Gear = 5,
    Visuals = 6,
    Gameplay = 7
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ModUpdateStatus
{
    Unknown = 0,
    Unlinked = 1,
    UpToDate = 2,
    UpdateAvailable = 3,
    CheckFailed = 4
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ModCompatibilityStatus
{
    Unknown = 0,
    Compatible = 1,
    PotentiallyOutdated = 2
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DownloadState
{
    Idle = 0,
    Downloading = 1,
    Installing = 2,
    Completed = 3,
    Failed = 4,
    Cancelled = 5
}

public sealed record ModUpdateInfo
{
    public ModUpdateStatus Status { get; init; } = ModUpdateStatus.Unknown;
    public string? LatestVersion { get; init; }
    public int? LatestFileId { get; init; }
    public string? LatestFileName { get; init; }
    public DateTime? LatestUploadedAtUtc { get; init; }
    public string? NexusPageUrl { get; init; }
    public DateTime CheckedAtUtc { get; init; } = DateTime.UtcNow;
    public string? ErrorMessage { get; init; }
}

public sealed record NexusAccountStatus
{
    public bool IsAuthenticated { get; init; }
    public bool IsValidated { get; init; }
    public string? UserName { get; init; }
    public bool IsPremium { get; init; }
    public int? DailyRemaining { get; init; }
    public int? HourlyRemaining { get; init; }
    public DateTime? TokenExpiresAtUtc { get; init; }
    public string? LastError { get; init; }
}

public sealed record DownloadProgressSnapshot
{
    public DownloadState State { get; init; } = DownloadState.Idle;
    public string? FileName { get; init; }
    public int? ModId { get; init; }
    public int? FileId { get; init; }
    public long BytesDownloaded { get; init; }
    public long? TotalBytes { get; init; }
    public double Percent { get; init; }
    public string? ErrorMessage { get; init; }
}

public sealed record ModMetadataEntry
{
    public string ModId { get; init; } = string.Empty;
    public ModSource Source { get; init; } = ModSource.Local;
    public string? NexusGameDomain { get; init; } = "readyornot";
    public int? NexusModId { get; init; }
    public int? NexusFileId { get; init; }
    public string? Version { get; init; }
    public string? ArchiveFileName { get; init; }
    public string? ArchiveMd5 { get; init; }
    public DateTime InstalledAtUtc { get; init; } = DateTime.UtcNow;
    public DateTime? UploadedAtUtc { get; init; }
    public string? OriginalName { get; init; }
    public bool IsLoadOrderOverridden { get; init; }
}

public sealed record NxmLinkInfo
{
    public string RawUri { get; init; } = string.Empty;
    public string GameDomain { get; init; } = string.Empty;
    public int ModId { get; init; }
    public int FileId { get; init; }
    public string? Key { get; init; }
    public long? Expires { get; init; }
    public int? UserId { get; init; }
    public DateTime ReceivedAtUtc { get; init; } = DateTime.UtcNow;
}

public sealed record NxmRegistrationStatus
{
    public bool IsRegistered { get; init; }
    public bool IsRegisteredToCurrentApp { get; init; }
    public string? RegisteredCommand { get; init; }
    public string CurrentExecutablePath { get; init; } = string.Empty;
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CrashCategory
{
    None = 0,
    ModAsset = 1,
    OutdatedPak = 2,
    Ue4ssLua = 3,
    GpuDirectX = 4,
    Unknown = 5
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CrashConfidence
{
    High = 0,
    Medium = 1,
    Low = 2
}

public sealed record CrashSuspectMod
{
    public string ModId { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public bool IsUe4ssMod { get; init; }
    public CrashConfidence Confidence { get; init; }
    public string Reason { get; init; } = string.Empty;
    public IReadOnlyList<string> MatchedPaths { get; init; } = Array.Empty<string>();
}

public sealed record CrashReportSnapshot
{
    public bool HasCrashData { get; init; }
    public DateTime? CrashTimeUtc { get; init; }
    public CrashCategory Category { get; init; } = CrashCategory.None;
    public string ErrorSummary { get; init; } = string.Empty;
    public string Recommendation { get; init; } = string.Empty;
    public IReadOnlyList<CrashSuspectMod> SuspectMods { get; init; } = Array.Empty<CrashSuspectMod>();
    public IReadOnlyList<string> LogSnippet { get; init; } = Array.Empty<string>();
    public string? CrashFolderPath { get; init; }
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum Ue4ssLoaderState
{
    NotInstalled = 0,
    Enabled = 1,
    Disabled = 2
}

public sealed record GameInstallation
{
    public GamePlatform Platform { get; init; }
    public string InstallPath { get; init; } = string.Empty;
    public string ContentPath { get; init; } = string.Empty;
    public string PaksPath { get; init; } = string.Empty;
    public string? ExecutablePath { get; init; }
    public string ConfigIniPath { get; init; } = string.Empty;
    public bool ConfigExists { get; init; }
    public string? LaunchUri { get; init; }
    public bool IsAutoDetected { get; init; }
    public string DisplayLabel { get; init; } = string.Empty;
}

public sealed record ModUnit
{
    public string Id { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string RawName { get; init; } = string.Empty;
    public ModBucket Bucket { get; init; }
    public bool IsDirectory { get; init; }
    public bool IsEnabled { get; init; }
    public bool IsCurrentlyActiveOnDisk { get; init; }
    public bool IsModIo { get; init; }
    public long TotalSizeBytes { get; init; }
    public IReadOnlyList<string> Files { get; init; } = Array.Empty<string>();
    public bool HasIoStoreFiles { get; init; }
    public int? PakChunkOrder { get; init; }
    public string? PrimaryPath { get; init; }
    public DateTime? LastModifiedUtc { get; init; }
    public bool HasHealthWarning { get; init; }
    public string? HealthWarningCode { get; init; }
    public int ConflictCount { get; init; }
    public ModMetadataEntry? Metadata { get; init; }
    public ModUpdateInfo? UpdateInfo { get; init; }
    public ModCompatibilityStatus CompatibilityStatus { get; init; } = ModCompatibilityStatus.Unknown;
    public string? OutdatedReason { get; init; }
    public IReadOnlyList<ModCategory> Categories { get; init; } = Array.Empty<ModCategory>();
}

public sealed record ChecksumSettings
{
    public bool ConfigFound { get; init; }
    public string ConfigPath { get; init; } = string.Empty;
    public bool ServerSideChecksum { get; init; } = true;
    public bool JoinModdedServers { get; init; }
    public bool AllowModdedPlayers { get; init; }
    public bool IsCoopModFriendly => !ServerSideChecksum && JoinModdedServers && AllowModdedPlayers;
    public bool HasBackup { get; init; }
    public string? BackupPath { get; init; }
}

public sealed class ModProfile
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public BuiltInProfileType BuiltInType { get; set; } = BuiltInProfileType.Custom;
    public string Description { get; set; } = string.Empty;
    public bool IsModdedMode { get; set; } = true;
    public bool EnableModIo { get; set; } = true;
    public bool EnableUe4ss { get; set; } = true;
    public bool DisableChecksum { get; set; } = true;
    public bool TrackNewModsAsEnabled { get; set; }
    public List<string> EnabledModIds { get; set; } = new();
    public List<string> DisabledModIds { get; set; } = new();
    public bool IsBuiltIn => BuiltInType != BuiltInProfileType.Custom;
}

public sealed class AppSettings
{
    public string Language { get; set; } = "auto";
    public GamePlatform PreferredPlatform { get; set; } = GamePlatform.Unknown;
    public string? CustomGamePath { get; set; }
    public LaunchMode LaunchMode { get; set; } = LaunchMode.PlatformUri;
    public bool MinimizeOnLaunch { get; set; }
    public bool IncludeModIoInSwitch { get; set; } = true;
    public bool AutoInstallNxm { get; set; } = true;
    public bool EnableDiscordRpc { get; set; } = true;
    public string? ActiveProfileId { get; set; } = "solo";
    public string? DismissedUpdateVersion { get; set; }
}

public sealed record ModScanSummary
{
    public WorkspaceMode WorkspaceMode { get; init; }
    public IReadOnlyList<ModUnit> Mods { get; init; } = Array.Empty<ModUnit>();
    public IReadOnlyList<ModUnit> ModIoEntries { get; init; } = Array.Empty<ModUnit>();
    public int ActivePakCount { get; init; }
    public int StashedPakCount { get; init; }
    public int SingleDisabledCount { get; init; }
    public int ModIoActiveCount { get; init; }
    public int ModIoStashedCount { get; init; }
    public long TotalActiveSizeBytes { get; init; }
    public bool HasLegacyDirsDetected { get; init; }
    public string ActiveModsPath { get; init; } = string.Empty;
    public string DisabledModsPath { get; init; } = string.Empty;
    public ConflictSummary? Conflicts { get; init; }
}

public sealed record ConflictSummary
{
    public int TotalConflictPairs { get; init; }
    public int TotalOverlappingAssets { get; init; }
    public IReadOnlyList<string> ConflictingModIds { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> CriticalConflictingModIds { get; init; } = Array.Empty<string>();
    public int HighSeverityPairCount { get; init; }
    public int LowSeverityPairCount { get; init; }
    public int UnreadableFilesCount { get; init; }
    public int EncryptedFilesCount { get; init; }
}

public sealed record ConflictModRef
{
    public string ModId { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string RawName { get; init; } = string.Empty;
    public int? PakChunkOrder { get; init; }
    public ModBucket Bucket { get; init; }
}

public enum ConflictSeverity
{
    Low,
    High
}

public sealed record ModConflictItem
{
    public ConflictModRef Winner { get; init; } = new();
    public ConflictModRef Overridden { get; init; } = new();
    public int TotalOverlappingFiles { get; init; }
    public ConflictSeverity Severity { get; init; } = ConflictSeverity.High;
    public IReadOnlyList<string> SampleOverlappingPaths { get; init; } = Array.Empty<string>();
}

public sealed record UnreadablePakEntry
{
    public string ModId { get; init; } = string.Empty;
    public string ModName { get; init; } = string.Empty;
    public string FileName { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
}

public sealed record ConflictReport
{
    public int TotalConflictPairs { get; init; }
    public int TotalOverlappingAssets { get; init; }
    public IReadOnlyList<ModConflictItem> Conflicts { get; init; } = Array.Empty<ModConflictItem>();
    public IReadOnlyList<UnreadablePakEntry> UnreadableFiles { get; init; } = Array.Empty<UnreadablePakEntry>();
}

public sealed record OperationResult
{
    public bool Success { get; init; }
    public string Code { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
    public string? Details { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
    public object? Data { get; init; }

    public static OperationResult Ok(
        string code,
        string message,
        IReadOnlyList<string>? warnings = null,
        string? details = null,
        object? data = null)
        => new()
        {
            Success = true,
            Code = code,
            Message = message,
            Warnings = warnings ?? Array.Empty<string>(),
            Details = details,
            Data = data
        };

    public static OperationResult Fail(string code, string message, string? details = null)
        => new()
        {
            Success = false,
            Code = code,
            Message = message,
            Details = details
        };
}

public sealed record SharedModEntry
{
    public string ModId { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string RawName { get; init; } = string.Empty;
    public string? OriginalName { get; init; }
    public int? NexusModId { get; init; }
    public int? NexusFileId { get; init; }
    public string? Version { get; init; }
    public string? ArchiveMd5 { get; init; }
}

public sealed record MissingSharedModDto
{
    public string DisplayName { get; init; } = string.Empty;
    public string ModId { get; init; } = string.Empty;
    public string RawName { get; init; } = string.Empty;
    public int? NexusModId { get; init; }
    public int? NexusFileId { get; init; }
    public string? Version { get; init; }
    public string? NexusPageUrl { get; init; }
    public bool CanAutoDownload { get; init; }
}

public sealed record SharedVersionMismatchDto
{
    public string DisplayName { get; init; } = string.Empty;
    public string? LocalVersion { get; init; }
    public string? SharedVersion { get; init; }
    public int? NexusModId { get; init; }
}

public sealed record ProfileCompareResult
{
    public string ProfileName { get; init; } = string.Empty;
    public bool DisableChecksum { get; init; }
    public bool EnableModIo { get; init; }
    public IReadOnlyList<string> MatchingMods { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> MissingLocalMods { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> ExtraLocalEnabledMods { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> MatchedLocalModIds { get; init; } = Array.Empty<string>();
    public IReadOnlyList<MissingSharedModDto> MissingModDetails { get; init; } = Array.Empty<MissingSharedModDto>();
    public IReadOnlyList<SharedVersionMismatchDto> VersionMismatches { get; init; } = Array.Empty<SharedVersionMismatchDto>();
}

public sealed record VosienModSettingField
{
    public string Key { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public string ValueType { get; init; } = "string"; // key | bool | int | float | enum | string
    public string Value { get; init; } = string.Empty;
    public IReadOnlyList<string> Options { get; init; } = Array.Empty<string>();
    public double? Min { get; init; }
    public double? Max { get; init; }
    public double? Step { get; init; }
    public bool Advanced { get; init; }
    public IReadOnlyDictionary<string, string>? LabelTranslations { get; init; }
    public string? Description { get; init; }
    public IReadOnlyDictionary<string, string>? DescriptionTranslations { get; init; }
}

public sealed record VosienModConfigInfo
{
    public string Id { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string? Version { get; init; }
    public string? NexusUrl { get; init; }
    public IReadOnlyDictionary<string, string>? DescriptionTranslations { get; init; }
    public bool IsInstalled { get; init; }
    public bool IsEnabled { get; init; }
    public bool HasConfigFile { get; init; }
    public string ConfigPath { get; init; } = string.Empty;
    public string Ue4ssState { get; init; } = "Missing"; // Active | DisabledByProfile | Missing
    public IReadOnlyList<VosienModSettingField> Settings { get; init; } = Array.Empty<VosienModSettingField>();
}

public sealed record IntroSkipStatus
{
    public bool IsSupported { get; init; }
    public bool IsEnabled { get; init; }
    public int ActiveIntroCount { get; init; }
    public int SkippedIntroCount { get; init; }
    public IReadOnlyList<string> TargetedFiles { get; init; } = Array.Empty<string>();
}

public sealed record PollStatusResult(bool GameRunning, bool WorkspaceDirty, DownloadProgressSnapshot? DownloadProgress = null);

public sealed record WorkspaceSnapshot
{
    public string AppName { get; init; } = "Vosien Mod Manager";
    public string AppVersion { get; init; } = "2.0.0";
    public string StudioName { get; init; } = "Vosien Labs";
    public string DiscordUrl { get; init; } = "https://discord.gg/F9dSFqwCxV";
    public string ResolvedLanguage { get; init; } = "en";
    public bool GameRunning { get; init; }
    public GameInstallation? ActiveInstallation { get; init; }
    public IReadOnlyList<GameInstallation> DetectedInstallations { get; init; } = Array.Empty<GameInstallation>();
    public ModScanSummary? ModSummary { get; init; }
    public ChecksumSettings? Checksum { get; init; }
    public IReadOnlyList<ModProfile> Profiles { get; init; } = Array.Empty<ModProfile>();
    public IReadOnlyList<VosienModConfigInfo> VosienMods { get; init; } = Array.Empty<VosienModConfigInfo>();
    public AppSettings Settings { get; init; } = new();
    public string? LegacyMigrationNotice { get; init; }
    public NxmRegistrationStatus? NxmStatus { get; init; }
    public IReadOnlyList<NxmLinkInfo> PendingNxmLinks { get; init; } = Array.Empty<NxmLinkInfo>();
    public NexusAccountStatus NexusAccount { get; init; } = new();
    public DownloadProgressSnapshot DownloadProgress { get; init; } = new();
    public Ue4ssLoaderState Ue4ssLoaderState { get; init; } = Ue4ssLoaderState.NotInstalled;
    public IntroSkipStatus IntroSkip { get; init; } = new();
}

public enum AppUpdateCheckStatus
{
    UpToDate,
    UpdateAvailable,
    Failed
}

public sealed record AppUpdateInfo
{
    public AppUpdateCheckStatus CheckStatus { get; init; } = AppUpdateCheckStatus.Failed;
    public string CurrentVersion { get; init; } = "2.0.0";
    public string LatestVersion { get; init; } = "2.0.0";
    public string ReleaseDate { get; init; } = string.Empty;
    public string DownloadUrl { get; init; } = string.Empty;
    public string Changelog { get; init; } = string.Empty;
    public bool Critical { get; init; }
    public bool IsDismissed { get; init; }
}

public sealed record SmartModUpdateSummary
{
    public int TotalMods { get; init; }
    public int CheckedCount { get; init; }
    public int UnlinkedCount { get; init; }
    public int UpdatesFoundCount { get; init; }
    public int UpdatesFound => UpdatesFoundCount;
}
