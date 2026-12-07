using System.Net;
using System.Text;
using RoNModSwitcher.Core.Models;
using RoNModSwitcher.Core.Services;

namespace RoNModSwitcher.Tests;

public class SmartUpdateAndMapConflictTests : IDisposable
{
    private readonly string _tempRoot;

    public SmartUpdateAndMapConflictTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "ron_smart_map_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
            Directory.Delete(_tempRoot, recursive: true);
    }

    [Fact]
    public async Task SmartCheckAndMatchUpdates_WithoutOAuth_ReturnsNotSignedInError()
    {
        var storageDir = Path.Combine(_tempRoot, "AppDataNoKey");
        Directory.CreateDirectory(storageDir);
        using var controller = new AppController(
            profileService: new ProfileService(storageDir),
            nexusApiService: new NexusApiService(storageDirOverride: storageDir, secretProtector: new TestProtector()),
            processService: new GameProcessService(_ => false));

        var res = await controller.SmartCheckAndMatchUpdatesAsync();
        Assert.False(res.Success);
        Assert.Equal("NEXUS_NOT_SIGNED_IN", res.Code);
    }

    [Fact]
    public async Task SmartCheckAndMatchUpdates_WithOAuth_MatchesMd5AndDetectsUpdate()
    {
        var storageDir = Path.Combine(_tempRoot, "AppDataWithKey");
        Directory.CreateDirectory(storageDir);
        var install = Path.Combine(_tempRoot, "Game");
        var paksDir = Path.Combine(install, "ReadyOrNot", "Content", "Paks");
        var modsDir = Path.Combine(paksDir, "~mods");
        Directory.CreateDirectory(modsDir);
        File.WriteAllBytes(Path.Combine(modsDir, "TestMod_P.pak"), [1, 2, 3, 4, 5]);

        var handler = new StubHttpHandler(req =>
        {
            var url = req.RequestUri!.ToString();
            if (url.Contains("md5_search"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""[{"mod":{"mod_id":7777},"file_details":{"file_id":10,"version":"1.0","file_name":"TestMod_P.pak"}}]""", Encoding.UTF8, "application/json")
                };
            }
            if (url.Contains("mods/7777/files.json"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"files":[{"file_id":25,"version":"2.0","file_name":"TestMod_P.pak","category_name":"MAIN"}]}""", Encoding.UTF8, "application/json")
                };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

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
        Assert.True(res.Success, $"{res.Code}: {res.Message}");
        Assert.Equal("SMART_UPDATES_CHECKED", res.Code);
        Assert.Equal(7777, metaSvc.Get("pak:testmod_p")?.NexusModId);
    }

    [Fact]
    public void MapClassifier_AssignsMapsForUmap_And_ConflictAnalyzerMarksSharedTemplateAssetsAsLow()
    {
        var cats = ModCategoryClassifier.Classify([
            "readyornot/content/mods/uwu_and_suffering/nightsinn.umap",
            "readyornot/content/mods/uwu_and_suffering/materials/glow.uasset",
            "readyornot/content/mods/uwu_and_suffering/template_bp/blueprints/bp_aispawn_managed.uasset"
        ]);
        Assert.Contains(ModCategory.Maps, cats);

        // Two map mods sharing only template blueprints and materials (no .umap overlap) -> Low severity
        var install = Path.Combine(_tempRoot, "MapGame");
        var modsDir = Path.Combine(install, "ReadyOrNot", "Content", "Paks", "~mods");
        Directory.CreateDirectory(modsDir);

        var pak1 = Path.Combine(modsDir, "pakchunk99-NightsInn.pak");
        var pak2 = Path.Combine(modsDir, "pakchunk99-Homeland.pak");
        WriteMinimalPak(pak1, [
            "ReadyOrNot/Content/Mods/uwu_and_suffering/NightsInn.umap",
            "ReadyOrNot/Content/Mods/uwu_and_suffering/template_bp/blueprints/bp_aispawn_managed.uasset",
            "ReadyOrNot/Content/Mods/uwu_and_suffering/materials/glow.uasset"
        ]);
        WriteMinimalPak(pak2, [
            "ReadyOrNot/Content/Mods/uwu_and_suffering/Homeland.umap",
            "ReadyOrNot/Content/Mods/uwu_and_suffering/template_bp/blueprints/bp_aispawn_managed.uasset",
            "ReadyOrNot/Content/Mods/uwu_and_suffering/materials/glow.uasset"
        ]);

        var engine = new ModEngine();
        var paths = ModWorkspacePaths.FromInstallation(new GameInstallation
        {
            Platform = GamePlatform.Epic,
            InstallPath = install,
            PaksPath = Path.Combine(install, "ReadyOrNot", "Content", "Paks")
        });
        var scan = engine.Scan(paths);
        var (report, summary, perModCounts, _) = new ConflictAnalyzerService().Analyze(scan);

        Assert.Single(report.Conflicts);
        Assert.Equal(ConflictSeverity.Low, report.Conflicts[0].Severity);
        Assert.Empty(summary.CriticalConflictingModIds);
        Assert.Equal(1, summary.LowSeverityPairCount);
        Assert.Empty(perModCounts);
    }

    private static void WriteMinimalPak(string path, string[] entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var bw = new BinaryWriter(fs, Encoding.UTF8, leaveOpen: true);

        bw.Write(Encoding.ASCII.GetBytes("PAK_PAYLOAD"));

        byte[] fullDirBytes;
        using (var fms = new MemoryStream())
        using (var fbw = new BinaryWriter(fms, Encoding.UTF8, leaveOpen: true))
        {
            fbw.Write(1);
            WriteFString(fbw, "");
            fbw.Write(entries.Length);
            foreach (var rel in entries)
            {
                WriteFString(fbw, rel);
                fbw.Write(0);
            }
            fbw.Flush();
            fullDirBytes = fms.ToArray();
        }

        long indexOffset = fs.Position;
        WriteFString(bw, "../../../");
        bw.Write(entries.Length);
        bw.Write(0UL);
        bw.Write(0);
        bw.Write(1);

        long fullDirOffsetPos = fs.Position;
        bw.Write(0L);
        bw.Write((long)fullDirBytes.Length);
        bw.Write(new byte[20]);
        long indexSize = fs.Position - indexOffset;

        long actualFullDirOffset = fs.Position;
        bw.Write(fullDirBytes);

        long footerPos = fs.Position;
        fs.Seek(fullDirOffsetPos, SeekOrigin.Begin);
        bw.Write(actualFullDirOffset);
        fs.Seek(footerPos, SeekOrigin.Begin);

        bw.Write(new byte[16]);
        bw.Write((byte)0);
        bw.Write(0x5A6F12E1u);
        bw.Write(11);
        bw.Write(indexOffset);
        bw.Write(indexSize);
        bw.Write(new byte[20]);
        bw.Write(new byte[160]);
    }

    private static void WriteFString(BinaryWriter bw, string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            bw.Write(0);
            return;
        }
        var bytes = Encoding.UTF8.GetBytes(value + "\0");
        bw.Write(bytes.Length);
        bw.Write(bytes);
    }

    private sealed class TestProtector : ISecretProtector
    {
        public string Protect(string plaintext) => Convert.ToBase64String(Encoding.UTF8.GetBytes(plaintext));
        public string Unprotect(string protectedBase64) => Encoding.UTF8.GetString(Convert.FromBase64String(protectedBase64));
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }
}
