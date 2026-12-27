using System.Net.Http.Headers;
using System.Text.Json;
using RoNModSwitcher.Core.Models;

namespace RoNModSwitcher.Core.Services;

public sealed class AppUpdateService
{
    public const string DefaultManifestUrl = "https://raw.githubusercontent.com/korv3xa/ron-mod-switcher/main/version.json";
    public const string DefaultFallbackDownloadUrl = "https://github.com/korv3xa/ron-mod-switcher/releases/latest";

    private readonly HttpClient _http;
    private readonly string _manifestUrl;

    public AppUpdateService(HttpClient? httpClient = null, string? manifestUrl = null)
    {
        _manifestUrl = string.IsNullOrWhiteSpace(manifestUrl) ? DefaultManifestUrl : manifestUrl.Trim();
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
    }

    public async Task<AppUpdateInfo> CheckForUpdateAsync(
        string currentVersion,
        string? uiLanguage,
        string? dismissedVersion,
        CancellationToken cancellationToken = default)
    {
        var normalizedCurrent = NormalizeVersionString(currentVersion);
        if (string.IsNullOrEmpty(normalizedCurrent))
            normalizedCurrent = "2.0.3";

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, _manifestUrl);
            req.Headers.UserAgent.Clear();
            req.Headers.UserAgent.Add(new ProductInfoHeaderValue("VosienModManager", "2.0.3"));

            using var resp = await _http.SendAsync(req, cancellationToken).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return FailedResult(normalizedCurrent);
            }

            var json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (root.ValueKind != JsonValueKind.Object)
                return FailedResult(normalizedCurrent);

            var rawLatest = root.TryGetProperty("latestVersion", out var lvEl) && lvEl.ValueKind == JsonValueKind.String
                ? lvEl.GetString()
                : null;
            var normalizedLatest = NormalizeVersionString(rawLatest);

            if (!TryParseSemVer(normalizedCurrent, out var curVer) ||
                !TryParseSemVer(normalizedLatest, out var latestVer))
            {
                return FailedResult(normalizedCurrent);
            }

            var releaseDate = root.TryGetProperty("releaseDate", out var rdEl) && rdEl.ValueKind == JsonValueKind.String
                ? rdEl.GetString() ?? string.Empty
                : string.Empty;

            var rawDownloadUrl = root.TryGetProperty("downloadUrl", out var duEl) && duEl.ValueKind == JsonValueKind.String
                ? duEl.GetString()
                : null;
            var safeDownloadUrl = ValidateDownloadUrl(rawDownloadUrl);

            var critical = root.TryGetProperty("critical", out var crEl) &&
                           (crEl.ValueKind == JsonValueKind.True || crEl.ValueKind == JsonValueKind.False) &&
                           crEl.GetBoolean();

            var changelog = ResolveChangelog(root, uiLanguage);
            bool updateAvailable = latestVer > curVer;

            var normalizedDismissed = NormalizeVersionString(dismissedVersion);
            bool isDismissed = updateAvailable &&
                               !string.IsNullOrEmpty(normalizedDismissed) &&
                               string.Equals(normalizedLatest, normalizedDismissed, StringComparison.OrdinalIgnoreCase);

            return new AppUpdateInfo
            {
                CheckStatus = updateAvailable ? AppUpdateCheckStatus.UpdateAvailable : AppUpdateCheckStatus.UpToDate,
                CurrentVersion = normalizedCurrent,
                LatestVersion = normalizedLatest,
                ReleaseDate = releaseDate,
                DownloadUrl = safeDownloadUrl,
                Changelog = changelog,
                Critical = critical,
                IsDismissed = isDismissed
            };
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine($"[AppUpdateService] Update check failed: {ex.Message}");
            return FailedResult(normalizedCurrent);
        }
    }

    public static bool TryParseSemVer(string? versionText, out Version version)
    {
        version = new Version(0, 0, 0);
        var clean = NormalizeVersionString(versionText);
        if (string.IsNullOrEmpty(clean))
            return false;

        var parts = clean.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || parts.Length > 4)
            return false;

        int[] nums = new int[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i], out nums[i]) || nums[i] < 0)
                return false;
        }

        version = parts.Length switch
        {
            2 => new Version(nums[0], nums[1], 0),
            3 => new Version(nums[0], nums[1], nums[2]),
            _ => new Version(nums[0], nums[1], nums[2], nums[3])
        };
        return true;
    }

    public static string NormalizeVersionString(string? versionText)
    {
        if (string.IsNullOrWhiteSpace(versionText))
            return string.Empty;

        var s = versionText.Trim();
        if (s.StartsWith('v') || s.StartsWith('V'))
            s = s[1..].Trim();

        int dashIdx = s.IndexOf('-');
        if (dashIdx >= 0) s = s[..dashIdx];

        int plusIdx = s.IndexOf('+');
        if (plusIdx >= 0) s = s[..plusIdx];

        return s.Trim();
    }

    public static string ValidateDownloadUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return DefaultFallbackDownloadUrl;

        if (Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) &&
            string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return uri.AbsoluteUri;
        }

        return DefaultFallbackDownloadUrl;
    }

    private static string ResolveChangelog(JsonElement root, string? uiLanguage)
    {
        if (!root.TryGetProperty("changelog", out var clEl) || clEl.ValueKind != JsonValueKind.Object)
            return string.Empty;

        if (!string.IsNullOrWhiteSpace(uiLanguage))
        {
            var lang = uiLanguage.Trim().ToLowerInvariant();
            if (clEl.TryGetProperty(lang, out var exactEl) && exactEl.ValueKind == JsonValueKind.String)
                return exactEl.GetString() ?? string.Empty;

            var dash = lang.IndexOf('-');
            if (dash > 0)
            {
                var shortLang = lang[..dash];
                if (clEl.TryGetProperty(shortLang, out var shortEl) && shortEl.ValueKind == JsonValueKind.String)
                    return shortEl.GetString() ?? string.Empty;
            }
        }

        if (clEl.TryGetProperty("en", out var enEl) && enEl.ValueKind == JsonValueKind.String)
            return enEl.GetString() ?? string.Empty;

        return string.Empty;
    }

    private static AppUpdateInfo FailedResult(string currentVersion) => new()
    {
        CheckStatus = AppUpdateCheckStatus.Failed,
        CurrentVersion = currentVersion,
        LatestVersion = currentVersion,
        DownloadUrl = DefaultFallbackDownloadUrl
    };
}
