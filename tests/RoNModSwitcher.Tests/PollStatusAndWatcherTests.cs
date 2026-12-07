using System.Text.Json;
using RoNModSwitcher.App.Bridge;
using RoNModSwitcher.Core.Services;

namespace RoNModSwitcher.Tests;

public sealed class PollStatusAndWatcherTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "RoNTests_Poll_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    private static JsonDocument Send(AppBridge bridge, string action, object? payload = null)
    {
        var json = JsonSerializer.Serialize(new
        {
            id = "req_poll",
            action,
            payload = payload ?? new { }
        });
        var wire = JsonSerializer.Serialize(json);
        return JsonDocument.Parse(bridge.HandleMessage(wire));
    }

    private (AppController Controller, AppBridge Bridge, string ModsDir, Action<bool> SetGameRunning) CreateTestHarness()
    {
        var localAppData = Path.Combine(_tempRoot, "LocalAppData");
        var storageDir = Path.Combine(_tempRoot, "Storage");
        var publicModIo = Path.Combine(_tempRoot, "PublicModIo");
        var steamRoot = Path.Combine(_tempRoot, "Steam");
        var steamLib = Path.Combine(_tempRoot, "SteamLib");
        var steamGame = Path.Combine(steamLib, "steamapps", "common", "Ready Or Not");
        var modsDir = Path.Combine(steamGame, "ReadyOrNot", "Content", "Paks", "~mods");

        Directory.CreateDirectory(modsDir);
        Directory.CreateDirectory(Path.Combine(steamRoot, "steamapps"));
        Directory.CreateDirectory(Path.Combine(steamLib, "steamapps"));
        Directory.CreateDirectory(publicModIo);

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

        var bridge = new AppBridge(
            controller,
            pickGameFolder: () => null,
            pickModFiles: () => Array.Empty<string>(),
            minimizeWindow: () => { },
            copyToClipboard: _ => { });

        return (controller, bridge, modsDir, val => gameRunning = val);
    }

    [Fact]
    public void PollStatus_ReturnsGameRunningWithoutSnapshot_AndReflectsProcessState()
    {
        var (controller, bridge, _, setGameRunning) = CreateTestHarness();
        using (controller)
        {
            using (var initDoc = Send(bridge, "getState"))
            {
                Assert.True(initDoc.RootElement.GetProperty("result").GetProperty("success").GetBoolean());
            }

            using (var poll1 = Send(bridge, "pollStatus"))
            {
                var root = poll1.RootElement;
                Assert.True(root.GetProperty("result").GetProperty("success").GetBoolean());
                Assert.Equal(JsonValueKind.Null, root.GetProperty("snapshot").ValueKind);

                var data = root.GetProperty("result").GetProperty("data");
                Assert.False(data.GetProperty("gameRunning").GetBoolean());
                Assert.False(data.GetProperty("workspaceDirty").GetBoolean());
            }

            setGameRunning(true);

            using (var poll2 = Send(bridge, "pollStatus"))
            {
                var data = poll2.RootElement.GetProperty("result").GetProperty("data");
                Assert.True(data.GetProperty("gameRunning").GetBoolean());
                Assert.False(data.GetProperty("workspaceDirty").GetBoolean());
            }
        }
    }

    [Fact]
    public async Task FileSystemWatcher_MarksWorkspaceDirtyOnExternalChange_AndResetsOnGetState()
    {
        var (controller, bridge, modsDir, _) = CreateTestHarness();
        using (controller)
        {
            using (var initDoc = Send(bridge, "getState"))
            {
                Assert.Equal(0, initDoc.RootElement.GetProperty("snapshot").GetProperty("modSummary").GetProperty("activePakCount").GetInt32());
            }

            // Simulate external mod file added in Windows Explorer
            File.WriteAllText(Path.Combine(modsDir, "pakchunk99-ExternalDrop_P.pak"), "external_pak");

            bool observedDirty = false;
            for (int i = 0; i < 20; i++)
            {
                using var pollDoc = Send(bridge, "pollStatus");
                var data = pollDoc.RootElement.GetProperty("result").GetProperty("data");
                if (data.GetProperty("workspaceDirty").GetBoolean())
                {
                    observedDirty = true;
                    break;
                }
                await Task.Delay(50);
            }

            Assert.True(observedDirty, "Expected FileSystemWatcher to mark workspaceDirty=true after external file creation.");

            // Calling getState must rescan the new mod and reset workspaceDirty=false
            using (var refreshDoc = Send(bridge, "getState"))
            {
                var snap = refreshDoc.RootElement.GetProperty("snapshot");
                Assert.Equal(1, snap.GetProperty("modSummary").GetProperty("activePakCount").GetInt32());
            }

            using (var pollAfter = Send(bridge, "pollStatus"))
            {
                var data = pollAfter.RootElement.GetProperty("result").GetProperty("data");
                Assert.False(data.GetProperty("workspaceDirty").GetBoolean());
            }
        }
    }
}
