using System.Data;
using System.Text.Json;
using Dapper;
using HealthMarket.BuildingBlocks;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.BuildingBlocks.Messaging;
using HealthMarket.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HealthMarket.Modules.Refills;

public sealed class RefillOptions
{
    public const string Section = "Refills";
    /// <summary>Attempts per occurrence before the plan is held for the patient (T-0, T+1, T+2 by default).</summary>
    public int MaxAttempts { get; set; } = 3;
    public int RetryAfterHours { get; set; } = 20;
    /// <summary>A run stuck in processing/awaiting payment this long is picked up again and re-verified.</summary>
    public int StaleAfterMinutes { get; set; } = 60;
    /// <summary>Refill orders wait longer for payment than app orders: bank mandates can settle slowly.</summary>
    public int PaymentWindowHours { get; set; } = 24;
}

/// <summary>
/// T-0 refill engine. For each due plan: check the prescription, place the order at today's price
/// (refusing if it rose beyond the patient's limit), charge the saved card or mandate, and either
/// advance the plan, retry on a later day, or hold it and tell the patient why.
///
/// Never charges twice: each occurrence is leased through refills.run (plan_id, run_on), the order
/// id is the run's attempt id (stable across a resumed pass), and payments re-verify any attempt
/// whose outcome is unknown before trying again.
/// </summary>
internal sealed class RefillCharger(
    IDbConnectionFactory db, IServiceScopeFactory scopes, IOutbox outbox, IOptions<RefillOptions> options,
    IOptions<WorkerOptions> workers, IOptions<HealthMarket.BuildingBlocks.DeploymentOptions> deployment, TimeProvider clock, ILogger<RefillCharger> log) : PeriodicWorker(log, workers)
{
    private readonly TimeZoneInfo _tz = deployment.Value.ResolveTimeZone();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    protected override TimeSpan Interval => TimeSpan.FromMinutes(15);

    protected override async Task RunOnceAsync(CancellationToken ct) => await ChargeDueAsync(ct);

    /// <summary>Processes due plans one at a time (each with its own lease) until none are left.</summary>
    internal async Task<int> ChargeDueAsync(CancellationToken ct)
    {
        var processed = 0;
        while (processed < 200 && await ChargeNextAsync(ct)) processed++;
        if (processed > 0) log.LogInformation("Refill charger pass: {Processed} due plan(s) processed", processed);
        else log.LogDebug("Refill charger pass: nothing due");
        return processed;
    }

    internal sealed record Due(Guid Id, Guid PatientId, Guid? PrescriptionId, Guid PharmacyId, string Items, short IntervalDays,
                               DateOnly NextRunOn, Guid PaymentAuthorizationId, string DeliveryAddress, long? LastSubtotalKobo,
                               int MaxIncreaseBps, Guid? RunOrderId);

    private abstract record Outcome
    {
        public sealed record Charged(Guid OrderId, long SubtotalKobo) : Outcome;
        public sealed record AwaitingPayment(Guid OrderId) : Outcome;
        public sealed record Retry(string HoldReasonIfExhausted, string Detail) : Outcome;
        public sealed record Hold(string Reason, string Detail) : Outcome;
    }

    private async Task<bool> ChargeNextAsync(CancellationToken ct)
    {
        var o = options.Value;
        Due? plan;
        short attempt;
        Guid attemptId;

        // 1. Lease one due occurrence. The run row (status=processing, updated_at=now) keeps other
        //    workers away until it is finished or goes stale.
        await using (var conn = await db.OpenAsync(ct))
        await using (var tx = await conn.BeginTransactionAsync(ct))
        {
            plan = await conn.QuerySingleOrDefaultAsync<Due>(new CommandDefinition("""
                SELECT p.id, p.patient_id, p.prescription_id, p.pharmacy_id, p.items::text AS items, p.interval_days, p.next_run_on,
                       p.payment_authorization_id, p.delivery_address::text AS delivery_address, p.last_subtotal_kobo, p.max_increase_bps,
                       r.order_id AS run_order_id
                FROM refills.plan p
                LEFT JOIN refills.run r ON r.plan_id = p.id AND r.run_on = p.next_run_on
                WHERE p.status = 'active' AND p.hold_reason IS NULL AND p.next_run_on <= @today
                  AND (r.plan_id IS NULL
                       OR (r.status = 'failed' AND r.attempts < @maxAttempts AND r.updated_at < now() - make_interval(hours => @retryHours))
                       OR (r.status IN ('processing', 'awaiting_payment') AND r.updated_at < now() - make_interval(mins => @staleMinutes)))
                ORDER BY p.next_run_on
                LIMIT 1
                FOR UPDATE OF p SKIP LOCKED
                """, new { today = Today(), maxAttempts = o.MaxAttempts, retryHours = o.RetryAfterHours, staleMinutes = o.StaleAfterMinutes },
                tx, cancellationToken: ct));
            if (plan is null) return false;

            (attempt, attemptId) = await conn.QuerySingleAsync<(short, Guid)>(new CommandDefinition("""
                INSERT INTO refills.run (plan_id, run_on, status, attempts) VALUES (@Id, @NextRunOn, 'processing', 1)
                ON CONFLICT (plan_id, run_on) DO UPDATE
                SET status = 'processing', updated_at = now(),
                    -- Re-checking an unknown outcome (stale processing/awaiting) continues the same attempt;
                    -- only a retry after a failure is a new attempt with a new id.
                    attempts   = refills.run.attempts + CASE WHEN refills.run.status = 'failed' THEN 1 ELSE 0 END,
                    attempt_id = CASE WHEN refills.run.status = 'failed' THEN EXCLUDED.attempt_id ELSE refills.run.attempt_id END
                RETURNING attempts, attempt_id
                """, plan, tx, cancellationToken: ct));
            await tx.CommitAsync(ct);
        }

        // 2. Do the work outside any lock. Every step is idempotent, so a crash here is retried safely.
        Outcome outcome;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            outcome = await ProcessAsync(plan, attemptId, scope.ServiceProvider, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError(ex, "Refill {PlanId} for {RunOn} failed unexpectedly", plan.Id, plan.NextRunOn);
            outcome = new Outcome.Retry("payment_failed", "Something went wrong on our side. We will try again.");
        }

        // 3. Record the result.
        await RecordAsync(plan, attempt, outcome, ct);
        return true;
    }

    private async Task<Outcome> ProcessAsync(Due plan, Guid attemptId, IServiceProvider sp, CancellationToken ct)
    {
        if (plan.PrescriptionId is { } rxId)
        {
            var check = await sp.GetRequiredService<IPrescriptionValidity>().CheckAsync(rxId, plan.PatientId, ct);
            if (!check.IsValid) return new Outcome.Hold("prescription_invalid", check.Problem ?? "The prescription can no longer be used.");
        }

        var orders = sp.GetRequiredService<IOrderPlacement>();
        var orderPayments = sp.GetRequiredService<IOrderPayments>();

        // Resume an order from an interrupted earlier pass if it is still live; otherwise place this attempt's order.
        Guid orderId;
        long subtotal;
        var previous = plan.RunOrderId is { } prevId ? await orderPayments.GetAsync(prevId, ct) : null;
        if (previous is not null && previous.Status is not ("cancelled" or "expired"))
        {
            orderId = previous.OrderId;
            subtotal = previous.SubtotalKobo;
        }
        else
        {
            var placed = await orders.PlaceAsync(new OrderPlacementRequest(attemptId,
                plan.PatientId, plan.PharmacyId,
                JsonSerializer.Deserialize<RefillItem[]>(plan.Items, Json)!.Select(i => new StockLine(i.ProductId, i.Qty)).ToList(),
                ToPlacementAddress(plan.DeliveryAddress), plan.PrescriptionId,
                MaxSubtotal(plan), TimeSpan.FromHours(options.Value.PaymentWindowHours)), ct);

            if (!placed.Succeeded)
                return placed.ErrorCode switch
                {
                    "price_above_limit" => new Outcome.Hold("price_increase",
                        "The price went up by more than your limit. Confirm the new price in the app to continue."),
                    "out_of_stock" => new Outcome.Retry("out_of_stock", "Your pharmacy is out of stock. We will try again tomorrow."),
                    "prescription_required" or "prescription_invalid" => new Outcome.Hold("prescription_invalid", placed.ErrorMessage!),
                    _ => new Outcome.Hold("pharmacy_unavailable", placed.ErrorMessage ?? "The pharmacy cannot fulfil this refill.")
                };
            orderId = placed.OrderId!.Value;
            subtotal = placed.SubtotalKobo;
            await SetRunOrderAsync(plan, orderId, ct);
        }

        var charge = await sp.GetRequiredService<IRecurringCharges>().ChargeOrderAsync(orderId, plan.PaymentAuthorizationId, ct);
        switch (charge.Outcome)
        {
            case RecurringChargeOutcome.Succeeded:
                return new Outcome.Charged(orderId, subtotal);
            case RecurringChargeOutcome.Pending:
                return new Outcome.AwaitingPayment(orderId);
            case RecurringChargeOutcome.MethodUnavailable:
                await orders.CancelUnpaidAsync(orderId, "Refill: saved payment method unavailable", ct);
                return new Outcome.Hold("payment_method_unavailable", "Your saved card can no longer be charged. Choose another payment method.");
            default:
                await orders.CancelUnpaidAsync(orderId, "Refill: payment declined", ct);
                return new Outcome.Retry("payment_failed", charge.Problem ?? "Your card was declined.");
        }
    }

    private async Task RecordAsync(Due plan, short attempt, Outcome outcome, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var key = new { plan.Id, plan.NextRunOn };

        switch (outcome)
        {
            case Outcome.Charged c:
                await RefillCompletion.CompleteAsync(conn, tx, outbox, c.OrderId, c.SubtotalKobo, ct);
                break;

            case Outcome.AwaitingPayment:
                await conn.ExecuteAsync(new CommandDefinition("""
                    UPDATE refills.run SET status = 'awaiting_payment', updated_at = now() WHERE plan_id = @Id AND run_on = @NextRunOn
                    """, key, tx, cancellationToken: ct));
                break;

            case Outcome.Retry r when attempt < options.Value.MaxAttempts:
                await conn.ExecuteAsync(new CommandDefinition("""
                    UPDATE refills.run SET status = 'failed', last_error = @Detail, updated_at = now() WHERE plan_id = @Id AND run_on = @NextRunOn;
                    UPDATE refills.plan SET failed_attempts = @attempt, updated_at = now() WHERE id = @Id;
                    """, new { plan.Id, plan.NextRunOn, r.Detail, attempt }, tx, cancellationToken: ct));
                break;

            case Outcome.Retry r:
                await HoldAsync(conn, tx, plan, r.HoldReasonIfExhausted, $"{r.Detail} We tried {attempt} times and have paused this refill.", ct);
                break;

            case Outcome.Hold h:
                await HoldAsync(conn, tx, plan, h.Reason, h.Detail, ct);
                break;
        }
        await tx.CommitAsync(ct);
    }

    private async Task HoldAsync(IDbConnection conn, IDbTransaction tx, Due plan, string reason, string detail, CancellationToken ct)
    {
        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE refills.run SET status = 'held', last_error = @detail, updated_at = now() WHERE plan_id = @Id AND run_on = @NextRunOn;
            UPDATE refills.plan SET hold_reason = @reason, updated_at = now() WHERE id = @Id;
            """, new { plan.Id, plan.NextRunOn, reason, detail }, tx, cancellationToken: ct));
        await outbox.EnqueueAsync(conn, tx, new RefillHeld(plan.Id, plan.PatientId, reason, detail), ct);
    }

    private async Task SetRunOrderAsync(Due plan, Guid orderId, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE refills.run SET order_id = @orderId, updated_at = now() WHERE plan_id = @Id AND run_on = @NextRunOn",
            new { plan.Id, plan.NextRunOn, orderId }, cancellationToken: ct));
    }

    /// <summary>First refill: no ceiling (the patient saw the price when opting in). Later: last subtotal + allowed increase.</summary>
    internal static long? MaxSubtotal(Due plan) =>
        plan.LastSubtotalKobo is { } last ? last + last * plan.MaxIncreaseBps / 10_000 : null;

    private static PlacementAddress ToPlacementAddress(string json)
    {
        var a = JsonSerializer.Deserialize<RefillAddress>(json, Json)!;
        return new PlacementAddress(a.Line1, a.Landmark, a.Lat, a.Lng);
    }

    private DateOnly Today() => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), _tz).DateTime);
}

internal static class RefillCompletion
{
    /// <summary>
    /// Marks the occurrence paid and moves the plan to its next date. Called by the charger on a
    /// synchronous success and by the OrderPaid handler for late (webhook) confirmations;
    /// whichever runs second finds nothing to do.
    /// </summary>
    public static async Task CompleteAsync(IDbConnection conn, IDbTransaction tx, IOutbox outbox, Guid orderId, long subtotalKobo, CancellationToken ct)
    {
        var done = await conn.QuerySingleOrDefaultAsync<(Guid PlanId, Guid PatientId, DateOnly NextRunOn)>(new CommandDefinition("""
            WITH r AS (
                UPDATE refills.run SET status = 'succeeded', last_error = NULL, updated_at = now()
                WHERE order_id = @orderId AND status <> 'succeeded'
                RETURNING plan_id, run_on)
            UPDATE refills.plan p
            SET next_run_on = r.run_on + p.interval_days, last_subtotal_kobo = @subtotalKobo, failed_attempts = 0,
                last_notified_for = NULL, updated_at = now()
            FROM r WHERE p.id = r.plan_id
            RETURNING p.id, p.patient_id, p.next_run_on
            """, new { orderId, subtotalKobo }, tx, cancellationToken: ct));
        if (done != default)
            await outbox.EnqueueAsync(conn, tx, new RefillCharged(done.PlanId, done.PatientId, orderId, subtotalKobo, done.NextRunOn), ct);
    }
}

/// <summary>Late confirmation (bank mandate or webhook after a pending charge).</summary>
internal sealed class CompleteRefillOnPayment(IDbConnectionFactory db, IOrderPayments orders, IOutbox outbox) : IIntegrationEventHandler<OrderPaid>
{
    public async Task HandleAsync(OrderPaid evt, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var isRefill = await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT EXISTS (SELECT 1 FROM refills.run WHERE order_id = @OrderId AND status <> 'succeeded')", evt, cancellationToken: ct));
        if (!isRefill) return;

        var order = await orders.GetAsync(evt.OrderId, ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await RefillCompletion.CompleteAsync(conn, tx, outbox, evt.OrderId, order?.SubtotalKobo ?? 0, ct);
        await tx.CommitAsync(ct);
    }
}
