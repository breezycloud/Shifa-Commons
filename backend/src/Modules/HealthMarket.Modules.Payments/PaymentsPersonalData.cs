using Dapper;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.BuildingBlocks.Security;
using HealthMarket.Contracts;
using Microsoft.Extensions.Logging;

namespace HealthMarket.Modules.Payments;

/// <summary>Payments and the ledger are financial records (kept); saved cards and mandates are revoked here and at the provider.</summary>
internal sealed class PaymentsPersonalData(IDbConnectionFactory db, GatewayRegistry gateways, IFieldEncryption crypto, ILogger<PaymentsPersonalData> log) : IPersonalData
{
    public string Area => "payments";

    public async Task<object?> ExportAsync(Guid userId, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        using var multi = await conn.QueryMultipleAsync(new CommandDefinition("""
            SELECT payable_kind, payable_id, reference, status, amount_kobo, created_at, paid_at FROM payments.payment WHERE customer_id = @userId ORDER BY created_at;
            SELECT kind, label, created_at, revoked_at FROM payments.payment_authorization WHERE user_id = @userId ORDER BY created_at;
            """, new { userId }, cancellationToken: ct));
        return new { payments = await multi.ReadAsync(), savedMethods = await multi.ReadAsync() };
    }

    public async Task<string?> OpenObligationAsync(Guid userId, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var pending = await conn.ExecuteScalarAsync<int>(new CommandDefinition("""
            SELECT count(*)::int FROM payments.refund r JOIN payments.payment p ON p.id = r.payment_id
            WHERE p.customer_id = @userId AND r.status IN ('requested', 'processing', 'failed')
            """, new { userId }, cancellationToken: ct));
        return pending > 0 ? "A refund to you is still being processed. Try again once it arrives." : null;
    }

    public async Task EraseAsync(Guid userId, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var codes = (await conn.QueryAsync<(byte[] Enc, string Gateway)>(new CommandDefinition("""
            UPDATE payments.payment_authorization SET revoked_at = now() WHERE user_id = @userId AND revoked_at IS NULL RETURNING authorization_enc, gateway
            """, new { userId }, cancellationToken: ct))).AsList();
        foreach (var (enc, gatewayName) in codes)
        {
            try { await gateways.Get(gatewayName).DeactivateAuthorizationAsync(crypto.Decrypt(enc), ct); }
            catch (PaymentGatewayException ex) { log.LogError(ex, "Provider deactivation failed during account erasure for {UserId}", userId); }
        }
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE payments.payment_authorization SET authorization_enc = '\\x00'::bytea, fingerprint = NULL WHERE user_id = @userId",
            new { userId }, cancellationToken: ct));
    }
}
