using RoNModSwitcher.Core.Models;
using RoNModSwitcher.Core.Services;
using Xunit;

namespace RoNModSwitcher.Tests;

public sealed class ModUpdateCompatibilityTests : IDisposable
{
    private readonly string _tempRoot;

    public ModUpdateCompatibilityTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "ron-compat-tests-" + Guid.NewGuid().ToString("N"));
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
    public void EvaluateCompatibility_IsCompatible_WhenUpdatedAfterV16_EvenIfCreatedOrUploadedEarlier()
    {
        var pakPath = Path.Combine(_tempRoot, "pakchunk99-DLC4_Mod_P.pak");
        File.WriteAllText(pakPath, "dummy");
        File.SetCreationTimeUtc(pakPath, new DateTime(2024, 5, 1, 0, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(pakPath, new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc));

        var unit = new ModUnit
        {
            Id = "pak:dlc4_mod",
            RawName = "pakchunk99-DLC4_Mod_P.pak",
            DisplayName = "DLC4 Mod",
            PrimaryPath = pakPath
        };

        var olderNexusMeta = new ModMetadataEntry
        {
            ModId = unit.Id,
            UploadedAtUtc = new DateTime(2024, 6, 1, 0, 0, 0, DateTimeKind.Utc)
        };

        var (status, reason) = ModUpdateService.EvaluateCompatibility(unit, olderNexusMeta);
        Assert.Equal(ModCompatibilityStatus.Compatible, status);
        Assert.Null(reason);
    }

    [Fact]
    public void EvaluateCompatibility_IsCompatible_WhenNexusUpdatedAfterV16_EvenIfLocalTimestampIsOlder()
    {
        var pakPath = Path.Combine(_tempRoot, "pakchunk99-Nexus_Updated_P.pak");
        File.WriteAllText(pakPath, "dummy");
        File.SetLastWriteTimeUtc(pakPath, new DateTime(2025, 1, 10, 0, 0, 0, DateTimeKind.Utc));

        var unit = new ModUnit
        {
            Id = "pak:nexus_updated",
            RawName = "pakchunk99-Nexus_Updated_P.pak",
            DisplayName = "Nexus Updated",
            PrimaryPath = pakPath
        };

        var newerNexusMeta = new ModMetadataEntry
        {
            ModId = unit.Id,
            UploadedAtUtc = new DateTime(2026, 12, 4, 15, 0, 0, DateTimeKind.Utc)
        };

        var (status, reason) = ModUpdateService.EvaluateCompatibility(unit, newerNexusMeta);
        Assert.Equal(ModCompatibilityStatus.Compatible, status);
        Assert.Null(reason);
    }

    [Fact]
    public void EvaluateCompatibility_IsPotentiallyOutdated_WhenBothLocalAndNexusAreBeforeV16()
    {
        var pakPath = Path.Combine(_tempRoot, "pakchunk99-Legacy_P.pak");
        File.WriteAllText(pakPath, "dummy");
        File.SetLastWriteTimeUtc(pakPath, new DateTime(2025, 5, 1, 0, 0, 0, DateTimeKind.Utc));

        var unit = new ModUnit
        {
            Id = "pak:legacy",
            RawName = "pakchunk99-Legacy_P.pak",
            DisplayName = "Legacy Mod",
            PrimaryPath = pakPath
        };

        var oldMeta = new ModMetadataEntry
        {
            ModId = unit.Id,
            UploadedAtUtc = new DateTime(2025, 6, 1, 0, 0, 0, DateTimeKind.Utc)
        };

        var (status, reason) = ModUpdateService.EvaluateCompatibility(unit, oldMeta);
        Assert.Equal(ModCompatibilityStatus.PotentiallyOutdated, status);
        Assert.NotNull(reason);
        Assert.Contains("2025-06-01", reason);
    }
}
