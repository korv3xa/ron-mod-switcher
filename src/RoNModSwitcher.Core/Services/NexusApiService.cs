using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using RoNModSwitcher.Core.Models;

namespace RoNModSwitcher.Core.Services;

public interface ISecretProtector
{
    string Protect(string plaintext);
    string Unprotect(string protectedBase64);
}

public sealed class WindowsDpapiSecretProtector : ISecretProtector
{
    public string Protect(string plaintext)
    {
        if (string.IsNullOrEmpty(plaintext)) return string.Empty;
        var bytes = Encoding.UTF8.GetBytes(plaintext);
        var protectedBytes = ProtectedData.Protect(bytes, optionalEntropy: null, DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(protectedBytes);
    }

    public string Unprotect(string protectedBase64)
    {
        if (string.IsNullOrEmpty(protectedBase64)) return string.Empty;
        var protectedBytes = Convert.FromBase64String(protectedBase64);
        var bytes = ProtectedData.Unprotect(protectedBytes, optionalEntropy: null, DataProtectionScope.CurrentUser);
        return Encoding.UTF8.GetString(bytes);
    }
}

public sealed record NexusMd5Match(int ModId, int FileId, string? Version, string? FileName, DateTime? UploadedAtUtc);

public sealed record NexusModFileInfo(
    int FileId,
    string? Version,
    string? FileName,
    string? CategoryName,
    bool IsPrimary,
    DateTime? UploadedAtUtc);

public sealed record NexusApiResponse<T>(bool Success, string Code, string Message, T? Data);

public sealed class NexusApiService
{
    public const string BaseUrl = "https://api.nexusmods.com/v1/";

    private sealed class NexusAuthStoreModel
    {
        public string? EncryptedApiKey { get; set; }
        public string? UserName { get; set; }
        public bool IsValidated { get; set; }
        public bool IsPremium { get; set; }
        public int? DailyRemaining { get; set; }
        public int? HourlyRemaining { get; set; }
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly object _lock = new();
    private readonly HttpClient _http;
    private readonly ISecretProtector _protector;
    private readonly string _storageDir;
    private readonly string _authPath;
    private NexusAuthStoreModel _store;

    public NexusApiService(
        HttpClient? httpClient = null,
        ISecretProtector? secretProtector = null,
        string? storageDirOverride = null)
    {
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        if (_http.BaseAddress is null)
        {
            _http.BaseAddress = new Uri(BaseUrl, UriKind.Absolute);
        }

        _protector = secretProtector ?? new WindowsDpapiSecretProtector();
        _storageDir = string.IsNullOrWhiteSpace(storageDirOverride)
            ? ProfileService.ResolveDefaultStorageDir()
            : storageDirOverride;
        _authPath = Path.Combine(_storageDir, "nexus-auth.json");
        _store = LoadStore();
    }

    public NexusAccountStatus GetAccountStatus()
    {
        lock (_lock)
        {
            return new NexusAccountStatus
            {
                HasApiKey = !string.IsNullOrWhiteSpace(_store.EncryptedApiKey),
                IsValidated = _store.IsValidated,
                UserName = _store.UserName,
                IsPremium = _store.IsPremium,
                DailyRemaining = _store.DailyRemaining,
                HourlyRemaining = _store.HourlyRemaining
            };
        }
    }

    public OperationResult SaveApiKey(string rawApiKey)
    {
        var trimmed = (rawApiKey ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return OperationResult.Fail("API_KEY_EMPTY", "Nexus API key cannot be empty.");
        }

        try
        {
            var encrypted = _protector.Protect(trimmed);
            lock (_lock)
            {
                _store.EncryptedApiKey = encrypted;
                _store.IsValidated = false;
                _store.UserName = null;
                _store.IsPremium = false;
                SaveStoreLocked();
            }
            return OperationResult.Ok("API_KEY_SAVED", "Nexus API key saved securely.");
        }
        catch (Exception ex)
        {
            return OperationResult.Fail("API_KEY_SAVE_FAILED", ex.Message);
        }
    }

