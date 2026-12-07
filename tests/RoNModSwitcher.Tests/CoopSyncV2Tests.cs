using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using RoNModSwitcher.Core.Models;
using RoNModSwitcher.Core.Services;

namespace RoNModSwitcher.Tests;

public sealed class CoopSyncV2Tests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "RoNTests_CoopV2_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    private sealed class FakeSecretProtector : ISecretProtector
    {
        public string Protect(string plaintext) => "ENC:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(plaintext));
        public string Unprotect(string protectedBase64) => protectedBase64.StartsWith("ENC:", StringComparison.Ordinal)
            ? Encoding.UTF8.GetString(Convert.FromBase64String(protectedBase64[4..]))
            : protectedBase64;
    }

    private sealed class MockHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _handler;
        public MockHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) => _handler = handler;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(_handler(request));
    }

    [Fact]
    public void ExportShareText_ProducesRonMods2WithNexusMetadata_AndBackwardCompatSupportsRonMods1AndPlainList()
    {
        var share = new ProfileShareService();
        var profile = new ModProfile
        {
            Id = "coop",
            Name = "Co-Op",
            IsModdedMode = true,
            DisableChecksum = true,
            EnableModIo = true,
            EnabledModIds = new List<string> { "pak:silah" }
        };

        var localMods = new List<ModUnit>
        {
            new()
            {
                Id = "pak:silah",
                DisplayName = "Silah Pack",
                RawName = "silah.pak",
                IsEnabled = true,
                Metadata = new ModMetadataEntry
                {
                    ModId = "pak:silah",
                    Source = ModSource.Nexus,
                    NexusModId = 4321,
                    NexusFileId = 8765,
                    Version = "1.2",
                    ArchiveMd5 = "abc123"
                }
            }
        };

        var exported = share.ExportShareText(profile, localMods);
        Assert.Contains("RONMODS2:", exported, StringComparison.Ordinal);
        Assert.Contains("https://www.nexusmods.com/readyornot/mods/4321", exported, StringComparison.Ordinal);

        // Backward compatibility: RONMODS1 token
        var v1PayloadJson = """{"V":1,"Name":"Legacy","DisableChecksum":true,"EnableModIo":true,"Mods":["silah.pak","missing_legacy.pak"]}""";
        var v1B64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(v1PayloadJson)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var v1Res = share.CompareSharedText($"RONMODS1:{v1B64}", localMods);
        Assert.True(v1Res.Success);
        var v1Cmp = Assert.IsType<ProfileCompareResult>(v1Res.Data);
        Assert.Single(v1Cmp.MatchingMods, "silah.pak");
        Assert.Single(v1Cmp.MissingLocalMods, "missing_legacy.pak");

        // Backward compatibility: plain .pak list
        var plainRes = share.CompareSharedText("- silah.pak\n- friend_only.pak\n", localMods);
        Assert.True(plainRes.Success);
        var plainCmp = Assert.IsType<ProfileCompareResult>(plainRes.Data);
        Assert.Single(plainCmp.MatchingMods, "silah.pak");
        Assert.Single(plainCmp.MissingLocalMods, "friend_only.pak");
    }

    [Fact]
    public void CompareSharedText_MatchesRenamedModByNexusId_AndFlagsVersionMismatch()
    {
        var share = new ProfileShareService();
        var friendProfile = new ModProfile
        {
            Id = "coop",
            Name = "Friend Co-Op",
            IsModdedMode = true,
            EnabledModIds = new List<string> { "pak:silah", "pak:missing_mod" }
        };
        var friendMods = new List<ModUnit>
        {
            new()
            {
                Id = "pak:silah",
                DisplayName = "Silah Pack",
                RawName = "silah.pak",
                Metadata = new ModMetadataEntry { ModId = "pak:silah", NexusModId = 4321, NexusFileId = 200, Version = "2.0" }
            },
            new()
            {
                Id = "pak:missing_mod",
                DisplayName = "Missing Map",
                RawName = "missing_map.pak",
                Metadata = new ModMetadataEntry { ModId = "pak:missing_mod", NexusModId = 9999, NexusFileId = 300, Version = "1.0" }
            }
        };

        var sharedText = share.ExportShareText(friendProfile, friendMods);

        // Local user has the SAME NexusModId 4321 but prioritized/renamed as zzz_01_silah.pak with v1.0
        var localMods = new List<ModUnit>
        {
            new()
            {
                Id = "pak:zzz_01_silah",
                DisplayName = "Silah Pack",
                RawName = "zzz_01_silah.pak",
                IsEnabled = true,
                Metadata = new ModMetadataEntry
                {
                    ModId = "pak:zzz_01_silah",
                    NexusModId = 4321,
                    NexusFileId = 100,
                    Version = "1.0",
                    OriginalName = "silah"
                }
            }
        };

        var cmpRes = share.CompareSharedText(sharedText, localMods, isPremiumUser: true);
        Assert.True(cmpRes.Success);
        var cmp = Assert.IsType<ProfileCompareResult>(cmpRes.Data);

        Assert.Single(cmp.MatchingMods, "zzz_01_silah.pak");
        Assert.Single(cmp.MissingModDetails);
        Assert.Equal(9999, cmp.MissingModDetails[0].NexusModId);
        Assert.True(cmp.MissingModDetails[0].CanAutoDownload);
        Assert.Single(cmp.VersionMismatches);
        Assert.Equal("1.0", cmp.VersionMismatches[0].LocalVersion);
        Assert.Equal("2.0", cmp.VersionMismatches[0].SharedVersion);
    }

    [Fact]
    public async Task DownloadMissingCoopMods_DownloadsAndInstallsForPremium_AndBlocksWhenGameRunning()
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

        byte[] zipBytes;
        using (var ms = new MemoryStream())
        {
            using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                var entry = archive.CreateEntry("~mods/pakchunk99-CoopMissing_P.pak");
                using var w = new StreamWriter(entry.Open());
                w.Write("coop_missing_pak_payload");
            }
            zipBytes = ms.ToArray();
        }

        bool gameRunning = false;
        var processSvc = new GameProcessService(_ => gameRunning);
        var metaSvc = new ModMetadataService(storageDir);
        var modEngine = new ModEngine(metaSvc);
        var apiHttp = new HttpClient(new MockHttpHandler(req =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path.Contains("users/validate.json", StringComparison.OrdinalIgnoreCase))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"name":"PremiumUser","is_premium":true}""", Encoding.UTF8, "application/json")
                };
            }
            if (path.Contains("download_link.json", StringComparison.OrdinalIgnoreCase))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""[{"URI":"https://cdn.example.invalid/mods/CoopMissing.zip"}]""", Encoding.UTF8, "application/json")
                };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        })) { BaseAddress = new Uri(NexusApiService.BaseUrl) };

        var nexusApi = new NexusApiService(apiHttp, new FakeSecretProtector(), storageDir);
        var updateSvc = new ModUpdateService(nexusApi, metaSvc);
        var dlHttp = new HttpClient(new MockHttpHandler(_ =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) };
            resp.Content.Headers.ContentLength = zipBytes.Length;
            return resp;
        }));
        var dlSvc = new NexusDownloadService(nexusApi, modEngine, metaSvc, processSvc, dlHttp, Path.Combine(_tempRoot, "TempDl"));

        using var controller = new AppController(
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

        nexusApi.SaveOAuthTokens("prem_oauth_token");
        Assert.True((await controller.ValidateNexusAccountAsync()).Success);

        var missing = new List<MissingSharedModDto>
        {
            new()
            {
                DisplayName = "CoopMissing",
                RawName = "pakchunk99-CoopMissing_P.pak",
                NexusModId = 6543,
                NexusFileId = 3210,
                Version = "1.4",
                CanAutoDownload = true
            }
        };

        gameRunning = true;
        var blocked = await controller.DownloadMissingCoopModsAsync(missing);
        Assert.False(blocked.Success);
        Assert.Equal("GAME_RUNNING", blocked.Code);

        gameRunning = false;
        var ok = await controller.DownloadMissingCoopModsAsync(missing);
        Assert.True(ok.Success);

        var snap = controller.GetSnapshot();
        var mod = Assert.Single(snap.ModSummary!.Mods);
        Assert.Equal("pak:pakchunk99-coopmissing_p", mod.Id);

        var savedMeta = new ModMetadataService(storageDir).Get(mod.Id);
        Assert.NotNull(savedMeta);
        Assert.Equal(6543, savedMeta!.NexusModId);
        Assert.Equal(3210, savedMeta.NexusFileId);
        Assert.Equal("1.4", savedMeta.Version);
    }
}
