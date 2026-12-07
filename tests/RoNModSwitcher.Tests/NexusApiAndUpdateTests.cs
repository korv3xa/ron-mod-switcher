using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RoNModSwitcher.App.Bridge;
using RoNModSwitcher.Core.Models;
using RoNModSwitcher.Core.Services;

namespace RoNModSwitcher.Tests;

public sealed class NexusApiAndUpdateTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "RoNTests_NexusApi_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    private sealed class FakeSecretProtector : ISecretProtector
    {
        public string Protect(string plaintext)
            => "ENC:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(plaintext));

        public string Unprotect(string protectedBase64)
            => protectedBase64.StartsWith("ENC:", StringComparison.Ordinal)
                ? Encoding.UTF8.GetString(Convert.FromBase64String(protectedBase64[4..]))
                : protectedBase64;
    }

    private sealed class MockHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _handler;

        public MockHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> handler)
        {
            _handler = handler;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(_handler(request));
    }

    private (AppController Controller, AppBridge Bridge, NexusApiService NexusApi, string StorageDir, string ModsDir, Action<bool> SetGameRunning) CreateHarness(
        Func<HttpRequestMessage, HttpResponseMessage> apiResponder,
        Func<HttpRequestMessage, HttpResponseMessage>? cdnResponder = null)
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

        bool gameRunning = false;
        var processSvc = new GameProcessService(_ => gameRunning);
        var metaSvc = new ModMetadataService(storageDir);
        var modEngine = new ModEngine(metaSvc);
        var apiHttp = new HttpClient(new MockHttpHandler(apiResponder)) { BaseAddress = new Uri(NexusApiService.BaseUrl) };
        var nexusApi = new NexusApiService(apiHttp, new FakeSecretProtector(), storageDir);
        var updateSvc = new ModUpdateService(nexusApi, metaSvc);
        var dlHttp = new HttpClient(new MockHttpHandler(cdnResponder ?? (_ => new HttpResponseMessage(HttpStatusCode.NotFound))));
        var dlSvc = new NexusDownloadService(nexusApi, modEngine, metaSvc, processSvc, dlHttp, Path.Combine(_tempRoot, "TempDl"));

        var controller = new AppController(
            processService: processSvc,
            modEngine: modEngine,
            profileService: new ProfileService(storageDir),
            detectionEnv: new DetectionEnvironment
            {
                LocalAppData = localAppData,
                EpicManifestsDir = Path.Combine(_tempRoot, "NoEpic"),
                ExplicitSteamPaths = new[] { steamRoot },
                QueryWindowsRegistry = false
            },
            publicModIoRootOverride: publicModIo,
            metadataService: metaSvc,
            nexusApiService: nexusApi,
            modUpdateService: updateSvc,
            nexusDownloadService: dlSvc);

        var bridge = new AppBridge(
            controller,
            pickGameFolder: () => null,
            pickModFiles: () => Array.Empty<string>(),
            minimizeWindow: () => { },
            copyToClipboard: _ => { });

        return (controller, bridge, nexusApi, storageDir, modsDir, val => gameRunning = val);
    }

    [Fact]
    public void OAuthToken_IsEncryptedAtRest_AndNeverLeakedInWorkspaceSnapshotJson()
    {
        const string rawSecret = "super_secret_nexus_oauth_token_xyz_999";
        var (controller, bridge, nexusApi, storageDir, _, _) = CreateHarness(req =>
        {
            Assert.Equal("Bearer", req.Headers.Authorization?.Scheme);
            Assert.Equal(rawSecret, req.Headers.Authorization?.Parameter);
            Assert.False(req.Headers.Contains("apikey"));

            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"name":"VosienTester","is_premium":true}""", Encoding.UTF8, "application/json")
            };
            resp.Headers.Add("x-rl-daily-remaining", "2450");
            resp.Headers.Add("x-rl-hourly-remaining", "95");
            return resp;
        });

        using (controller)
        {
            Assert.True(nexusApi.SaveOAuthTokens(rawSecret, "refresh_secret_123", DateTime.UtcNow.AddHours(1)).Success);
            var validateWire = JsonSerializer.Serialize(JsonSerializer.Serialize(new
            {
                id = "s1",
                action = "validateNexusAccount"
            }));

            var respJson = bridge.HandleMessage(validateWire);
            Assert.DoesNotContain(rawSecret, respJson, StringComparison.Ordinal);

            using var doc = JsonDocument.Parse(respJson);
            Assert.True(doc.RootElement.GetProperty("result").GetProperty("success").GetBoolean());
            var acc = doc.RootElement.GetProperty("snapshot").GetProperty("nexusAccount");
            Assert.True(acc.GetProperty("isAuthenticated").GetBoolean());
            Assert.True(acc.GetProperty("isValidated").GetBoolean());
            Assert.Equal("VosienTester", acc.GetProperty("userName").GetString());
            Assert.True(acc.GetProperty("isPremium").GetBoolean());
            Assert.Equal(2450, acc.GetProperty("dailyRemaining").GetInt32());
            Assert.Equal(95, acc.GetProperty("hourlyRemaining").GetInt32());

            // Verify nexus-auth.json on disk also does not contain plaintext secret
            var authFile = File.ReadAllText(Path.Combine(storageDir, "nexus-auth.json"));
            Assert.DoesNotContain(rawSecret, authFile, StringComparison.Ordinal);
            Assert.Contains("ENC:", authFile, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Md5Search_LinksLocalModToNexusId_AndPersistsToModsMetaJson()
    {
        var (controller, _, nexusApi, storageDir, modsDir, _) = CreateHarness(req =>
        {
            if (req.RequestUri!.AbsolutePath.Contains("md5_search", StringComparison.OrdinalIgnoreCase))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""
                    [
                      {
                        "mod": { "mod_id": 9336 },
                        "file_details": { "file_id": 4411, "version": "1.0.0", "file_name": "ModSwitch.zip", "uploaded_timestamp": 1735689600 }
                      }
                    ]
                    """, Encoding.UTF8, "application/json")
                };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using (controller)
        {
            var pakPath = Path.Combine(modsDir, "pakchunk99-LocalHashMod_P.pak");
            File.WriteAllText(pakPath, "deterministic_pak_bytes_for_md5");

            nexusApi.SaveOAuthTokens("test_oauth_token");
            var res = await controller.MatchModsByMd5Async();
            Assert.True(res.Success);

            var meta = new ModMetadataService(storageDir).Get("pak:pakchunk99-localhashmod_p");
            Assert.NotNull(meta);
            Assert.Equal(ModSource.Nexus, meta!.Source);
            Assert.Equal(9336, meta.NexusModId);
            Assert.Equal(4411, meta.NexusFileId);
            Assert.Equal("1.0.0", meta.Version);
        }
    }

    [Fact]
    public async Task CheckUpdates_DetectsUpdateAvailable_AndFlagsPotentiallyOutdatedMod()
    {
        var (controller, _, nexusApi, _, modsDir, _) = CreateHarness(req =>
        {
            if (req.RequestUri!.AbsolutePath.Contains("/mods/5050/files.json", StringComparison.OrdinalIgnoreCase))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""
                    {
                      "files": [
                        { "file_id": 100, "version": "1.0", "file_name": "OldMod.zip", "category_name": "MAIN", "is_primary": false, "uploaded_timestamp": 1704067200 },
                        { "file_id": 250, "version": "2.1", "file_name": "NewMod.zip", "category_name": "MAIN", "is_primary": true, "uploaded_timestamp": 1735689600 }
                      ]
                    }
                    """, Encoding.UTF8, "application/json")
                };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using (controller)
        {
            var pakPath = Path.Combine(modsDir, "pakchunk99-OldSwat_P.pak");
            File.WriteAllText(pakPath, "old_pak");
            // Set file timestamp before Home Invasion / Dark Waters breaking patches
            File.SetLastWriteTimeUtc(pakPath, new DateTime(2024, 1, 15, 0, 0, 0, DateTimeKind.Utc));

            nexusApi.SaveOAuthTokens("test_oauth_token");
            controller.UpdateModMetadata("pak:pakchunk99-oldswat_p", 5050, "1.0");

            var updRes = await controller.CheckModUpdatesAsync();
            Assert.True(updRes.Success);

            var snap = controller.GetSnapshot();
            var mod = Assert.Single(snap.ModSummary!.Mods);
            Assert.NotNull(mod.UpdateInfo);
            Assert.Equal(ModUpdateStatus.UpdateAvailable, mod.UpdateInfo!.Status);
            Assert.Equal("2.1", mod.UpdateInfo.LatestVersion);
            Assert.Equal(250, mod.UpdateInfo.LatestFileId);

            Assert.Equal(ModCompatibilityStatus.PotentiallyOutdated, mod.CompatibilityStatus);
            Assert.False(string.IsNullOrWhiteSpace(mod.OutdatedReason));
        }
    }

    [Fact]
    public async Task InstallNxmLink_DownloadsZipInstallsMod_AndBlocksWhenGameRunning()
    {
        // Build a synthetic .zip payload to be served by mock CDN
        byte[] zipBytes;
        using (var ms = new MemoryStream())
        {
            using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                var entry = archive.CreateEntry("~mods/pakchunk99-DownloadedNxm_P.pak");
                using var w = new StreamWriter(entry.Open());
                w.Write("downloaded_nxm_pak_payload");
            }
            zipBytes = ms.ToArray();
        }
        var expectedMd5 = Convert.ToHexString(MD5.HashData(zipBytes)).ToLowerInvariant();

        var (controller, _, nexusApi, storageDir, _, setGameRunning) = CreateHarness(
            apiResponder: req =>
            {
                if (req.RequestUri!.AbsolutePath.Contains("download_link.json", StringComparison.OrdinalIgnoreCase))
                {
                    Assert.Contains("key=secretKey", req.RequestUri.Query);
                    Assert.Contains("expires=1893456000", req.RequestUri.Query);
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("""[{"URI":"https://cdn.example.invalid/mods/DownloadedNxm.zip"}]""", Encoding.UTF8, "application/json")
                    };
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            },
            cdnResponder: _ =>
            {
                var resp = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(zipBytes)
                };
                resp.Content.Headers.ContentLength = zipBytes.Length;
                return resp;
            });

        using (controller)
        {
            nexusApi.SaveOAuthTokens("test_oauth_token");
            var nxmRes = controller.HandleNxmUri("nxm://readyornot/mods/7777/files/8888?key=secretKey&expires=1893456000&user_id=1");
            Assert.True(nxmRes.Success);

            // 1. Game running lock must block install
            setGameRunning(true);
            var blockedRes = await controller.InstallNxmLinkAsync(7777, 8888);
            Assert.False(blockedRes.Success);
            Assert.Equal("GAME_RUNNING", blockedRes.Code);

            // 2. Game closed -> download & install succeeds
            setGameRunning(false);
            var okRes = await controller.InstallNxmLinkAsync(7777, 8888);
            Assert.True(okRes.Success);

            var snap = controller.GetSnapshot();
            Assert.Empty(snap.PendingNxmLinks);
            var mod = Assert.Single(snap.ModSummary!.Mods);
            Assert.Equal("pak:pakchunk99-downloadednxm_p", mod.Id);

            var meta = new ModMetadataService(storageDir).Get(mod.Id);
            Assert.NotNull(meta);
            Assert.Equal(ModSource.Nexus, meta!.Source);
            Assert.Equal(7777, meta.NexusModId);
            Assert.Equal(8888, meta.NexusFileId);
            Assert.Equal(expectedMd5, meta.ArchiveMd5);
        }
    }
}
