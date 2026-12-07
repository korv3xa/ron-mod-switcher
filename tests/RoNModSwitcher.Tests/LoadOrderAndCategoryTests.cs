using System.Text;
using System.Text.Json;
using RoNModSwitcher.App.Bridge;
using RoNModSwitcher.Core.Models;
using RoNModSwitcher.Core.Services;

namespace RoNModSwitcher.Tests;

public sealed class LoadOrderAndCategoryTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "RoNTests_LoadOrder_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    private static void WriteFString(BinaryWriter bw, string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            bw.Write(0);
            return;
        }
        var bytes = Encoding.UTF8.GetBytes(value + "\0");
        bw.Write(bytes.Length);
        bw.Write(bytes);
    }

    private static void WriteSyntheticPakV11(string path, string mountPoint, string[] relativePaths)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var bw = new BinaryWriter(fs, Encoding.UTF8, leaveOpen: true);

        bw.Write(Encoding.ASCII.GetBytes("PAK_PAYLOAD"));

        byte[] fullDirBytes;
        using (var fms = new MemoryStream())
        using (var fbw = new BinaryWriter(fms, Encoding.UTF8, leaveOpen: true))
        {
            fbw.Write(1);
            WriteFString(fbw, "");
            fbw.Write(relativePaths.Length);
            foreach (var rel in relativePaths)
            {
                WriteFString(fbw, rel);
                fbw.Write(0);
            }
            fbw.Flush();
            fullDirBytes = fms.ToArray();
        }

        long indexOffset = fs.Position;
        WriteFString(bw, mountPoint);
        bw.Write(relativePaths.Length);
        bw.Write(0UL);
        bw.Write(0);
        bw.Write(1);

        long fullDirOffsetPos = fs.Position;
        bw.Write(0L);
        bw.Write((long)fullDirBytes.Length);
        bw.Write(new byte[20]);
        long indexSize = fs.Position - indexOffset;

        long actualFullDirOffset = fs.Position;
        bw.Write(fullDirBytes);

        long footerPos = fs.Position;
        fs.Seek(fullDirOffsetPos, SeekOrigin.Begin);
        bw.Write(actualFullDirOffset);
        fs.Seek(footerPos, SeekOrigin.Begin);

        bw.Write(new byte[16]);
        bw.Write((byte)0);
        bw.Write(0x5A6F12E1u);
        bw.Write(11);
        bw.Write(indexOffset);
        bw.Write(indexSize);
        bw.Write(new byte[20]);
        bw.Write(new byte[160]);
    }

    private (AppController Controller, AppBridge Bridge, string StorageDir, string ModsDir, Action<bool> SetGameRunning) CreateHarness()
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

        return (controller, bridge, storageDir, modsDir, val => gameRunning = val);
    }

    [Fact]
    public void ModCategoryClassifier_DetectsTop2Categories_AndUnknownFallback()
    {
        var weaponAudio = ModCategoryClassifier.Classify(new[]
        {
            "readyornot/content/weapons/m4a1.uasset",
            "readyornot/content/weapons/ak47.uasset",
            "readyornot/content/attachments/holo.uasset",
            "readyornot/content/audio/gunshot.bnk",
            "readyornot/content/audio/reload.wem",
            "readyornot/content/maps/lobby_prop.uasset"
        });
        Assert.Equal(2, weaponAudio.Count);
        Assert.Equal(ModCategory.Weapons, weaponAudio[0]);
        Assert.Equal(ModCategory.Audio, weaponAudio[1]);

        var unknown = ModCategoryClassifier.Classify(new[] { "readyornot/content/misc/readme.txt" });
        Assert.Single(unknown, ModCategory.Unknown);
    }

    [Fact]
    public void PrioritizeModOver_And_ResetModPriority_RenameCompanionFiles_FlipWinner_AndSyncMetadataAndProfiles()
    {
        var (controller, bridge, storageDir, modsDir, setGameRunning) = CreateHarness();
        using (controller)
        {
            // aaa_mod has .pak + .ucas + .utoc + .sig companion files
            WriteSyntheticPakV11(Path.Combine(modsDir, "aaa_mod.pak"), "../../../ReadyOrNot/Content/", ["Weapons/Rifle.uasset"]);
            File.WriteAllText(Path.Combine(modsDir, "aaa_mod.ucas"), "ucas");
            File.WriteAllText(Path.Combine(modsDir, "aaa_mod.utoc"), "utoc");
            File.WriteAllText(Path.Combine(modsDir, "aaa_mod.sig"), "sig");

            WriteSyntheticPakV11(Path.Combine(modsDir, "mmm_mod.pak"), "../../../ReadyOrNot/Content/", ["Weapons/Rifle.uasset"]);

            // Seed metadata and profile reference for pak:aaa_mod
            controller.UpdateModMetadata("pak:aaa_mod", 9001, "1.5");
            var snap0 = controller.GetSnapshot();
            Assert.Contains(snap0.Profiles.First(p => p.Id == "coop").EnabledModIds, id => id == "pak:aaa_mod");

            // Verify mmm_mod initially wins over aaa_mod
            var rep0 = Assert.IsType<ConflictReport>(controller.GetConflictReport().Data);
            Assert.Equal("mmm_mod.pak", rep0.Conflicts[0].Winner.RawName);
            Assert.Equal("aaa_mod.pak", rep0.Conflicts[0].Overridden.RawName);
            Assert.Contains(ModCategory.Weapons, snap0.ModSummary!.Mods.First(m => m.Id == "pak:aaa_mod").Categories);

            // Game running must block priority change
            setGameRunning(true);
            var blocked = controller.PrioritizeModOver("pak:aaa_mod", "pak:mmm_mod");
            Assert.False(blocked.Success);
            Assert.Equal("GAME_RUNNING", blocked.Code);
            setGameRunning(false);

            // Prioritize aaa_mod over mmm_mod via AppBridge
            var prioWire = JsonSerializer.Serialize(JsonSerializer.Serialize(new
            {
                id = "p1",
                action = "prioritizeModOver",
                payload = new { winnerModId = "pak:aaa_mod", loserModId = "pak:mmm_mod" }
            }));
            using (var doc = JsonDocument.Parse(bridge.HandleMessage(prioWire)))
            {
                Assert.True(doc.RootElement.GetProperty("result").GetProperty("success").GetBoolean());
                var rep = doc.RootElement.GetProperty("result").GetProperty("data");
                Assert.Equal("zzz_01_aaa_mod.pak", rep.GetProperty("conflicts")[0].GetProperty("winner").GetProperty("rawName").GetString());
                Assert.Equal("mmm_mod.pak", rep.GetProperty("conflicts")[0].GetProperty("overridden").GetProperty("rawName").GetString());
            }

            // All companion files must be renamed
            Assert.True(File.Exists(Path.Combine(modsDir, "zzz_01_aaa_mod.pak")));
            Assert.True(File.Exists(Path.Combine(modsDir, "zzz_01_aaa_mod.ucas")));
            Assert.True(File.Exists(Path.Combine(modsDir, "zzz_01_aaa_mod.utoc")));
            Assert.True(File.Exists(Path.Combine(modsDir, "zzz_01_aaa_mod.sig")));
            Assert.False(File.Exists(Path.Combine(modsDir, "aaa_mod.pak")));

            // Metadata & Profiles synced to new ID
            var metaSvc = new ModMetadataService(storageDir);
            Assert.Null(metaSvc.Get("pak:aaa_mod"));
            var newMeta = metaSvc.Get("pak:zzz_01_aaa_mod");
            Assert.NotNull(newMeta);
            Assert.True(newMeta!.IsLoadOrderOverridden);
            Assert.Equal("aaa_mod", newMeta.OriginalName);
            Assert.Equal(9001, newMeta.NexusModId);
            Assert.Equal("1.5", newMeta.Version);

            var snap1 = controller.GetSnapshot();
            Assert.Contains(snap1.Profiles.First(p => p.Id == "coop").EnabledModIds, id => id == "pak:zzz_01_aaa_mod");
            Assert.DoesNotContain(snap1.Profiles.First(p => p.Id == "coop").EnabledModIds, id => id == "pak:aaa_mod");

            // Reset priority back to original name via AppBridge
            var resetWire = JsonSerializer.Serialize(JsonSerializer.Serialize(new
            {
                id = "r1",
                action = "resetModPriority",
                payload = new { modId = "pak:zzz_01_aaa_mod" }
            }));
            using (var doc = JsonDocument.Parse(bridge.HandleMessage(resetWire)))
            {
                Assert.True(doc.RootElement.GetProperty("result").GetProperty("success").GetBoolean());
            }

            Assert.True(File.Exists(Path.Combine(modsDir, "aaa_mod.pak")));
            Assert.True(File.Exists(Path.Combine(modsDir, "aaa_mod.ucas")));
            Assert.True(File.Exists(Path.Combine(modsDir, "aaa_mod.utoc")));
            Assert.True(File.Exists(Path.Combine(modsDir, "aaa_mod.sig")));

            var restoredMeta = new ModMetadataService(storageDir).Get("pak:aaa_mod");
            Assert.NotNull(restoredMeta);
            Assert.False(restoredMeta!.IsLoadOrderOverridden);
            Assert.Null(restoredMeta.OriginalName);
            Assert.Equal(9001, restoredMeta.NexusModId);

            var snap2 = controller.GetSnapshot();
            Assert.Contains(snap2.Profiles.First(p => p.Id == "coop").EnabledModIds, id => id == "pak:aaa_mod");
            var rep2 = Assert.IsType<ConflictReport>(controller.GetConflictReport().Data);
            Assert.Equal("mmm_mod.pak", rep2.Conflicts[0].Winner.RawName);
        }
    }
}