    public OperationResult ClearApiKey()
    {
        lock (_lock)
        {
            _store = new NexusAuthStoreModel();
            try
            {
                if (File.Exists(_authPath)) File.Delete(_authPath);
            }
            catch { }
        }
        return OperationResult.Ok("API_KEY_CLEARED", "Nexus API key removed.");
    }

    public async Task<OperationResult> ValidateKeyAsync(CancellationToken ct = default)
    {
        var apiKey = GetPlainApiKey();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return OperationResult.Fail("NO_API_KEY", "Save a Nexus Mods API key first.");
        }

        var resp = await SendJsonAsync("users/validate.json", apiKey, ct).ConfigureAwait(false);
        if (!resp.Success || resp.Data is null)
        {
            lock (_lock)
            {
                _store.IsValidated = false;
                SaveStoreLocked();
            }
            return OperationResult.Fail(resp.Code, resp.Message);
        }

        using (resp.Data)
        {
            var root = resp.Data.RootElement;
            var name = root.TryGetProperty("name", out var nEl) ? nEl.GetString() : null;
            bool isPremium = root.TryGetProperty("is_premium", out var pEl) && pEl.ValueKind == JsonValueKind.True;

            lock (_lock)
            {
                _store.IsValidated = true;
                _store.UserName = name;
                _store.IsPremium = isPremium;
                SaveStoreLocked();
            }

            return OperationResult.Ok(
                "NEXUS_KEY_VALIDATED",
                $"Connected as {name ?? "Nexus User"} ({(isPremium ? "Premium" : "Free")}).",
                data: GetAccountStatus());
        }
    }

    public async Task<NexusApiResponse<IReadOnlyList<NexusMd5Match>>> SearchByMd5Async(string md5Hex, CancellationToken ct = default)
    {
        var apiKey = GetPlainApiKey();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return new NexusApiResponse<IReadOnlyList<NexusMd5Match>>(false, "NO_API_KEY", "Nexus API key is required.", null);
        }

        var resp = await SendJsonAsync($"games/{NxmProtocolService.TargetGameDomain}/mods/md5_search/{md5Hex.Trim().ToLowerInvariant()}.json", apiKey, ct).ConfigureAwait(false);
        if (!resp.Success || resp.Data is null)
        {
            return new NexusApiResponse<IReadOnlyList<NexusMd5Match>>(false, resp.Code, resp.Message, null);
        }

