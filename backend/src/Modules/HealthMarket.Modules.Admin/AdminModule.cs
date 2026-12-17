using Dapper;
using HealthMarket.BuildingBlocks.Auth;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.BuildingBlocks.Http;
using HealthMarket.BuildingBlocks.Modules;
using HealthMarket.BuildingBlocks.Results;
using HealthMarket.BuildingBlocks.Storage;
using HealthMarket.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace HealthMarket.Modules.Admin;

public sealed record TodayMetrics(int OrdersCreated, int OrdersPaid, long GmvKobo, long CommissionKobo, int PendingPharmacies,
                                  int RxAwaitingReview, int OpenDeliveries, int OutboxBacklog, int FailedWebhooks,
                                  int PendingDoctors, int PendingLabs, int OpenDisputes, int FailedRefunds, int ReconciliationIssues,
                                  int FailedEvents, int AwaitingReturn);

public sealed record OrderHit(Guid Id, string Reference, string Status, string Fulfilment, long TotalKobo, DateTimeOffset CreatedAt,
                              string PharmacyName, string? CustomerName, string? CustomerPhone);

/// <summary>Everything support needs about one order, across modules.</summary>
public sealed record AdminOrderView(OrderHead Order, IReadOnlyList<OrderLineView> Items, IReadOnlyList<HistoryView> History,
                                    DeliveryView? Delivery, IReadOnlyList<PaymentView> Payments, IReadOnlyList<RefundView> Refunds, DisputeView? Dispute);
public sealed record OrderHead(Guid Id, string Reference, string Status, string Fulfilment, DateTimeOffset CreatedAt, long SubtotalKobo,
                               long DeliveryKobo, long ServiceFeeKobo, long TotalKobo, string? DeliveryLine, bool AwaitingReturn, bool RetryRequested,
                               Guid PharmacyId, string PharmacyName, string PharmacyPhone, Guid CustomerId, string? CustomerName, string? CustomerPhone,
                               DateTimeOffset? ReturnedAt);
public sealed record OrderLineView(string ProductName, int Qty, long UnitPriceKobo, bool RxRequired);
public sealed record HistoryView(string? FromStatus, string ToStatus, string? Note, DateTimeOffset At, string? ActorName);
public sealed record DeliveryView(string Status, string? RiderName, string? RiderPhone, DateTimeOffset? AssignedAt, DateTimeOffset? PickedUpAt,
                                  DateTimeOffset? DeliveredAt, string? FailedReason, string? FailedNote, int? FailedDistanceM, DateTimeOffset? ReturnedAt);
public sealed record PaymentView(string Reference, string Status, long AmountKobo, DateTimeOffset CreatedAt, DateTimeOffset? PaidAt);
public sealed record RefundView(Guid Id, long AmountKobo, string Status, string Reason, string? LastError, DateTimeOffset CreatedAt);
public sealed record DisputeView(string Reason, string? Resolution, string? Note, DateTimeOffset CreatedAt);
public sealed record VendorRef(Guid Id, string Name, string Status);
public sealed record FailedEvent(long Id, string Type, int Attempts, string? LastError, DateTimeOffset CreatedAt);
public sealed record AuditRow(DateTimeOffset At, Guid? ActorId, string Action, string Entity, string EntityId);

/// <summary>Operations console. Owns no tables; reads across schemas (ADR-002). Its only write is re-queuing failed platform events.</summary>
public sealed class AdminModule : IModule
{
    public string Name => "admin";

    public void AddServices(IServiceCollection services, IConfiguration configuration) { }

