using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace HealthMarket.Modules.Notifications;

internal sealed record FcmCredentials(
    [property: JsonPropertyName("project_id")] string ProjectId,
    [property: JsonPropertyName("client_email")] string ClientEmail,
    [property: JsonPropertyName("private_key")] string PrivateKey)
{
    public static bool TryParse(string json, out FcmCredentials? credentials)
    {
        credentials = null;
        if (string.IsNullOrWhiteSpace(json)) return false;
        try
        {
            credentials = JsonSerializer.Deserialize<FcmCredentials>(json);
            return credentials is { ProjectId.Length: > 0, ClientEmail.Length: > 0, PrivateKey.Length: > 0 };
        }
        catch (JsonException) { return false; }
    }
}

/// <summary>
/// OAuth 2.0 access token for FCM from the service account (Google "Using OAuth 2.0 for server to
/// server applications", HTTP/REST): RS256 JWT {iss, scope, aud, iat, exp ≤ 1h} exchanged at
/// https://oauth2.googleapis.com/token with grant_type urn:ietf:params:oauth:grant-type:jwt-bearer.
/// Cached until five minutes before expiry.
/// </summary>
internal sealed class FcmAccessTokens(IHttpClientFactory httpClients, IOptions<NotificationsOptions> options, TimeProvider clock)
{
    public const string HttpClientName = "google-oauth";
    private const string Scope = "https://www.googleapis.com/auth/firebase.messaging";
    private const string TokenUrl = "https://oauth2.googleapis.com/token";

    private readonly SemaphoreSlim _lock = new(1, 1);
    private (string Token, DateTimeOffset ExpiresAt)? _cached;

    public FcmCredentials Credentials => FcmCredentials.TryParse(options.Value.FcmServiceAccountJson, out var c)
        ? c! : throw new InvalidOperationException("FCM service account is not configured.");

    public async Task<string> GetAsync(CancellationToken ct)
    {
        if (_cached is { } c && c.ExpiresAt > clock.GetUtcNow().AddMinutes(5)) return c.Token;
        await _lock.WaitAsync(ct);
        try
        {
            if (_cached is { } again && again.ExpiresAt > clock.GetUtcNow().AddMinutes(5)) return again.Token;

            var creds = Credentials;
            using var rsa = RSA.Create();
            rsa.ImportFromPem(creds.PrivateKey);
            var now = clock.GetUtcNow();
            var assertion = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Issuer = creds.ClientEmail,
                Audience = TokenUrl,
                Claims = new Dictionary<string, object> { ["scope"] = Scope },
                IssuedAt = now.UtcDateTime,
                NotBefore = now.UtcDateTime,
                Expires = now.AddMinutes(55).UtcDateTime,
                SigningCredentials = new SigningCredentials(new RsaSecurityKey(rsa.ExportParameters(true)), SecurityAlgorithms.RsaSha256)
            });

            using var http = httpClients.CreateClient(HttpClientName);
            using var res = await http.PostAsync(TokenUrl, new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "urn:ietf:params:oauth:grant-type:jwt-bearer",
                ["assertion"] = assertion
            }), ct);
            if (!res.IsSuccessStatusCode)
                throw new HttpRequestException($"Google token exchange failed ({(int)res.StatusCode}): {await res.Content.ReadAsStringAsync(ct)}");
            var token = await res.Content.ReadFromJsonAsync<TokenResponse>(ct)
                ?? throw new HttpRequestException("Google token exchange returned no body.");
            _cached = (token.AccessToken, now.AddSeconds(token.ExpiresIn));
            return token.AccessToken;
        }
        finally { _lock.Release(); }
    }

    private sealed record TokenResponse(
        [property: JsonPropertyName("access_token")] string AccessToken,
        [property: JsonPropertyName("expires_in")] int ExpiresIn);
}

/// <summary>
/// FCM HTTP v1: POST https://fcm.googleapis.com/v1/projects/{project}/messages:send.
/// UNREGISTERED (HTTP 404) means the token is gone for good; 429/5xx are retried by the outbox.
/// </summary>
internal sealed class FcmPushSender(HttpClient http, FcmAccessTokens tokens, ILogger<FcmPushSender> log) : IPushSender
{
    public async Task<bool> SendAsync(string token, string title, string body, IReadOnlyDictionary<string, string> data, CancellationToken ct)
    {
        var project = tokens.Credentials.ProjectId;
        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://fcm.googleapis.com/v1/projects/{Uri.EscapeDataString(project)}/messages:send")
        {
            Content = JsonContent.Create(new { message = new { token, notification = new { title, body }, data } })
        };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", await tokens.GetAsync(ct));
        using var res = await http.SendAsync(request, ct);
        if (res.IsSuccessStatusCode) return true;

        var error = await res.Content.ReadAsStringAsync(ct);
        if (res.StatusCode == HttpStatusCode.NotFound || error.Contains("UNREGISTERED", StringComparison.Ordinal)) return false;
        if (res.StatusCode == HttpStatusCode.TooManyRequests || (int)res.StatusCode >= 500)
            throw new HttpRequestException($"FCM temporarily unavailable ({(int)res.StatusCode}).");
        // INVALID_ARGUMENT / SENDER_ID_MISMATCH / auth errors: a configuration or payload problem, not worth retrying.
        log.LogError("FCM rejected a message ({Status}): {Error}", (int)res.StatusCode, error[..Math.Min(error.Length, 500)]);
        return true;
    }
}
