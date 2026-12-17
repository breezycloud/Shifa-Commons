using System.Data;
using Dapper;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.BuildingBlocks.Messaging;
using HealthMarket.BuildingBlocks.Security;
using HealthMarket.Contracts;
using Microsoft.Extensions.Logging;

namespace HealthMarket.Modules.Payments;

/// <summary>Finds the module that owns a payable kind (order, consult, lab).</summary>
internal sealed class PayableSources(IEnumerable<IPayableSource> sources)
{
    public Task<PayableInfo?> GetAsync(string kind, Guid id, CancellationToken ct) =>
        (sources.FirstOrDefault(s => s.Kind == kind) ?? throw new InvalidOperationException($"No payable source for '{kind}'."))
            .GetAsync(id, ct);
}

/// <summary>Turns provider confirmations into ledger postings and integration events. Safe to call repeatedly.</summary>
internal sealed class ChargeProcessor(
    IDbConnectionFactory db, GatewayRegistry gateways, PayableSources payables, IOutbox outbox, IFieldEncryption crypto,
    ILogger<ChargeProcessor> log)
{
    private sealed record PaymentRow(Guid Id, string PayableKind, Guid PayableId, Guid CustomerId, string VendorKind, Guid VendorId,
                                     string Status, long AmountKobo, long CommissionKobo, long SubsidyKobo, bool SaveAuthorization, string Gateway);

    /// <summary>Webhook / dev endpoint entry point.</summary>
    public Task ChargeSucceededAsync(string reference, CancellationToken ct) => ReconcileAsync(reference, null, ct);

    /// <summary>
    /// Brings our payment row in line with the provider and returns its resulting status
    /// (succeeded | failed | initialized). Re-verifies with the provider unless the caller just did.
    /// Only a definitive provider failure marks the payment failed; pending stays initialized.
    /// </summary>
    public async Task<string> ReconcileAsync(string reference, VerifiedCharge? known, CancellationToken ct)
    {
        // Ask the provider the payment was made through, which is not necessarily the one switched on now.
        var verified = known ?? await (await gateways.ForPaymentAsync(reference, ct)).VerifyAsync(reference, ct);

        // What was paid for, read before this method takes its own connection: PayableSources opens one of its own, and
        // holding a connection while waiting for another starves the pool under load (found by load testing).
        PayableInfo? paidFor = null;
        if (verified.Succeeded)
        {
            (string Kind, Guid Id) target;
            await using (var look = await db.OpenAsync(ct))
                target = await look.QuerySingleOrDefaultAsync<(string Kind, Guid Id)>(new CommandDefinition(
                    "SELECT payable_kind, payable_id FROM payments.payment WHERE reference = @reference", new { reference }, cancellationToken: ct));
            if (target != default) paidFor = await payables.GetAsync(target.Kind, target.Id, ct);   // after the connection above is back in the pool
        }

        await using var conn = await db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        var payment = await conn.QuerySingleOrDefaultAsync<PaymentRow>(new CommandDefinition("""
            SELECT id, payable_kind, payable_id, customer_id, vendor_kind, vendor_id, status, amount_kobo, commission_kobo, subsidy_kobo, save_authorization, gateway
            FROM payments.payment WHERE reference = @reference FOR UPDATE
            """, new { reference }, tx, cancellationToken: ct));

        if (payment is null) { log.LogWarning("Charge for unknown reference {Reference}", reference); return "unknown"; }
        // A verified success always wins: money was taken, so a stale "failed" must not hide it.
        if (payment.Status != "initialized" && !(payment.Status == "failed" && verified.Succeeded)) return payment.Status;

        if (verified.Succeeded && verified.AmountKobo != payment.AmountKobo)
        {
            log.LogError("Payment {Reference}: {Gateway} reports {Amount} kobo, expected {Expected}. Marked failed for finance review.",
                reference, payment.Gateway, verified.AmountKobo, payment.AmountKobo);
            verified = verified with { Status = "failed" };
        }
        if (!verified.Succeeded)
        {
            if (!verified.Failed) return "initialized";   // still pending at the provider
            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE payments.payment SET status = 'failed' WHERE id = @Id", payment, tx, cancellationToken: ct));
            await tx.CommitAsync(ct);
            return "failed";
        }

        var payable = paidFor
            ?? throw new InvalidOperationException($"{payment.PayableKind} {payment.PayableId} for payment {reference} not found.");

        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE payments.payment SET status = 'succeeded', paid_at = now() WHERE id = @Id", payment, tx, cancellationToken: ct));

        var lines = Ledger.Payment(payment.Gateway, payment.VendorKind, payment.VendorId, payable.TotalKobo, payable.SubtotalKobo,
            payment.CommissionKobo, payable.DeliveryKobo, payable.ServiceFeeKobo, payment.SubsidyKobo);
        await PostAsync(conn, tx, payment.Id, lines, ct);

        if (payment.SaveAuthorization && verified is { Reusable: true, AuthorizationCode: { } code })
            await conn.ExecuteAsync(new CommandDefinition("""
                INSERT INTO payments.payment_authorization (user_id, gateway, kind, authorization_enc, fingerprint, label)
                VALUES (@CustomerId, @gateway, 'card', @enc, @fingerprint, @label)
                ON CONFLICT (user_id, gateway, fingerprint) WHERE revoked_at IS NULL DO NOTHING
                """, new
            {
                payment.CustomerId, gateway = payment.Gateway, enc = crypto.Encrypt(code), fingerprint = crypto.Fingerprint(code),
                label = verified.CardLabel ?? "Saved card"
            }, tx, cancellationToken: ct));

        await outbox.EnqueueAsync(conn, tx, new PayablePaid(payment.PayableKind, payment.PayableId, payment.Id, payment.AmountKobo), ct);
        if (payment.PayableKind == PayableKinds.Order)
            await outbox.EnqueueAsync(conn, tx, new OrderPaid(payment.PayableId, payment.Id, payment.AmountKobo), ct);
        await tx.CommitAsync(ct);
        return "succeeded";
    }

    /// <summary>Provider confirmed the refund: reverse the original posting (fully or proportionally).</summary>
    public async Task RefundSucceededAsync(string transactionReference, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var refund = await conn.QuerySingleOrDefaultAsync<(Guid PaymentId, long RefundKobo, long PaymentKobo)>(new CommandDefinition("""
            UPDATE payments.refund r SET status = 'succeeded', completed_at = now()
            FROM payments.payment p
            WHERE p.reference = @transactionReference AND r.payment_id = p.id AND r.status <> 'succeeded'
            RETURNING p.id, r.amount_kobo, p.amount_kobo
            """, new { transactionReference }, tx, cancellationToken: ct));
        if (refund == default) return;

        var original = (await conn.QueryAsync<LedgerLine>(new CommandDefinition("""
            SELECT account, direction, amount_kobo, coalesce(memo, '') AS memo
            FROM payments.ledger_entry WHERE txn_id = @PaymentId ORDER BY id
            """, new { refund.PaymentId }, tx, cancellationToken: ct))).AsList();
        var reversal = refund.RefundKobo == refund.PaymentKobo
            ? Ledger.Reverse(original)
            : Ledger.ReversePartial(original, refund.RefundKobo);
        await PostAsync(conn, tx, Guid.CreateVersion7(), reversal, ct);
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE payments.payment SET status = @status WHERE id = @PaymentId",
            new { refund.PaymentId, status = refund.RefundKobo == refund.PaymentKobo ? "refunded" : "partially_refunded" }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
    }

    /// <summary>Reverses a zero-cash (100% subsidized or free) payment when the underlying order/booking is cancelled.</summary>
    public async Task ReverseZeroCashAsync(string payableKind, Guid payableId, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var paymentId = await conn.ExecuteScalarAsync<Guid?>(new CommandDefinition("""
            UPDATE payments.payment SET status = 'refunded'
            WHERE payable_kind = @payableKind AND payable_id = @payableId AND status = 'succeeded' AND amount_kobo = 0
            RETURNING id
            """, new { payableKind, payableId }, tx, cancellationToken: ct));
        if (paymentId is null) return;
        var original = (await conn.QueryAsync<LedgerLine>(new CommandDefinition("""
            SELECT account, direction, amount_kobo, coalesce(memo, '') AS memo
            FROM payments.ledger_entry WHERE txn_id = @paymentId ORDER BY id
            """, new { paymentId }, tx, cancellationToken: ct))).AsList();
        await PostAsync(conn, tx, Guid.CreateVersion7(), Ledger.Reverse(original), ct);
        await tx.CommitAsync(ct);
    }

    internal static Task PostAsync(IDbConnection conn, IDbTransaction tx, Guid txnId, IReadOnlyList<LedgerLine> lines, CancellationToken ct) =>
        lines.Count == 0
            ? Task.CompletedTask
            : conn.ExecuteAsync(new CommandDefinition("""
            INSERT INTO payments.ledger_entry (txn_id, account, direction, amount_kobo, memo)
            SELECT @txnId, x.account, x.direction, x.amount, x.memo
            FROM unnest(@accounts::text[], @directions::char[], @amounts::bigint[], @memos::text[]) AS x(account, direction, amount, memo)
            """, new
        {
            txnId,
            accounts = lines.Select(l => l.Account).ToArray(),
            directions = lines.Select(l => l.Direction.ToString()).ToArray(),
            amounts = lines.Select(l => l.AmountKobo).ToArray(),
            memos = lines.Select(l => l.Memo).ToArray()
        }, tx, cancellationToken: ct));
}

