using System.Net;
using System.Text;
using RoNModSwitcher.Core.Services;

namespace RoNModSwitcher.Tests;

public sealed class NexusOAuthPkceTests : IDisposable
{
    private readonly string _tempRoot;

    public NexusOAuthPkceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "VMM_OAuthPkce_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, recursive: true); } catch { }
    }

    private sealed class StubProtector : ISecretProtector
    {
        public string Protect(string plaintext) => "ENC:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(plaintext));
        public string Unprotect(string protectedBase64)
            => Encoding.UTF8.GetString(Convert.FromBase64String(protectedBase64.Replace("ENC:", string.Empty)));
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;
        public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) => _responder = responder;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(_responder(request));
    }

    [Fact]
    public void ComputeS256Challenge_MatchesRfc7636TestVector()
    {
        // RFC 7636 Appendix B test vector
        const string verifier = "dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk";
        const string expected = "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM";
        Assert.Equal(expected, NexusOAuthPkceHelper.ComputeS256Challenge(verifier));
    }

    [Fact]
    public void BuildAuthorizeUrl_And_ParseCallbackQuery_EnforcePkceAndState()
    {
        var pkce = NexusOAuthPkceHelper.CreatePkcePair();
        Assert.True(pkce.CodeVerifier.Length >= 43);
        Assert.Equal(NexusOAuthPkceHelper.ComputeS256Challenge(pkce.CodeVerifier), pkce.CodeChallenge);

        var url = NexusOAuthPkceHelper.BuildAuthorizeUrl(
            "vosien-mod-manager",
            NexusOAuthPkceHelper.DefaultRedirectUri,
            pkce.CodeChallenge,
            pkce.State);

        Assert.StartsWith(NexusOAuthPkceHelper.AuthorizeEndpoint + "?", url, StringComparison.Ordinal);
        Assert.Contains("response_type=code", url);
        Assert.Contains("code_challenge_method=S256", url);
        Assert.Contains($"code_challenge={Uri.EscapeDataString(pkce.CodeChallenge)}", url);
        Assert.Contains($"state={Uri.EscapeDataString(pkce.State)}", url);

        // Valid callback
        var okCb = NexusOAuthPkceHelper.ParseCallbackQuery(
            new Uri($"{NexusOAuthPkceHelper.DefaultRedirectUri}?code=abc123&state={Uri.EscapeDataString(pkce.State)}"),
            pkce.State);
        Assert.True(okCb.Success);
        Assert.Equal("abc123", okCb.Code);

        // Mismatched state must be rejected
        var badState = NexusOAuthPkceHelper.ParseCallbackQuery(
            new Uri($"{NexusOAuthPkceHelper.DefaultRedirectUri}?code=abc123&state=tampered"),
            pkce.State);
        Assert.False(badState.Success);
        Assert.Equal("invalid_state", badState.Error);
    }

    [Fact]
    public async Task ExchangeAuthorizationCode_And_AutoRefreshOn401_UseBearerHeader()
    {
        int validateCalls = 0;
        var handler = new StubHandler(req =>
        {
            if (req.RequestUri!.ToString() == NexusOAuthPkceHelper.TokenEndpoint)
            {
                var form = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                if (form.Contains("grant_type=authorization_code"))
                {
                    Assert.Contains("code=auth_code_1", form);
                    Assert.Contains("code_verifier=my_verifier_123", form);
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("""{"access_token":"tok_v1","refresh_token":"ref_v1","expires_in":3600}""", Encoding.UTF8, "application/json")
                    };
                }
                if (form.Contains("grant_type=refresh_token"))
                {
                    Assert.Contains("refresh_token=ref_v1", form);
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("""{"access_token":"tok_v2","refresh_token":"ref_v2","expires_in":3600}""", Encoding.UTF8, "application/json")
                    };
                }
            }

            if (req.RequestUri!.AbsolutePath.EndsWith("users/validate.json", StringComparison.OrdinalIgnoreCase))
            {
                validateCalls++;
                Assert.False(req.Headers.Contains("apikey"));
                Assert.Equal("Bearer", req.Headers.Authorization?.Scheme);

                if (req.Headers.Authorization?.Parameter == "tok_v1")
                {
                    return new HttpResponseMessage(HttpStatusCode.Unauthorized);
                }
                if (req.Headers.Authorization?.Parameter == "tok_v2")
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("""{"name":"korvexa0","is_premium":false}""", Encoding.UTF8, "application/json")
                    };
                }
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var svc = new NexusApiService(new HttpClient(handler), new StubProtector(), _tempRoot);
        var ex = await svc.ExchangeAuthorizationCodeAsync("auth_code_1", "my_verifier_123");
        Assert.True(ex.Success);
        Assert.True(svc.GetAccountStatus().IsAuthenticated);

        // ValidateAccountAsync should hit 401 with tok_v1, auto-refresh to tok_v2, and succeed
        var val = await svc.ValidateAccountAsync();
        Assert.True(val.Success);
        Assert.Equal(2, validateCalls);
        Assert.Equal("korvexa0", svc.GetAccountStatus().UserName);

        // DisconnectAccount removes tokens
        var disc = svc.DisconnectAccount();
        Assert.True(disc.Success);
        Assert.False(svc.GetAccountStatus().IsAuthenticated);
    }
}
