using RoNModSwitcher.Core.Services;
using Xunit;

namespace RoNModSwitcher.Tests;

public sealed class IntroSkipServiceTests : IDisposable
{
    private readonly string _tempRoot;

    public IntroSkipServiceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "ron-intro-skip-tests-" + Guid.NewGuid().ToString("N"));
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

    private string CreateMoviesDir(params string[] fileNames)
    {
        var moviesDir = Path.Combine(_tempRoot, "ReadyOrNot", "Content", "Movies");
        Directory.CreateDirectory(moviesDir);
        foreach (var name in fileNames)
        {
            File.WriteAllText(Path.Combine(moviesDir, name), $"dummy-content:{name}");
        }
        return moviesDir;
    }

    [Fact]
    public void SetEnabled_True_HidesOnlyStartupIntros_AndLeavesProtectedVideosUntouched()
    {
        var moviesDir = CreateMoviesDir(
            "ReadyOrNot_StartupMovie.mp4",
            "RoNLogo.mp4",
            "DLC03_WarMovie.mp4",
            "LowRes_Boat.mp4",
            "Lowres_Rigcin_CutNAudio.mp4",
            "LowRes_Weather01.mp4",
            "SinsMoviescreen.mp4",
            "MainMenu_BG.mp4");

        var service = new IntroSkipService();
        var before = service.GetStatus(_tempRoot);
        Assert.True(before.IsSupported);
        Assert.False(before.IsEnabled);
        Assert.Equal(2, before.ActiveIntroCount);
        Assert.Equal(0, before.SkippedIntroCount);
        Assert.Equal(["ReadyOrNot_StartupMovie.mp4", "RoNLogo.mp4"], before.TargetedFiles);

        var res = service.SetEnabled(_tempRoot, true);
        Assert.True(res.Success);
        Assert.Equal("INTRO_SKIP_ENABLED", res.Code);

        // Startup intros renamed to .vosien_bak
        Assert.False(File.Exists(Path.Combine(moviesDir, "ReadyOrNot_StartupMovie.mp4")));
        Assert.False(File.Exists(Path.Combine(moviesDir, "RoNLogo.mp4")));
        Assert.True(File.Exists(Path.Combine(moviesDir, "ReadyOrNot_StartupMovie.mp4.vosien_bak")));
        Assert.True(File.Exists(Path.Combine(moviesDir, "RoNLogo.mp4.vosien_bak")));

        // Protected videos completely untouched
        foreach (var protectedFile in new[]
        {
            "DLC03_WarMovie.mp4",
            "LowRes_Boat.mp4",
            "Lowres_Rigcin_CutNAudio.mp4",
            "LowRes_Weather01.mp4",
            "SinsMoviescreen.mp4",
            "MainMenu_BG.mp4"
        })
        {
            Assert.True(File.Exists(Path.Combine(moviesDir, protectedFile)));
            Assert.False(File.Exists(Path.Combine(moviesDir, protectedFile + ".vosien_bak")));
        }

        var after = service.GetStatus(_tempRoot);
        Assert.True(after.IsSupported);
        Assert.True(after.IsEnabled);
        Assert.Equal(0, after.ActiveIntroCount);
        Assert.Equal(2, after.SkippedIntroCount);
    }

    [Fact]
    public void SetEnabled_False_RestoresAllHiddenStartupIntros()
    {
        var moviesDir = CreateMoviesDir(
            "ReadyOrNot_StartupMovie.mp4.vosien_bak",
            "RoNLogo.mp4.vosien_bak",
            "SinsMoviescreen.mp4");

        var service = new IntroSkipService();
        Assert.True(service.GetStatus(_tempRoot).IsEnabled);

        var res = service.SetEnabled(_tempRoot, false);
        Assert.True(res.Success);
        Assert.Equal("INTRO_SKIP_DISABLED", res.Code);

        Assert.True(File.Exists(Path.Combine(moviesDir, "ReadyOrNot_StartupMovie.mp4")));
        Assert.True(File.Exists(Path.Combine(moviesDir, "RoNLogo.mp4")));
        Assert.False(File.Exists(Path.Combine(moviesDir, "ReadyOrNot_StartupMovie.mp4.vosien_bak")));
        Assert.False(File.Exists(Path.Combine(moviesDir, "RoNLogo.mp4.vosien_bak")));
        Assert.True(File.Exists(Path.Combine(moviesDir, "SinsMoviescreen.mp4")));

        var after = service.GetStatus(_tempRoot);
        Assert.False(after.IsEnabled);
        Assert.Equal(2, after.ActiveIntroCount);
        Assert.Equal(0, after.SkippedIntroCount);
    }

    [Fact]
    public void SetEnabled_HandlesSteamOrEpicUpdateDuplicateFilesWithoutCrashing()
    {
        var moviesDir = CreateMoviesDir(
            "ReadyOrNot_StartupMovie.mp4",
            "ReadyOrNot_StartupMovie.mp4.vosien_bak",
            "RoNLogo.mp4.vosien_bak");

        // Write distinct new content to the newly downloaded file
        File.WriteAllText(Path.Combine(moviesDir, "ReadyOrNot_StartupMovie.mp4"), "new-updated-intro");

        var service = new IntroSkipService();
        var enableRes = service.SetEnabled(_tempRoot, true);
        Assert.True(enableRes.Success);
        Assert.False(File.Exists(Path.Combine(moviesDir, "ReadyOrNot_StartupMovie.mp4")));
        Assert.True(File.Exists(Path.Combine(moviesDir, "ReadyOrNot_StartupMovie.mp4.vosien_bak")));
        Assert.Equal("new-updated-intro", File.ReadAllText(Path.Combine(moviesDir, "ReadyOrNot_StartupMovie.mp4.vosien_bak")));

        // Now simulate duplicate during disable as well
        File.WriteAllText(Path.Combine(moviesDir, "RoNLogo.mp4"), "already-restored-logo");
        var disableRes = service.SetEnabled(_tempRoot, false);
        Assert.True(disableRes.Success);
        Assert.True(File.Exists(Path.Combine(moviesDir, "ReadyOrNot_StartupMovie.mp4")));
        Assert.True(File.Exists(Path.Combine(moviesDir, "RoNLogo.mp4")));
        Assert.False(File.Exists(Path.Combine(moviesDir, "RoNLogo.mp4.vosien_bak")));
    }

    [Fact]
    public void GetStatus_ReturnsUnsupported_WhenMoviesMissingOrEmpty()
    {
        var service = new IntroSkipService();

        var missing = service.GetStatus(_tempRoot);
        Assert.False(missing.IsSupported);
        Assert.False(missing.IsEnabled);
        Assert.Equal(0, missing.ActiveIntroCount);
        Assert.Equal(0, missing.SkippedIntroCount);

        var failMissing = service.SetEnabled(_tempRoot, true);
        Assert.False(failMissing.Success);
        Assert.Equal("MOVIES_NOT_FOUND", failMissing.Code);

        CreateMoviesDir("SinsMoviescreen.mp4", "LowRes_Weather01.mp4");
        var onlyProtected = service.GetStatus(_tempRoot);
        Assert.False(onlyProtected.IsSupported);
        Assert.False(onlyProtected.IsEnabled);

        var failNoIntros = service.SetEnabled(_tempRoot, true);
        Assert.False(failNoIntros.Success);
        Assert.Equal("NO_INTRO_VIDEOS", failNoIntros.Code);
    }
}
