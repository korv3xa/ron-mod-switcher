using System.Security.Cryptography;
using System.Text;

namespace RoNModSwitcher.Core.Services;

public sealed record PkceParameters(string CodeVerifier, string CodeChallenge, string State);

public sealed record OAuthCallbackResult(bool Success, string? Code, string? Error, string? ErrorDescription);

/// <summary>
/// Implements RFC 7636 (OAuth 2.0 PKCE with S256) and RFC 8252 loopback redirect helpers
/// for Nexus Mods authentication (https://modding.wiki/en/api/oauth2-guide).
/// </summary>
public static class NexusOAuthPkceHelper
{
    public const string AuthorizeEndpoint = "https://users.nexusmods.com/oauth/authorize";
    public const string TokenEndpoint = "https://users.nexusmods.com/oauth/token";
    public const string DefaultClientId = "vosien-mod-manager";
    public const string DefaultRedirectUri = "http://127.0.0.1:47821/oauth/callback";
    public const string DefaultScope = "openid profile email";

    public static string ResolveClientId(string? overrideClientId = null)
    {
        if (!string.IsNullOrWhiteSpace(overrideClientId))
        {
            return overrideClientId.Trim();
        }

        var env = Environment.GetEnvironmentVariable("VOSIEN_NEXUS_CLIENT_ID");
        return !string.IsNullOrWhiteSpace(env) ? env.Trim() : DefaultClientId;
    }

    public static PkceParameters CreatePkcePair()
    {
        var verifierBytes = RandomNumberGenerator.GetBytes(32);
        var stateBytes = RandomNumberGenerator.GetBytes(24);
        var verifier = Base64UrlEncode(verifierBytes);
        var challenge = ComputeS256Challenge(verifier);
        var state = Base64UrlEncode(stateBytes);
        return new PkceParameters(verifier, challenge, state);
    }

    public static string ComputeS256Challenge(string codeVerifier)
    {
        var hash = SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier));
        return Base64UrlEncode(hash);
    }

    public static string Base64UrlEncode(byte[] bytes)
    {
        return Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    public static string BuildAuthorizeUrl(
        string clientId,
        string redirectUri,
        string codeChallenge,
        string state,
        string scope = DefaultScope)
    {
        var query = string.Join("&", new[]
        {
            "response_type=code",
            $"client_id={Uri.EscapeDataString(clientId)}",
            $"redirect_uri={Uri.EscapeDataString(redirectUri)}",
            $"scope={Uri.EscapeDataString(scope)}",
            $"state={Uri.EscapeDataString(state)}",
            $"code_challenge={Uri.EscapeDataString(codeChallenge)}",
            "code_challenge_method=S256"
        });
        return $"{AuthorizeEndpoint}?{query}";
    }

    public static OAuthCallbackResult ParseCallbackQuery(Uri callbackUri, string expectedState)
    {
        var queryParams = ParseQueryString(callbackUri.Query);

        if (queryParams.TryGetValue("error", out var err) && !string.IsNullOrWhiteSpace(err))
        {
            queryParams.TryGetValue("error_description", out var desc);
            return new OAuthCallbackResult(false, null, err, desc);
        }

        if (!queryParams.TryGetValue("state", out var state) ||
            !CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(state ?? string.Empty),
                Encoding.UTF8.GetBytes(expectedState ?? string.Empty)))
        {
            return new OAuthCallbackResult(false, null, "invalid_state", "OAuth state verification failed.");
        }

        if (!queryParams.TryGetValue("code", out var code) || string.IsNullOrWhiteSpace(code))
        {
            return new OAuthCallbackResult(false, null, "missing_code", "Authorization code was not returned.");
        }

        return new OAuthCallbackResult(true, code, null, null);
    }

    private static Dictionary<string, string> ParseQueryString(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(query)) return result;

        var trimmed = query.StartsWith('?') ? query[1..] : query;
        foreach (var pair in trimmed.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var idx = pair.IndexOf('=');
            if (idx < 0)
            {
                result[Uri.UnescapeDataString(pair.Replace('+', ' '))] = string.Empty;
            }
            else
            {
                var k = Uri.UnescapeDataString(pair[..idx].Replace('+', ' '));
                var v = Uri.UnescapeDataString(pair[(idx + 1)..].Replace('+', ' '));
                result[k] = v;
            }
        }
        return result;
    }
}
