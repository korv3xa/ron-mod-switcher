using System.IO.Compression;
using System.Net;
using System.Text;
using RoNModSwitcher.Core.Models;
using RoNModSwitcher.Core.Services;

namespace RoNModSwitcher.Tests;

public class Ue4ssAutoInstallTests : IDisposable
{
    private readonly string _tempRoot;

    public Ue4ssAutoInstallTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "ron_ue4ss_auto_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
            Directory.Delete(_tempRoot, recursive: true);
    }

    private string CreateGameInstall(bool withUe4ss = true)
    {
        var install = Path.Combine(_tempRoot, "Game");
        Directory.CreateDirectory(Path.Combine(install, "ReadyOrNot", "Content", "Paks", "~mods"));
        if (withUe4ss)
        {
            Directory.CreateDirectory(Path.Combine(install, "ReadyOrNot", "Binaries", "Win64", "ue4ss", "Mods"));
            File.WriteAllText(Path.Combine(install, "ReadyOrNot", "Binaries", "Win64", "ue4ss", "Mods", "mods.txt"), "Keybinds : 1\n");
        }
        return install;
    }

    private static string CreateUe4ssZip(string zipPath, string? configContent = null)
    {
        using var fs = File.Create(zipPath);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);

        void AddEntry(string name, string content)
        {
            var e = zip.CreateEntry(name);
            using var sw = new StreamWriter(e.Open(), Encoding.UTF8);
            sw.Write(content);
        }

        AddEntry("Mods/RoNSmartLoadout/Scripts/main.lua", "-- RoNSmartLoadout main\n");
        AddEntry("Mods/RoNSmartLoadout/Scripts/config.lua", configContent ?? "return { ApplyPresetKey = Key.PAGE_DOWN }\n");
        return zipPath;
    }

    [Fact]
    public void InstallUe4ssModArchive_ExtractsToUe4ssMods_And_ActivatesInModsTxt()
    {
        var install = CreateGameInstall(withUe4ss: true);
        var zipPath = CreateUe4ssZip(Path.Combine(_tempRoot, "tracker.zip"));

        Assert.Equal(ModEngine.ModArchiveType.Ue4ssLua, ModEngine.DetectArchiveType(zipPath));

        var svc = new VosienModsConfigService(cacheDirectory: Path.Combine(_tempRoot, "Cache"));
        var (res, modId) = svc.InstallUe4ssModArchive(install, zipPath);

        Assert.True(res.Success, $"{res.Code}: {res.Message}");
        Assert.Equal("RoNSmartLoadout", modId);

        var installedMain = Path.Combine(install, "ReadyOrNot", "Binaries", "Win64", "ue4ss", "Mods", "RoNSmartLoadout", "Scripts", "main.lua");
        Assert.True(File.Exists(installedMain));
        Assert.True(File.Exists(Path.Combine(install, "ReadyOrNot", "Binaries", "Win64", "ue4ss", "Mods", "RoNSmartLoadout", "enabled.txt")));

        var modsTxt = File.ReadAllText(Path.Combine(install, "ReadyOrNot", "Binaries", "Win64", "ue4ss", "Mods", "mods.txt"));
        Assert.Contains("RoNSmartLoadout : 1", modsTxt);
        Assert.Empty(Directory.GetFiles(Path.Combine(install, "ReadyOrNot", "Content", "Paks", "~mods")));
    }

    [Fact]
    public void InstallUe4ssModArchive_BacksUpExistingConfigLua()
    {
        var install = CreateGameInstall(withUe4ss: true);
        var scriptsDir = Path.Combine(install, "ReadyOrNot", "Binaries", "Win64", "ue4ss", "Mods", "RoNSmartLoadout", "Scripts");
        Directory.CreateDirectory(scriptsDir);
        File.WriteAllText(Path.Combine(scriptsDir, "config.lua"), "return { ApplyPresetKey = Key.F12 }\n");

        var zipPath = CreateUe4ssZip(Path.Combine(_tempRoot, "loadout_update.zip"), "return { ApplyPresetKey = Key.F8 }\n");
        var svc = new VosienModsConfigService(cacheDirectory: Path.Combine(_tempRoot, "Cache"));
        var (res, _) = svc.InstallUe4ssModArchive(install, zipPath);

        Assert.True(res.Success, $"{res.Code}: {res.Message}");
        var bakPath = Path.Combine(scriptsDir, "config.lua.ronswitch.bak");
        Assert.True(File.Exists(bakPath));
        Assert.Contains("Key.F12", File.ReadAllText(bakPath));
    }

    [Fact]
    public void InstallUe4ssModArchive_FailsWhenUe4ssMissing_Or_GameRunning()
    {
        var noUe4ssInstall = CreateGameInstall(withUe4ss: false);
        var zipPath = CreateUe4ssZip(Path.Combine(_tempRoot, "tracker.zip"));
        var svc = new VosienModsConfigService(cacheDirectory: Path.Combine(_tempRoot, "Cache"));

        var (missingRes, _) = svc.InstallUe4ssModArchive(noUe4ssInstall, zipPath);
        Assert.False(missingRes.Success);
        Assert.Equal("UE4SS_NOT_INSTALLED", missingRes.Code);

        var runningRes = svc.InstallUe4ssModArchive(CreateGameInstall(withUe4ss: true), zipPath, isGameRunning: true);
        Assert.False(runningRes.Result.Success);
        Assert.Equal("GAME_RUNNING", runningRes.Result.Code);
    }

    [Fact]
    public async Task AutoInstallNxm_DownloadsAndInstallsUe4ssMod_And_RecordsMetadata()
    {
        var install = CreateGameInstall(withUe4ss: true);
        var zipBytes = File.ReadAllBytes(CreateUe4ssZip(Path.Combine(_tempRoot, "nxm_tracker.zip")));

        var handler = new StubHttpMessageHandler(req =>
        {
            var url = req.RequestUri!.ToString();
            if (url.Contains("download_link.json"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""[{"URI":"https://cdn.example.invalid/tracker.zip","name":"CDN"}]""", Encoding.UTF8, "application/json")
                };
            }
            if (url.Contains("files/100.json"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"file_id":100,"file_name":"RoNSmartLoadout.zip","version":"1.3.0","category_name":"MAIN"}""", Encoding.UTF8, "application/json")
                };
            }
            if (url.Contains("cdn.example.invalid"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(zipBytes)
                };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var settingsDir = Path.Combine(_tempRoot, "AppData");
        Directory.CreateDirectory(settingsDir);
        var metaSvc = new ModMetadataService(settingsDir);
        var apiSvc = new NexusApiService(new HttpClient(handler), null);
        apiSvc.SaveOAuthTokens("test-oauth-token");
        var modEngine = new ModEngine(metaSvc);
        var procSvc = new GameProcessService(_ => false);
        var dlSvc = new NexusDownloadService(apiSvc, modEngine, metaSvc, procSvc, new HttpClient(handler), Path.Combine(_tempRoot, "dl"));

        var gameInstall = new GameInstallation { Platform = GamePlatform.Steam, InstallPath = install };
        var paths = ModWorkspacePaths.FromInstallation(gameInstall);
        var res = await dlSvc.DownloadAndInstallAsync(
            gameInstall,
            paths,
            modId: 9100,
            fileId: 100,
            nxmKey: "k",
            nxmExpires: 999999);

        Assert.True(res.Success, $"{res.Code}: {res.Message}");
        Assert.True(File.Exists(Path.Combine(install, "ReadyOrNot", "Binaries", "Win64", "ue4ss", "Mods", "RoNSmartLoadout", "Scripts", "main.lua")));
        var meta = metaSvc.Get("ue4ss:RoNSmartLoadout");
        Assert.NotNull(meta);
        Assert.Equal(9100, meta!.NexusModId);
        Assert.Equal(100, meta.NexusFileId);
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }
}