        using (resp.Data)
        {
            var matches = new List<NexusMd5Match>();
            if (resp.Data.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in resp.Data.RootElement.EnumerateArray())
                {
                    int modId = 0;
                    if (item.TryGetProperty("mod", out var modEl) && modEl.TryGetProperty("mod_id", out var mIdEl))
                    {
                        modId = mIdEl.GetInt32();
                    }
                    int fileId = 0;
                    string? version = null;
                    string? fileName = null;
                    DateTime? uploadedAt = null;
                    if (item.TryGetProperty("file_details", out var fdEl))
                    {
                        if (fdEl.TryGetProperty("file_id", out var fIdEl)) fileId = fIdEl.GetInt32();
                        if (fdEl.TryGetProperty("version", out var vEl)) version = vEl.GetString();
                        if (fdEl.TryGetProperty("file_name", out var fnEl)) fileName = fnEl.GetString();
                        if (fdEl.TryGetProperty("uploaded_timestamp", out var tsEl) && tsEl.TryGetInt64(out var ts))
                        {
                            uploadedAt = DateTimeOffset.FromUnixTimeSeconds(ts).UtcDateTime;
                        }
                    }

                    if (modId > 0)
                    {
                        matches.Add(new NexusMd5Match(modId, fileId, version, fileName, uploadedAt));
                    }
                }
            }
            return new NexusApiResponse<IReadOnlyList<NexusMd5Match>>(true, "OK", "OK", matches);
        }
    }

    public async Task<NexusApiResponse<IReadOnlyList<NexusModFileInfo>>> GetModFilesAsync(int modId, CancellationToken ct = default)
    {
        var apiKey = GetPlainApiKey();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return new NexusApiResponse<IReadOnlyList<NexusModFileInfo>>(false, "NO_API_KEY", "Nexus API key is required.", null);
        }

        var resp = await SendJsonAsync($"games/{NxmProtocolService.TargetGameDomain}/mods/{modId}/files.json?category=main,update", apiKey, ct).ConfigureAwait(false);
        if (!resp.Success || resp.Data is null)
        {
            return new NexusApiResponse<IReadOnlyList<NexusModFileInfo>>(false, resp.Code, resp.Message, null);
        }

        using (resp.Data)
        {
            var files = new List<NexusModFileInfo>();
            if (resp.Data.RootElement.TryGetProperty("files", out var filesEl) && filesEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var f in filesEl.EnumerateArray())
                {
                    int fileId = f.TryGetProperty("file_id", out var idEl) ? idEl.GetInt32() : 0;
                    if (fileId <= 0) continue;

                    string? version = f.TryGetProperty("version", out var vEl) ? vEl.GetString() : null;
                    string? fileName = f.TryGetProperty("file_name", out var fnEl) ? fnEl.GetString() : null;
                    string? catName = f.TryGetProperty("category_name", out var cnEl) ? cnEl.GetString() : null;
                    bool isPrimary = f.TryGetProperty("is_primary", out var ipEl) && ipEl.ValueKind == JsonValueKind.True;
                    DateTime? uploadedAt = null;
                    if (f.TryGetProperty("uploaded_timestamp", out var tsEl) && tsEl.TryGetInt64(out var ts))
                    {
                        uploadedAt = DateTimeOffset.FromUnixTimeSeconds(ts).UtcDateTime;
                    }

                    files.Add(new NexusModFileInfo(fileId, version, fileName, catName, isPrimary, uploadedAt));
                }
            }
            return new NexusApiResponse<IReadOnlyList<NexusModFileInfo>>(true, "OK", "OK", files);
        }
    }

    public async Task<NexusApiResponse<IReadOnlyList<string>>> GetDownloadLinksAsync(
        int modId,
        int fileId,
        string? nxmKey = null,
        long? nxmExpires = null,
        CancellationToken ct = default)
    {
        var apiKey = GetPlainApiKey();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return new NexusApiResponse<IReadOnlyList<string>>(false, "NO_API_KEY", "Nexus API key is required.", null);
        }

        var path = $"games/{NxmProtocolService.TargetGameDomain}/mods/{modId}/files/{fileId}/download_link.json";
        if (!string.IsNullOrWhiteSpace(nxmKey) && nxmExpires.HasValue)
        {
            path += $"?key={Uri.EscapeDataString(nxmKey)}&expires={nxmExpires.Value}";
        }

        var resp = await SendJsonAsync(path, apiKey, ct).ConfigureAwait(false);
        if (!resp.Success || resp.Data is null)
        {
            return new NexusApiResponse<IReadOnlyList<string>>(false, resp.Code, resp.Message, null);
        }

        using (resp.Data)
        {
            var urls = new List<string>();
            if (resp.Data.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in resp.Data.RootElement.EnumerateArray())
                {
                    if (item.TryGetProperty("URI", out var uriEl) && uriEl.ValueKind == JsonValueKind.String)
                    {
                        var u = uriEl.GetString();
                        if (!string.IsNullOrWhiteSpace(u)) urls.Add(u);
                    }
                }
            }
            return new NexusApiResponse<IReadOnlyList<string>>(true, "OK", "OK", urls);
        }
    }

    private async Task<NexusApiResponse<JsonDocument>> SendJsonAsync(string relativeUrl, string apiKey, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, relativeUrl);
            req.Headers.Add("apikey", apiKey);
            req.Headers.Add("Application-Name", "RoNModSwitcher");
            req.Headers.Add("Application-Version", "1.1.0");
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            UpdateRateLimits(resp);

            if (resp.StatusCode == HttpStatusCode.Unauthorized || resp.StatusCode == HttpStatusCode.Forbidden)
            {
                return new NexusApiResponse<JsonDocument>(false, "NEXUS_AUTH_FAILED", "Invalid or unauthorized Nexus API key.", null);
            }
            if (resp.StatusCode == (HttpStatusCode)429)
            {
                return new NexusApiResponse<JsonDocument>(false, "NEXUS_RATE_LIMITED", "Nexus API rate limit reached. Please try again later.", null);
            }
            if (resp.StatusCode == HttpStatusCode.NotFound)
            {
                return new NexusApiResponse<JsonDocument>(false, "NEXUS_NOT_FOUND", "Mod or file not found on Nexus Mods.", null);
            }
            if ((int)resp.StatusCode >= 500)
            {
                return new NexusApiResponse<JsonDocument>(false, "NEXUS_SERVER_ERROR", $"Nexus Mods server error ({(int)resp.StatusCode}).", null);
            }
            if (!resp.IsSuccessStatusCode)
            {
                return new NexusApiResponse<JsonDocument>(false, "NEXUS_HTTP_ERROR", $"Nexus API error ({(int)resp.StatusCode}).", null);
            }

            var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var doc = JsonDocument.Parse(body);
            return new NexusApiResponse<JsonDocument>(true, "OK", "OK", doc);
        }
        catch (OperationCanceledException)
        {
            return new NexusApiResponse<JsonDocument>(false, "CANCELLED", "Request cancelled.", null);
        }
        catch (Exception ex)
        {
            return new NexusApiResponse<JsonDocument>(false, "NEXUS_NETWORK_ERROR", ex.Message, null);
        }
    }

    private void UpdateRateLimits(HttpResponseMessage resp)
    {
        int? daily = TryReadIntHeader(resp, "x-rl-daily-remaining");
        int? hourly = TryReadIntHeader(resp, "x-rl-hourly-remaining");

        if (daily.HasValue || hourly.HasValue)
        {
            lock (_lock)
            {
                if (daily.HasValue) _store.DailyRemaining = daily;
                if (hourly.HasValue) _store.HourlyRemaining = hourly;
                SaveStoreLocked();
            }
        }
    }

    private static int? TryReadIntHeader(HttpResponseMessage resp, string name)
    {
        if (resp.Headers.TryGetValues(name, out var vals))
        {
            var first = vals.FirstOrDefault();
            if (int.TryParse(first, out int n)) return n;
        }
        return null;
    }

    private string? GetPlainApiKey()
    {
        lock (_lock)
        {
            if (string.IsNullOrWhiteSpace(_store.EncryptedApiKey)) return null;
            try
            {
                return _protector.Unprotect(_store.EncryptedApiKey);
            }
            catch
            {
                return null;
            }
        }
    }

    private NexusAuthStoreModel LoadStore()
    {
        try
        {
            if (File.Exists(_authPath))
            {
                var json = File.ReadAllText(_authPath);
                return JsonSerializer.Deserialize<NexusAuthStoreModel>(json, JsonOptions) ?? new NexusAuthStoreModel();
            }
        }
        catch { }
        return new NexusAuthStoreModel();
    }

    private void SaveStoreLocked()
    {
        Directory.CreateDirectory(_storageDir);
        var json = JsonSerializer.Serialize(_store, JsonOptions);
        var tmp = _authPath + ".tmp";
        File.WriteAllText(tmp, json);
        File.Move(tmp, _authPath, overwrite: true);
    }
}
