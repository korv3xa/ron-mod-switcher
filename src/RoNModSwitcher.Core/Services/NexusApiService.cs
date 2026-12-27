using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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
        public string? EncryptedAccessToken { get; set; }
        public string? EncryptedRefreshToken { get; set; }
        public DateTime? AccessTokenExpiresAtUtc { get; set; }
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
    private readonly string _clientId;
    private readonly string _redirectUri;
    private NexusAuthStoreModel _store;

    public NexusApiService(
        HttpClient? httpClient = null,
        ISecretProtector? secretProtector = null,
        string? storageDirOverride = null,
        string? oauthClientIdOverride = null,
        string? oauthRedirectUriOverride = null)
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
        _clientId = NexusOAuthPkceHelper.ResolveClientId(oauthClientIdOverride);
        _redirectUri = string.IsNullOrWhiteSpace(oauthRedirectUriOverride)
            ? NexusOAuthPkceHelper.DefaultRedirectUri
            : oauthRedirectUriOverride.Trim();
        _store = LoadStore();
    }

    public string ClientId => _clientId;
    public string RedirectUri => _redirectUri;

    public NexusAccountStatus GetAccountStatus()
    {
        lock (_lock)
        {
            return new NexusAccountStatus
            {
                IsAuthenticated = !string.IsNullOrWhiteSpace(_store.EncryptedAccessToken),
                IsValidated = _store.IsValidated,
                UserName = _store.UserName,
                IsPremium = _store.IsPremium,
                DailyRemaining = _store.DailyRemaining,
                HourlyRemaining = _store.HourlyRemaining,
                TokenExpiresAtUtc = _store.AccessTokenExpiresAtUtc
            };
        }
    }

    public OperationResult SaveOAuthTokens(string accessToken, string? refreshToken = null, DateTime? expiresAtUtc = null)
    {
        var trimmed = (accessToken ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return OperationResult.Fail("OAUTH_TOKEN_EMPTY", "OAuth access token cannot be empty.");
        }

        try
        {
            var encAccess = _protector.Protect(trimmed);
            var encRefresh = !string.IsNullOrWhiteSpace(refreshToken)
                ? _protector.Protect(refreshToken.Trim())
                : null;

            lock (_lock)
            {
                _store.EncryptedAccessToken = encAccess;
                if (encRefresh is not null)
                {
                    _store.EncryptedRefreshToken = encRefresh;
                }
                _store.AccessTokenExpiresAtUtc = expiresAtUtc;
                _store.IsValidated = false;
                SaveStoreLocked();
            }

            return OperationResult.Ok("OAUTH_TOKENS_SAVED", "Nexus Mods OAuth session saved securely.");
        }
        catch (Exception ex)
        {
            return OperationResult.Fail("OAUTH_TOKEN_SAVE_FAILED", ex.Message);
        }
    }

    public OperationResult DisconnectAccount()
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
        return OperationResult.Ok("NEXUS_DISCONNECTED", "Signed out of Nexus Mods.");
    }

    /// <summary>
    /// Runs the full OAuth 2.0 + PKCE browser sign-in flow using a temporary local loopback listener.
    /// </summary>
    public async Task<OperationResult> StartOAuthLoginAsync(
        Action<string>? openBrowserAction = null,
        TimeSpan? timeout = null,
        CancellationToken ct = default)
    {
        var pkce = NexusOAuthPkceHelper.CreatePkcePair();
        var authUrl = NexusOAuthPkceHelper.BuildAuthorizeUrl(
            _clientId,
            _redirectUri,
            pkce.CodeChallenge,
            pkce.State);

        var listenerPrefix = _redirectUri.EndsWith('/') ? _redirectUri : _redirectUri + "/";
        using var listener = new HttpListener();
        try
        {
            listener.Prefixes.Add(listenerPrefix);
            listener.Start();
        }
        catch (Exception ex)
        {
            return OperationResult.Fail(
                "OAUTH_LISTENER_FAILED",
                $"Could not start local OAuth callback listener on {listenerPrefix}: {ex.Message}");
        }

        try
        {
            if (openBrowserAction is not null)
            {
                openBrowserAction(authUrl);
            }
            else
            {
                Process.Start(new ProcessStartInfo(authUrl) { UseShellExecute = true });
            }
        }
        catch (Exception ex)
        {
            return OperationResult.Fail("OAUTH_BROWSER_FAILED", $"Could not open browser for Nexus Mods sign-in: {ex.Message}");
        }

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linkedCts.CancelAfter(timeout ?? TimeSpan.FromMinutes(3));

        HttpListenerContext context;
        try
        {
            context = await listener.GetContextAsync().WaitAsync(linkedCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return OperationResult.Fail("OAUTH_TIMEOUT", "Nexus Mods sign-in timed out or was cancelled.");
        }
        catch (Exception ex)
        {
            return OperationResult.Fail("OAUTH_CALLBACK_FAILED", ex.Message);
        }

        var callbackUri = context.Request.Url ?? new Uri(_redirectUri);
        var parsed = NexusOAuthPkceHelper.ParseCallbackQuery(callbackUri, pkce.State);

        await WriteCallbackHtmlAsync(context.Response, parsed.Success, parsed.ErrorDescription ?? parsed.Error).ConfigureAwait(false);

        if (!parsed.Success || string.IsNullOrWhiteSpace(parsed.Code))
        {
            return OperationResult.Fail(
                "OAUTH_AUTHORIZATION_FAILED",
                parsed.ErrorDescription ?? parsed.Error ?? "Nexus Mods authorization was declined or failed.");
        }

        var exchange = await ExchangeAuthorizationCodeAsync(parsed.Code, pkce.CodeVerifier, _redirectUri, _clientId, ct).ConfigureAwait(false);
        if (!exchange.Success)
        {
            return exchange;
        }

        return await ValidateAccountAsync(ct).ConfigureAwait(false);
    }

    public async Task<OperationResult> ExchangeAuthorizationCodeAsync(
        string authorizationCode,
        string codeVerifier,
        string? redirectUri = null,
        string? clientId = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(authorizationCode) || string.IsNullOrWhiteSpace(codeVerifier))
        {
            return OperationResult.Fail("OAUTH_EXCHANGE_INVALID", "Authorization code and PKCE code_verifier are required.");
        }

        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = string.IsNullOrWhiteSpace(clientId) ? _clientId : clientId,
            ["code"] = authorizationCode.Trim(),
            ["redirect_uri"] = string.IsNullOrWhiteSpace(redirectUri) ? _redirectUri : redirectUri,
            ["code_verifier"] = codeVerifier.Trim()
        };

        return await RequestOAuthTokenAsync(form, ct).ConfigureAwait(false);
    }

    public async Task<OperationResult> RefreshAccessTokenAsync(string? clientId = null, CancellationToken ct = default)
    {
        var refreshToken = GetPlainRefreshToken();
        if (string.IsNullOrWhiteSpace(refreshToken))
        {
            return OperationResult.Fail("OAUTH_NO_REFRESH_TOKEN", "No Nexus Mods refresh token available. Please sign in again.");
        }

        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = string.IsNullOrWhiteSpace(clientId) ? _clientId : clientId,
            ["refresh_token"] = refreshToken
        };

        return await RequestOAuthTokenAsync(form, ct).ConfigureAwait(false);
    }

    private async Task<OperationResult> RequestOAuthTokenAsync(Dictionary<string, string> formFields, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, NexusOAuthPkceHelper.TokenEndpoint)
            {
                Content = new FormUrlEncodedContent(formFields)
            };
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            req.Headers.Add("Application-Name", "VosienModManager");
            req.Headers.Add("Application-Version", "2.0.3");

            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

            if (!resp.IsSuccessStatusCode)
            {
                var detail = ExtractOAuthError(body) ?? $"Token endpoint returned HTTP {(int)resp.StatusCode}.";
                return OperationResult.Fail("OAUTH_TOKEN_EXCHANGE_FAILED", detail);
            }

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var accessToken = root.TryGetProperty("access_token", out var atEl) ? atEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(accessToken))
            {
                return OperationResult.Fail("OAUTH_TOKEN_MISSING", "OAuth token response did not contain an access_token.");
            }

            var refreshToken = root.TryGetProperty("refresh_token", out var rtEl) ? rtEl.GetString() : null;
            DateTime? expiresAtUtc = null;
            if (root.TryGetProperty("expires_in", out var expEl) && expEl.TryGetInt64(out var expSec) && expSec > 0)
            {
                expiresAtUtc = DateTime.UtcNow.AddSeconds(expSec);
            }

            return SaveOAuthTokens(accessToken, refreshToken, expiresAtUtc);
        }
        catch (OperationCanceledException)
        {
            return OperationResult.Fail("CANCELLED", "OAuth token request cancelled.");
        }
        catch (Exception ex)
        {
            return OperationResult.Fail("OAUTH_NETWORK_ERROR", ex.Message);
        }
    }

    public async Task<OperationResult> ValidateAccountAsync(CancellationToken ct = default)
    {
        var token = await GetValidAccessTokenAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(token))
        {
            return OperationResult.Fail("NEXUS_NOT_SIGNED_IN", "Sign in with Nexus Mods (OAuth 2.0) first.");
        }

        var resp = await SendJsonAsync("users/validate.json", ct).ConfigureAwait(false);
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
                "NEXUS_ACCOUNT_VALIDATED",
                $"Connected as {name ?? "Nexus User"} ({(isPremium ? "Premium" : "Free")}).",
                data: GetAccountStatus());
        }
    }

    public async Task<NexusApiResponse<IReadOnlyList<NexusMd5Match>>> SearchByMd5Async(string md5Hex, CancellationToken ct = default)
    {
        var resp = await SendJsonAsync($"games/{NxmProtocolService.TargetGameDomain}/mods/md5_search/{md5Hex.Trim().ToLowerInvariant()}.json", ct).ConfigureAwait(false);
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
        var resp = await SendJsonAsync($"games/{NxmProtocolService.TargetGameDomain}/mods/{modId}/files.json?category=main,update", ct).ConfigureAwait(false);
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
        var path = $"games/{NxmProtocolService.TargetGameDomain}/mods/{modId}/files/{fileId}/download_link.json";
        if (!string.IsNullOrWhiteSpace(nxmKey) && nxmExpires.HasValue)
        {
            path += $"?key={Uri.EscapeDataString(nxmKey)}&expires={nxmExpires.Value}";
        }

        var resp = await SendJsonAsync(path, ct).ConfigureAwait(false);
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
                        if (!string.IsNullOrWhiteSpace(u) &&
                            Uri.TryCreate(u, UriKind.Absolute, out var parsedUri) &&
                            parsedUri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                        {
                            urls.Add(u);
                        }
                    }
                }
            }
            return new NexusApiResponse<IReadOnlyList<string>>(true, "OK", "OK", urls);
        }
    }

    private async Task<NexusApiResponse<JsonDocument>> SendJsonAsync(string relativeUrl, CancellationToken ct, bool allowRefreshRetry = true)
    {
        var accessToken = await GetValidAccessTokenAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            return new NexusApiResponse<JsonDocument>(false, "NEXUS_NOT_SIGNED_IN", "Sign in with Nexus Mods (OAuth 2.0) first.", null);
        }

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, relativeUrl);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            req.Headers.Add("Application-Name", "VosienModManager");
            req.Headers.Add("Application-Version", "2.0.3");
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            UpdateRateLimits(resp);

            if (resp.StatusCode == HttpStatusCode.Unauthorized && allowRefreshRetry && !string.IsNullOrWhiteSpace(GetPlainRefreshToken()))
            {
                var refreshed = await RefreshAccessTokenAsync(ct: ct).ConfigureAwait(false);
                if (refreshed.Success)
                {
                    return await SendJsonAsync(relativeUrl, ct, allowRefreshRetry: false).ConfigureAwait(false);
                }
            }

            if (resp.StatusCode == HttpStatusCode.Unauthorized || resp.StatusCode == HttpStatusCode.Forbidden)
            {
                return new NexusApiResponse<JsonDocument>(false, "NEXUS_AUTH_FAILED", "Nexus Mods OAuth session expired or unauthorized. Please sign in again.", null);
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

    private async Task<string?> GetValidAccessTokenAsync(CancellationToken ct)
    {
        DateTime? expiresAt;
        string? access;
        string? refresh;
        lock (_lock)
        {
            expiresAt = _store.AccessTokenExpiresAtUtc;
            access = DecryptLocked(_store.EncryptedAccessToken);
            refresh = DecryptLocked(_store.EncryptedRefreshToken);
        }

        if (string.IsNullOrWhiteSpace(access)) return null;

        if (expiresAt.HasValue && expiresAt.Value <= DateTime.UtcNow.AddMinutes(2) && !string.IsNullOrWhiteSpace(refresh))
        {
            var refreshed = await RefreshAccessTokenAsync(ct: ct).ConfigureAwait(false);
            if (refreshed.Success)
            {
                lock (_lock)
                {
                    return DecryptLocked(_store.EncryptedAccessToken);
                }
            }
        }

        return access;
    }

    private static async Task WriteCallbackHtmlAsync(HttpListenerResponse response, bool success, string? error)
    {
        try
        {
            var title = success ? "Signed in to Vosien Mod Manager" : "Nexus Mods Sign-In Failed";
            var msg = success
                ? "Authentication succeeded. You can close this browser tab and return to Vosien Mod Manager."
                : $"Authentication could not be completed ({WebUtility.HtmlEncode(error ?? "unknown_error")}). You can close this tab and try again.";
            var html = $"<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>{title}</title>" +
                       "<style>body{background:#151314;color:#f2efea;font-family:Segoe UI,sans-serif;display:flex;align-items:center;justify-content:center;height:100vh;margin:0;}" +
                       ".card{background:#1e1b1c;border:1px solid #b08666;border-radius:10px;padding:28px 32px;max-width:460px;text-align:center;}" +
                       "h1{font-size:18px;margin:0 0 10px;color:#e08a4c;}p{font-size:14px;color:#c9c2bc;margin:0;line-height:1.5;}</style></head>" +
                       $"<body><div class=\"card\"><h1>{title}</h1><p>{msg}</p></div></body></html>";
            var bytes = Encoding.UTF8.GetBytes(html);
            response.StatusCode = success ? 200 : 400;
            response.ContentType = "text/html; charset=utf-8";
            response.ContentLength64 = bytes.Length;
            await response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
            response.OutputStream.Close();
        }
        catch { }
    }

    private static string? ExtractOAuthError(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.TryGetProperty("error_description", out var dEl) && dEl.ValueKind == JsonValueKind.String)
                return dEl.GetString();
            if (root.TryGetProperty("error", out var eEl) && eEl.ValueKind == JsonValueKind.String)
                return eEl.GetString();
        }
        catch { }
        return null;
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

    private string? GetPlainRefreshToken()
    {
        lock (_lock)
        {
            return DecryptLocked(_store.EncryptedRefreshToken);
        }
    }

    private string? DecryptLocked(string? encrypted)
    {
        if (string.IsNullOrWhiteSpace(encrypted)) return null;
        try
        {
            return _protector.Unprotect(encrypted);
        }
        catch
        {
            return null;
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
