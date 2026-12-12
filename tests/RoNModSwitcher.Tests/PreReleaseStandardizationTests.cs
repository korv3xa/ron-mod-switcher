using System.IO.Compression;
using System.Net;
using System.Text;
using RoNModSwitcher.Core.Models;
using RoNModSwitcher.Core.Services;

namespace RoNModSwitcher.Tests;

public class PreReleaseStandardizationTests : IDisposable
{
    private readonly string _tempRoot;

    public PreReleaseStandardizationTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "ron_prerelease_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
            Directory.Delete(_tempRoot, recursive: true);
    }

    [Fact]
    public async Task SmartCheckAndMatchUpdates_ReturnsHonestCounts_WhenNoModsMatchNexus()
    {
        var storageDir = Path.Combine(_tempRoot, "AppDataNoMatch");
        var install = Path.Combine(_tempRoot, "GameNoMatch");
        var modsDir = Path.Combine(install, "ReadyOrNot", "Content", "Paks", "~mods");
        Directory.CreateDirectory(storageDir);
        Directory.CreateDirectory(modsDir);
        File.WriteAllBytes(Path.Combine(modsDir, "ManualPak_P.pak"), [11, 22, 33, 44]);

        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        var metaSvc = new ModMetadataService(storageDir);
        var apiSvc = new NexusApiService(new HttpClient(handler), new TestProtector(), storageDir);
        apiSvc.SaveOAuthTokens("valid-oauth-token");

        var profileSvc = new ProfileService(storageDir);
        var settings = profileSvc.LoadSettings();
        settings.CustomGamePath = install;
        profileSvc.SaveSettings(settings);

        using var controller = new AppController(
            profileService: profileSvc,
            metadataService: metaSvc,
            nexusApiService: apiSvc,
            modUpdateService: new ModUpdateService(apiSvc, metaSvc),
            processService: new GameProcessService(_ => false));

        var res = await controller.SmartCheckAndMatchUpdatesAsync();
        Assert.True(res.Success);
        var summary = Assert.IsType<SmartModUpdateSummary>(res.Data);
        Assert.Equal(1, summary.TotalMods);
        Assert.Equal(0, summary.CheckedCount);
        Assert.Equal(1, summary.UnlinkedCount);
        Assert.Equal(0, summary.UpdatesFoundCount);
    }

    [Fact]
    public async Task InstallZip_CapturesArchiveMd5_And_MatchModsQueriesArchiveMd5First()
    {
        var storageDir = Path.Combine(_tempRoot, "AppDataZipMd5");
        var install = Path.Combine(_tempRoot, "GameZipMd5");
        var paksDir = Path.Combine(install, "ReadyOrNot", "Content", "Paks");
        Directory.CreateDirectory(storageDir);
        Directory.CreateDirectory(Path.Combine(paksDir, "~mods"));

        var zipPath = Path.Combine(_tempRoot, "MyModArchive.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("ArchiveMod_P.pak");
            using var s = entry.Open();
            s.Write([1, 2, 3, 4, 5, 6, 7, 8]);
        }

        var expectedArchiveMd5 = ModMetadataService.ComputeFileMd5Hex(zipPath);
        Assert.False(string.IsNullOrWhiteSpace(expectedArchiveMd5));

        var metaSvc = new ModMetadataService(storageDir);
        var engine = new ModEngine(metaSvc);
        var paths = ModWorkspacePaths.FromInstallation(new GameInstallation { InstallPath = install, PaksPath = paksDir, Platform = GamePlatform.Custom });
        var (installRes, _) = engine.InstallModFiles(paths, [zipPath]);
        Assert.True(installRes.Success);

        var savedMeta = metaSvc.Get("pak:archivemod_p");
        Assert.NotNull(savedMeta);
        Assert.Equal(expectedArchiveMd5, savedMeta!.ArchiveMd5);

        var queriedUrls = new List<string>();
        var handler = new StubHandler(req =>
        {
            var url = req.RequestUri!.ToString();
            queriedUrls.Add(url);
            if (url.Contains($"md5_search/{expectedArchiveMd5}", StringComparison.OrdinalIgnoreCase))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""[{"mod":{"mod_id":4242},"file_details":{"file_id":99,"version":"1.0","file_name":"MyModArchive.zip"}}]""", Encoding.UTF8, "application/json")
                };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var apiSvc = new NexusApiService(new HttpClient(handler), new TestProtector(), storageDir);
        apiSvc.SaveOAuthTokens("valid-oauth-token");
        var updateSvc = new ModUpdateService(apiSvc, metaSvc);
        var scanned = engine.Scan(paths).Mods;
        await updateSvc.MatchModsByMd5Async(scanned);

        Assert.NotEmpty(queriedUrls);
        Assert.Contains(expectedArchiveMd5!, queriedUrls[0], StringComparison.OrdinalIgnoreCase);
        Assert.Equal(4242, metaSvc.Get("pak:archivemod_p")?.NexusModId);
    }

    [Fact]
    public void ModCategoryClassifier_GivesUmapHighestPriority_EvenWithManyOtherAssets()
    {
        var paths = new List<string>
        {
            "readyornot/content/mods/uwu_and_suffering/homeland.umap"
        };
        for (int i = 0; i < 60; i++)
        {
            paths.Add($"readyornot/content/weapons/wep_{i}.uasset");
            paths.Add($"readyornot/content/materials/mat_{i}.uasset");
            paths.Add($"readyornot/content/audio/sfx_{i}.bnk");
        }

        var cats = ModCategoryClassifier.Classify(paths);
        Assert.Equal(2, cats.Count);
        Assert.Equal(ModCategory.Maps, cats[0]);
    }

    [Theory]
    [InlineData("Mods/RoNLiveRankHUD/")]
    [InlineData("ue4ss/Mods/RoNLiveRankHUD/")]
    [InlineData("RoNLiveRankHUD/")]
    public void InstallUe4ssModArchive_NormalizesAllRootFormats_WithoutNestedModsFolder(string prefix)
    {
        var install = Path.Combine(_tempRoot, "Ue4ssGame_" + Guid.NewGuid().ToString("N"));
        var ue4ssDir = Path.Combine(install, "ReadyOrNot", "Binaries", "Win64", "ue4ss");
        Directory.CreateDirectory(ue4ssDir);

        var zipPath = Path.Combine(_tempRoot, $"TestMod_{Guid.NewGuid():N}.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            // Include root README.md & LICENSE just like Nexus standardized archives
            using (var sw = new StreamWriter(zip.CreateEntry("README.md").Open())) sw.Write("# Readme");
            using (var sw = new StreamWriter(zip.CreateEntry("LICENSE").Open())) sw.Write("MIT");
            using (var sw = new StreamWriter(zip.CreateEntry(prefix + "Scripts/main.lua").Open())) sw.Write("-- main");
            using (var sw = new StreamWriter(zip.CreateEntry(prefix + "Scripts/config.lua").Open())) sw.Write("return {}");
            using (var sw = new StreamWriter(zip.CreateEntry(prefix + "enabled.txt").Open())) sw.Write("");
        }

        var svc = new VosienModsConfigService(cacheDirectory: Path.Combine(_tempRoot, "Cache"));
        var (res, modId) = svc.InstallUe4ssModArchive(install, zipPath);
        Assert.True(res.Success, $"{res.Code}: {res.Message}");
        Assert.Equal("RoNLiveRankHUD", modId);

        var modsRoot = VosienModsConfigService.GetUe4ssModsRoot(install);
        Assert.True(File.Exists(Path.Combine(modsRoot, "RoNLiveRankHUD", "Scripts", "main.lua")));
        Assert.True(File.Exists(Path.Combine(modsRoot, "RoNLiveRankHUD", "Scripts", "config.lua")));
        Assert.False(Directory.Exists(Path.Combine(modsRoot, "Mods")));
        Assert.False(Directory.Exists(Path.Combine(modsRoot, "README.md")));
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
