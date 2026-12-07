using System.Text;
using System.Text.Json;
using RoNModSwitcher.App.Bridge;
using RoNModSwitcher.Core.Models;
using RoNModSwitcher.Core.Services;

namespace RoNModSwitcher.Tests;

public sealed class CrashAnalyzerTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "RoNTests_Crash_" + Guid.NewGuid().ToString("N"));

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

    private (AppController Controller, AppBridge Bridge, string LocalAppData, string SteamGame, string ModsDir) CreateHarness()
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

        var controller = new AppController(
            processService: new GameProcessService(_ => false),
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

        return (controller, bridge, localAppData, steamGame, modsDir);
    }

    [Fact]
    public void AnalyzeLatestCrash_EmptyOrMissingFolders_ReturnsHasCrashDataFalseWithoutThrowing()
    {
        var (controller, _, _, _, _) = CreateHarness();
        using (controller)
        {
            var res = controller.AnalyzeLatestCrash();
            Assert.True(res.Success);
            var report = Assert.IsType<CrashReportSnapshot>(res.Data);
            Assert.False(report.HasCrashData);
            Assert.Equal(CrashCategory.None, report.Category);
            Assert.Empty(report.SuspectMods);
        }
    }

    [Fact]
    public void AnalyzeLatestCrash_MatchesCrashedAssetInPak_WithHighConfidence_ViaAppBridge()
    {
        var (controller, bridge, localAppData, _, modsDir) = CreateHarness();
        using (controller)
        {
            WriteSyntheticPakV11(
                Path.Combine(modsDir, "pakchunk99-CustomM4_P.pak"),
                "../../../ReadyOrNot/Content/",
                ["Weapons/M4A1/BP_M4A1.uasset"]);

            var crashDir = Path.Combine(localAppData, "ReadyOrNot", "Saved", "Crashes", "UECC-Windows-1234");
            Directory.CreateDirectory(crashDir);
            File.WriteAllText(Path.Combine(crashDir, "CrashContext.runtime-xml"), """
            <FGenericCrashContext>
              <RuntimeProperties>
                <ErrorMessage>Assertion failed: /Game/Weapons/M4A1/BP_M4A1.BP_M4A1_C could not serialize</ErrorMessage>
                <PCallStack>ReadyOrNot!UWorld::LoadMap()</PCallStack>
              </RuntimeProperties>
            </FGenericCrashContext>
            """);

            var wire = JsonSerializer.Serialize(JsonSerializer.Serialize(new { id = "c1", action = "analyzeLatestCrash", payload = new { } }));
            using var doc = JsonDocument.Parse(bridge.HandleMessage(wire));

            Assert.True(doc.RootElement.GetProperty("result").GetProperty("success").GetBoolean());
            var data = doc.RootElement.GetProperty("result").GetProperty("data");
            Assert.True(data.GetProperty("hasCrashData").GetBoolean());
            Assert.Equal("modAsset", data.GetProperty("category").GetString());

            var suspects = data.GetProperty("suspectMods");
            Assert.Equal(1, suspects.GetArrayLength());
            Assert.Equal("pak:pakchunk99-customm4_p", suspects[0].GetProperty("modId").GetString());
            Assert.Equal("high", suspects[0].GetProperty("confidence").GetString());
            Assert.False(suspects[0].GetProperty("isUe4ssMod").GetBoolean());
        }
    }

    [Fact]
    public void AnalyzeLatestCrash_DetectsUe4ssLuaError_AndIdentifiesMod()
    {
        var (controller, _, _, steamGame, _) = CreateHarness();
        using (controller)
        {
            var ue4ssDir = Path.Combine(steamGame, "ReadyOrNot", "Binaries", "Win64", "ue4ss");
            Directory.CreateDirectory(Path.Combine(ue4ssDir, "Mods", "RoNSmartMagRepack", "Scripts"));
            File.WriteAllText(
                Path.Combine(ue4ssDir, "UE4SS.log"),
                "[2026-12-04 17:00:00] [Lua] Error: ...\\Mods\\RoNSmartMagRepack\\Scripts\\main.lua:42: attempt to index a nil value\nstack traceback:\n");

            var res = controller.AnalyzeLatestCrash();
            Assert.True(res.Success);
            var report = Assert.IsType<CrashReportSnapshot>(res.Data);
            Assert.True(report.HasCrashData);
            Assert.Equal(CrashCategory.Ue4ssLua, report.Category);

            var suspect = Assert.Single(report.SuspectMods);
            Assert.True(suspect.IsUe4ssMod);
            Assert.Equal("RoNSmartMagRepack", suspect.ModId);
            Assert.Equal(CrashConfidence.High, suspect.Confidence);
        }
    }

    [Fact]
    public void AnalyzeLatestCrash_DetectsGpuDirectXError_AndRecommendsDx11()
    {
        var (controller, _, localAppData, _, _) = CreateHarness();
        using (controller)
        {
            var logsDir = Path.Combine(localAppData, "ReadyOrNot", "Saved", "Logs");
            Directory.CreateDirectory(logsDir);
            File.WriteAllText(
                Path.Combine(logsDir, "ReadyOrNot.log"),
                "[2026.12.04-17.00.00] LogD3D12RHI: Error: GPU Crashed or D3D Device Removed (DXGI_ERROR_DEVICE_HUNG)\n");

            var res = controller.AnalyzeLatestCrash();
            Assert.True(res.Success);
            var report = Assert.IsType<CrashReportSnapshot>(res.Data);
            Assert.True(report.HasCrashData);
            Assert.Equal(CrashCategory.GpuDirectX, report.Category);
            Assert.Contains("DX11", report.Recommendation, StringComparison.OrdinalIgnoreCase);
        }
    }
}
