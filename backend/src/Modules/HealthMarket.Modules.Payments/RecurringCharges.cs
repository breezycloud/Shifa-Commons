using Dapper;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.BuildingBlocks.Security;
using HealthMarket.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HealthMarket.Modules.Payments;

/// <summary>
/// Customer-not-present charges for refill orders. Safe to call again for the same order:
/// 1) a succeeded payment is reported, 2) an attempt with an unknown outcome is re-verified,
/// 3) only if every earlier attempt definitely failed is a new attempt (new reference) made.
/// </summary>
internal sealed class RecurringCharges(
    IDbConnectionFactory db, IPaymentGateway gateway, PayableSources payables,
    ChargeProcessor processor, IFieldEncryption crypto, IOptions<PaymentsOptions> options, ILogger<RecurringCharges> log) : IRecurringCharges
{
    private sealed record Attempt(string Reference, string Status);
    private sealed record SavedMethod(byte[] AuthorizationEnc, string Gateway);

    public async Task<bool> CanChargeAsync(Guid paymentAuthorizationId, Guid userId, CancellationToken ct) =>
        await LoadMethodAsync(paymentAuthorizationId, userId, ct) is not null;

    public async Task<RecurringChargeResult> ChargeOrderAsync(Guid orderId, Guid paymentAuthorizationId, CancellationToken ct)
    {
        var order = await payables.GetAsync(PayableKinds.Order, orderId, ct);
        if (order is null) return new(RecurringChargeOutcome.Failed, "Order not found.");

        await using (var conn = await db.OpenAsync(ct))
        {
            var attempts = (await conn.QueryAsync<Attempt>(new CommandDefinition(
                "SELECT reference, status FROM payments.payment WHERE payable_kind = 'order' AND payable_id = @orderId ORDER BY created_at",
                new { orderId }, cancellationToken: ct))).AsList();

            if (attempts.Any(a => a.Status == "succeeded")) return new(RecurringChargeOutcome.Succeeded, null);
            foreach (var open in attempts.Where(a => a.Status == "initialized"))
            {
                var status = await processor.ReconcileAsync(open.Reference, null, ct);
                if (status == "succeeded") return new(RecurringChargeOutcome.Succeeded, null);
                if (status == "initialized") return new(RecurringChargeOutcome.Pending, "Waiting for the bank to confirm the earlier attempt.");
            }
            if (!order.AwaitingPayment) return new(RecurringChargeOutcome.Failed, $"Order is '{order.Status}'.");

            var method = await LoadMethodAsync(paymentAuthorizationId, order.CustomerId, ct);
            if (method is null || method.Gateway != gateway.Name)
                return new(RecurringChargeOutcome.MethodUnavailable, "The saved payment method was removed or can no longer be charged.");

            var (commission, platformShare) = await Commission.ForPayableAsync(conn, order, ct);
            var paymentId = Guid.CreateVersion7();
            var reference = $"HM-R-{orderId:N}-{attempts.Count + 1}";

            // Row first, then the provider call: if we crash in between, the next run re-verifies this reference.
            await conn.ExecuteAsync(new CommandDefinition("""
                INSERT INTO payments.payment (id, payable_kind, payable_id, order_id, customer_id, vendor_kind, vendor_id, pharmacy_id,
                                              gateway, reference, status, amount_kobo, commission_kobo, payment_authorization_id)
                VALUES (@paymentId, 'order', @Id, @Id, @CustomerId, @VendorKind, @VendorId, @VendorId,
                        @gateway, @reference, 'initialized', @TotalKobo, @commission, @paymentAuthorizationId)
                """, new { paymentId, order.Id, order.CustomerId, order.VendorKind, order.VendorId, gateway = gateway.Name, reference, order.TotalKobo,
                           commission, paymentAuthorizationId }, cancellationToken: ct));

            VerifiedCharge result;
            try
            {
                result = await gateway.ChargeAuthorizationAsync(new ChargeAuthorization(reference, options.Value.CustomerEmail(order.CustomerId),
                    order.TotalKobo, crypto.Decrypt(method.AuthorizationEnc), Subaccounts.UsableBy(gateway.Name, order.VendorSubaccount), platformShare), ct);
            }
            catch (PaymentGatewayException ex)
            {
                // Outcome unknown (timeout, 5xx). Leave it initialized; the next run verifies before trying again.
                log.LogWarning(ex, "Recurring charge {Reference} outcome unknown", reference);
                return new(RecurringChargeOutcome.Pending, "The payment provider did not answer; the charge will be checked again.");
            }

            return await processor.ReconcileAsync(reference, result, ct) switch
            {
                "succeeded" => new(RecurringChargeOutcome.Succeeded, null),
                "failed" => new(RecurringChargeOutcome.Failed, "The card was declined."),
                _ => new(RecurringChargeOutcome.Pending, "Waiting for the bank to confirm the charge.")
            };
        }
    }

    private async Task<SavedMethod?> LoadMethodAsync(Guid id, Guid userId, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<SavedMethod>(new CommandDefinition("""
            SELECT authorization_enc, gateway FROM payments.payment_authorization
            WHERE id = @id AND user_id = @userId AND revoked_at IS NULL AND reusable
            """, new { id, userId }, cancellationToken: ct));
    }
}
