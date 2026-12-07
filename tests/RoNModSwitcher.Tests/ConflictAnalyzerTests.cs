using System.Text;
using System.Text.Json;
using RoNModSwitcher.App.Bridge;
using RoNModSwitcher.Core.Models;
using RoNModSwitcher.Core.Services;

namespace RoNModSwitcher.Tests;

public sealed class ConflictAnalyzerTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "RoNTests_Conflict_" + Guid.NewGuid().ToString("N"));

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

    private static void WriteSyntheticPakV11(string path, string mountPoint, string[] relativePaths, bool encryptedIndex = false)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var bw = new BinaryWriter(fs, Encoding.UTF8, leaveOpen: true);

        bw.Write(Encoding.ASCII.GetBytes("PAK_PAYLOAD"));

        // Build FullDirectoryIndex first in memory so we know exact size
        byte[] fullDirBytes;
        using (var fms = new MemoryStream())
        using (var fbw = new BinaryWriter(fms, Encoding.UTF8, leaveOpen: true))
        {
            fbw.Write(1); // DirectoryCount = 1
            WriteFString(fbw, ""); // root dir
            fbw.Write(relativePaths.Length);
            foreach (var rel in relativePaths)
            {
                WriteFString(fbw, rel);
                fbw.Write(0); // EncodedEntryOffset
            }
            fbw.Flush();
            fullDirBytes = fms.ToArray();
        }

        long indexOffset = fs.Position;
        WriteFString(bw, mountPoint);
        bw.Write(relativePaths.Length);
        bw.Write(0UL); // PathHashSeed
        bw.Write(0);   // bHasPathHashIndex = 0
        bw.Write(1);   // bHasFullDirectoryIndex = 1

        long fullDirOffsetPos = fs.Position;
        bw.Write(0L); // placeholder FullDirectoryIndexOffset
        bw.Write((long)fullDirBytes.Length);
        bw.Write(new byte[20]); // FullDirectoryIndexHash
        long indexSize = fs.Position - indexOffset;

        long actualFullDirOffset = fs.Position;
        bw.Write(fullDirBytes);

        // Patch FullDirectoryIndexOffset
        long footerPos = fs.Position;
        fs.Seek(fullDirOffsetPos, SeekOrigin.Begin);
        bw.Write(actualFullDirOffset);
        fs.Seek(footerPos, SeekOrigin.Begin);

        // Write FPakInfo v11 footer
        bw.Write(new byte[16]); // EncryptionKeyGuid
        bw.Write((byte)(encryptedIndex ? 1 : 0));
        bw.Write(0x5A6F12E1u);
        bw.Write(11);
        bw.Write(indexOffset);
        bw.Write(indexSize);
        bw.Write(new byte[20]);  // IndexHash
        bw.Write(new byte[160]); // CompressionMethods (5 * 32)
    }

    private static void WriteSyntheticUtoc(string path, string mountPoint, string[] relativePaths)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        byte[] dirIndexBytes;
        using (var dms = new MemoryStream())
        using (var dbw = new BinaryWriter(dms, Encoding.UTF8, leaveOpen: true))
        {
            WriteFString(dbw, mountPoint);
            dbw.Write(1); // DirectoryEntriesCount
            // Root dir: Name=0, Parent=Max, FirstChild=Max, NextSibling=Max, FirstFile=0
            dbw.Write(0u);
            dbw.Write(uint.MaxValue);
            dbw.Write(uint.MaxValue);
            dbw.Write(uint.MaxValue);
            dbw.Write(relativePaths.Length > 0 ? 0u : uint.MaxValue);

            dbw.Write(relativePaths.Length); // FileEntriesCount
            for (int i = 0; i < relativePaths.Length; i++)
            {
                dbw.Write((uint)(i + 1)); // Name string index
                dbw.Write(i + 1 < relativePaths.Length ? (uint)(i + 1) : uint.MaxValue); // NextFile
                dbw.Write(0u); // UserData
            }

            dbw.Write(1 + relativePaths.Length); // StringTableCount
            WriteFString(dbw, "");
            foreach (var rel in relativePaths)
            {
                WriteFString(dbw, rel);
            }
            dbw.Flush();
            dirIndexBytes = dms.ToArray();
        }

        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
        var header = new byte[144];
        Encoding.ASCII.GetBytes("-==--==--==--==-").CopyTo(header, 0);
        header[16] = 3; // Version 3
        BitConverter.GetBytes(144u).CopyTo(header, 20); // TocHeaderSize
        BitConverter.GetBytes(1u).CopyTo(header, 24);   // TocEntryCount
        BitConverter.GetBytes(0u).CopyTo(header, 28);   // TocCompressedBlockEntryCount
        BitConverter.GetBytes(12u).CopyTo(header, 32);  // TocCompressedBlockEntrySize
        BitConverter.GetBytes(0u).CopyTo(header, 36);   // CompressionMethodNameCount
        BitConverter.GetBytes(32u).CopyTo(header, 40);  // CompressionMethodNameLength
        BitConverter.GetBytes((uint)dirIndexBytes.Length).CopyTo(header, 48); // DirectoryIndexSize
        header[88] = 0x02; // Indexed

        fs.Write(header);
        fs.Write(new byte[12]); // 1 x FIoChunkId
        fs.Write(new byte[10]); // 1 x FIoOffsetAndLength
        fs.Write(dirIndexBytes);
    }

    private (ModWorkspacePaths Paths, string ModsDir) CreateWorkspace()
    {
        var gameRoot = Path.Combine(_tempRoot, "Game");
        var paks = Path.Combine(gameRoot, "ReadyOrNot", "Content", "Paks");
        var modsDir = Path.Combine(paks, "~mods");
        Directory.CreateDirectory(modsDir);

        var install = new GameInstallation
        {
            Platform = GamePlatform.Steam,
            InstallPath = gameRoot,
            ContentPath = Path.Combine(gameRoot, "ReadyOrNot", "Content"),
            PaksPath = paks,
            ConfigIniPath = Path.Combine(_tempRoot, "GameUserSettings.ini"),
            DisplayLabel = "Steam"
        };

        return (ModWorkspacePaths.FromInstallation(install, Path.Combine(_tempRoot, "PublicModIo")), modsDir);
    }

    [Fact]
    public void TwoPakMods_OverlappingAsset_SelectsAlphabeticallyLaterWinner()
    {
        var (paths, modsDir) = CreateWorkspace();
        WriteSyntheticPakV11(
            Path.Combine(modsDir, "aaa_mod.pak"),
            "../../../ReadyOrNot/Content/",
            ["AI/SwatConfig.uasset", "AI/SwatConfig.uexp", "Audio/OnlyA.uasset"]);
        WriteSyntheticPakV11(
            Path.Combine(modsDir, "zzz_mod.pak"),
            "../../../ReadyOrNot/Content/",
            ["AI/SwatConfig.uasset", "AI/SwatConfig.uexp", "Audio/OnlyZ.uasset"]);

        var engine = new ModEngine();
        var scan = engine.Scan(paths);

        var analyzer = new ConflictAnalyzerService();
        var (report, summary, perMod, _) = analyzer.Analyze(scan);

        Assert.Equal(1, summary.TotalConflictPairs);
        Assert.Equal(1, summary.TotalOverlappingAssets); // .uasset + .uexp grouped into 1 logical asset
        Assert.Single(report.Conflicts);

        var pair = report.Conflicts[0];
        Assert.Equal("zzz_mod.pak", pair.Winner.RawName);
        Assert.Equal("aaa_mod.pak", pair.Overridden.RawName);
        Assert.Equal(1, pair.TotalOverlappingFiles);
        Assert.Contains("readyornot/content/ai/swatconfig.uasset", pair.SampleOverlappingPaths);
        Assert.Equal(1, perMod[pair.Winner.ModId]);
        Assert.Equal(1, perMod[pair.Overridden.ModId]);
    }

    [Fact]
    public void UtocIoStoreMod_DetectsConflictAgainstPakMod()
    {
        var (paths, modsDir) = CreateWorkspace();
        WriteSyntheticPakV11(
            Path.Combine(modsDir, "pakchunk99-BasePak_P.pak"),
            "../../../ReadyOrNot/Content/",
            ["Weapons/M4A1.uasset"]);

        var utocBase = Path.Combine(modsDir, "pakchunk99-OverrideIo_P");
        File.WriteAllText(utocBase + ".ucas", "ucas_stub");
        WriteSyntheticUtoc(
            utocBase + ".utoc",
            "../../../ReadyOrNot/Content/",
            ["Weapons/M4A1.uasset", "Weapons/M4A1.ubulk"]);

        var engine = new ModEngine();
        var scan = engine.Scan(paths);

        var analyzer = new ConflictAnalyzerService();
        var (report, summary, _, _) = analyzer.Analyze(scan);

        Assert.Equal(1, summary.TotalConflictPairs);
        Assert.Single(report.Conflicts);
        Assert.Equal("pakchunk99-OverrideIo_P.ucas", report.Conflicts[0].Winner.RawName);
        Assert.Equal("pakchunk99-BasePak_P.pak", report.Conflicts[0].Overridden.RawName);
    }

    [Fact]
    public void CorruptAndEncryptedPak_DoNotThrow_AndAreReportedSafely()
    {
        var (paths, modsDir) = CreateWorkspace();
        File.WriteAllBytes(Path.Combine(modsDir, "corrupt_random.pak"), Encoding.ASCII.GetBytes("NOT_A_VALID_PAK_FILE_AT_ALL_0123456789_PADDING_BYTES"));
        WriteSyntheticPakV11(
            Path.Combine(modsDir, "encrypted_mod.pak"),
            "../../../ReadyOrNot/Content/",
            ["Secret/Hidden.uasset"],
            encryptedIndex: true);

        var corruptRes = PakIndexReader.ReadIndex(Path.Combine(modsDir, "corrupt_random.pak"));
        Assert.Equal(PakReadStatus.Corrupt, corruptRes.Status);

        var encRes = PakIndexReader.ReadIndex(Path.Combine(modsDir, "encrypted_mod.pak"));
        Assert.Equal(PakReadStatus.Encrypted, encRes.Status);

        var engine = new ModEngine();
        var scan = engine.Scan(paths);

        var analyzer = new ConflictAnalyzerService();
        var (report, summary, _, _) = analyzer.Analyze(scan);

        Assert.Equal(0, summary.TotalConflictPairs);
        Assert.Equal(2, summary.UnreadableFilesCount);
        Assert.Equal(1, summary.EncryptedFilesCount);
        Assert.Contains(report.UnreadableFiles, u => u.FileName == "corrupt_random.pak" && u.Status == "corrupt");
        Assert.Contains(report.UnreadableFiles, u => u.FileName == "encrypted_mod.pak" && u.Status == "encrypted");
    }

    [Fact]
    public void ConflictAnalyzer_CachesParsedIndexes_OnRepeatedAnalysis()
    {
        var (paths, modsDir) = CreateWorkspace();
        var pakA = Path.Combine(modsDir, "aaa_cache.pak");
        var pakB = Path.Combine(modsDir, "zzz_cache.pak");
        WriteSyntheticPakV11(pakA, "../../../ReadyOrNot/Content/", ["Maps/TestMap.umap"]);
        WriteSyntheticPakV11(pakB, "../../../ReadyOrNot/Content/", ["Maps/TestMap.umap"]);

        var engine = new ModEngine();
        var scan = engine.Scan(paths);
        var analyzer = new ConflictAnalyzerService();

        var first = analyzer.Analyze(scan);
        Assert.Equal(2, analyzer.CachedFileCount);

        var second = analyzer.Analyze(scan);
        Assert.Equal(2, analyzer.CachedFileCount);
        Assert.Equal(first.Summary.TotalConflictPairs, second.Summary.TotalConflictPairs);
        Assert.Equal(first.Summary.TotalOverlappingAssets, second.Summary.TotalOverlappingAssets);
    }

    [Fact]
    public void AppBridge_GetConflictReport_ReturnsExpectedEndToEndJson()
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

        WriteSyntheticPakV11(Path.Combine(modsDir, "aaa_bridge.pak"), "../../../ReadyOrNot/Content/", ["UI/Hud.uasset"]);
        WriteSyntheticPakV11(Path.Combine(modsDir, "zzz_bridge.pak"), "../../../ReadyOrNot/Content/", ["UI/Hud.uasset"]);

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
            publicModIoRootOverride: publicModIo);

        var bridge = new AppBridge(
            controller,
            pickGameFolder: () => null,
            pickModFiles: () => Array.Empty<string>(),
            minimizeWindow: () => { },
            copyToClipboard: _ => { });

        var stateReq = JsonSerializer.Serialize(JsonSerializer.Serialize(new { id = "1", action = "getState", payload = new { } }));
        using (var stateDoc = JsonDocument.Parse(bridge.HandleMessage(stateReq)))
        {
            var summary = stateDoc.RootElement.GetProperty("snapshot").GetProperty("modSummary").GetProperty("conflicts");
            Assert.Equal(1, summary.GetProperty("totalConflictPairs").GetInt32());
        }

        var repReq = JsonSerializer.Serialize(JsonSerializer.Serialize(new { id = "2", action = "getConflictReport", payload = new { } }));
        using var repDoc = JsonDocument.Parse(bridge.HandleMessage(repReq));
        var root = repDoc.RootElement;
        Assert.True(root.GetProperty("result").GetProperty("success").GetBoolean());
        var data = root.GetProperty("result").GetProperty("data");
        Assert.Equal(1, data.GetProperty("totalConflictPairs").GetInt32());
        Assert.Equal("zzz_bridge.pak", data.GetProperty("conflicts")[0].GetProperty("winner").GetProperty("rawName").GetString());
        Assert.Equal("aaa_bridge.pak", data.GetProperty("conflicts")[0].GetProperty("overridden").GetProperty("rawName").GetString());
    }
}
