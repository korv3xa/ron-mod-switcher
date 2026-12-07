using System.Net;
using System.Text;
using RoNModSwitcher.Core.Models;
using RoNModSwitcher.Core.Services;

namespace RoNModSwitcher.Tests;

public class AppUpdateServiceTests : IDisposable
{
    private readonly string _tempRoot;

    public AppUpdateServiceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "ron_app_update_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
            Directory.Delete(_tempRoot, recursive: true);
    }

    [Fact]
    public void SemVerComparison_HandlesMajorMinorPatchAndPrefixes()
    {
        Assert.True(AppUpdateService.TryParseSemVer("2.1.0", out var v210));
        Assert.True(AppUpdateService.TryParseSemVer("2.0.0", out var v200));
        Assert.True(AppUpdateService.TryParseSemVer("2.10.0", out var v2100));
        Assert.True(AppUpdateService.TryParseSemVer("2.2.0", out var v220));
        Assert.True(AppUpdateService.TryParseSemVer("v2.0.1", out var v201));

        Assert.True(v210 > v200);
        Assert.True(v2100 > v220);
        Assert.Equal(new Version(2, 0, 0), v200);
        Assert.True(v201 > v200);
    }

    [Fact]
    public async Task CheckForUpdateAsync_DetectsNewVersion_And_FallbacksLanguageToEnglish()
    {
        const string manifest = """
        {
          "latestVersion": "2.1.0",
          "releaseDate": "2026-12-06",
          "downloadUrl": "https://www.nexusmods.com/readyornot/mods/9999?tab=files",
          "changelog": {
            "en": "English release notes",
            "tr": "Türkçe sürüm notları"
          },
          "critical": false
        }
        """;

        var http = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(manifest, Encoding.UTF8, "application/json")
        }));

        var svc = new AppUpdateService(http, "https://example.com/version.json");

        var trInfo = await svc.CheckForUpdateAsync("2.0.0", "tr", null);
        Assert.Equal(AppUpdateCheckStatus.UpdateAvailable, trInfo.CheckStatus);
        Assert.Equal("2.1.0", trInfo.LatestVersion);
        Assert.Equal("Türkçe sürüm notları", trInfo.Changelog);
        Assert.Equal("https://www.nexusmods.com/readyornot/mods/9999?tab=files", trInfo.DownloadUrl);

        var frInfo = await svc.CheckForUpdateAsync("2.0.0", "fr", null);
        Assert.Equal(AppUpdateCheckStatus.UpdateAvailable, frInfo.CheckStatus);
        Assert.Equal("English release notes", frInfo.Changelog);
    }

    [Fact]
    public async Task CheckForUpdateAsync_Offline404OrBadJson_ReturnsFailedWithoutThrowing()
    {
        var http404 = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        var svc404 = new AppUpdateService(http404, "https://example.com/version.json");
        var res404 = await svc404.CheckForUpdateAsync("2.0.0", "en", null);
        Assert.Equal(AppUpdateCheckStatus.Failed, res404.CheckStatus);

        var httpBadJson = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{not-json", Encoding.UTF8, "application/json")
        }));
        var svcBad = new AppUpdateService(httpBadJson, "https://example.com/version.json");
        var resBad = await svcBad.CheckForUpdateAsync("2.0.0", "en", null);
        Assert.Equal(AppUpdateCheckStatus.Failed, resBad.CheckStatus);

        var httpThrow = new HttpClient(new StubHandler(_ => throw new HttpRequestException("No network")));
        var svcThrow = new AppUpdateService(httpThrow, "https://example.com/version.json");
        var resThrow = await svcThrow.CheckForUpdateAsync("2.0.0", "en", null);
        Assert.Equal(AppUpdateCheckStatus.Failed, resThrow.CheckStatus);
    }

    [Theory]
    [InlineData("file:///C:/Windows/cmd.exe")]
    [InlineData("http://insecure.example.com/app.exe")]
    [InlineData("javascript:alert(1)")]
    [InlineData("cmd.exe /c calc")]
    public void ValidateDownloadUrl_RejectsNonHttpsSchemes(string unsafeUrl)
    {
        var safe = AppUpdateService.ValidateDownloadUrl(unsafeUrl);
        Assert.Equal(AppUpdateService.DefaultFallbackDownloadUrl, safe);
    }

    [Fact]
    public async Task DismissAppUpdate_PersistsInSettingsJson_And_MarksSubsequentCheckDismissed()
    {
        const string manifest = """
        {
          "latestVersion": "2.1.0",
          "releaseDate": "2026-12-06",
          "downloadUrl": "https://www.nexusmods.com/readyornot/mods/9999?tab=files",
          "changelog": { "en": "Notes" },
          "critical": false
        }
        """;

        var http = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(manifest, Encoding.UTF8, "application/json")
        }));

        var profileSvc = new ProfileService(_tempRoot);
        using var controller = new AppController(
            profileService: profileSvc,
            nexusApiService: new NexusApiService(storageDirOverride: _tempRoot, secretProtector: new TestProtector()),
            processService: new GameProcessService(_ => false),
            appUpdateService: new AppUpdateService(http, "https://example.com/version.json"));

        var dismissRes = controller.DismissAppUpdate("v2.1.0");
        Assert.True(dismissRes.Success);

        var reloadedSettings = new ProfileService(_tempRoot).LoadSettings();
        Assert.Equal("2.1.0", reloadedSettings.DismissedUpdateVersion);

        var checkRes = await controller.CheckAppUpdateAsync(manual: false, currentVersionOverride: "2.0.0");
        Assert.True(checkRes.Success);
        var info = Assert.IsType<AppUpdateInfo>(checkRes.Data);
        Assert.Equal(AppUpdateCheckStatus.UpdateAvailable, info.CheckStatus);
        Assert.True(info.IsDismissed);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(handler(request));
    }

    private sealed class TestProtector : ISecretProtector
    {
        public string Protect(string plainText) => Convert.ToBase64String(Encoding.UTF8.GetBytes(plainText));
        public string Unprotect(string protectedText) => Encoding.UTF8.GetString(Convert.FromBase64String(protectedText));
    }
}
