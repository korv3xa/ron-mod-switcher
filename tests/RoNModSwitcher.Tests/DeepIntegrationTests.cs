using System.Globalization;
using System.Text;
using RoNModSwitcher.Core.Models;
using RoNModSwitcher.Core.Services;

namespace RoNModSwitcher.Tests;

public class DeepIntegrationTests : IDisposable
{
    private readonly string _tempRoot;

    public DeepIntegrationTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "ron_deep_int_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
            Directory.Delete(_tempRoot, recursive: true);
    }

    private string CreateGameInstall(bool withUe4ss = true)
    {
        var install = Path.Combine(_tempRoot, "Game_" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(Path.Combine(install, "ReadyOrNot", "Content", "Paks", "~mods"));
        if (withUe4ss)
        {
            Directory.CreateDirectory(Path.Combine(install, "ReadyOrNot", "Binaries", "Win64", "ue4ss", "Mods"));
            File.WriteAllText(Path.Combine(install, "ReadyOrNot", "Binaries", "Win64", "ue4ss", "Mods", "mods.txt"), "Keybinds : 1\n");
        }
        return install;
    }

    [Fact]
    public void Area1_SettingsAndOAuthSession_PersistAcrossRestartSimulation()
    {
        var storageDir = Path.Combine(_tempRoot, "AppData");
        Directory.CreateDirectory(storageDir);
        var protector = new TestProtector();
        var firstNexus = new NexusApiService(storageDirOverride: storageDir, secretProtector: protector);

        using (var first = new AppController(
            profileService: new ProfileService(storageDir),
            nexusApiService: firstNexus,
            processService: new GameProcessService(_ => false)))
        {
            Assert.True(firstNexus.SaveOAuthTokens("secret-oauth-token-123", "secret-refresh-456").Success);
            Assert.True(first.SetLanguage("tr").Success);
            Assert.True(first.SetDiscordRpc(false).Success);
            Assert.True(first.SetAutoInstallNxm(false).Success);
            Assert.True(first.UpdatePreferences(LaunchMode.DirectDx11, minimizeOnLaunch: true, includeModIoInSwitch: false).Success);
        }

        using var restarted = new AppController(
            profileService: new ProfileService(storageDir),
            nexusApiService: new NexusApiService(storageDirOverride: storageDir, secretProtector: protector),
            processService: new GameProcessService(_ => false));

        var snap = restarted.GetSnapshot();
        Assert.True(snap.NexusAccount.IsAuthenticated);
        Assert.Equal("tr", snap.Settings.Language);
        Assert.False(snap.Settings.EnableDiscordRpc);
        Assert.False(snap.Settings.AutoInstallNxm);
        Assert.Equal(LaunchMode.DirectDx11, snap.Settings.LaunchMode);
        Assert.True(snap.Settings.MinimizeOnLaunch);
        Assert.False(snap.Settings.IncludeModIoInSwitch);
    }

    [Fact]
    public void Area2_CoopSyncV2_ExportImportDiff_And_CorruptResilience()
    {
        var shareSvc = new ProfileShareService();
        var metaSvc = new ModMetadataService(Path.Combine(_tempRoot, "Meta"));
        metaSvc.Upsert(new ModMetadataEntry { ModId = "pak:alpha", NexusModId = 1001, Version = "1.0" });

        var profile = new ModProfile { Id = "coop", Name = "Co-Op", DisableChecksum = true, EnableModIo = true, EnabledModIds = ["pak:alpha", "pak:beta"] };
        var activeMods = new[]
        {
            new ModUnit { Id = "pak:alpha", DisplayName = "Alpha", RawName = "Alpha.pak", IsEnabled = true, Metadata = metaSvc.Get("pak:alpha") },
            new ModUnit { Id = "pak:beta", DisplayName = "Beta", RawName = "Beta.pak", IsEnabled = true }
        };

        var exported = shareSvc.ExportShareText(profile, activeMods);
        Assert.Contains("RONMODS2:", exported);

        var localMods = new[]
        {
            new ModUnit { Id = "pak:alpha", DisplayName = "Alpha", RawName = "Alpha.pak", IsEnabled = true },
            new ModUnit { Id = "pak:gamma", DisplayName = "Gamma", RawName = "Gamma.pak", IsEnabled = true }
        };
        var diffRes = shareSvc.CompareSharedText(exported, localMods);
        Assert.True(diffRes.Success);
        var diff = Assert.IsType<ProfileCompareResult>(diffRes.Data);
        Assert.Contains("Beta.pak", diff.MissingLocalMods);
        Assert.Contains("Gamma.pak", diff.ExtraLocalEnabledMods);

        var corrupt = shareSvc.CompareSharedText("RONMODS2:!!!INVALID_BASE64!!!", localMods);
        Assert.False(corrupt.Success);
    }

    [Fact]
    public void Area3_SingleAndBulkToggle_PreservesPakAndIoStoreGroups()
    {
        var install = CreateGameInstall(withUe4ss: false);
        var modsDir = Path.Combine(install, "ReadyOrNot", "Content", "Paks", "~mods");
        File.WriteAllBytes(Path.Combine(modsDir, "SingleMod_P.pak"), [1, 2, 3]);
        foreach (var ext in new[] { ".pak", ".ucas", ".utoc", ".sig" })
            File.WriteAllBytes(Path.Combine(modsDir, "IoMod_P" + ext), [4, 5, 6]);

        var engine = new ModEngine();
        var contentPath = Path.Combine(install, "ReadyOrNot", "Content");
        var paksPath = Path.Combine(contentPath, "Paks");
        var paths = ModWorkspacePaths.FromInstallation(new GameInstallation { Platform = GamePlatform.Steam, InstallPath = install, ContentPath = contentPath, PaksPath = paksPath }, publicModIoRootOverride: Path.Combine(install, "PublicModIo"));
        var scan1 = engine.Scan(paths);
        Assert.Equal(2, scan1.ActivePakCount);

        Assert.True(engine.SetBulkModsEnabled(paths, scan1.Mods.Select(m => m.Id), false).Success);
        var scan2 = engine.Scan(paths);
        Assert.Equal(0, scan2.ActivePakCount);
        Assert.Equal(2, scan2.SingleDisabledCount);

        Assert.True(engine.SetModEnabled(paths, "pak:iomod_p", true).Success);
        var scan3 = engine.Scan(paths);
        Assert.Equal(1, scan3.ActivePakCount);
        Assert.True(File.Exists(Path.Combine(modsDir, "IoMod_P.utoc")));
    }

    [Fact]
    public void Area4_CategoryClassifier_ClassifiesWeaponsAndMaps()
    {
        var weaponCats = ModCategoryClassifier.Classify(["readyornot/content/weapons/m4a1.uasset"]);
        Assert.Contains(ModCategory.Weapons, weaponCats);

        var mapCats = ModCategoryClassifier.Classify(["readyornot/content/maps/hospital/level.umap"]);
        Assert.Contains(ModCategory.Maps, mapCats);
    }

    [Fact]
    public void Area5_MetadataAndV16Threshold_DetectsOutdatedMod()
    {
        var storageDir = Path.Combine(_tempRoot, "MetaAppData");
        Directory.CreateDirectory(storageDir);
        var metaSvc = new ModMetadataService(storageDir);
        metaSvc.Upsert(new ModMetadataEntry
        {
            ModId = "pak:oldmod",
            NexusModId = 555,
            Version = "1.0",
            UploadedAtUtc = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc)
        });

        Assert.Equal(555, metaSvc.Get("pak:oldmod")!.NexusModId);
        var latestBreaking = ModUpdateService.BreakingPatches[^1];
        Assert.Equal("Ready or Not v1.6 Update", latestBreaking.Name);
        Assert.True(metaSvc.Get("pak:oldmod")!.UploadedAtUtc < latestBreaking.DateUtc);
    }

    [Fact]
    public void Area6_ConfigLua_PreservesMultilineTablesAndComments()
    {
        var install = CreateGameInstall(withUe4ss: true);
        var scriptsDir = Path.Combine(VosienModsConfigService.GetUe4ssModsRoot(install), "RoNSmartLoadout", "Scripts");
        Directory.CreateDirectory(scriptsDir);
        File.WriteAllText(Path.Combine(scriptsDir, "config.lua"), """
            -- User header comment
            return {
                ApplyPresetKey = Key.PAGE_DOWN, -- keybind
                MapPresets = {
                    ["Port"] = { PresetName = "Heavy" },
                },
                PresetNotificationSeconds = 3.5,
            }
            """);

        var svc = new VosienModsConfigService(cacheDirectory: Path.Combine(_tempRoot, "Cache"));
        Assert.True(svc.SaveModConfig(install, "RoNSmartLoadout", new Dictionary<string, string>
        {
            ["ApplyPresetKey"] = "F10",
            ["PresetNotificationSeconds"] = "5.0"
        }).Success);

        var baseText = File.ReadAllText(Path.Combine(scriptsDir, "config.lua"));
        Assert.Contains("-- User header comment", baseText);
        Assert.Contains("[\"Port\"] = { PresetName = \"Heavy\" },", baseText);
        var overrideText = File.ReadAllText(Path.Combine(scriptsDir, "config.override.lua"));
        Assert.Contains("ApplyPresetKey = Key.F10", overrideText);
    }

    [Fact]
    public void Area7_NxmParse_CleanFirstLaunch_And_BenignLogSafety()
    {
        var (ok, _, _, parsed) = NxmProtocolService.ParseNxmUri("nxm://readyornot/mods/1234/files/5678?key=abc&expires=999999");
        Assert.True(ok);
        Assert.Equal(1234, parsed!.ModId);
        Assert.Equal(5678, parsed.FileId);

        var emptyAppData = Path.Combine(_tempRoot, "EmptyAppData");
        Directory.CreateDirectory(emptyAppData);
        using var controller = new AppController(
            profileService: new ProfileService(emptyAppData),
            nexusApiService: new NexusApiService(storageDirOverride: emptyAppData, secretProtector: new TestProtector()),
            processService: new GameProcessService(_ => false));

        var snap = controller.GetSnapshot();
        Assert.NotNull(snap);
        Assert.True(snap.Profiles.Count >= 3);
        Assert.True(snap.Settings.EnableDiscordRpc);
        Assert.True(snap.Settings.AutoInstallNxm);

        // Benign UE4SS.log info lines must not trigger false Crash Doctor alerts
        var install = CreateGameInstall(withUe4ss: true);
        var ue4ssLog = Path.Combine(install, "ReadyOrNot", "Binaries", "Win64", "ue4ss", "UE4SS.log");
        File.WriteAllText(ue4ssLog, "[Lua] [RoNLiveRankHUD] Loaded v1.0.0\nLogInit: Display: Running\n");
        var crashReport = new CrashAnalyzerService().AnalyzeLatest(
            new GameInstallation { Platform = GamePlatform.Steam, InstallPath = install },
            Array.Empty<ModUnit>(),
            Array.Empty<VosienModConfigInfo>(),
            savedRootOverride: Path.Combine(_tempRoot, "EmptySaved"),
            ue4ssLogPathOverride: ue4ssLog);
        Assert.False(crashReport.HasCrashData);
    }

    private sealed class TestProtector : ISecretProtector
    {
        public string Protect(string plaintext) => Convert.ToBase64String(Encoding.UTF8.GetBytes(plaintext));
        public string Unprotect(string protectedBase64) => Encoding.UTF8.GetString(Convert.FromBase64String(protectedBase64));
    }
}
