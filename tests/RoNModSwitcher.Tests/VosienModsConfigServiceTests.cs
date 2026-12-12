using System.Globalization;
using System.IO;
using System.Text;
using RoNModSwitcher.Core.Services;

namespace RoNModSwitcher.Tests;

public class VosienModsConfigServiceTests : IDisposable
{
    private readonly string _tempRoot;

    public VosienModsConfigServiceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "ron_vosien_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
            Directory.Delete(_tempRoot, recursive: true);
    }

    [Fact]
    public void Scan_Save_And_Toggle_VosienMod_Updates_Config_And_ModsTxt()
    {
        var modsRoot = VosienModsConfigService.GetUe4ssModsRoot(_tempRoot);
        var magDir = Path.Combine(modsRoot, "RoNSmartMagRepack", "Scripts");
        Directory.CreateDirectory(magDir);
        File.WriteAllText(Path.Combine(modsRoot, "RoNSmartMagRepack", "enabled.txt"), "");
        File.WriteAllText(Path.Combine(modsRoot, "mods.txt"), "RoNSmartMagRepack : 1\n; Built-in keybinds\nKeybinds : 1\n");
        File.WriteAllText(Path.Combine(magDir, "config.lua"),
            "return {\n    RepackKey = \"HOME\",\n    BaseDelayMs = 2500,\n    SkipActiveMag = false,\n    SlowWalkMultiplier = 0.16,\n}\n");

        var svc = new VosienModsConfigService(cacheDirectory: Path.Combine(_tempRoot, "Cache"));
        var scanned = svc.ScanMods(_tempRoot);
        Assert.Single(scanned);
        Assert.True(scanned[0].IsEnabled);
        Assert.Equal("HOME", scanned[0].Settings.First(s => s.Key == "RepackKey").Value);
        // Legacy v1.0.0/v1.1.0 config missing v1.2.0 keys falls back safely to defaults
        Assert.Equal("true", scanned[0].Settings.First(s => s.Key == "StepByStepTransfer").Value);
        Assert.Equal("bottom-center", scanned[0].Settings.First(s => s.Key == "ProgressHudPosition").Value);
        Assert.Equal("true", scanned[0].Settings.First(s => s.Key == "GroupInspectByAmmoType").Value);

        var res = svc.SaveModConfig(_tempRoot, "RoNSmartMagRepack", new Dictionary<string, string>
        {
            ["RepackKey"] = "F4",
            ["BaseDelayMs"] = "3200",
            ["SkipActiveMag"] = "true",
            ["SlowWalkMultiplier"] = "0.25"
        });
        Assert.True(res.Success);

        var reloaded = svc.ScanMods(_tempRoot);
        Assert.Equal("F4", reloaded[0].Settings.First(s => s.Key == "RepackKey").Value);
        Assert.Equal("3200", reloaded[0].Settings.First(s => s.Key == "BaseDelayMs").Value);
        Assert.Equal("true", reloaded[0].Settings.First(s => s.Key == "SkipActiveMag").Value);
        Assert.Equal("0.25", reloaded[0].Settings.First(s => s.Key == "SlowWalkMultiplier").Value);

        var tog = svc.SetModEnabled(_tempRoot, "RoNSmartMagRepack", false);
        Assert.True(tog.Success);
        Assert.False(File.Exists(Path.Combine(modsRoot, "RoNSmartMagRepack", "enabled.txt")));
        Assert.Contains("RoNSmartMagRepack : 0", File.ReadAllText(Path.Combine(modsRoot, "mods.txt")));
    }

    [Fact]
    public void RoNSmartMagRepack_V120_Fields_Read_And_Save_Correctly()
    {
        var modsRoot = VosienModsConfigService.GetUe4ssModsRoot(_tempRoot);
        var magDir = Path.Combine(modsRoot, "RoNSmartMagRepack", "Scripts");
        Directory.CreateDirectory(magDir);
        File.WriteAllText(Path.Combine(modsRoot, "RoNSmartMagRepack", "enabled.txt"), "");
        File.WriteAllText(Path.Combine(magDir, "config.lua"), """
            return {
                RepackKey = "HOME",
                InspectKey = "END",
                BaseDelayMs = 2500,
                PerMagDelayMs = 1400,
                SkipActiveMag = false,
                StepByStepTransfer = true,
                InterruptOnCombatAction = true,
                InterruptOnDamage = true,
                AllowManualCancel = true,
                SortMagsAfterRepack = true,
                AllowSecondaryWeapons = true,
                WarnOnMultiplayerClient = true,
                PlayMagCheckAnim = true,
                PlayMagSounds = true,
                ForceLowReady = true,
                SlowWalkMultiplier = 0.16,
                ShowToastNotifications = true,
                ShowProgressHud = true,
                ProgressHudPosition = "bottom-center",
                GroupInspectByAmmoType = true,
            }
            """);

        var svc = new VosienModsConfigService(cacheDirectory: Path.Combine(_tempRoot, "Cache"));
        var initial = svc.ScanMods(_tempRoot).Single();
        Assert.Equal("true", initial.Settings.First(s => s.Key == "StepByStepTransfer").Value);
        Assert.Equal("bottom-center", initial.Settings.First(s => s.Key == "ProgressHudPosition").Value);
        Assert.Contains("top-center", initial.Settings.First(s => s.Key == "ProgressHudPosition").Options);
        Assert.Contains("bottom-right", initial.Settings.First(s => s.Key == "ProgressHudPosition").Options);

        var saveRes = svc.SaveModConfig(_tempRoot, "RoNSmartMagRepack", new Dictionary<string, string>
        {
            ["StepByStepTransfer"] = "false",
            ["InterruptOnCombatAction"] = "false",
            ["InterruptOnDamage"] = "false",
            ["AllowManualCancel"] = "false",
            ["SortMagsAfterRepack"] = "false",
            ["AllowSecondaryWeapons"] = "false",
            ["WarnOnMultiplayerClient"] = "false",
            ["ShowProgressHud"] = "false",
            ["ProgressHudPosition"] = "top-center",
            ["GroupInspectByAmmoType"] = "false"
        });
        Assert.True(saveRes.Success);

        var reloaded = svc.ScanMods(_tempRoot).Single();
        Assert.Equal("false", reloaded.Settings.First(s => s.Key == "StepByStepTransfer").Value);
        Assert.Equal("false", reloaded.Settings.First(s => s.Key == "InterruptOnCombatAction").Value);
        Assert.Equal("false", reloaded.Settings.First(s => s.Key == "InterruptOnDamage").Value);
        Assert.Equal("false", reloaded.Settings.First(s => s.Key == "AllowManualCancel").Value);
        Assert.Equal("false", reloaded.Settings.First(s => s.Key == "SortMagsAfterRepack").Value);
        Assert.Equal("false", reloaded.Settings.First(s => s.Key == "AllowSecondaryWeapons").Value);
        Assert.Equal("false", reloaded.Settings.First(s => s.Key == "WarnOnMultiplayerClient").Value);
        Assert.Equal("false", reloaded.Settings.First(s => s.Key == "ShowProgressHud").Value);
        Assert.Equal("top-center", reloaded.Settings.First(s => s.Key == "ProgressHudPosition").Value);
        Assert.Equal("false", reloaded.Settings.First(s => s.Key == "GroupInspectByAmmoType").Value);

        var savedOverride = File.ReadAllText(Path.Combine(magDir, "config.override.lua"));
        Assert.Contains("ProgressHudPosition = \"top-center\"", savedOverride);
        Assert.Contains("StepByStepTransfer = false", savedOverride);
    }

    [Fact]
    public void RoNLiveRankHUD_SaveModConfig_Writes_Override_Without_Modifying_ConfigLua_And_Merges_On_Scan()
    {
        var modsRoot = VosienModsConfigService.GetUe4ssModsRoot(_tempRoot);
        var scriptsDir = Path.Combine(modsRoot, "RoNLiveRankHUD", "Scripts");
        Directory.CreateDirectory(scriptsDir);
        File.WriteAllText(Path.Combine(modsRoot, "RoNLiveRankHUD", "enabled.txt"), "");

        const string originalConfig = "return {\n    ToggleKey = \"F10\",\n    DefaultMode = \"detailed\",\n    FontSize = 13,\n}\n";
        var configPath = Path.Combine(scriptsDir, "config.lua");
        var overridePath = Path.Combine(scriptsDir, "config.override.lua");
        File.WriteAllText(configPath, originalConfig, new UTF8Encoding(false));

        var svc = new VosienModsConfigService(cacheDirectory: Path.Combine(_tempRoot, "Cache"));
        var res = svc.SaveModConfig(_tempRoot, "RoNLiveRankHUD", new Dictionary<string, string>
        {
            ["DefaultMode"] = "minimal",
            ["FontSize"] = "18"
        });
        Assert.True(res.Success);

        // config.lua must remain untouched
        Assert.Equal(originalConfig, File.ReadAllText(configPath, Encoding.UTF8));

        // config.override.lua must exist, be UTF-8 without BOM, and be valid Lua return { ... }
        Assert.True(File.Exists(overridePath));
        var rawBytes = File.ReadAllBytes(overridePath);
        Assert.False(rawBytes.Length >= 3 && rawBytes[0] == 0xEF && rawBytes[1] == 0xBB && rawBytes[2] == 0xBF);
        var overrideText = File.ReadAllText(overridePath, Encoding.UTF8);
        Assert.Contains("return {", overrideText);
        Assert.Contains("DefaultMode = \"minimal\"", overrideText);
        Assert.Contains("FontSize = 18", overrideText);

        // ScanMods must merge config.lua + config.override.lua (override wins)
        var scanned = svc.ScanMods(_tempRoot).Single();
        Assert.Equal("F10", scanned.Settings.First(s => s.Key == "ToggleKey").Value);
        Assert.Equal("minimal", scanned.Settings.First(s => s.Key == "DefaultMode").Value);
        Assert.Equal("18", scanned.Settings.First(s => s.Key == "FontSize").Value);
    }

    [Fact]
    public void RoNLiveRankHUD_HudOpacity_Formats_With_Dot_Under_Turkish_Culture()
    {
        var modsRoot = VosienModsConfigService.GetUe4ssModsRoot(_tempRoot);
        var scriptsDir = Path.Combine(modsRoot, "RoNLiveRankHUD", "Scripts");
        Directory.CreateDirectory(scriptsDir);
        File.WriteAllText(Path.Combine(scriptsDir, "config.lua"), "return { HudOpacity = 1.0 }\n");

        var prevCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("tr-TR");
            var svc = new VosienModsConfigService(cacheDirectory: Path.Combine(_tempRoot, "Cache"));
            var res = svc.SaveModConfig(_tempRoot, "RoNLiveRankHUD", new Dictionary<string, string>
            {
                ["HudOpacity"] = "0,85"
            });
            Assert.True(res.Success);

            var overrideText = File.ReadAllText(Path.Combine(scriptsDir, "config.override.lua"), Encoding.UTF8);
            Assert.Contains("HudOpacity = 0.85", overrideText);
            Assert.DoesNotContain("0,85", overrideText);
        }
        finally
        {
            CultureInfo.CurrentCulture = prevCulture;
        }
    }

    [Fact]
    public void RoNLiveRankHUD_LegacyFallback_And_PrimaryPrecedence_Works()
    {
        var legacyRoot = VosienModsConfigService.GetLegacyUe4ssModsRoot(_tempRoot);
        var legacyModDir = Path.Combine(legacyRoot, "RoNLiveRankHUD");
        var legacyScriptsDir = Path.Combine(legacyModDir, "Scripts");
        Directory.CreateDirectory(legacyScriptsDir);
        File.WriteAllText(Path.Combine(legacyModDir, "enabled.txt"), "");
        File.WriteAllText(Path.Combine(legacyRoot, "mods.txt"), "RoNLiveRankHUD : 1\n");
        File.WriteAllText(Path.Combine(legacyScriptsDir, "config.lua"), "return {\n    FontSize = 14\n}\n");

        var svc = new VosienModsConfigService(cacheDirectory: Path.Combine(_tempRoot, "Cache"));
        var legacyScan = svc.ScanMods(_tempRoot).Single();
        Assert.True(legacyScan.IsEnabled);
        Assert.Equal("14", legacyScan.Settings.First(s => s.Key == "FontSize").Value);

        var saveRes = svc.SaveModConfig(_tempRoot, "RoNLiveRankHUD", new Dictionary<string, string> { ["FontSize"] = "16" });
        Assert.True(saveRes.Success);
        Assert.True(File.Exists(Path.Combine(legacyScriptsDir, "config.override.lua")));

        var togRes = svc.SetModEnabled(_tempRoot, "RoNLiveRankHUD", false);
        Assert.True(togRes.Success);
        Assert.False(File.Exists(Path.Combine(legacyModDir, "enabled.txt")));

        // Now add primary ue4ss\Mods\RoNLiveRankHUD and verify primary takes precedence
        var primaryRoot = VosienModsConfigService.GetUe4ssModsRoot(_tempRoot);
        var primaryScriptsDir = Path.Combine(primaryRoot, "RoNLiveRankHUD", "Scripts");
        Directory.CreateDirectory(primaryScriptsDir);
        File.WriteAllText(Path.Combine(primaryRoot, "RoNLiveRankHUD", "enabled.txt"), "");
        File.WriteAllText(Path.Combine(primaryScriptsDir, "config.lua"), "return {\n    FontSize = 20\n}\n");

        var primaryScan = svc.ScanMods(_tempRoot).Single();
        Assert.True(primaryScan.IsEnabled);
        Assert.Equal("20", primaryScan.Settings.First(s => s.Key == "FontSize").Value);
    }

    [Fact]
    public void RoNLiveRankHUD_V20_Settings_RoundTrip()
    {
        var modsRoot = VosienModsConfigService.GetUe4ssModsRoot(_tempRoot);
        var scriptsDir = Path.Combine(modsRoot, "RoNLiveRankHUD", "Scripts");
        Directory.CreateDirectory(scriptsDir);
        File.WriteAllText(Path.Combine(scriptsDir, "config.lua"), "return {}\n");

        var svc = new VosienModsConfigService(cacheDirectory: Path.Combine(_tempRoot, "Cache"));
        var res = svc.SaveModConfig(_tempRoot, "RoNLiveRankHUD", new Dictionary<string, string>
        {
            ["DefaultMode"] = "minimal",
            ["AlertOnSRankReady"] = "false",
            ["TextShadow"] = "false",
            ["FontSize"] = "18",
            ["Language"] = "tr"
        });
        Assert.True(res.Success);

        var reloaded = svc.ScanMods(_tempRoot).Single();
        Assert.Equal("minimal", reloaded.Settings.First(s => s.Key == "DefaultMode").Value);
        Assert.Equal("false", reloaded.Settings.First(s => s.Key == "AlertOnSRankReady").Value);
        Assert.Equal("false", reloaded.Settings.First(s => s.Key == "TextShadow").Value);
        Assert.Equal("18", reloaded.Settings.First(s => s.Key == "FontSize").Value);
        Assert.Equal("tr", reloaded.Settings.First(s => s.Key == "Language").Value);
    }

    [Fact]
    public void RoNSmartMagRepack_InvariantCulture_And_MissingKeyAppend()
    {
        var modsRoot = VosienModsConfigService.GetUe4ssModsRoot(_tempRoot);
        var scriptsDir = Path.Combine(modsRoot, "RoNSmartMagRepack", "Scripts");
        Directory.CreateDirectory(scriptsDir);
        File.WriteAllText(Path.Combine(modsRoot, "RoNSmartMagRepack", "enabled.txt"), "");
        File.WriteAllText(Path.Combine(scriptsDir, "config.lua"), """
            -- Header comment preserved
            return {
                RepackKey = "HOME", -- inline comment
                SlowWalkMultiplier = 0.16,
                BaseDelayMs = 2500
            }
            """);

        var svc = new VosienModsConfigService(cacheDirectory: Path.Combine(_tempRoot, "Cache"));
        var prevCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("tr-TR");
            var res = svc.SaveModConfig(_tempRoot, "RoNSmartMagRepack", new Dictionary<string, string>
            {
                ["SlowWalkMultiplier"] = "0,35",
                ["ShowToastNotifications"] = "false"
            });
            Assert.True(res.Success);
        }
        finally
        {
            CultureInfo.CurrentCulture = prevCulture;
        }

        var rawConfig = File.ReadAllText(Path.Combine(scriptsDir, "config.lua"), Encoding.UTF8);
        Assert.Contains("-- Header comment preserved", rawConfig);
        Assert.Contains("-- inline comment", rawConfig);
        var rawOverride = File.ReadAllText(Path.Combine(scriptsDir, "config.override.lua"), Encoding.UTF8);
        Assert.Contains("SlowWalkMultiplier = 0.35", rawOverride);
        Assert.Contains("ShowToastNotifications = false", rawOverride);
    }

    [Fact]
    public void ScanMods_Reports_Accurate_Ue4ssState()
    {
        var modsRoot = VosienModsConfigService.GetUe4ssModsRoot(_tempRoot);
        var scriptsDir = Path.Combine(modsRoot, "RoNSmartLoadout", "Scripts");
        Directory.CreateDirectory(scriptsDir);
        File.WriteAllText(Path.Combine(scriptsDir, "config.lua"), "return { ApplyPresetKey = Key.PAGE_DOWN }\n");

        var svc = new VosienModsConfigService(cacheDirectory: Path.Combine(_tempRoot, "Cache"));
        Assert.Equal("Missing", svc.ScanMods(_tempRoot).Single().Ue4ssState);

        var disabledPath = VosienModsConfigService.GetUe4ssLoaderDisabledPath(_tempRoot);
        Directory.CreateDirectory(Path.GetDirectoryName(disabledPath)!);
        File.WriteAllText(disabledPath, "disabled");
        Assert.Equal("DisabledByProfile", svc.ScanMods(_tempRoot).Single().Ue4ssState);

        var activePath = VosienModsConfigService.GetUe4ssLoaderDllPath(_tempRoot);
        File.Move(disabledPath, activePath);
        Assert.Equal("Active", svc.ScanMods(_tempRoot).Single().Ue4ssState);
    }

    [Fact]
    public void ParseAndSave_Preserves_MultilineLuaTables_And_QuotedComments()
    {
        var modsRoot = VosienModsConfigService.GetUe4ssModsRoot(_tempRoot);
        var scriptsDir = Path.Combine(modsRoot, "RoNSmartLoadout", "Scripts");
        Directory.CreateDirectory(scriptsDir);
        File.WriteAllText(Path.Combine(scriptsDir, "config.lua"), """
            return {
                ApplyPresetKey = Key.PAGE_DOWN, -- apply preset
                AutoApplySavedMapBindings = true,
                MapPresets = {
                    ["Lobby"] = {
                        AutoApplySavedMapBindings = false,
                        PresetName = "Swat",
                    },
                },
                PresetNotificationSeconds = 3.5,
            }
            """);

        var svc = new VosienModsConfigService(cacheDirectory: Path.Combine(_tempRoot, "Cache"));
        var scanned = svc.ScanMods(_tempRoot).Single();

        // Top-level keys must not be overwritten by nested MapPresets entries
        Assert.Equal("true", scanned.Settings.First(s => s.Key == "AutoApplySavedMapBindings").Value);
        Assert.Equal("PAGE_DOWN", scanned.Settings.First(s => s.Key == "ApplyPresetKey").Value);

        var res = svc.SaveModConfig(_tempRoot, "RoNSmartLoadout", new Dictionary<string, string>
        {
            ["ApplyPresetKey"] = "F9",
            ["AutoApplySavedMapBindings"] = "false"
        });
        Assert.True(res.Success);

        var baseText = File.ReadAllText(Path.Combine(scriptsDir, "config.lua"));
        Assert.Contains("MapPresets = {", baseText);
        Assert.Contains("PresetName = \"Swat\"", baseText);
        var overrideText = File.ReadAllText(Path.Combine(scriptsDir, "config.override.lua"));
        Assert.Contains("ApplyPresetKey = Key.F9", overrideText);
    }

    [Fact]
    public void AllCatalogMods_UseOverrideFile_IsTrue()
    {
        var flags = VosienModsConfigService.GetCatalogOverrideFlags();
        Assert.Equal(7, flags.Count);
        Assert.True(flags.ContainsKey("RoNNVGIRSync"));
        Assert.True(flags.ContainsKey("RoNSmartMagRepack"));
        Assert.True(flags.ContainsKey("RoNSmartLoadout"));
        Assert.True(flags.ContainsKey("RoNLiveRankHUD"));
        Assert.True(flags.ContainsKey("RoNClearShield"));
        Assert.True(flags.ContainsKey("RoNRescueUnstuck"));
        Assert.True(flags.ContainsKey("RoNGen12ExtendedMag"));
        Assert.False(flags.ContainsKey("VosienQoL"));
        Assert.False(flags.ContainsKey("RoNBetterDoors"));
        Assert.False(flags.ContainsKey("RoNDarkFlashbang"));
        Assert.False(flags.ContainsKey("RoNTacticalChemlights"));
        Assert.False(flags.ContainsKey("RoNEnhancedOptiwand"));
        Assert.All(flags, kv => Assert.True(kv.Value, $"{kv.Key} should have UseOverrideFile=true"));
    }

    [Fact]
    public void SaveModConfig_WritesVosienQolNestedSubtablesToOverride_WithoutTouchingConfigLua_And_ResetDeletesOverride()
    {
        var scriptsDir = Path.Combine(_tempRoot, "ReadyOrNot", "Binaries", "Win64", "ue4ss", "Mods", "VosienQoL", "Scripts");
        Directory.CreateDirectory(scriptsDir);
        var modDir = Path.GetDirectoryName(scriptsDir)!;
        File.WriteAllText(Path.Combine(modDir, "enabled.txt"), "");
        File.WriteAllText(Path.Combine(modDir, "vosien_schema.json"), """
            {
              "schemaVersion": 1,
              "id": "VosienQoL",
              "displayName": "VosienQoL",
              "settings": [
                { "key": "Enabled", "type": "bool", "default": true },
                { "key": "LobbyAndHQ.HqWalkSpeedMultiplier", "type": "float", "default": 1.35, "min": 1.0, "max": 2.0, "step": 0.05 },
                { "key": "VisualsAndPostProcess.DisableMotionBlur", "type": "bool", "default": true }
              ]
            }
            """);
        var baseConfig = """
            return {
                Enabled = true,
                LobbyAndHQ = {
                    Enabled = true,
                    HqWalkSpeedMultiplier = 1.35
                }
            }
            """;
        var configPath = Path.Combine(scriptsDir, "config.lua");
        File.WriteAllText(configPath, baseConfig);

        var svc = new VosienModsConfigService(cacheDirectory: Path.Combine(_tempRoot, "Cache"));
        var saveRes = svc.SaveModConfig(_tempRoot, "VosienQoL", new Dictionary<string, string>
        {
            ["LobbyAndHQ.HqWalkSpeedMultiplier"] = "1.65",
            ["VisualsAndPostProcess.DisableMotionBlur"] = "false"
        });
        Assert.True(saveRes.Success);

        Assert.Equal(baseConfig, File.ReadAllText(configPath));
        var overridePath = Path.Combine(scriptsDir, "config.override.lua");
        Assert.True(File.Exists(overridePath));
        var overrideText = File.ReadAllText(overridePath);
        Assert.Contains("LobbyAndHQ = {", overrideText);
        Assert.Contains("HqWalkSpeedMultiplier = 1.65", overrideText);
        Assert.DoesNotContain("LobbyAndHQ.HqWalkSpeedMultiplier", overrideText);

        var reloaded = svc.ScanMods(_tempRoot).Single(m => m.Id == "VosienQoL");
        Assert.Equal("1.65", reloaded.Settings.First(s => s.Key == "LobbyAndHQ.HqWalkSpeedMultiplier").Value);
        Assert.Equal("false", reloaded.Settings.First(s => s.Key == "VisualsAndPostProcess.DisableMotionBlur").Value);

        var resetRes = svc.ResetModConfig(_tempRoot, "VosienQoL");
        Assert.True(resetRes.Success);
        Assert.False(File.Exists(overridePath));

        var afterReset = svc.ScanMods(_tempRoot).Single(m => m.Id == "VosienQoL");
        Assert.Equal("1.35", afterReset.Settings.First(s => s.Key == "LobbyAndHQ.HqWalkSpeedMultiplier").Value);
    }

    [Fact]
    public void InstallUe4ssModArchive_PreservesExistingConfigOverrideLua_EvenIfArchiveContainsOne()
    {
        var ue4ssDir = Path.Combine(_tempRoot, "ReadyOrNot", "Binaries", "Win64", "ue4ss");
        var scriptsDir = Path.Combine(ue4ssDir, "Mods", "RoNNVGIRSync", "Scripts");
        Directory.CreateDirectory(scriptsDir);
        var overridePath = Path.Combine(scriptsDir, "config.override.lua");
        const string userOverride = "return {\n    ToggleKey = \"F12\"\n}\n";
        File.WriteAllText(overridePath, userOverride);

        var zipPath = Path.Combine(_tempRoot, "RoNNVGIRSync_Update.zip");
        using (var zip = System.IO.Compression.ZipFile.Open(zipPath, System.IO.Compression.ZipArchiveMode.Create))
        {
            using (var sw = new StreamWriter(zip.CreateEntry("Mods/RoNNVGIRSync/Scripts/main.lua").Open())) sw.Write("-- updated main");
            using (var sw = new StreamWriter(zip.CreateEntry("Mods/RoNNVGIRSync/Scripts/config.lua").Open())) sw.Write("return { ToggleKey = \"F5\" }");
            using (var sw = new StreamWriter(zip.CreateEntry("Mods/RoNNVGIRSync/Scripts/config.override.lua").Open())) sw.Write("return { ToggleKey = \"HACK\" }");
            using (var sw = new StreamWriter(zip.CreateEntry("Mods/RoNNVGIRSync/enabled.txt").Open())) sw.Write("");
        }

        var svc = new VosienModsConfigService(cacheDirectory: Path.Combine(_tempRoot, "Cache"));
        var (res, modId) = svc.InstallUe4ssModArchive(_tempRoot, zipPath);
        Assert.True(res.Success);
        Assert.Equal("RoNNVGIRSync", modId);
        Assert.Equal(userOverride, File.ReadAllText(overridePath));
    }

    [Fact]
    public void RoNGen12ExtendedMag_SaveModConfig_WritesOverrideWithoutTouchingConfigLua()
    {
        var scriptsDir = Path.Combine(_tempRoot, "ReadyOrNot", "Binaries", "Win64", "ue4ss", "Mods", "RoNGen12ExtendedMag", "Scripts");
        Directory.CreateDirectory(scriptsDir);

        var configLuaPath = Path.Combine(scriptsDir, "config.lua");
        var baseContent = """
            return {
                Enabled = true,
                TargetMagCapacity = 10,
                ApplyToReserveMags = true,
                ApplyInHQ = true,
                EnableVisualMagExtension = true,
                VisualScaleZ = 1.55,
                VisualOffsetZ = -2.5,
                WarnOnMultiplayerClient = true,
                ShowToastNotifications = true,
                Language = "auto",
                DebugLog = true,
            }
            """;
        File.WriteAllText(configLuaPath, baseContent);
        var originalBytes = File.ReadAllBytes(configLuaPath);

        var service = new VosienModsConfigService(cacheDirectory: Path.Combine(_tempRoot, "Cache"));
        var mods = service.ScanMods(_tempRoot);
        var gen12 = Assert.Single(mods, m => m.Id == "RoNGen12ExtendedMag");

        var capField = Assert.Single(gen12.Settings, f => f.Key == "TargetMagCapacity");
        Assert.Equal(["5", "8", "10", "12", "15"], capField.Options);

        var saveRes = service.SaveModConfig(_tempRoot, "RoNGen12ExtendedMag", new Dictionary<string, string>
        {
            ["TargetMagCapacity"] = "12",
            ["VisualScaleZ"] = "1.80",
            ["VisualOffsetZ"] = "-3.5",
        });
        Assert.True(saveRes.Success);

        // config.lua must remain byte-for-byte untouched
        Assert.Equal(originalBytes, File.ReadAllBytes(configLuaPath));

        var overridePath = Path.Combine(scriptsDir, "config.override.lua");
        Assert.True(File.Exists(overridePath));
        var overrideText = File.ReadAllText(overridePath);
        Assert.Contains("TargetMagCapacity = 12", overrideText);
        Assert.Contains("VisualScaleZ = 1.80", overrideText);
        Assert.Contains("VisualOffsetZ = -3.50", overrideText);

        var reloaded = Assert.Single(service.ScanMods(_tempRoot), m => m.Id == "RoNGen12ExtendedMag");
        Assert.Equal("12", Assert.Single(reloaded.Settings, f => f.Key == "TargetMagCapacity").Value);
        Assert.Equal("1.80", Assert.Single(reloaded.Settings, f => f.Key == "VisualScaleZ").Value);
        Assert.Equal("-3.50", Assert.Single(reloaded.Settings, f => f.Key == "VisualOffsetZ").Value);
    }

    [Fact]
    public void RoNClearShield_SaveModConfig_WritesOverride_WithoutTouchingConfigLua_And_ClampsValues()
    {
        var scriptsDir = Path.Combine(_tempRoot, "ReadyOrNot", "Binaries", "Win64", "ue4ss", "Mods", "RoNClearShield", "Scripts");
        Directory.CreateDirectory(scriptsDir);
        File.WriteAllText(Path.Combine(_tempRoot, "ReadyOrNot", "Binaries", "Win64", "ue4ss", "Mods", "RoNClearShield", "enabled.txt"), "");

        var configLuaPath = Path.Combine(scriptsDir, "config.lua");
        var baseContent = """
            return {
                Enabled = true,
                Preset = "realistic",
                GlassOpacity = 0.28,
                CrackIntensity = 0.25,
                DirtIntensity = 0.15,
                ReduceFirstPersonOverlay = true,
                ApplyInHQ = true,
                ShowToastNotifications = true,
                Language = "auto",
                DebugLog = false,
            }
            """;
        File.WriteAllText(configLuaPath, baseContent);
        var originalBytes = File.ReadAllBytes(configLuaPath);

        var service = new VosienModsConfigService(cacheDirectory: Path.Combine(_tempRoot, "Cache"));
        var mods = service.ScanMods(_tempRoot);
        var shieldMod = Assert.Single(mods, m => m.Id == "RoNClearShield");

        var presetField = Assert.Single(shieldMod.Settings, f => f.Key == "Preset");
        Assert.Equal(["realistic", "ultra_clear", "custom"], presetField.Options);
        Assert.DoesNotContain(shieldMod.Settings, f => f.ValueType == "key");

        // Save with out-of-range values to verify clamping (GlassOpacity min 0.12, Crack/Dirt max 1.00)
        var saveRes = service.SaveModConfig(_tempRoot, "RoNClearShield", new Dictionary<string, string>
        {
            ["Preset"] = "custom",
            ["GlassOpacity"] = "0.02",
            ["CrackIntensity"] = "1.75",
            ["DirtIntensity"] = "-0.25",
            ["Language"] = "tr",
            ["DebugLog"] = "true",
        });
        Assert.True(saveRes.Success);

        // config.lua must remain byte-for-byte untouched
        Assert.Equal(originalBytes, File.ReadAllBytes(configLuaPath));

        var overridePath = Path.Combine(scriptsDir, "config.override.lua");
        Assert.True(File.Exists(overridePath));
        var overrideText = File.ReadAllText(overridePath);
        Assert.Contains("Preset = \"custom\"", overrideText);
        Assert.Contains("GlassOpacity = 0.12", overrideText);
        Assert.Contains("CrackIntensity = 1.00", overrideText);
        Assert.Contains("DirtIntensity = 0.00", overrideText);
        Assert.Contains("Language = \"tr\"", overrideText);
        Assert.Contains("DebugLog = true", overrideText);

        var reloaded = Assert.Single(service.ScanMods(_tempRoot), m => m.Id == "RoNClearShield");
        Assert.Equal("custom", Assert.Single(reloaded.Settings, f => f.Key == "Preset").Value);
        Assert.Equal("0.12", Assert.Single(reloaded.Settings, f => f.Key == "GlassOpacity").Value);
        Assert.Equal("1.00", Assert.Single(reloaded.Settings, f => f.Key == "CrackIntensity").Value);
        Assert.Equal("0.00", Assert.Single(reloaded.Settings, f => f.Key == "DirtIntensity").Value);
        Assert.Equal("tr", Assert.Single(reloaded.Settings, f => f.Key == "Language").Value);
    }

    [Fact]
    public void RoNRescueUnstuck_SaveModConfig_WritesOverride_WithoutTouchingConfigLua()
    {
        var scriptsDir = Path.Combine(_tempRoot, "ReadyOrNot", "Binaries", "Win64", "ue4ss", "Mods", "RoNRescueUnstuck", "Scripts");
        Directory.CreateDirectory(scriptsDir);
        File.WriteAllText(Path.Combine(_tempRoot, "ReadyOrNot", "Binaries", "Win64", "ue4ss", "Mods", "RoNRescueUnstuck", "enabled.txt"), "");

        var configLuaPath = Path.Combine(scriptsDir, "config.lua");
        var baseContent = """
            return {
                Enabled = true,
                EnableEvidenceRescue = true,
                EnableAiUnstuck = false,
                Language = "auto",
                DebugLog = false,
                RescueEvidenceKey = "UP",
                ScanStuckKey = "RIGHT",
                OnlyRescueNormalAfterChaosCleared = true,
                CooldownSeconds = 2.0,
            }
            """;
        File.WriteAllText(configLuaPath, baseContent);
        var originalBytes = File.ReadAllBytes(configLuaPath);

        var service = new VosienModsConfigService(cacheDirectory: Path.Combine(_tempRoot, "Cache"));
        var mods = service.ScanMods(_tempRoot);
        var rescueMod = Assert.Single(mods, m => m.Id == "RoNRescueUnstuck");
        Assert.Equal("RIGHT", Assert.Single(rescueMod.Settings, f => f.Key == "ScanStuckKey").Value);
        Assert.Equal("UP", Assert.Single(rescueMod.Settings, f => f.Key == "RescueEvidenceKey").Value);
        Assert.DoesNotContain(rescueMod.Settings, f => f.Key == "UnstuckAiKey");
        Assert.DoesNotContain(rescueMod.Settings, f => f.Key == "AllowActiveSuspectUnstuck");

        var saveRes = service.SaveModConfig(_tempRoot, "RoNRescueUnstuck", new Dictionary<string, string>
        {
            ["EnableEvidenceRescue"] = "true",
            ["RescueEvidenceKey"] = "F6",
            ["ScanStuckKey"] = "F8",
            ["Language"] = "tr",
            ["CooldownSeconds"] = "1.5",
        });
        Assert.True(saveRes.Success);

        Assert.Equal(originalBytes, File.ReadAllBytes(configLuaPath));

        var overridePath = Path.Combine(scriptsDir, "config.override.lua");
        Assert.True(File.Exists(overridePath));
        var overrideText = File.ReadAllText(overridePath);
        Assert.Contains("ScanStuckKey = \"F8\"", overrideText);
        Assert.Contains("Language = \"tr\"", overrideText);

        var reloaded = Assert.Single(service.ScanMods(_tempRoot), m => m.Id == "RoNRescueUnstuck");
        Assert.Equal("F6", Assert.Single(reloaded.Settings, f => f.Key == "RescueEvidenceKey").Value);
        Assert.Equal("F8", Assert.Single(reloaded.Settings, f => f.Key == "ScanStuckKey").Value);
        Assert.Equal("1.50", Assert.Single(reloaded.Settings, f => f.Key == "CooldownSeconds").Value);
    }

    [Fact]
    public void DynamicSchema_DetectsNewMod_ReadsWritesConfig_AndTogglesEnabledTxt()
    {
        var modDir = Path.Combine(_tempRoot, "ReadyOrNot", "Binaries", "Win64", "ue4ss", "Mods", "RoNDynamicSample");
        var scriptsDir = Path.Combine(modDir, "scripts");
        Directory.CreateDirectory(scriptsDir);
        File.WriteAllText(Path.Combine(modDir, "enabled.txt"), "");
        File.WriteAllText(Path.Combine(scriptsDir, "config.lua"), "return {\n    Enabled = true,\n    Strength = 1.5\n}");
        File.WriteAllText(Path.Combine(modDir, "vosien_schema.json"), """
            {
              "schemaVersion": 1,
              "id": "RoNDynamicSample",
              "displayName": "Dynamic Sample Mod",
              "description": { "en": "Dynamic EN", "tr": "Dinamik TR" },
              "configRelativePath": "scripts/config.lua",
              "settings": [
                { "key": "Enabled", "type": "bool", "default": true, "label": { "en": "Enable", "tr": "Aç" } },
                { "key": "Strength", "type": "float", "default": 1.0, "min": 0.5, "max": 3.0, "step": 0.1, "advanced": true, "label": "Strength" }
              ]
            }
            """);

        var svc = new VosienModsConfigService(cacheDirectory: Path.Combine(_tempRoot, "Cache"));
        var mod = Assert.Single(svc.ScanMods(_tempRoot), m => m.Id == "RoNDynamicSample");
        Assert.True(mod.IsInstalled);
        Assert.True(mod.IsEnabled);
        Assert.Equal("Dynamic Sample Mod", mod.DisplayName);
        Assert.Equal("Dinamik TR", mod.DescriptionTranslations?["tr"]);
        Assert.Equal("1.5", Assert.Single(mod.Settings, f => f.Key == "Strength").Value);
        Assert.True(Assert.Single(mod.Settings, f => f.Key == "Strength").Advanced);

        var saveRes = svc.SaveModConfig(_tempRoot, "RoNDynamicSample", new Dictionary<string, string> { ["Strength"] = "2.25" });
        Assert.True(saveRes.Success);
        Assert.Contains("Strength = 2.25", File.ReadAllText(Path.Combine(scriptsDir, "config.override.lua")));

        var toggleRes = svc.SetModEnabled(_tempRoot, "RoNDynamicSample", false);
        Assert.True(toggleRes.Success);
        Assert.False(File.Exists(Path.Combine(modDir, "enabled.txt")));
    }

    [Fact]
    public void DynamicSchema_LocalSchemaOverridesEmbeddedMod()
    {
        var modDir = Path.Combine(_tempRoot, "ReadyOrNot", "Binaries", "Win64", "ue4ss", "Mods", "RoNNVGIRSync");
        var scriptsDir = Path.Combine(modDir, "Scripts");
        Directory.CreateDirectory(scriptsDir);
        File.WriteAllText(Path.Combine(modDir, "enabled.txt"), "");
        File.WriteAllText(Path.Combine(scriptsDir, "config.lua"), "return {\n    ToggleKey = \"F6\",\n    CustomFlag = true\n}");
        File.WriteAllText(Path.Combine(modDir, "vosien_schema.json"), """
            {
              "schemaVersion": 1,
              "id": "RoNNVGIRSync",
              "displayName": "NVG & IR Laser Sync",
              "description": "Overridden local schema",
              "settings": [
                { "key": "ToggleKey", "type": "keybind", "default": "F5", "label": "Toggle" },
                { "key": "CustomFlag", "type": "bool", "default": false, "label": "Custom Flag" }
              ]
            }
            """);

        var svc = new VosienModsConfigService(cacheDirectory: Path.Combine(_tempRoot, "Cache"));
        var mod = Assert.Single(svc.ScanMods(_tempRoot), m => m.Id == "RoNNVGIRSync");
        Assert.Equal("Overridden local schema", mod.Description);
        Assert.Contains(mod.Settings, f => f.Key == "CustomFlag" && f.Value == "true");
    }

    [Fact]
    public void DynamicSchema_CorruptJsonIsSafelySkipped()
    {
        var modDir = Path.Combine(_tempRoot, "ReadyOrNot", "Binaries", "Win64", "ue4ss", "Mods", "RoNBrokenSchema");
        Directory.CreateDirectory(modDir);
        File.WriteAllText(Path.Combine(modDir, "vosien_schema.json"), "{ not valid json !!!");

        var svc = new VosienModsConfigService(cacheDirectory: Path.Combine(_tempRoot, "Cache"));
        var mods = svc.ScanMods(_tempRoot);
        Assert.DoesNotContain(mods, m => m.Id == "RoNBrokenSchema");
    }

    [Fact]
    public async Task RemoteCatalog_MergesNewUninstalledMod_AndFallsBackSafelyOffline()
    {
        var modsRoot = Path.Combine(_tempRoot, "ReadyOrNot", "Binaries", "Win64", "ue4ss", "Mods");
        Directory.CreateDirectory(modsRoot);

        var okJson = """
            {
              "schemaVersion": 1,
              "mods": [
                {
                  "id": "RoNRemoteFutureMod",
                  "displayName": "Remote Future Mod",
                  "version": "1.0.0",
                  "description": { "en": "Future EN", "tr": "Gelecek TR" },
                  "nexusUrl": "https://www.nexusmods.com/readyornot/mods/9999"
                }
              ]
            }
            """;

        using var okHttp = new HttpClient(new StubHttpHandler(System.Net.HttpStatusCode.OK, okJson));
        var cacheDir = Path.Combine(_tempRoot, "CacheOk");
        var svc = new VosienModsConfigService(cacheDir, okHttp, "https://example.invalid/vosien-catalog.json");
        var refreshed = await svc.RefreshRemoteCatalogIfStaleAsync();
        Assert.True(refreshed);

        var remoteMod = Assert.Single(svc.ScanMods(_tempRoot), m => m.Id == "RoNRemoteFutureMod");
        Assert.False(remoteMod.IsInstalled);
        Assert.Equal("https://www.nexusmods.com/readyornot/mods/9999", remoteMod.NexusUrl);

        // Offline / 404 fallback must not throw and must keep embedded catalog working
        using var failHttp = new HttpClient(new StubHttpHandler(System.Net.HttpStatusCode.NotFound, ""));
        var offlineSvc = new VosienModsConfigService(Path.Combine(_tempRoot, "CacheFail"), failHttp, "https://example.invalid/404.json");
        var offlineRefreshed = await offlineSvc.RefreshRemoteCatalogIfStaleAsync();
        Assert.False(offlineRefreshed);
        Assert.NotNull(offlineSvc.ScanMods(_tempRoot));
    }

    private sealed class StubHttpHandler(System.Net.HttpStatusCode code, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") });
    }
}
