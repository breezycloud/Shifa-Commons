using Dapper;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.Contracts;

namespace HealthMarket.Modules.Payments;

/// <summary>
/// Zero-fee NGO / public-health program settlement gateway ("program").
/// Supports free care (0 kobo), 100%-subsidized voucher orders, and direct clinic/NGO settlement
/// without requiring Paystack or Flutterwave API keys.
/// </summary>
internal sealed class ProgramGateway(IDbConnectionFactory db) : IPaymentGateway
{
    public string Name => "program";
    public bool SupportsMandates => false;

    public Task<InitializedCharge> InitializeAsync(InitializeCharge request, CancellationToken ct) =>
        Task.FromResult(new InitializedCharge("program://confirmed"));

    public async Task<VerifiedCharge> VerifyAsync(string reference, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var amount = await conn.ExecuteScalarAsync<long?>(new CommandDefinition(
            "SELECT amount_kobo FROM payments.payment WHERE reference = @reference",
            new { reference }, cancellationToken: ct));
        return amount is null
            ? new VerifiedCharge("failed", 0, null, false, null)
            : new VerifiedCharge("success", amount.Value, null, false, null);
    }

    public Task<bool> RefundAsync(string reference, long amountKobo, CancellationToken ct) => Task.FromResult(true);

    public Task<VerifiedCharge> ChargeAuthorizationAsync(ChargeAuthorization request, CancellationToken ct) =>
        throw new PaymentGatewayException("Saved cards are not used in program settlement mode.", 422);

    public Task<MandateInitialized> InitializeMandateAsync(string email, string callbackUrl, CancellationToken ct) =>
        throw new PaymentGatewayException("Bank mandates are not used in program settlement mode.", 422);

    public Task<MandateStatus> VerifyMandateAsync(string reference, CancellationToken ct) =>
        Task.FromResult(new MandateStatus(false, null, null));

    public Task DeactivateAuthorizationAsync(string authorizationCode, CancellationToken ct) => Task.CompletedTask;

    public bool VerifyWebhookSignature(ReadOnlySpan<byte> body, string? signature) => false;

    public async Task<IReadOnlyList<GatewayTransaction>> ListSuccessfulAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var rows = await conn.QueryAsync<GatewayTransaction>(new CommandDefinition("""
            SELECT reference, amount_kobo, paid_at
            FROM payments.payment
            WHERE gateway = 'program' AND status IN ('succeeded', 'refunded', 'partially_refunded')
              AND paid_at >= @from AND paid_at < @to
            """, new { from, to }, cancellationToken: ct));
        return rows.AsList();
    }

    public Task<ProviderTransfer?> FindTransferAsync(string reference, CancellationToken ct) =>
        Task.FromResult<ProviderTransfer?>(null);

    public Task<ProviderTransfer> StartTransferAsync(string reference, long amountKobo, string recipientCode, CancellationToken ct) =>
        throw new PaymentGatewayException("Automated bank transfers require Paystack or Flutterwave; settle rider pay offline or via program disbursement.", 422);

    public Task<IReadOnlyList<Bank>> ListBanksAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<Bank>>([]);

    public Task<string> ResolveAccountAsync(string bankCode, string accountNumber, CancellationToken ct) =>
        throw new BankAccountException("Bank account lookup requires Paystack or Flutterwave.");

    public Task<string> CreateRecipientAsync(string accountName, string bankCode, string accountNumber, CancellationToken ct) =>
        throw new BankAccountException("Bank payout recipients require Paystack or Flutterwave.");

    public Task<PayoutSubaccount> SaveSubaccountAsync(string? existingCode, string businessName, string bankCode, string accountNumber, decimal percentageCharge,
        string? contactName, string? contactPhone, CancellationToken ct) =>
        throw new PayoutSetupUnavailableException("Split subaccounts are not required in program settlement mode.");

    public Task SetSubaccountActiveAsync(string subaccountCode, bool active, CancellationToken ct) => Task.CompletedTask;
}
