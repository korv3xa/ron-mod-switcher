using RoNModSwitcher.Core.Models;
using RoNModSwitcher.Core.Services;
using Xunit;

namespace RoNModSwitcher.Tests;

public sealed class DisabledModCategoryTests : IDisposable
{
    private readonly string _tempRoot;

    public DisabledModCategoryTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "ron-disabled-cat-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // Ignore temp cleanup locks
        }
    }

    [Fact]
    public void Analyze_IncludesDisabledPakMod_InPerModCategories_WithoutReportingConflicts()
    {
        var disabledPakPath = Path.Combine(_tempRoot, "pakchunk99-CustomRifle_P.pak.disabled");
        File.WriteAllText(disabledPakPath, "dummy");

        var disabledUnit = new ModUnit
        {
            Id = "pak:customrifle",
            RawName = "pakchunk99-CustomRifle_P.pak.disabled",
            DisplayName = "Custom Rifle",
            Bucket = ModBucket.SingleDisabled,
            IsEnabled = false,
            PrimaryPath = disabledPakPath,
            Files = [disabledPakPath]
        };

        var summary = new ModScanSummary
        {
            Mods = [disabledUnit]
        };

        var analyzer = new ConflictAnalyzerService();
        var (report, _, _, categories) = analyzer.Analyze(summary);

        Assert.Equal(0, report.TotalConflictPairs);
        Assert.True(categories.ContainsKey(disabledUnit.Id));

        var weaponCats = ModCategoryClassifier.Classify(["ReadyOrNot/Content/Weapons/AssaultRifles/M4A1/M4A1.uasset"]);
        Assert.Contains(ModCategory.Weapons, weaponCats);
    }
}
