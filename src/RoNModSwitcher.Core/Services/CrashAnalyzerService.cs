using System.Text;
using System.Text.RegularExpressions;
using RoNModSwitcher.Core.Models;

namespace RoNModSwitcher.Core.Services;

public sealed class CrashAnalyzerService
{
    private const int MaxTailBytes = 512 * 1024;
    private const int MaxSnippetLines = 40;

    private static readonly Regex XmlErrorRegex = new(@"<ErrorMessage>(.*?)</ErrorMessage>", RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex XmlCallStackRegex = new(@"<PCallStack>(.*?)</PCallStack>", RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex GameAssetRegex = new(@"/Game/([A-Za-z0-9_./\-]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ContentAssetRegex = new(@"ReadyOrNot/Content/([A-Za-z0-9_./\-]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex UassetFileRegex = new(@"([A-Za-z0-9_./\-]+\.uasset)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Ue4ssModErrorRegex = new(@"Mods[\\/]([A-Za-z0-9_]+)[\\/](Scripts[\\/][^\s:]+)?", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly string[] CriticalLogMarkers =
    [
        "Fatal error",
        "Assertion failed",
        "Corrupt data found",
        "Package version",
        "FArchive",
        "Serialize",
        "Unhandled Exception",
        "DXGI_ERROR_DEVICE_HUNG",
        "DXGI_ERROR_DEVICE_REMOVED",
        "D3D12",
        "Out of video memory"
    ];

    private static readonly string[] GpuMarkers =
    [
        "DXGI_ERROR_DEVICE_HUNG",
        "DXGI_ERROR_DEVICE_REMOVED",
        "D3D12",
        "Out of video memory"
    ];

    private static readonly string[] CorruptPakMarkers =
    [
        "Corrupt data found",
        "Package version",
        "FArchive",
        "Serialize"
    ];

    public static string ResolveSavedRoot(GameInstallation install, string? localAppDataOverride = null)
    {
        if (!string.IsNullOrWhiteSpace(install.ConfigIniPath))
        {
            // Expected: <LocalAppData>\ReadyOrNot[EGS]\Saved\Config\Windows[NoEditor]\GameUserSettings.ini
            var windowsDir = Path.GetDirectoryName(install.ConfigIniPath);
            var configDir = windowsDir is not null ? Path.GetDirectoryName(windowsDir) : null;
            var savedDir = configDir is not null ? Path.GetDirectoryName(configDir) : null;
            if (!string.IsNullOrWhiteSpace(savedDir) &&
                Path.GetFileName(savedDir).Equals("Saved", StringComparison.OrdinalIgnoreCase))
            {
                return savedDir;
            }
        }

        var localAppData = string.IsNullOrWhiteSpace(localAppDataOverride)
            ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
            : localAppDataOverride;

        var isEpic = install.Platform == GamePlatform.Epic ||
                     install.DisplayLabel.Contains("Epic", StringComparison.OrdinalIgnoreCase);
        return Path.Combine(localAppData, isEpic ? "ReadyOrNotEGS" : "ReadyOrNot", "Saved");
    }

    public CrashReportSnapshot AnalyzeLatest(
        GameInstallation install,
        IReadOnlyList<ModUnit> activeMods,
        IReadOnlyList<VosienModConfigInfo> vosienMods,
        string? savedRootOverride = null,
        string? ue4ssLogPathOverride = null)
    {
        var savedRoot = string.IsNullOrWhiteSpace(savedRootOverride)
            ? ResolveSavedRoot(install)
            : savedRootOverride;

        var crashesDir = Path.Combine(savedRoot, "Crashes");
        var logsDir = Path.Combine(savedRoot, "Logs");
        var ronLogPath = Path.Combine(logsDir, "ReadyOrNot.log");
        var ue4ssLogPath = string.IsNullOrWhiteSpace(ue4ssLogPathOverride)
            ? Path.Combine(install.InstallPath, "ReadyOrNot", "Binaries", "Win64", "ue4ss", "UE4SS.log")
            : ue4ssLogPathOverride;

        var collectedText = new StringBuilder();
        var snippetLines = new List<string>();
        DateTime? crashTimeUtc = null;
        string? crashFolderPath = null;
        string? primaryErrorSummary = null;

        // 1. Latest Crash folder
        var latestCrashDir = FindLatestCrashFolder(crashesDir);
        if (latestCrashDir is not null)
        {
            crashFolderPath = latestCrashDir.FullName;
            crashTimeUtc = latestCrashDir.LastWriteTimeUtc;

            var runtimeXml = Path.Combine(latestCrashDir.FullName, "CrashContext.runtime-xml");
            if (File.Exists(runtimeXml))
            {
                var xmlText = ReadTailSafe(runtimeXml);
                var errMsg = ExtractXmlTag(xmlText, XmlErrorRegex);
                var callStack = ExtractXmlTag(xmlText, XmlCallStackRegex);

                if (!string.IsNullOrWhiteSpace(errMsg))
                {
                    primaryErrorSummary = FirstLine(errMsg);
                    collectedText.AppendLine(errMsg);
                    AddSnippetLines(snippetLines, errMsg);
                }
                if (!string.IsNullOrWhiteSpace(callStack))
                {
                    collectedText.AppendLine(callStack);
                    AddSnippetLines(snippetLines, callStack, maxToAdd: 12);
                }
            }

            try
            {
                foreach (var logFile in Directory.EnumerateFiles(latestCrashDir.FullName, "*.log", SearchOption.TopDirectoryOnly))
                {
                    var logTail = ReadTailSafe(logFile);
                    if (!string.IsNullOrWhiteSpace(logTail))
                    {
                        collectedText.AppendLine(logTail);
                        ExtractCriticalLines(logTail, snippetLines, ref primaryErrorSummary);
                    }
                }
            }
            catch { }
        }

        // 2. ReadyOrNot.log
        if (File.Exists(ronLogPath))
        {
            var ronLogTail = ReadTailSafe(ronLogPath);
            if (!string.IsNullOrWhiteSpace(ronLogTail))
            {
                var beforeCount = snippetLines.Count;
                ExtractCriticalLines(ronLogTail, snippetLines, ref primaryErrorSummary);
                if (snippetLines.Count > beforeCount)
                {
                    collectedText.AppendLine(ronLogTail);
                    crashTimeUtc ??= SafeGetLastWriteUtc(ronLogPath);
                    crashFolderPath ??= logsDir;
                }
            }
        }

        // 3. UE4SS.log
        var ue4ssErrorLines = new List<string>();
        if (File.Exists(ue4ssLogPath))
        {
            var ue4ssTail = ReadTailSafe(ue4ssLogPath);
            if (!string.IsNullOrWhiteSpace(ue4ssTail))
            {
                foreach (var rawLine in ue4ssTail.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var line = rawLine.Trim();
                    bool isActualError =
                        line.Contains("[Lua Error]", StringComparison.OrdinalIgnoreCase) ||
                        line.Contains("Lua error", StringComparison.OrdinalIgnoreCase) ||
                        line.Contains("stack traceback", StringComparison.OrdinalIgnoreCase) ||
                        line.Contains("Fatal", StringComparison.OrdinalIgnoreCase) ||
                        line.Contains("EXCEPTION", StringComparison.OrdinalIgnoreCase) ||
                        line.Contains("Error:", StringComparison.OrdinalIgnoreCase);
                    bool isBenign =
                        line.Contains("LogInit", StringComparison.OrdinalIgnoreCase) ||
                        line.Contains("Loaded v", StringComparison.OrdinalIgnoreCase);

                    if (isActualError && !isBenign)
                    {
                        ue4ssErrorLines.Add(line);
                        if (snippetLines.Count < MaxSnippetLines)
                        {
                            snippetLines.Add(line);
                        }
                    }
                }

                if (ue4ssErrorLines.Count > 0)
                {
                    collectedText.AppendLine(string.Join('\n', ue4ssErrorLines));
                    crashTimeUtc ??= SafeGetLastWriteUtc(ue4ssLogPath);
                    crashFolderPath ??= Path.GetDirectoryName(ue4ssLogPath);
                    primaryErrorSummary ??= ue4ssErrorLines[0];
                }
            }
        }

        if (latestCrashDir is null && snippetLines.Count == 0)
        {
            return new CrashReportSnapshot
            {
                HasCrashData = false,
                Category = CrashCategory.None,
                CrashFolderPath = Directory.Exists(crashesDir) ? crashesDir : (Directory.Exists(logsDir) ? logsDir : null)
            };
        }

        var fullText = collectedText.ToString();
        var suspectMods = new List<CrashSuspectMod>();

        // Match normalized asset paths against active .pak / .utoc indexes
        var crashAssets = ExtractNormalizedAssetPaths(fullText);
        if (crashAssets.Count > 0)
        {
            foreach (var unit in activeMods)
            {
                if (unit.Bucket != ModBucket.ActivePaks && unit.Bucket != ModBucket.ModIoPaksActive)
                {
                    continue;
                }

                var matched = FindMatchingModAssets(unit, crashAssets);
                if (matched.Count > 0)
                {
                    suspectMods.Add(new CrashSuspectMod
                    {
                        ModId = unit.Id,
                        DisplayName = unit.DisplayName,
                        IsUe4ssMod = false,
                        Confidence = CrashConfidence.High,
                        Reason = "Crashed asset path found inside this active mod package.",
                        MatchedPaths = matched
                    });
                }
            }
        }

        // Match UE4SS / Vosien Lua errors
        var matchedUe4ssIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in ue4ssErrorLines)
        {
            foreach (Match m in Ue4ssModErrorRegex.Matches(line))
            {
                var ue4ssId = m.Groups[1].Value;
                if (!matchedUe4ssIds.Add(ue4ssId)) continue;

                var vosien = vosienMods.FirstOrDefault(v => v.Id.Equals(ue4ssId, StringComparison.OrdinalIgnoreCase));
                var scriptRel = m.Groups[2].Success ? m.Groups[2].Value.Replace('\\', '/') : $"Mods/{ue4ssId}";
                suspectMods.Add(new CrashSuspectMod
                {
                    ModId = ue4ssId,
                    DisplayName = vosien?.DisplayName ?? ue4ssId,
                    IsUe4ssMod = true,
                    Confidence = CrashConfidence.High,
                    Reason = "UE4SS Lua script error traced to this mod.",
                    MatchedPaths = new[] { scriptRel }
                });
            }
        }

        bool isGpu = GpuMarkers.Any(m => fullText.Contains(m, StringComparison.OrdinalIgnoreCase));
        bool isCorruptPak = CorruptPakMarkers.Any(m => fullText.Contains(m, StringComparison.OrdinalIgnoreCase));

        // Medium confidence: PotentiallyOutdated mods on serialization / corrupt pak errors
        if (isCorruptPak)
        {
            foreach (var unit in activeMods)
            {
                if (unit.Bucket != ModBucket.ActivePaks && unit.Bucket != ModBucket.ModIoPaksActive) continue;
                if (suspectMods.Any(s => s.ModId.Equals(unit.Id, StringComparison.OrdinalIgnoreCase))) continue;

                var (compat, reason) = ModUpdateService.EvaluateCompatibility(unit, unit.Metadata);
                if (compat == ModCompatibilityStatus.PotentiallyOutdated)
                {
                    suspectMods.Add(new CrashSuspectMod
                    {
                        ModId = unit.Id,
                        DisplayName = unit.DisplayName,
                        IsUe4ssMod = false,
                        Confidence = CrashConfidence.Medium,
                        Reason = reason ?? "Potentially outdated pak during serialization error.",
                        MatchedPaths = Array.Empty<string>()
                    });
                }
            }
        }

        var category = DetermineCategory(suspectMods, isGpu, isCorruptPak);
        var recommendation = BuildRecommendation(category, suspectMods);

        return new CrashReportSnapshot
        {
            HasCrashData = true,
            CrashTimeUtc = crashTimeUtc,
            Category = category,
            ErrorSummary = primaryErrorSummary ?? "Critical error detected in Ready or Not crash/log files.",
            Recommendation = recommendation,
            SuspectMods = suspectMods,
            LogSnippet = snippetLines.Take(MaxSnippetLines).ToList(),
            CrashFolderPath = crashFolderPath
        };
    }

    private static CrashCategory DetermineCategory(List<CrashSuspectMod> suspects, bool isGpu, bool isCorruptPak)
    {
        if (suspects.Any(s => !s.IsUe4ssMod && s.Confidence == CrashConfidence.High))
            return CrashCategory.ModAsset;
        if (suspects.Any(s => s.IsUe4ssMod && s.Confidence == CrashConfidence.High))
            return CrashCategory.Ue4ssLua;
        if (isGpu)
            return CrashCategory.GpuDirectX;
        if (isCorruptPak)
            return CrashCategory.OutdatedPak;
        return CrashCategory.Unknown;
    }

    private static string BuildRecommendation(CrashCategory category, List<CrashSuspectMod> suspects)
    {
        return category switch
        {
            CrashCategory.ModAsset => "Disable or reprioritize the suspect mod(s) listed below and test again.",
            CrashCategory.Ue4ssLua => "Disable the failing UE4SS Lua mod or check its script configuration.",
            CrashCategory.GpuDirectX => "Switch launch mode to DirectX 11 (DX11) and verify your GPU drivers.",
            CrashCategory.OutdatedPak => suspects.Count > 0
                ? "A serialization/corrupt package error occurred. Disable outdated mods or check for updates."
                : "Verify game files in Steam/Epic and remove outdated .pak mods.",
            _ => "Review the log snippet below or test with Vanilla mode to rule out mod conflicts."
        };
    }

    private static HashSet<string> ExtractNormalizedAssetPaths(string text)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (Match m in GameAssetRegex.Matches(text))
        {
            var raw = StripObjectSuffix(m.Groups[1].Value);
            var norm = PakIndexReader.NormalizeAssetPath("ReadyOrNot/Content", raw);
            AddAssetVariants(set, norm);
        }

        foreach (Match m in ContentAssetRegex.Matches(text))
        {
            var raw = StripObjectSuffix(m.Groups[1].Value);
            var norm = PakIndexReader.NormalizeAssetPath("ReadyOrNot/Content", raw);
            AddAssetVariants(set, norm);
        }

        foreach (Match m in UassetFileRegex.Matches(text))
        {
            var norm = PakIndexReader.NormalizeAssetPath(string.Empty, m.Groups[1].Value);
            if (!string.IsNullOrEmpty(norm)) set.Add(norm);
        }

        return set;
    }

    private static string StripObjectSuffix(string path)
    {
        // Convert "Weapons/M4A1/BP_M4A1.BP_M4A1_C" -> "Weapons/M4A1/BP_M4A1"
        var lastSlash = path.LastIndexOf('/');
        var dot = path.IndexOf('.', Math.Max(0, lastSlash));
        if (dot > 0)
        {
            var ext = path[dot..];
            if (!ext.Equals(".uasset", StringComparison.OrdinalIgnoreCase) &&
                !ext.Equals(".umap", StringComparison.OrdinalIgnoreCase) &&
                !ext.Equals(".ini", StringComparison.OrdinalIgnoreCase))
            {
                return path[..dot];
            }
        }
        return path;
    }

    private static void AddAssetVariants(HashSet<string> set, string norm)
    {
        if (string.IsNullOrWhiteSpace(norm)) return;
        set.Add(norm);
        if (!Path.HasExtension(norm))
        {
            set.Add(norm + ".uasset");
            set.Add(norm + ".umap");
        }
    }

    private static List<string> FindMatchingModAssets(ModUnit unit, HashSet<string> crashAssets)
    {
        var matched = new List<string>();
        foreach (var file in unit.Files)
        {
            var ext = Path.GetExtension(file);
            if (!ext.Equals(".pak", StringComparison.OrdinalIgnoreCase) &&
                !ext.Equals(".utoc", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var res = PakIndexReader.ReadIndex(file);
            if (res.Status != PakReadStatus.Parsed) continue;

            foreach (var p in res.NormalizedPaths)
            {
                if (crashAssets.Contains(p) ||
                    crashAssets.Any(ca => p.EndsWith("/" + ca, StringComparison.OrdinalIgnoreCase)))
                {
                    matched.Add(p);
                    if (matched.Count >= 10) return matched;
                }
            }
        }
        return matched;
    }

    private static DirectoryInfo? FindLatestCrashFolder(string crashesDir)
    {
        if (!Directory.Exists(crashesDir)) return null;
        try
        {
            return new DirectoryInfo(crashesDir)
                .GetDirectories()
                .OrderByDescending(d => d.LastWriteTimeUtc)
                .FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    private static string ReadTailSafe(string filePath)
    {
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            long len = fs.Length;
            if (len == 0) return string.Empty;

            if (len > MaxTailBytes)
            {
                fs.Seek(len - MaxTailBytes, SeekOrigin.Begin);
            }

            using var reader = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return reader.ReadToEnd();
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string? ExtractXmlTag(string xml, Regex regex)
    {
        var m = regex.Match(xml);
        if (!m.Success) return null;
        return System.Net.WebUtility.HtmlDecode(m.Groups[1].Value.Trim());
    }

    private static string FirstLine(string text)
    {
        var idx = text.IndexOfAny(new[] { '\r', '\n' });
        return idx >= 0 ? text[..idx].Trim() : text.Trim();
    }

    private static void AddSnippetLines(List<string> snippetLines, string block, int maxToAdd = 15)
    {
        int added = 0;
        foreach (var line in block.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (snippetLines.Count >= MaxSnippetLines || added >= maxToAdd) break;
            var trimmed = line.Trim();
            if (!string.IsNullOrEmpty(trimmed))
            {
                snippetLines.Add(trimmed);
                added++;
            }
        }
    }

    private static void ExtractCriticalLines(string logText, List<string> snippetLines, ref string? primaryErrorSummary)
    {
        foreach (var raw in logText.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (raw.Contains("LogInit", StringComparison.OrdinalIgnoreCase) ||
                raw.Contains("LogStreaming", StringComparison.OrdinalIgnoreCase) ||
                raw.Contains("LogExit", StringComparison.OrdinalIgnoreCase) ||
                raw.Contains("Preparing to exit", StringComparison.OrdinalIgnoreCase) ||
                raw.Contains("Texture streaming", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (CriticalLogMarkers.Any(m => raw.Contains(m, StringComparison.OrdinalIgnoreCase)))
            {
                var trimmed = raw.Trim();
                primaryErrorSummary ??= trimmed;
                if (snippetLines.Count < MaxSnippetLines)
                {
                    snippetLines.Add(trimmed);
                }
            }
        }
    }

    private static DateTime? SafeGetLastWriteUtc(string path)
    {
        try { return File.GetLastWriteTimeUtc(path); } catch { return null; }
    }
}
