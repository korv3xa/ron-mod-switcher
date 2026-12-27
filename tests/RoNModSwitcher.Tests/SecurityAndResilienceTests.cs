using System.IO.Compression;
using System.Text;
using RoNModSwitcher.Core.Models;
using RoNModSwitcher.Core.Services;
using Xunit;

namespace RoNModSwitcher.Tests;

public sealed class SecurityAndResilienceTests : IDisposable
{
    private readonly string _tempRoot;

    public SecurityAndResilienceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "RoNSwitcherSecTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, recursive: true); } catch { }
    }

    [Fact]
    public void LoadProfiles_CorruptJson_DoesNotReturnFirstRun_AndCreatesBackup()
    {
        var storage = Path.Combine(_tempRoot, "storage");
        Directory.CreateDirectory(storage);
        var profilesPath = Path.Combine(storage, "profiles.json");
        var corruptContent = "{ not valid json [";
        File.WriteAllText(profilesPath, corruptContent);

        var svc = new ProfileService(storage);
        var (profiles, isFirstRun) = svc.LoadProfiles();

        Assert.False(isFirstRun);
        Assert.NotEmpty(profiles);
        Assert.False(string.IsNullOrWhiteSpace(svc.LastLoadWarning));
        Assert.Equal(corruptContent, File.ReadAllText(profilesPath));
        Assert.NotEmpty(Directory.GetFiles(storage, "profiles.json.corrupt.*.bak"));
    }

    [Fact]
    public void LoadProfiles_MissingFile_ReturnsFirstRunTrue()
    {
        var storage = Path.Combine(_tempRoot, "storage_fresh");
        var svc = new ProfileService(storage);

        var (profiles, isFirstRun) = svc.LoadProfiles();

        Assert.True(isFirstRun);
        Assert.NotEmpty(profiles);
        Assert.Null(svc.LastLoadWarning);
    }

    [Fact]
    public void SaveModConfig_RejectsUnsafeModIdAndConfigRelativePathTraversal()
    {
        var installRoot = Path.Combine(_tempRoot, "game_traversal");
        var modsRoot = VosienModsConfigService.GetUe4ssModsRoot(installRoot);
        var badModDir = Path.Combine(modsRoot, "EvilMod");
        Directory.CreateDirectory(Path.Combine(badModDir, "Scripts"));

        var escapeTarget = Path.Combine(modsRoot, "pwned.lua");
        File.WriteAllText(
            Path.Combine(badModDir, "vosien_schema.json"),
            """
            {
              "id": "EvilMod",
              "displayName": "Evil",
              "configRelativePath": "../../pwned.lua",
              "useOverrideFile": false,
              "settings": [
                { "key": "Foo", "label": "Foo", "type": "string", "default": "bar" }
              ]
            }
            """);

        var svc = new VosienModsConfigService();
        var resBadId = svc.SaveModConfig(installRoot, "..\\EvilMod", new Dictionary<string, string> { ["Foo"] = "x" });
        Assert.False(resBadId.Success);
        Assert.Equal("INVALID_MOD_ID", resBadId.Code);

        var resBadSchema = svc.SaveModConfig(installRoot, "EvilMod", new Dictionary<string, string> { ["Foo"] = "x" });
        Assert.False(resBadSchema.Success);
        Assert.False(File.Exists(escapeTarget));
    }

    [Fact]
    public void SaveModConfig_EscapesBackslashesAndNewlinesInLuaStrings()
    {
        var installRoot = Path.Combine(_tempRoot, "game_escape");
        var modsRoot = VosienModsConfigService.GetUe4ssModsRoot(installRoot);
        var modDir = Path.Combine(modsRoot, "TestEscapeMod");
        Directory.CreateDirectory(Path.Combine(modDir, "Scripts"));
        File.WriteAllText(Path.Combine(modDir, "Scripts", "config.lua"), "return { CustomPath = \"a\" }\n");
        File.WriteAllText(
            Path.Combine(modDir, "vosien_schema.json"),
            """
            {
              "id": "TestEscapeMod",
              "displayName": "Test Escape",
              "configRelativePath": "Scripts/config.lua",
              "useOverrideFile": true,
              "settings": [
                { "key": "CustomPath", "label": "Path", "type": "string", "default": "a" }
              ]
            }
            """);

        var svc = new VosienModsConfigService();
        var res = svc.SaveModConfig(installRoot, "TestEscapeMod", new Dictionary<string, string>
        {
            ["CustomPath"] = "C:\\Games\\RoN\nLine2"
        });

        Assert.True(res.Success);
        var written = File.ReadAllText(Path.Combine(modDir, "Scripts", "config.override.lua"));
        Assert.Contains("C:\\\\Games\\\\RoN\\nLine2", written);
    }

    [Fact]
    public void InstallUe4ssModArchive_BlocksZipSlipEntries()
    {
        var installRoot = Path.Combine(_tempRoot, "game_ue4ss_slip");
        var ue4ssDir = Path.Combine(installRoot, "ReadyOrNot", "Binaries", "Win64", "ue4ss");
        Directory.CreateDirectory(ue4ssDir);

        var zipPath = Path.Combine(_tempRoot, "slip_ue4ss.zip");
        using (var z = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var e1 = z.CreateEntry("SafeMod/Scripts/main.lua");
            using (var w = new StreamWriter(e1.Open())) w.Write("print('ok')");

            var e2 = z.CreateEntry("SafeMod/../../escaped.txt");
            using (var w = new StreamWriter(e2.Open())) w.Write("evil");
        }

        var svc = new VosienModsConfigService();
        var (res, modId) = svc.InstallUe4ssModArchive(installRoot, zipPath);

        Assert.True(res.Success);
        Assert.Equal("SafeMod", modId);
        Assert.True(File.Exists(Path.Combine(ue4ssDir, "Mods", "SafeMod", "Scripts", "main.lua")));
        Assert.False(File.Exists(Path.Combine(ue4ssDir, "escaped.txt")));
    }

    [Fact]
    public void ApplyProfile_RollsBackEarlierMovesOnDestinationCollision()
    {
        var installRoot = Path.Combine(_tempRoot, "game_rollback");
        var paks = Path.Combine(installRoot, "ReadyOrNot", "Content", "Paks");
        Directory.CreateDirectory(paks);
        var install = new GameInstallation
        {
            Platform = GamePlatform.Steam,
            InstallPath = installRoot,
            PaksPath = paks,
            ConfigIniPath = Path.Combine(_tempRoot, "GameUserSettings.ini"),
            ConfigExists = false
        };
        var paths = ModWorkspacePaths.FromInstallation(install);
        Directory.CreateDirectory(paths.ActiveModsDir);
        Directory.CreateDirectory(paths.SingleDisabledDir);

        // ModA is active, ModB is active AND also has a conflicting file in SingleDisabledDir
        var activeA = Path.Combine(paths.ActiveModsDir, "ModA_P.pak");
        var activeB = Path.Combine(paths.ActiveModsDir, "ModB_P.pak");
        var collisionB = Path.Combine(paths.SingleDisabledDir, "ModB_P.pak");
        File.WriteAllText(activeA, "activeA");
        File.WriteAllText(activeB, "activeB");
        File.WriteAllText(collisionB, "existingDisabledB");

        var engine = new ModEngine();
        var profile = new ModProfile
        {
            Id = "empty_modded",
            Name = "EmptyModded",
            IsModdedMode = true,
            TrackNewModsAsEnabled = false,
            EnabledModIds = new List<string>()
        };

        var res = engine.ApplyProfile(paths, profile, includeModIo: false);

        Assert.False(res.Success);
        Assert.Equal("PROFILE_APPLY_FAILED", res.Code);
        // ModA must be rolled back to ActiveModsDir, and existingDisabledB must remain intact
        Assert.True(File.Exists(activeA));
        Assert.True(File.Exists(activeB));
        Assert.Equal("existingDisabledB", File.ReadAllText(collisionB));
    }

    [Fact]
    public void InstallModFiles_FolderInstallCopiesOnlySupportedModExtensions()
    {
        var installRoot = Path.Combine(_tempRoot, "game_folder_filter");
        var paks = Path.Combine(installRoot, "ReadyOrNot", "Content", "Paks");
        Directory.CreateDirectory(paks);
        var install = new GameInstallation
        {
            Platform = GamePlatform.Steam,
            InstallPath = installRoot,
            PaksPath = paks,
            ConfigIniPath = Path.Combine(_tempRoot, "GameUserSettings.ini"),
            ConfigExists = false
        };
        var paths = ModWorkspacePaths.FromInstallation(install);

        var srcFolder = Path.Combine(_tempRoot, "MyModPack");
        Directory.CreateDirectory(srcFolder);
        File.WriteAllText(Path.Combine(srcFolder, "CoolMod_P.pak"), "pakdata");
        File.WriteAllText(Path.Combine(srcFolder, "README.txt"), "readme");
        File.WriteAllText(Path.Combine(srcFolder, "helper.exe"), "exe");

        var engine = new ModEngine();
        var (res, _) = engine.InstallModFiles(paths, new[] { srcFolder });

        Assert.True(res.Success);
        var installedDir = Path.Combine(paths.ActiveModsDir, "MyModPack");
        Assert.True(File.Exists(Path.Combine(installedDir, "CoolMod_P.pak")));
        Assert.False(File.Exists(Path.Combine(installedDir, "README.txt")));
        Assert.False(File.Exists(Path.Combine(installedDir, "helper.exe")));
    }

    [Fact]
    public void DetectArchiveType_CorruptZip_ReturnsCorrupt()
    {
        var corruptZip = Path.Combine(_tempRoot, "broken.zip");
        File.WriteAllBytes(corruptZip, Encoding.UTF8.GetBytes("not a zip archive at all"));

        Assert.Equal(ModEngine.ModArchiveType.Corrupt, ModEngine.DetectArchiveType(corruptZip));
    }
}
