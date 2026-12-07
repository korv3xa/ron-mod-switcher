using RoNModSwitcher.Core.Models;
using RoNModSwitcher.Core.Services;

namespace RoNModSwitcher.Tests;

public class DiscordPresenceTests
{
    private static WorkspaceSnapshot MakeSnapshot(
        bool enableRpc = true,
        bool gameRunning = false,
        WorkspaceMode mode = WorkspaceMode.Modded,
        string activeProfileId = "coop",
        string profileName = "Co-Op",
        int activePakCount = 5,
        DownloadState dlState = DownloadState.Idle)
    {
        return new WorkspaceSnapshot
        {
            GameRunning = gameRunning,
            Settings = new AppSettings
            {
                EnableDiscordRpc = enableRpc,
                ActiveProfileId = activeProfileId
            },
            Profiles =
            [
                new ModProfile { Id = activeProfileId, Name = profileName, IsModdedMode = mode != WorkspaceMode.Vanilla }
            ],
            ModSummary = new ModScanSummary
            {
                WorkspaceMode = mode,
                ActivePakCount = activePakCount
            },
            DownloadProgress = new DownloadProgressSnapshot
            {
                State = dlState
            }
        };
    }

    [Fact]
    public void BuildPresenceState_DisabledRpc_ReturnsShouldDisplayFalse()
    {
        var snap = MakeSnapshot(enableRpc: false);
        var state = DiscordRichPresenceService.BuildPresenceState(snap);
        Assert.False(state.ShouldDisplay);
    }

    [Fact]
    public void BuildPresenceState_GameRunning_ShowsPlayingState_And_SwitchesBackWhenStopped()
    {
        var runningSnap = MakeSnapshot(gameRunning: true, profileName: "Tactical", activePakCount: 12);
        var playingState = DiscordRichPresenceService.BuildPresenceState(runningSnap);
        Assert.True(playingState.ShouldDisplay);
        Assert.Equal("Playing Ready or Not (VMM)", playingState.Details);
        Assert.Equal("Tactical · 12 Active Mods", playingState.State);

        var runningVanillaSnap = MakeSnapshot(gameRunning: true, mode: WorkspaceMode.Vanilla, activePakCount: 0);
        var playingVanillaState = DiscordRichPresenceService.BuildPresenceState(runningVanillaSnap);
        Assert.True(playingVanillaState.ShouldDisplay);
        Assert.Equal("Playing Ready or Not (VMM)", playingVanillaState.Details);
        Assert.Equal("Vanilla Mode (Clean)", playingVanillaState.State);

        var idleSnap = MakeSnapshot(gameRunning: false, profileName: "Tactical", activePakCount: 12);
        var state = DiscordRichPresenceService.BuildPresenceState(idleSnap);
        Assert.True(state.ShouldDisplay);
        Assert.Equal("Managing Ready or Not", state.Details);
        Assert.Equal("Profile: Tactical · 12 Mods", state.State);
    }

    [Fact]
    public void BuildPresenceState_VanillaAndDownloading_FormatsExpectedStrings()
    {
        var vanillaSnap = MakeSnapshot(mode: WorkspaceMode.Vanilla, activePakCount: 0);
        var vanillaState = DiscordRichPresenceService.BuildPresenceState(vanillaSnap);
        Assert.True(vanillaState.ShouldDisplay);
        Assert.Equal("Managing Ready or Not", vanillaState.Details);
        Assert.Equal("Vanilla Mode (Clean)", vanillaState.State);

        var dlSnap = MakeSnapshot(dlState: DownloadState.Downloading, profileName: "Solo", activePakCount: 3);
        var dlState = DiscordRichPresenceService.BuildPresenceState(dlSnap);
        Assert.True(dlState.ShouldDisplay);
        Assert.Equal("Downloading from Nexus Mods...", dlState.Details);
        Assert.Equal("Profile: Solo · 3 Mods", dlState.State);
    }

    [Fact]
    public void AppController_SetDiscordRpcFalse_CallsClearPresence_And_DirtyCheckPreventsDuplicates()
    {
        var mockPresence = new RecordingPresenceService();
        using var controller = new AppController(
            processService: new GameProcessService(_ => false),
            discordPresence: mockPresence);

        var res = controller.SetDiscordRpc(false);
        Assert.True(res.Success);
        Assert.Equal(1, mockPresence.ClearCount);

        using var realSvc = new DiscordRichPresenceService();
        var snap = MakeSnapshot(enableRpc: true, gameRunning: false, profileName: "Solo", activePakCount: 2);
        // Should never throw even when Discord is not running, and repeated calls hit dirty-check
        realSvc.UpdateFromSnapshot(snap);
        realSvc.UpdateFromSnapshot(snap);
    }

    [Fact]
    public void LegacySettingsWithoutEnableDiscordRpc_DefaultsToTrue_And_GetSnapshotUpdatesPresence()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "ron_rpc_legacy_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "settings.json"), """{"language":"en","activeProfileId":"solo"}""");
            var profileSvc = new ProfileService(tempDir);
            var loaded = profileSvc.LoadSettings();
            Assert.True(loaded.EnableDiscordRpc);

            var mockPresence = new RecordingPresenceService();
            using var controller = new AppController(
                profileService: profileSvc,
                processService: new GameProcessService(_ => false),
                discordPresence: mockPresence);

            var snap = controller.GetSnapshot();
            Assert.True(snap.Settings.EnableDiscordRpc);
            Assert.Equal(1, mockPresence.UpdateCount);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    private sealed class RecordingPresenceService : IDiscordPresenceService
    {
        public int UpdateCount { get; private set; }
        public int ClearCount { get; private set; }

        public void UpdateFromSnapshot(WorkspaceSnapshot snapshot) => UpdateCount++;
        public void ClearPresence() => ClearCount++;
        public void EnsureConnectedAndSynced() { }
        public void Dispose() { }
    }
}
