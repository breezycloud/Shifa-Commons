using System.Net.Http.Headers;
using Dapper;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.BuildingBlocks.Security;
using Microsoft.Extensions.Options;

namespace HealthMarket.Modules.Payments;

/// <param name="Source">"database" (entered by the admin in the console) or "server" (the server's settings).</param>
internal sealed record CredentialInfo(string Provider, string Source, string KeyHint, string Mode, bool HasWebhookSecret, DateTimeOffset? UpdatedAt);

/// <summary>
/// The API keys the gateways use. A key the platform admin saved in the console (stored encrypted) wins over one in the server's
/// settings, so keys can be set, changed and removed without touching the server. Read on every request from memory; refreshed from
/// the database every few seconds so every API instance follows a change.
/// </summary>
internal sealed class ProviderCredentials(
    IOptions<PaymentsOptions> options,
    IDbConnectionFactory db,
    IFieldEncryption crypto,
    IOptions<HealthMarket.BuildingBlocks.DeploymentOptions>? deployment = null)
{
    private sealed record Stored(string Secret, string? Hash, string Last4, DateTimeOffset UpdatedAt);

    private volatile Dictionary<string, Stored> _stored = [];

    public static readonly string[] Providers = ["paystack", "flutterwave"];

    private bool ProgramAllowed => options.Value.Gateway == "program" || deployment?.Value.IsCommons == true;

    // ---------------------------------------------------------------- what the gateways read

    public string SecretKey(string provider) => _stored.TryGetValue(provider, out var s) ? s.Secret : provider switch
    {
        "paystack" => options.Value.PaystackSecretKey,
        "flutterwave" => options.Value.FlutterwaveSecretKey,
        _ => ""
    };

    public string WebhookHash(string provider) => _stored.TryGetValue(provider, out var s) ? s.Hash ?? "" : provider == "flutterwave" ? options.Value.FlutterwaveWebhookHash : "";

    /// <summary>Whether a provider has everything it needs to work (a well-formed key, and for Flutterwave a webhook secret).</summary>
    public bool IsConfigured(string provider) => provider switch
    {
        "paystack" => ValidKey("paystack", SecretKey("paystack")),
        "flutterwave" => ValidKey("flutterwave", SecretKey("flutterwave")) && WebhookHash("flutterwave").Length >= 16,
        "program" => ProgramAllowed,
        "fake" => options.Value.Gateway == "fake",
        _ => false
    };

    /// <summary>Every provider that can take payments right now.</summary>
    public IReadOnlyList<string> ConfiguredNames() =>
        (options.Value.Gateway == "fake" ? ["fake"] : Array.Empty<string>())
        .Concat(ProgramAllowed ? ["program"] : Array.Empty<string>())
        .Concat(Providers.Where(IsConfigured))
        .ToList();

    public static bool ValidKey(string provider, string key) => provider switch
    {
        "paystack" => key.StartsWith("sk_", StringComparison.Ordinal) && key.Length >= 12,
        "flutterwave" => key.StartsWith("FLWSECK", StringComparison.Ordinal) && key.Length >= 12,
        _ => false
    };

    /// <summary>"test" or "live", from the key's own prefix.</summary>
    public static string ModeOf(string provider, string key) => provider switch
    {
        "paystack" => key.StartsWith("sk_test_", StringComparison.Ordinal) ? "test" : key.StartsWith("sk_live_", StringComparison.Ordinal) ? "live" : "unknown",
        "flutterwave" => key.StartsWith("FLWSECK_TEST", StringComparison.Ordinal) ? "test" : "live",
        _ => "unknown"
    };

    /// <summary>What the console may show about a provider's keys: where they came from, the last four characters, and the mode. Never the key.</summary>
    public CredentialInfo? Describe(string provider)
    {
        var key = SecretKey(provider);
        if (key.Length == 0) return null;
        var fromDb = _stored.TryGetValue(provider, out var s);
        return new CredentialInfo(provider, fromDb ? "database" : "server", "…" + (fromDb ? s!.Last4 : key[^Math.Min(4, key.Length)..]), ModeOf(provider, key),
            WebhookHash(provider).Length > 0, fromDb ? s!.UpdatedAt : null);
    }

    // ---------------------------------------------------------------- storing

    public async Task RefreshAsync(CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var rows = await conn.QueryAsync<(string Provider, byte[] Secret, byte[]? Hash, string Last4, DateTimeOffset UpdatedAt)>(new CommandDefinition(
            "SELECT provider, secret_enc, webhook_hash_enc, secret_last4, updated_at FROM payments.provider_credential", cancellationToken: ct));
        _stored = rows.ToDictionary(r => r.Provider, r => new Stored(crypto.Decrypt(r.Secret), r.Hash is null ? null : crypto.Decrypt(r.Hash), r.Last4, r.UpdatedAt));
    }

    public async Task SaveAsync(string provider, string secret, string? webhookHash, Guid adminId, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        // A replacement key keeps the existing webhook secret unless a new one is given.
        var keepHash = webhookHash is null && _stored.TryGetValue(provider, out var existing) ? existing.Hash : webhookHash;
        await conn.ExecuteAsync(new CommandDefinition("""
            INSERT INTO payments.provider_credential (provider, secret_enc, webhook_hash_enc, secret_last4, updated_by)
            VALUES (@provider, @secretEnc, @hashEnc, @last4, @adminId)
            ON CONFLICT (provider) DO UPDATE SET secret_enc = EXCLUDED.secret_enc, webhook_hash_enc = EXCLUDED.webhook_hash_enc,
                secret_last4 = EXCLUDED.secret_last4, updated_at = now(), updated_by = EXCLUDED.updated_by
            """, new
        {
            provider, secretEnc = crypto.Encrypt(secret), hashEnc = keepHash is null ? null : crypto.Encrypt(keepHash), last4 = secret[^4..], adminId
        }, cancellationToken: ct));
        await RefreshAsync(ct);
    }

    public async Task RemoveAsync(string provider, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("DELETE FROM payments.provider_credential WHERE provider = @provider", new { provider }, cancellationToken: ct));
        await RefreshAsync(ct);
    }
}

/// <summary>Puts the provider's current secret key on every request, so a key changed in the console is used at once and never baked into a client.</summary>
internal sealed class BearerKeyHandler(string provider, ProviderCredentials credentials) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var key = credentials.SecretKey(provider);
        if (key.Length == 0) throw new PaymentGatewayException($"The {provider} API key has not been set.", 422);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        return base.SendAsync(request, ct);
    }
}
