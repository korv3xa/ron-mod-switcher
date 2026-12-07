using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using RoNModSwitcher.App.Bridge;
using RoNModSwitcher.Core.Models;
using RoNModSwitcher.Core.Services;

namespace RoNModSwitcher.Tests;

public sealed class NxmAndMetadataTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "RoNTests_NxmMeta_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    private sealed class FakeRegistryAccessor : IRegistryAccessor
    {
        private readonly Dictionary<string, Dictionary<string, string>> _store = new(StringComparer.OrdinalIgnoreCase);

        public bool SubKeyExists(string subKeyPath) => _store.ContainsKey(subKeyPath);

        public string? GetValue(string subKeyPath, string? valueName)
        {
            if (!_store.TryGetValue(subKeyPath, out var values)) return null;
            var key = valueName ?? string.Empty;
            return values.TryGetValue(key, out var val) ? val : null;
        }

        public void SetValue(string subKeyPath, string? valueName, string value)
        {
            if (!_store.TryGetValue(subKeyPath, out var values))
            {
                values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                _store[subKeyPath] = values;
            }
            values[valueName ?? string.Empty] = value;
        }

        public void DeleteSubKeyTree(string subKeyPath)
        {
            var prefix = subKeyPath + "\\";
            var toRemove = _store.Keys
                .Where(k => k.Equals(subKeyPath, StringComparison.OrdinalIgnoreCase) ||
                            k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .ToList();
            foreach (var k in toRemove)
            {
                _store.Remove(k);
            }
        }
    }

    [Fact]
    public void ParseNxmUri_ValidReadyOrNotUri_ExtractsAllFields()
    {
        const string uri = "nxm://readyornot/mods/1234/files/5678?key=abcDEF123&expires=999999&user_id=42";
        var (success, code, _, link) = NxmProtocolService.ParseNxmUri(uri);

        Assert.True(success);
        Assert.Equal("NXM_PARSED", code);
        Assert.NotNull(link);
        Assert.Equal("readyornot", link!.GameDomain);
        Assert.Equal(1234, link.ModId);
        Assert.Equal(5678, link.FileId);
        Assert.Equal("abcDEF123", link.Key);
        Assert.Equal(999999L, link.Expires);
        Assert.Equal(42, link.UserId);
    }

    [Theory]
    [InlineData("nxm://skyrim/mods/1234/files/5678", "NXM_UNSUPPORTED_GAME")]
    [InlineData("https://www.nexusmods.com/readyornot/mods/1234", "NXM_INVALID_SCHEME")]
    [InlineData("nxm://readyornot/mods/abc/files/5678", "NXM_INVALID_PATH")]
    [InlineData("", "NXM_EMPTY")]
    public void ParseNxmUri_InvalidOrUnsupportedUri_RejectsSafely(string rawUri, string expectedCode)
    {
        var (success, code, _, link) = NxmProtocolService.ParseNxmUri(rawUri);

        Assert.False(success);
        Assert.Equal(expectedCode, code);
        Assert.Null(link);
    }

    [Fact]
    public void NxmProtocolService_RegisterGetStatusAndUnregister_UsesRegistryAccessorSafely()
    {
        var fakeReg = new FakeRegistryAccessor();
        const string exePath = @"C:\Apps\RoNModSwitcher\RoNModSwitcher.exe";
        var svc = new NxmProtocolService(fakeReg, exePath);

        var initial = svc.GetRegistrationStatus();
        Assert.False(initial.IsRegistered);
        Assert.False(initial.IsRegisteredToCurrentApp);

        var regRes = svc.Register();
        Assert.True(regRes.Success);

        var registered = svc.GetRegistrationStatus();
        Assert.True(registered.IsRegistered);
        Assert.True(registered.IsRegisteredToCurrentApp);
        Assert.Equal($"\"{exePath}\" \"%1\"", registered.RegisteredCommand);

        // Simulate another app owning nxm:// -> non-forced Unregister must refuse
        fakeReg.SetValue(NxmProtocolService.CommandKeyPath, null, "\"C:\\Other\\Vortex.exe\" \"%1\"");
        var otherStatus = svc.GetRegistrationStatus();
        Assert.True(otherStatus.IsRegistered);
        Assert.False(otherStatus.IsRegisteredToCurrentApp);
        Assert.Equal("NXM_OWNED_BY_OTHER", svc.Unregister(force: false).Code);

        // Re-register to us, then cleanly unregister
        Assert.True(svc.Register().Success);
        var unregRes = svc.Unregister(force: false);
        Assert.True(unregRes.Success);
        Assert.False(svc.GetRegistrationStatus().IsRegistered);
    }

    [Fact]
    public void ModMetadataService_And_ModEngine_RecordMd5OnInstall_AndRemoveOnDelete()
    {
        var storageDir = Path.Combine(_tempRoot, "Storage");
        var gameRoot = Path.Combine(_tempRoot, "Game");
        var paks = Path.Combine(gameRoot, "ReadyOrNot", "Content", "Paks");
        Directory.CreateDirectory(paks);

        var install = new GameInstallation
        {
            Platform = GamePlatform.Steam,
            InstallPath = gameRoot,
            ContentPath = Path.Combine(gameRoot, "ReadyOrNot", "Content"),
            PaksPath = paks,
            ConfigIniPath = Path.Combine(_tempRoot, "GameUserSettings.ini"),
            DisplayLabel = "Steam"
        };
        var paths = ModWorkspacePaths.FromInstallation(install, Path.Combine(_tempRoot, "PublicModIo"));

        var zipPath = Path.Combine(_tempRoot, "MyNexusMod.zip");
        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("~mods/pakchunk99-CoolMod_P.pak");
            using var w = new StreamWriter(entry.Open());
            w.Write("cool_mod_payload_12345");
        }

        string expectedMd5;
        using (var fs = File.OpenRead(zipPath))
        {
            expectedMd5 = Convert.ToHexString(MD5.HashData(fs)).ToLowerInvariant();
        }

        var metaService = new ModMetadataService(storageDir);
        var engine = new ModEngine(metaService);

        var (installRes, addedIds) = engine.InstallModFiles(paths, new[] { zipPath });
        Assert.True(installRes.Success);
        var modId = Assert.Single(addedIds);

        // Verify persisted in mods-meta.json
        var reloadedMeta = new ModMetadataService(storageDir).Get(modId);
        Assert.NotNull(reloadedMeta);
        Assert.Equal("MyNexusMod.zip", reloadedMeta!.ArchiveFileName);
        Assert.Equal(expectedMd5, reloadedMeta.ArchiveMd5);
        Assert.Equal(ModSource.Local, reloadedMeta.Source);

        // Delete mod -> metadata cleaned up
        var delRes = engine.DeleteMod(paths, modId, sendToRecycleBin: false);
        Assert.True(delRes.Success);
        Assert.Null(new ModMetadataService(storageDir).Get(modId));
    }

    [Fact]
    public void AppBridge_HandleNxmUri_And_UpdateModMetadata_WorkEndToEnd()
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
        File.WriteAllText(Path.Combine(modsDir, "pakchunk99-ManualMod_P.pak"), "pak_data");

        File.WriteAllText(Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf"), $$"""
        "libraryfolders" { "0" { "path" "{{steamLib.Replace("\\", "\\\\")}}" } }
        """);
        File.WriteAllText(Path.Combine(steamLib, "steamapps", "appmanifest_1144200.acf"), """
        "AppState" { "appid" "1144200" "installdir" "Ready Or Not" }
        """);

        var fakeReg = new FakeRegistryAccessor();
        var metaSvc = new ModMetadataService(storageDir);
        var nxmSvc = new NxmProtocolService(fakeReg, @"C:\Apps\RoNModSwitcher.exe");

        using var controller = new AppController(
            processService: new GameProcessService(_ => false),
            profileService: new ProfileService(storageDir),
            detectionEnv: new DetectionEnvironment
            {
                LocalAppData = localAppData,
                EpicManifestsDir = Path.Combine(_tempRoot, "NoEpic"),
                ExplicitSteamPaths = new[] { steamRoot },
                QueryWindowsRegistry = false
            },
            publicModIoRootOverride: publicModIo,
            metadataService: metaSvc,
            nxmService: nxmSvc);

        var bridge = new AppBridge(
            controller,
            pickGameFolder: () => null,
            pickModFiles: () => Array.Empty<string>(),
            minimizeWindow: () => { },
            copyToClipboard: _ => { });

        static JsonDocument Send(AppBridge b, string action, object? payload = null)
        {
            var wire = JsonSerializer.Serialize(JsonSerializer.Serialize(new { id = "t1", action, payload = payload ?? new { } }));
            return JsonDocument.Parse(b.HandleMessage(wire));
        }

        // 1. Register NXM & handle URI
        Assert.True(Send(bridge, "registerNxmHandler").RootElement.GetProperty("result").GetProperty("success").GetBoolean());
        using (var doc = Send(bridge, "handleNxmUri", new { uri = "nxm://readyornot/mods/9336/files/101?key=k1&expires=123&user_id=7" }))
        {
            Assert.True(doc.RootElement.GetProperty("result").GetProperty("success").GetBoolean());
            var pending = doc.RootElement.GetProperty("snapshot").GetProperty("pendingNxmLinks");
            Assert.Equal(1, pending.GetArrayLength());
            Assert.Equal(9336, pending[0].GetProperty("modId").GetInt32());
        }

        // 2. Update manual metadata
        using (var doc = Send(bridge, "updateModMetadata", new { modId = "pak:pakchunk99-manualmod_p", nexusModId = 9336, version = "1.2.0" }))
        {
            Assert.True(doc.RootElement.GetProperty("result").GetProperty("success").GetBoolean());
            var mod = doc.RootElement.GetProperty("snapshot").GetProperty("modSummary").GetProperty("mods")[0];
            var meta = mod.GetProperty("metadata");
            Assert.Equal("nexus", meta.GetProperty("source").GetString());
            Assert.Equal(9336, meta.GetProperty("nexusModId").GetInt32());
            Assert.Equal("1.2.0", meta.GetProperty("version").GetString());
        }

        // 3. Dismiss pending NXM
        using (var doc = Send(bridge, "dismissPendingNxm", new { modId = 9336, fileId = 101 }))
        {
            Assert.Equal(0, doc.RootElement.GetProperty("snapshot").GetProperty("pendingNxmLinks").GetArrayLength());
        }
    }
}