    public void MapEndpoints(IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/admin").WithTags(Tags.Admin).RequireAuthorization(Policies.Admin);
        api.MapApplicantDocumentsAdmin();

        g.MapGet("/metrics/today", async (IDbConnectionFactory db, Microsoft.Extensions.Options.IOptions<HealthMarket.BuildingBlocks.Messaging.OutboxOptions> outbox,
            Microsoft.Extensions.Options.IOptions<HealthMarket.BuildingBlocks.DeploymentOptions> deployment, CancellationToken ct) =>
        {
            var tz = deployment.Value.ResolveTimeZone().Id;
            await using var conn = await db.OpenAsync(ct);
            var m = await conn.QuerySingleAsync<TodayMetrics>(new CommandDefinition("""
                WITH day AS (SELECT date_trunc('day', now() AT TIME ZONE @tz) AT TIME ZONE @tz AS start)
                SELECT
                  (SELECT count(*)::int FROM orders.customer_order, day WHERE created_at >= day.start)                      AS orders_created,
                  (SELECT count(*)::int FROM payments.payment, day WHERE status = 'succeeded' AND paid_at >= day.start)     AS orders_paid,
                  (SELECT coalesce(sum(amount_kobo), 0)::bigint FROM payments.payment, day WHERE status = 'succeeded' AND paid_at >= day.start) AS gmv_kobo,
                  (SELECT coalesce(sum(commission_kobo), 0)::bigint FROM payments.payment, day WHERE status = 'succeeded' AND paid_at >= day.start) AS commission_kobo,
                  (SELECT count(*)::int FROM pharmacy.pharmacy WHERE status = 'pending')                                   AS pending_pharmacies,
                  (SELECT count(*)::int FROM rx.prescription WHERE status IN ('uploaded', 'in_review'))                    AS rx_awaiting_review,
                  (SELECT count(*)::int FROM delivery.job WHERE status IN ('pending', 'assigned', 'picked_up'))            AS open_deliveries,
                  (SELECT count(*)::int FROM platform.outbox WHERE processed_at IS NULL)                                   AS outbox_backlog,
                  (SELECT count(*)::int FROM payments.webhook_inbox WHERE processed_at IS NULL AND error IS NOT NULL)      AS failed_webhooks,
                  (SELECT count(*)::int FROM consult.doctor WHERE status = 'pending')                                      AS pending_doctors,
                  (SELECT count(*)::int FROM lab.lab WHERE status = 'pending')                                             AS pending_labs,
                  (SELECT count(*)::int FROM orders.dispute WHERE resolution IS NULL)                                      AS open_disputes,
                  (SELECT count(*)::int FROM payments.refund WHERE status = 'failed')                                      AS failed_refunds,
                  (SELECT count(*)::int FROM payments.reconciliation_issue WHERE resolved_at IS NULL)                      AS reconciliation_issues,
                  (SELECT count(*)::int FROM platform.outbox WHERE processed_at IS NULL AND attempts >= @max)              AS failed_events,
                  (SELECT count(*)::int FROM orders.customer_order WHERE awaiting_return)                                  AS awaiting_return
                """, new { max = outbox.Value.MaxAttempts, tz }, cancellationToken: ct));
            return TypedResults.Ok(m);
        }).WithSummary("Today's operating numbers (deployment local day)");

        g.MapGet("/events/failed", async (IDbConnectionFactory db, Microsoft.Extensions.Options.IOptions<HealthMarket.BuildingBlocks.Messaging.OutboxOptions> outbox, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var rows = await conn.QueryAsync<FailedEvent>(new CommandDefinition("""
                SELECT id, type, attempts, last_error, created_at FROM platform.outbox
                WHERE processed_at IS NULL AND attempts >= @max ORDER BY id LIMIT 200
                """, new { max = outbox.Value.MaxAttempts }, cancellationToken: ct));
            return Results.Ok(rows.AsList());
        }).WithSummary("Integration events that exhausted their retries (e.g. a refund request the provider kept rejecting)");

        g.MapPost("/events/{id:long}/retry", async (long id, IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var n = await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE platform.outbox SET attempts = 0, available_at = now(), last_error = NULL WHERE id = @id AND processed_at IS NULL",
                new { id }, cancellationToken: ct));
            return n == 0 ? Results.NotFound() : Results.NoContent();
        }).WithSummary("Retry after fixing the cause; handlers that already succeeded are not repeated");

        g.MapGet("/orders", async (string q, IDbConnectionFactory db, CancellationToken ct) =>
        {
            var term = q.Trim().TrimStart('#').Replace(" ", "");
            var reference = System.Text.RegularExpressions.Regex.IsMatch(term, "^[0-9a-fA-F]{6,32}$") ? term.ToLowerInvariant() : null;
            var digits = new string(term.Where(char.IsDigit).ToArray());
            var phoneTail = digits.Length >= 7 ? digits[^Math.Min(10, digits.Length)..] : null;   // 0803 123 4567 and +234 803 … match alike
            if (reference is null && phoneTail is null)
                return Error.Validation("query", "Search by order reference (e.g. #9EC089) or the customer's phone number.").ToProblem();
            await using var conn = await db.OpenAsync(ct);
            var rows = await conn.QueryAsync<(Guid Id, string Status, string Fulfilment, long TotalKobo, DateTimeOffset CreatedAt, string PharmacyName,
                string? CustomerName, string? CustomerPhone)>(new CommandDefinition("""
                SELECT o.id, o.status, o.fulfilment, o.total_kobo, o.created_at, ph.name, u.full_name, u.phone_e164
                FROM orders.customer_order o
                JOIN pharmacy.pharmacy ph ON ph.id = o.pharmacy_id
                JOIN identity.app_user u ON u.id = o.customer_id
                WHERE (@reference::text IS NOT NULL AND (replace(o.id::text, '-', '') LIKE '%' || @reference OR replace(o.id::text, '-', '') LIKE @reference || '%'))
                   OR (@phoneTail::text IS NOT NULL AND u.phone_e164 LIKE '%' || @phoneTail)
                ORDER BY o.created_at DESC LIMIT 50
                """, new { reference, phoneTail }, cancellationToken: ct));
            return Results.Ok(rows.Select(r => new OrderHit(r.Id, OrderReference.Of(r.Id), r.Status, r.Fulfilment, r.TotalKobo, r.CreatedAt,
                r.PharmacyName, r.CustomerName, r.CustomerPhone)).ToList());
        }).WithSummary("Support search: order reference (#9EC089, or the id) or customer phone");

        g.MapGet("/orders/{id:guid}", async Task<IResult> (Guid id, IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            using var multi = await conn.QueryMultipleAsync(new CommandDefinition("""
                SELECT o.id, o.status, o.fulfilment, o.created_at, o.subtotal_kobo, o.delivery_kobo, o.service_fee_kobo, o.total_kobo,
                       o.delivery_address->>'line1' AS delivery_line, o.awaiting_return, o.retry_requested, o.returned_at,
                       ph.id AS pharmacy_id, ph.name AS pharmacy_name, ph.phone_e164 AS pharmacy_phone,
                       u.id AS customer_id, u.full_name AS customer_name, u.phone_e164 AS customer_phone
                FROM orders.customer_order o JOIN pharmacy.pharmacy ph ON ph.id = o.pharmacy_id JOIN identity.app_user u ON u.id = o.customer_id
                WHERE o.id = @id;
                SELECT product_name, qty, unit_price_kobo, rx_required FROM orders.order_item WHERE order_id = @id ORDER BY product_name;
                SELECT h.from_status, h.to_status, h.note, h.at, coalesce(a.full_name, a.phone_e164) AS actor_name
                FROM orders.status_history h LEFT JOIN identity.app_user a ON a.id = h.actor_id WHERE h.order_id = @id ORDER BY h.at;
                SELECT j.status, coalesce(r.full_name, r.phone_e164) AS rider_name, r.phone_e164 AS rider_phone, j.assigned_at, j.picked_up_at, j.delivered_at,
                       j.failed_reason, j.failed_note, j.failed_distance_m, j.returned_at
                FROM delivery.job j LEFT JOIN identity.app_user r ON r.id = j.rider_id WHERE j.order_id = @id;
                SELECT reference, status, amount_kobo, created_at, paid_at FROM payments.payment
                WHERE payable_kind = 'order' AND payable_id = @id ORDER BY created_at;
                SELECT f.id, f.amount_kobo, f.status, f.reason, f.last_error, f.created_at FROM payments.refund f
                WHERE f.payable_kind = 'order' AND f.payable_id = @id ORDER BY f.created_at;
                SELECT reason, resolution, note, created_at FROM orders.dispute WHERE order_id = @id;
                """, new { id }, cancellationToken: ct));
            var head = await multi.ReadSingleOrDefaultAsync<(Guid Id, string Status, string Fulfilment, DateTimeOffset CreatedAt, long SubtotalKobo,
                long DeliveryKobo, long ServiceFeeKobo, long TotalKobo, string? DeliveryLine, bool AwaitingReturn, bool RetryRequested,
                DateTimeOffset? ReturnedAt, Guid PharmacyId, string PharmacyName, string PharmacyPhone, Guid CustomerId, string? CustomerName,
                string? CustomerPhone)>();
            if (head == default) return Results.NotFound();
            var view = new AdminOrderView(
                new OrderHead(head.Id, OrderReference.Of(head.Id), head.Status, head.Fulfilment, head.CreatedAt, head.SubtotalKobo, head.DeliveryKobo,
                    head.ServiceFeeKobo, head.TotalKobo, head.DeliveryLine, head.AwaitingReturn, head.RetryRequested, head.PharmacyId, head.PharmacyName,
                    head.PharmacyPhone, head.CustomerId, head.CustomerName, head.CustomerPhone, head.ReturnedAt),
                (await multi.ReadAsync<OrderLineView>()).AsList(),
                (await multi.ReadAsync<HistoryView>()).AsList(),
                await multi.ReadSingleOrDefaultAsync<DeliveryView>(),
                (await multi.ReadAsync<PaymentView>()).AsList(),
                (await multi.ReadAsync<RefundView>()).AsList(),
                await multi.ReadSingleOrDefaultAsync<DisputeView>());
            return Results.Ok(view);
        }).WithSummary("One order end to end: customer, pharmacy, timeline with who acted, delivery and rider, payments, refunds, dispute");

        // Finance staff (not only admins) need vendor ids to pull payout statements.
        api.MapGet("/admin/vendors", async Task<IResult> (string kind, IDbConnectionFactory db, CancellationToken ct) =>
        {
            var sql = kind switch
            {
                "pharmacy" => "SELECT id, name, status FROM pharmacy.pharmacy WHERE status <> 'pending' ORDER BY name",
                "doctor" => "SELECT id, full_name AS name, status FROM consult.doctor WHERE status <> 'pending' ORDER BY full_name",
                "lab" => "SELECT id, name, status FROM lab.lab WHERE status <> 'pending' ORDER BY name",
                _ => null
            };
            if (sql is null) return Error.Validation("kind", "Use pharmacy, doctor or lab.").ToProblem();
            await using var conn = await db.OpenAsync(ct);
            return Results.Ok((await conn.QueryAsync<VendorRef>(new CommandDefinition(sql, cancellationToken: ct))).AsList());
        }).WithTags(Tags.Admin).RequireAuthorization(Policies.Finance).WithSummary("Approved vendors of one kind, for statements");

        g.MapGet("/audit", async (string entity, string entityId, IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var rows = await conn.QueryAsync<AuditRow>(new CommandDefinition("""
                SELECT at, actor_id, action, entity, entity_id FROM platform.audit_log
                WHERE entity = @entity AND entity_id = @entityId ORDER BY at DESC LIMIT 200
                """, new { entity, entityId }, cancellationToken: ct));
            return TypedResults.Ok(rows.AsList());
        }).WithSummary("Who did what to a record (prescriptions, pharmacies, refunds)");
    }
}
