using Dapper;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HealthMarket.Modules.Payments;

/// <summary>
/// Which payment provider is switched on. The platform admin chooses it (stored in <c>payments.setting</c>); configuration only says
/// which providers have credentials and which one starts as the default. Read often and cheaply, refreshed every few seconds so every
/// API instance follows a switch within moments.
/// </summary>
internal sealed class ActiveProvider(IOptions<PaymentsOptions> options, IDbConnectionFactory db, ProviderCredentials credentials, ILogger<ActiveProvider> log) : BackgroundService
{
    public const string SettingKey = "provider";
    private volatile string _current = options.Value.Gateway;

    public string Current => _current;

    public async Task RefreshAsync(CancellationToken ct)
    {
        await credentials.RefreshAsync(ct);   // keys the admin saved in the console
        await using var conn = await db.OpenAsync(ct);
        var stored = await conn.ExecuteScalarAsync<string?>(new CommandDefinition("SELECT value FROM payments.setting WHERE key = @SettingKey", new { SettingKey }, cancellationToken: ct));
        // A stored choice only counts while that provider still has credentials here.
        var configured = credentials.ConfiguredNames();
        var fallback = options.Value.Gateway;
        _current =
            stored is not null && configured.Contains(stored) ? stored                       // the admin's choice, while that provider still has keys
            : configured.Contains(fallback) ? fallback                                      // otherwise the server's default
            : configured.Count == 1 ? configured[0]                                         // the default has no keys but exactly one provider does: use it
            : fallback;
    }

    /// <summary>Records the choice and applies it at once on this instance.</summary>
    public async Task SetAsync(string provider, Guid adminId, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("""
            INSERT INTO payments.setting (key, value, updated_by) VALUES (@SettingKey, @provider, @adminId)
            ON CONFLICT (key) DO UPDATE SET value = EXCLUDED.value, updated_at = now(), updated_by = EXCLUDED.updated_by
            """, new { SettingKey, provider, adminId }, cancellationToken: ct));
        _current = provider;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await RefreshAsync(stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogWarning(ex, "Could not read the payment provider setting; keeping {Provider}", _current); }
            try { await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }
}

/// <summary>Finds the gateway for a provider name: the active one for new money, the recorded one for anything that already exists.</summary>
internal sealed class GatewayRegistry(IServiceProvider sp, ProviderCredentials credentials, ActiveProvider active, IDbConnectionFactory db)
{
    /// <summary>Providers with working keys right now (the admin can add or remove keys at run time).</summary>
    public IReadOnlyList<string> Configured => credentials.ConfiguredNames();

    public string ActiveName => active.Current;
    /// <summary>The test gateway is available (development and tests only; production refuses it).</summary>
    public bool HasFake => credentials.IsConfigured("fake");

    public IPaymentGateway Active => Get(ActiveName);

    public IPaymentGateway Get(string name)
    {
        if (!Configured.Contains(name))
            throw new PaymentGatewayException($"The {name} payment provider is not set up on this server.", 422);
        return name switch
        {
            "paystack" => sp.GetRequiredService<PaystackGateway>(),
            "flutterwave" => sp.GetRequiredService<FlutterwaveGateway>(),
            "program" => sp.GetRequiredService<ProgramGateway>(),
            _ => sp.GetRequiredService<FakeGateway>()
        };
    }

    /// <summary>The gateway a payment was made through, whichever provider is active now.</summary>
    public async Task<IPaymentGateway> ForPaymentAsync(string reference, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var name = await conn.ExecuteScalarAsync<string?>(new CommandDefinition("SELECT gateway FROM payments.payment WHERE reference = @reference", new { reference }, cancellationToken: ct));
        return Get(name ?? ActiveName);
    }
}

/// <summary>What every other part of the system sees as "the payment gateway": whichever provider is switched on right now.</summary>
internal sealed class ActiveGateway(GatewayRegistry registry) : IPaymentGateway
{
    private IPaymentGateway G => registry.Active;

    public string Name => registry.ActiveName;
    public bool SupportsMandates => G.SupportsMandates;
    public Task<InitializedCharge> InitializeAsync(InitializeCharge request, CancellationToken ct) => G.InitializeAsync(request, ct);
    public Task<VerifiedCharge> VerifyAsync(string reference, CancellationToken ct) => G.VerifyAsync(reference, ct);
    public Task<bool> RefundAsync(string reference, long amountKobo, CancellationToken ct) => G.RefundAsync(reference, amountKobo, ct);
    public Task<VerifiedCharge> ChargeAuthorizationAsync(ChargeAuthorization request, CancellationToken ct) => G.ChargeAuthorizationAsync(request, ct);
    public Task<MandateInitialized> InitializeMandateAsync(string email, string callbackUrl, CancellationToken ct) => G.InitializeMandateAsync(email, callbackUrl, ct);
    public Task<MandateStatus> VerifyMandateAsync(string reference, CancellationToken ct) => G.VerifyMandateAsync(reference, ct);
    public Task DeactivateAuthorizationAsync(string authorizationCode, CancellationToken ct) => G.DeactivateAuthorizationAsync(authorizationCode, ct);
    public bool VerifyWebhookSignature(ReadOnlySpan<byte> body, string? signature) => G.VerifyWebhookSignature(body, signature);
    public Task<IReadOnlyList<GatewayTransaction>> ListSuccessfulAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct) => G.ListSuccessfulAsync(from, to, ct);
    public Task<ProviderTransfer?> FindTransferAsync(string reference, CancellationToken ct) => G.FindTransferAsync(reference, ct);
    public Task<ProviderTransfer> StartTransferAsync(string reference, long amountKobo, string recipientCode, CancellationToken ct) => G.StartTransferAsync(reference, amountKobo, recipientCode, ct);
    public Task<IReadOnlyList<Bank>> ListBanksAsync(CancellationToken ct) => G.ListBanksAsync(ct);
    public Task<string> ResolveAccountAsync(string bankCode, string accountNumber, CancellationToken ct) => G.ResolveAccountAsync(bankCode, accountNumber, ct);
    public Task<string> CreateRecipientAsync(string accountName, string bankCode, string accountNumber, CancellationToken ct) => G.CreateRecipientAsync(accountName, bankCode, accountNumber, ct);
    public Task<PayoutSubaccount> SaveSubaccountAsync(string? existingCode, string businessName, string bankCode, string accountNumber, decimal percentageCharge,
        string? contactName, string? contactPhone, CancellationToken ct) => G.SaveSubaccountAsync(existingCode, businessName, bankCode, accountNumber, percentageCharge, contactName, contactPhone, ct);
    public Task SetSubaccountActiveAsync(string subaccountCode, bool active, CancellationToken ct) => G.SetSubaccountActiveAsync(subaccountCode, active, ct);
}

/// <summary>Subaccount codes belong to the provider that made them: Paystack's start ACCT_, Flutterwave's RS_.</summary>
internal static class Subaccounts
{
    public static string? Prefix(string provider) => provider switch { "paystack" => "ACCT_", "flutterwave" => "RS_", _ => null };

    /// <summary>The code if the active provider can use it, otherwise null (the payment then settles to the platform until the vendor is re-linked).</summary>
    public static string? UsableBy(string provider, string? code) =>
        code is null ? null
        : code.StartsWith("ACCT_fake", StringComparison.Ordinal) && provider != "fake" ? null   // a test-gateway code is never sent to a real provider
        : Prefix(provider) is not { } p || code.StartsWith(p, StringComparison.Ordinal) ? code : null;
}