/// <summary>Requests refunds from the provider. One refund per payment; failed requests can be retried.</summary>
internal sealed class Refunds(IDbConnectionFactory db, GatewayRegistry gateways, ChargeProcessor charges, ILogger<Refunds> log)
{
    /// <param name="amountKobo">null = the full amount paid.</param>
    /// <returns>false when there is nothing to refund (never paid, or already refunded/in progress).</returns>
    public async Task<bool> RequestAsync(string payableKind, Guid payableId, long? amountKobo, string reason, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var refund = await conn.QuerySingleOrDefaultAsync<(Guid Id, string Reference, long Amount, string Gateway)>(new CommandDefinition("""
            INSERT INTO payments.refund (payment_id, order_id, payable_kind, payable_id, amount_kobo, reason)
            SELECT p.id, p.order_id, p.payable_kind, p.payable_id, least(coalesce(@amountKobo, p.amount_kobo), p.amount_kobo), @reason
            FROM payments.payment p
            WHERE p.payable_kind = @payableKind AND p.payable_id = @payableId AND p.status = 'succeeded'
              AND least(coalesce(@amountKobo, p.amount_kobo), p.amount_kobo) > 0
            ON CONFLICT (payment_id) DO UPDATE SET status = 'requested', last_error = NULL
                WHERE payments.refund.status = 'failed'          -- retry only failed attempts
            RETURNING id, (SELECT reference FROM payments.payment WHERE id = payment_id), amount_kobo, (SELECT gateway FROM payments.payment WHERE id = payment_id)
            """, new { payableKind, payableId, amountKobo, reason }, cancellationToken: ct));
        if (refund == default)
        {
            await charges.ReverseZeroCashAsync(payableKind, payableId, ct);
            return false;
        }

        try
        {
            var done = await gateways.Get(refund.Gateway).RefundAsync(refund.Reference, refund.Amount, ct);   // back through the provider that took the money
            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE payments.refund SET status = 'processing' WHERE id = @Id", new { refund.Id }, cancellationToken: ct));
            // Some providers confirm in the same answer; the rest tell us later by webhook.
            if (done) await charges.RefundSucceededAsync(refund.Reference, ct);
            return true;
        }
        catch (PaymentGatewayException ex)
        {
            log.LogError(ex, "Refund for {Kind} {Id} failed at gateway", payableKind, payableId);
            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE payments.refund SET status = 'failed', last_error = @error WHERE id = @Id",
                new { refund.Id, error = ex.Message }, cancellationToken: ct));
            throw;   // outbox retries with backoff
        }
    }
}

