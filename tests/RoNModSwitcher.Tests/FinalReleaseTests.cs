using RoNModSwitcher.Core.Models;
using RoNModSwitcher.Core.Services;

namespace RoNModSwitcher.Tests;

public sealed class FinalReleaseTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "RoNTests_Final_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    private (AppController Controller, string SteamGame, string Win64Dir, Action<bool> SetGameRunning) CreateHarness(bool withUe4ss)
    {
        var localAppData = Path.Combine(_tempRoot, "LocalAppData");
        var storageDir = Path.Combine(_tempRoot, "Storage");
        var publicModIo = Path.Combine(_tempRoot, "PublicModIo");
        var steamRoot = Path.Combine(_tempRoot, "Steam");
        var steamLib = Path.Combine(_tempRoot, "SteamLib");
        var steamGame = Path.Combine(steamLib, "steamapps", "common", "Ready Or Not");
        var modsDir = Path.Combine(steamGame, "ReadyOrNot", "Content", "Paks", "~mods");
        var win64Dir = Path.Combine(steamGame, "ReadyOrNot", "Binaries", "Win64");

        Directory.CreateDirectory(modsDir);
        Directory.CreateDirectory(win64Dir);
        Directory.CreateDirectory(Path.Combine(steamRoot, "steamapps"));
        Directory.CreateDirectory(Path.Combine(steamLib, "steamapps"));
        Directory.CreateDirectory(publicModIo);

        if (withUe4ss)
        {
            File.WriteAllText(Path.Combine(win64Dir, "dwmapi.dll"), "ue4ss_loader_stub");
            var magDir = Path.Combine(win64Dir, "ue4ss", "Mods", "RoNSmartMagRepack", "Scripts");
            Directory.CreateDirectory(magDir);
            File.WriteAllText(Path.Combine(win64Dir, "ue4ss", "Mods", "RoNSmartMagRepack", "enabled.txt"), "");
            File.WriteAllText(Path.Combine(win64Dir, "ue4ss", "Mods", "mods.txt"), "RoNSmartMagRepack : 1\n");
            File.WriteAllText(Path.Combine(magDir, "config.lua"), "return {\n    RepackKey = \"HOME\",\n}\n");
        }

        File.WriteAllText(Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf"), $$"""
        "libraryfolders" { "0" { "path" "{{steamLib.Replace("\\", "\\\\")}}" } }
        """);
        File.WriteAllText(Path.Combine(steamLib, "steamapps", "appmanifest_1144200.acf"), """
        "AppState" { "appid" "1144200" "installdir" "Ready Or Not" }
        """);

        bool gameRunning = false;
        var controller = new AppController(
            processService: new GameProcessService(_ => gameRunning),
            profileService: new ProfileService(storageDir),
            detectionEnv: new DetectionEnvironment
            {
                LocalAppData = localAppData,
                EpicManifestsDir = Path.Combine(_tempRoot, "NoEpic"),
                ExplicitSteamPaths = new[] { steamRoot },
                QueryWindowsRegistry = false
            },
            publicModIoRootOverride: publicModIo);

        return (controller, steamGame, win64Dir, val => gameRunning = val);
    }

    [Fact]
    public void VanillaProfile_DisablesUe4ssLoader_AndSoloReenablesIt()
    {
        var (controller, _, win64Dir, _) = CreateHarness(withUe4ss: true);
        using (controller)
        {
            var dwmActive = Path.Combine(win64Dir, "dwmapi.dll");
            var dwmDisabled = Path.Combine(win64Dir, "dwmapi.dll.ronswitch.disabled");

            var snap0 = controller.GetSnapshot();
            Assert.Equal("2.0.0", snap0.AppVersion);
            Assert.Equal(Ue4ssLoaderState.Enabled, snap0.Ue4ssLoaderState);

            // Switch to Vanilla -> dwmapi.dll renamed
            Assert.True(controller.ApplyProfile("vanilla").Success);
            Assert.False(File.Exists(dwmActive));
            Assert.True(File.Exists(dwmDisabled));
            Assert.Equal(Ue4ssLoaderState.Disabled, controller.GetSnapshot().Ue4ssLoaderState);

            // Switch to Solo -> dwmapi.dll restored
            Assert.True(controller.ApplyProfile("solo").Success);
            Assert.True(File.Exists(dwmActive));
            Assert.False(File.Exists(dwmDisabled));
            Assert.Equal(Ue4ssLoaderState.Enabled, controller.GetSnapshot().Ue4ssLoaderState);
        }
    }

    [Fact]
    public void VanillaProfile_WhenUe4ssNotInstalled_SucceedsWithoutError()
    {
        var (controller, _, _, _) = CreateHarness(withUe4ss: false);
        using (controller)
        {
            var snap0 = controller.GetSnapshot();
            Assert.Equal(Ue4ssLoaderState.NotInstalled, snap0.Ue4ssLoaderState);

            var res = controller.ApplyProfile("vanilla");
            Assert.True(res.Success);
            Assert.Equal(Ue4ssLoaderState.NotInstalled, controller.GetSnapshot().Ue4ssLoaderState);
        }
    }

    [Fact]
    public void VosienModMutations_AreBlockedWithGameRunning_WhenGameIsRunning()
    {
        var (controller, _, _, setGameRunning) = CreateHarness(withUe4ss: true);
        using (controller)
        {
            setGameRunning(true);

            var saveRes = controller.SaveVosienModConfig("RoNSmartMagRepack", new Dictionary<string, string> { ["RepackKey"] = "F4" });
            Assert.False(saveRes.Success);
            Assert.Equal("GAME_RUNNING", saveRes.Code);

            var togRes = controller.SetVosienModEnabled("RoNSmartMagRepack", false);
            Assert.False(togRes.Success);
            Assert.Equal("GAME_RUNNING", togRes.Code);
        }
    }
}
