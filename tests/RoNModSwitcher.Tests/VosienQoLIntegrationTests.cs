using System.IO;
using System.Text;
using System.Text.Json;
using RoNModSwitcher.Core.Services;

namespace RoNModSwitcher.Tests;

public class VosienQoLIntegrationTests : IDisposable
{
    private readonly string _tempRoot;

    public VosienQoLIntegrationTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "ron_vosien_qol_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
            Directory.Delete(_tempRoot, recursive: true);
    }

    private string CreateSampleVosienQolConfig()
    {
        var modsRoot = VosienModsConfigService.GetUe4ssModsRoot(_tempRoot);
        var scriptsDir = Path.Combine(modsRoot, "VosienQoL", "Scripts");
        Directory.CreateDirectory(scriptsDir);
        File.WriteAllText(Path.Combine(modsRoot, "VosienQoL", "enabled.txt"), "");
        File.WriteAllText(Path.Combine(modsRoot, "mods.txt"), "VosienQoL : 1\n");

        const string configLua = """
            return {
                Enabled = true,
                DebugLogging = false,
                SafeCoopOnly = false, -- Co-Op safety filter

                Keybinds = {
                    SdkProbeDump = "F10", -- Dump runtime info
                    ToggleHud = "F9",
                    ReapplyQoL = "F8",
                    SmartCallout = "F4",
                    HqFastTravelCycle = "F3",
                    InstantRetry = "DELETE",
                },

                SdkProbe = {
                    Enabled = true,
                    WriteToFile = true,
                },

                LobbyAndHQ = {
                    Enabled = true,
                    EnableHqSpeedBoost = true,
                    HqWalkSpeedMultiplier = 1.35, -- Safe range: 1.0 - 2.0
                    HqMapKeywords = { "Lobby", "HQ", "PoliceStation", "Station" },
                },

                VisualsAndPostProcess = {
                    Enabled = true,
                    DisableVignette = true,
                    DisableChromaticAberration = true,
                    DisableFilmGrain = true,
                    DisableMotionBlur = true,
                    ReduceLensFlares = false,
                    ClearMaskVignette = true,
                    EnableFovOverride = false,
                    TargetFov = 95.0,
                },

                HUDAndUI = {
                    Enabled = true,
                    StartWithHudHidden = false,
                },

                GearTactical = {
                    Enabled = false,
                    EnableFlashlightBoost = true,
                    FlashlightIntensityMultiplier = 1.35,
                    FlashlightAttenuationMultiplier = 1.25,
                    FlashlightOuterConeBonus = 5.0,
                    EnableNvgClarity = false,
                    NvgExposureOffset = 0.25,
                },

                InteractionAndGear = {
                    Enabled = false,
                    GlobalInteractSpeedMultiplier = 1.25,
                    AffectArrestAndCuffs = true,
                    AffectEvidenceBagging = true,
                    AffectLockpickAndDoors = true,
                },

                InstantRetry = {
                    Enabled = false,
                    DoubleTapWindowSec = 1.5, -- Safe range
                    DisableInHq = true,
                },

                SmartCallout = {
                    Enabled = false,
                    Mode = "Hold",
                    CooldownSec = 2.5,
                    MaxSightDistance = 1800.0,
                },

                FireModeMemory = {
                    Enabled = false,
                    RestoreDelaySec = 1.0,
                    PersistToFile = true,
                },

                HqFastTravel = {
                    Enabled = false,
                    CycleOrder = { "Loadout", "Briefing", "ShootingRange", "Training" },
                    Stations = {
                        Loadout       = { X = 0.0, Y = 0.0, Z = 0.0, Yaw = 0.0 },
                        Briefing      = { X = 0.0, Y = 0.0, Z = 0.0, Yaw = 0.0 },
                    },
                },
            }
            """;

        var configPath = Path.Combine(scriptsDir, "config.lua");
        File.WriteAllText(configPath, configLua, new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(scriptsDir)!, "vosien_schema.json"), """
            {
              "schemaVersion": 1,
              "id": "VosienQoL",
              "displayName": "VosienQoL",
              "settings": [
                { "key": "Enabled", "type": "bool", "default": true },
                { "key": "SafeCoopOnly", "type": "bool", "default": false },
                { "key": "Keybinds.SdkProbeDump", "type": "keybind", "default": "F10" },
                { "key": "Keybinds.ToggleHud", "type": "keybind", "default": "F9" },
                { "key": "Keybinds.HqFastTravelCycle", "type": "keybind", "default": "F3" },
                { "key": "Keybinds.SmartCallout", "type": "keybind", "default": "F4" },
                { "key": "Keybinds.InstantRetry", "type": "keybind", "default": "DELETE" },
                { "key": "LobbyAndHQ.HqWalkSpeedMultiplier", "type": "float", "default": 1.35, "min": 1.0, "max": 2.0, "step": 0.05 },
                { "key": "GearTactical.Enabled", "type": "bool", "default": true },
                { "key": "InstantRetry.Enabled", "type": "bool", "default": false },
                { "key": "InstantRetry.DoubleTapWindowSec", "type": "float", "default": 1.5, "min": 0.5, "max": 4.0, "step": 0.25 },
                { "key": "SmartCallout.Mode", "type": "enum", "default": "Hold", "options": ["Hold", "Tap", "AutoSight"] },
                { "key": "FireModeMemory.Enabled", "type": "bool", "default": true },
                { "key": "HqFastTravel.Enabled", "type": "bool", "default": false },
                { "key": "InteractionAndGear.Enabled", "type": "bool", "default": false }
              ]
            }
            """, new UTF8Encoding(false));
        return configPath;
    }

    [Fact]
    public void Scan_And_Save_VosienQoL_Preserves_Comments_And_Nested_Tables()
    {
        var configPath = CreateSampleVosienQolConfig();
        var svc = new VosienModsConfigService(cacheDirectory: Path.Combine(_tempRoot, "Cache"));

        var scanned = svc.ScanMods(_tempRoot);
        var qol = Assert.Single(scanned, m => m.Id == "VosienQoL");
        Assert.True(qol.IsEnabled);
        Assert.Equal("F10", qol.Settings.First(s => s.Key == "Keybinds.SdkProbeDump").Value);
        Assert.Equal("1.35", qol.Settings.First(s => s.Key == "LobbyAndHQ.HqWalkSpeedMultiplier").Value);
        Assert.Equal("false", qol.Settings.First(s => s.Key == "InteractionAndGear.Enabled").Value);

        var saveRes = svc.SaveModConfig(_tempRoot, "VosienQoL", new Dictionary<string, string>
        {
            ["SafeCoopOnly"] = "true",
            ["Keybinds.ToggleHud"] = "F7",
            ["LobbyAndHQ.HqWalkSpeedMultiplier"] = "1.5",
            ["GearTactical.Enabled"] = "true",
            ["InstantRetry.Enabled"] = "true",
            ["InstantRetry.DoubleTapWindowSec"] = "2.0",
            ["SmartCallout.Enabled"] = "true",
            ["SmartCallout.Mode"] = "AutoSight",
            ["FireModeMemory.Enabled"] = "true",
            ["HqFastTravel.Enabled"] = "true"
        });
        Assert.True(saveRes.Success);

        var reloaded = svc.ScanMods(_tempRoot).Single(m => m.Id == "VosienQoL");
        Assert.Equal("true", reloaded.Settings.First(s => s.Key == "SafeCoopOnly").Value);
        Assert.Equal("F7", reloaded.Settings.First(s => s.Key == "Keybinds.ToggleHud").Value);
        Assert.Equal("1.50", reloaded.Settings.First(s => s.Key == "LobbyAndHQ.HqWalkSpeedMultiplier").Value);
        Assert.Equal("true", reloaded.Settings.First(s => s.Key == "GearTactical.Enabled").Value);
        Assert.Equal("true", reloaded.Settings.First(s => s.Key == "InstantRetry.Enabled").Value);
        Assert.Equal("2.00", reloaded.Settings.First(s => s.Key == "InstantRetry.DoubleTapWindowSec").Value);
        Assert.Equal("AutoSight", reloaded.Settings.First(s => s.Key == "SmartCallout.Mode").Value);
        Assert.Equal("true", reloaded.Settings.First(s => s.Key == "FireModeMemory.Enabled").Value);
        Assert.Equal("true", reloaded.Settings.First(s => s.Key == "HqFastTravel.Enabled").Value);
        Assert.Equal("F3", reloaded.Settings.First(s => s.Key == "Keybinds.HqFastTravelCycle").Value);
        Assert.Equal("F4", reloaded.Settings.First(s => s.Key == "Keybinds.SmartCallout").Value);
        Assert.Equal("DELETE", reloaded.Settings.First(s => s.Key == "Keybinds.InstantRetry").Value);

        var savedText = File.ReadAllText(configPath);
        Assert.Contains("-- Co-Op safety filter", savedText);
        Assert.Contains("HqMapKeywords = { \"Lobby\", \"HQ\", \"PoliceStation\", \"Station\" }", savedText);
        Assert.Contains("CycleOrder = { \"Loadout\", \"Briefing\", \"ShootingRange\", \"Training\" }", savedText);
        Assert.Contains("Loadout       = { X = 0.0, Y = 0.0, Z = 0.0, Yaw = 0.0 }", savedText);
    }

    [Fact]
    public void SetModEnabled_Toggles_VosienQoL_In_ModsTxt_And_EnabledTxt()
    {
        CreateSampleVosienQolConfig();
        var svc = new VosienModsConfigService(cacheDirectory: Path.Combine(_tempRoot, "Cache"));
        var modsRoot = VosienModsConfigService.GetUe4ssModsRoot(_tempRoot);

        var offRes = svc.SetModEnabled(_tempRoot, "VosienQoL", false);
        Assert.True(offRes.Success);
        Assert.False(File.Exists(Path.Combine(modsRoot, "VosienQoL", "enabled.txt")));
        Assert.Contains("VosienQoL : 0", File.ReadAllText(Path.Combine(modsRoot, "mods.txt")));

        var onRes = svc.SetModEnabled(_tempRoot, "VosienQoL", true);
        Assert.True(onRes.Success);
        Assert.True(File.Exists(Path.Combine(modsRoot, "VosienQoL", "enabled.txt")));
        Assert.Contains("VosienQoL : 1", File.ReadAllText(Path.Combine(modsRoot, "mods.txt")));
    }

    [Fact]
    public void All_12_Locale_Files_Are_Valid_Json_And_Contain_VosienQoL_Keys()
    {
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var localesDir = Path.Combine(repoRoot, "src", "RoNModSwitcher.App", "wwwroot", "locales");
        var files = Directory.GetFiles(localesDir, "*.json");
        Assert.Equal(12, files.Length);

        string[] requiredKeys =
        [
            "vosienQolPresetsLabel",
            "vosienQolPresetVanillaPlus",
            "vosienQolPresetTactical",
            "vosienQolPresetComfort",
            "vosienQolSafeCoopNotice",
            "vosienQolGroupGeneral",
            "vosienQolGroupKeybinds",
            "vosienQolGroupHq",
            "vosienQolGroupVisuals",
            "vosienQolGroupAssist",
            "vosienQolGroupHost",
            "vosienQolBadgeClientSafe",
            "vosienQolBadgeHostOnly",
            "vosienOpt_Hold",
            "vosienOpt_AutoSight"
        ];

        foreach (var file in files)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file, Encoding.UTF8));
            foreach (var key in requiredKeys)
            {
                Assert.True(doc.RootElement.TryGetProperty(key, out _), $"Missing '{key}' in {Path.GetFileName(file)}");
            }
        }
    }

    [Fact]
    public void VosienQoL_SourceSchema_HasZeroKeybindConflicts_WithAll9EcosystemMods()
    {
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var schemaPath = Path.Combine(repoRoot, "mods-src", "VosienQoL", "vosien_schema.json");
        var catalogPath = Path.Combine(repoRoot, "vosien-catalog.json");

        Assert.True(File.Exists(schemaPath), "mods-src/VosienQoL/vosien_schema.json must exist");
        Assert.True(File.Exists(catalogPath), "vosien-catalog.json must exist");

        // Verify vosien-catalog.json contains VosienQoL
        using (var catDoc = JsonDocument.Parse(File.ReadAllText(catalogPath, Encoding.UTF8)))
        {
            var modsArr = catDoc.RootElement.GetProperty("mods").EnumerateArray();
            Assert.Contains(modsArr, m => string.Equals(m.GetProperty("id").GetString(), "VosienQoL", StringComparison.OrdinalIgnoreCase));
        }

        // All default keys claimed by the 9 standalone Vosien Suite Nexus mods
        var ecosystemKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "F2",                          // RoNClearShield & RoNGen12ExtendedMag (Debug)
            "F5",                          // RoNNVGIRSync
            "F6", "F7", "F8", "F9",        // RoNSearchTracker (Tactical Sweep) + RoNCustomAmmoNamer (F9)
            "F10", "F11",                  // RoNLiveRankHUD
            "HOME", "END",                 // RoNSmartMagRepack
            "PAGE_UP", "PAGE_DOWN", "INS", "INSERT", // RoNSmartLoadout
            "UP", "UP_ARROW", "RIGHT", "RIGHT_ARROW" // RoNRescueUnstuck
        };

        using var schemaDoc = JsonDocument.Parse(File.ReadAllText(schemaPath, Encoding.UTF8));
        var qolKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var setting in schemaDoc.RootElement.GetProperty("settings").EnumerateArray())
        {
            if (setting.TryGetProperty("type", out var tEl) && string.Equals(tEl.GetString(), "keybind", StringComparison.OrdinalIgnoreCase))
            {
                var defKey = setting.GetProperty("default").GetString() ?? string.Empty;
                Assert.False(string.IsNullOrWhiteSpace(defKey));
                Assert.True(qolKeys.Add(defKey), $"Duplicate internal keybind in VosienQoL: {defKey}");
                Assert.DoesNotContain(defKey, ecosystemKeys);
            }
        }

        Assert.Equal(6, qolKeys.Count);
    }
}