/// <summary>A paid order was cancelled, rejected, or refunded after a dispute: full refund.</summary>
internal sealed class RefundCancelledOrders(Refunds refunds) : IIntegrationEventHandler<OrderStatusChanged>
{
    public async Task HandleAsync(OrderStatusChanged evt, CancellationToken ct)
    {
        if (!evt.WasPaid || evt.To is not ("cancelled" or "rejected" or "refunded")) return;
        await refunds.RequestAsync(PayableKinds.Order, evt.OrderId, null, $"Order {evt.To}", ct);
    }
}

/// <summary>A paid consultation or lab booking was cancelled: refund what the cancellation policy allows.</summary>
internal sealed class RefundCancelledBookings(Refunds refunds) : IIntegrationEventHandler<PayableCancelled>
{
    public async Task HandleAsync(PayableCancelled evt, CancellationToken ct)
    {
        if (evt.RefundKobo <= 0) return;
        await refunds.RequestAsync(evt.Kind, evt.PayableId, evt.RefundKobo, evt.Reason, ct);
    }
}

/// <summary>Mirrors rider earnings and payouts in the ledger. The earning or payout id is the transaction id, so a redelivered event posts nothing twice.</summary>
internal sealed class MirrorRiderPay(IDbConnectionFactory db) : IIntegrationEventHandler<RiderEarned>, IIntegrationEventHandler<RiderPaidOut>
{
    public Task HandleAsync(RiderEarned evt, CancellationToken ct) => PostOnceAsync(evt.EarningId, Ledger.RiderEarning(evt.RiderId, evt.Kind, evt.AmountKobo), ct);

    public Task HandleAsync(RiderPaidOut evt, CancellationToken ct) => PostOnceAsync(evt.PayoutId, Ledger.RiderPayout(evt.RiderId, evt.AmountKobo, evt.Reference), ct);

    private async Task PostOnceAsync(Guid txnId, IReadOnlyList<LedgerLine> lines, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        // Serialise redeliveries of the same event on the transaction id.
        await conn.ExecuteAsync(new CommandDefinition("SELECT pg_advisory_xact_lock(hashtextextended(@key, 0))", new { key = txnId.ToString() }, tx, cancellationToken: ct));
        var done = await conn.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT EXISTS (SELECT 1 FROM payments.ledger_entry WHERE txn_id = @txnId)", new { txnId }, tx, cancellationToken: ct));
        if (!done) await ChargeProcessor.PostAsync(conn, tx, txnId, lines, ct);
        await tx.CommitAsync(ct);
    }
}
