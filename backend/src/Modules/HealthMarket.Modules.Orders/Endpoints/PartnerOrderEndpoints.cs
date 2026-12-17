using Dapper;
using HealthMarket.BuildingBlocks.Auth;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.BuildingBlocks.Http;
using HealthMarket.BuildingBlocks.Messaging;
using HealthMarket.BuildingBlocks.Results;
using HealthMarket.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;

namespace HealthMarket.Modules.Orders.Endpoints;

public sealed record PartnerOrderItem(Guid ProductId, string ProductName, int Qty, long UnitPriceKobo, bool RxRequired);
/// <param name="AwaitingReturn">A failed delivery is on its way back: confirm with POST /partner/orders/{id}/returned.</param>
public sealed record PartnerOrder(Guid Id, string Status, string Fulfilment, long SubtotalKobo, Guid? PrescriptionId,
                                  DateTimeOffset CreatedAt, IReadOnlyList<PartnerOrderItem> Items, bool AwaitingReturn, bool RetryRequested, string? ForLabel = null);
public sealed record PartnerAction(string? Reason, string? PickupCode);

internal static class PartnerOrderEndpoints
{
    // Route verb -> target status.
    private static readonly Dictionary<string, string> Actions = new()
    {
        ["accept"] = OrderStatus.Accepted,
        ["reject"] = OrderStatus.Rejected,
        ["preparing"] = OrderStatus.Preparing,
        ["ready"] = OrderStatus.Ready,
        ["collected"] = OrderStatus.Completed,
    };

    public static void MapPartnerOrderEndpoints(this IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/partner").WithTags(Tags.Partner).RequireAuthorization(Policies.PharmacyStaff);

        g.MapGet("/pharmacies/{pharmacyId:guid}/orders", async Task<Results<Ok<List<PartnerOrder>>, ForbidHttpResult>> (
            Guid pharmacyId, ICurrentUser me, IDbConnectionFactory db, CancellationToken ct) =>
        {
            if (!me.ActsFor(PartnerKinds.Pharmacy, pharmacyId)) return TypedResults.Forbid();
            await using var conn = await db.OpenAsync(ct);
            using var multi = await conn.QueryMultipleAsync(new CommandDefinition("""
                SELECT o.id, o.status, o.fulfilment, o.subtotal_kobo, o.rx_id AS prescription_id, o.created_at, o.awaiting_return, o.retry_requested, o.for_label
                FROM orders.customer_order o
                WHERE o.pharmacy_id = @pharmacyId
                  AND (o.status IN ('placed', 'accepted', 'preparing', 'ready', 'delivery_failed') OR o.awaiting_return)
                ORDER BY o.created_at;
                SELECT i.order_id, i.product_id, i.product_name, i.qty, i.unit_price_kobo, i.rx_required
                FROM orders.order_item i JOIN orders.customer_order o ON o.id = i.order_id
                WHERE o.pharmacy_id = @pharmacyId
                  AND (o.status IN ('placed', 'accepted', 'preparing', 'ready', 'delivery_failed') OR o.awaiting_return);
                """, new { pharmacyId }, cancellationToken: ct));
            var heads = (await multi.ReadAsync<(Guid Id, string Status, string Fulfilment, long SubtotalKobo, Guid? PrescriptionId, DateTimeOffset CreatedAt,
                bool AwaitingReturn, bool RetryRequested, string? ForLabel)>()).AsList();
            var items = (await multi.ReadAsync<(Guid OrderId, Guid ProductId, string ProductName, int Qty, long UnitPriceKobo, bool RxRequired)>())
                .ToLookup(i => i.OrderId, i => new PartnerOrderItem(i.ProductId, i.ProductName, i.Qty, i.UnitPriceKobo, i.RxRequired));
            return TypedResults.Ok(heads.Select(h => new PartnerOrder(h.Id, h.Status, h.Fulfilment, h.SubtotalKobo, h.PrescriptionId, h.CreatedAt,
                items[h.Id].ToList(), h.AwaitingReturn, h.RetryRequested, h.ForLabel)).ToList());
        }).WithSummary("Open orders (paid and not yet handed over, or coming back after a failed delivery), oldest first");

        g.MapPost("/orders/{id:guid}/returned", async (Guid id, ICurrentUser me, IDbConnectionFactory db, OrderTransitions transitions, IOutbox outbox,
            CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var order = await conn.QuerySingleOrDefaultAsync<OrderRow>(new CommandDefinition("""
                SELECT id, customer_id, pharmacy_id, status, fulfilment, rx_id, delivery_address::text AS delivery_address,
                       delivery_kobo, pickup_code, awaiting_return, retry_requested
                FROM orders.customer_order WHERE id = @id FOR UPDATE
                """, new { id }, tx, cancellationToken: ct));
            if (order is null || !me.ActsFor(PartnerKinds.Pharmacy, order.PharmacyId)) return Error.NotFound("order_not_found", "Order not found.").ToProblem();
            if (!order.AwaitingReturn) return Error.Conflict("not_awaiting_return", "This order is not on its way back.").ToProblem();

            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE orders.customer_order SET awaiting_return = false, returned_at = now() WHERE id = @id", new { id }, tx, cancellationToken: ct));
            await outbox.EnqueueAsync(conn, tx, new DeliveryReturned(id, order.PharmacyId), ct);

            if (order.Status == OrderStatus.Cancelled)
                await transitions.ReleaseStockAsync(conn, tx, order, ct);            // cancelled while travelling back: restock now
            else if (order.Status == OrderStatus.DeliveryFailed && order.RetryRequested)
            {
                var sent = await transitions.ApplyAsync(conn, tx, id, OrderStatus.Ready, me.Id, "Back at the pharmacy. Sending it again.", null, ct);
                if (!sent.IsSuccess) return sent.Error!.ToProblem();
                await conn.ExecuteAsync(new CommandDefinition(
                    "UPDATE orders.customer_order SET retry_requested = false WHERE id = @id", new { id }, tx, cancellationToken: ct));
            }
            await tx.CommitAsync(ct);
            return Results.NoContent();
        }).WithSummary("Confirm a failed delivery's package is back: restocks a cancelled order or sends a re-requested one out again");

        g.MapPost("/orders/{id:guid}/{action}", async (
            Guid id, string action, PartnerAction req, ICurrentUser me, IDbConnectionFactory db, OrderTransitions transitions, CancellationToken ct) =>
        {
            if (!Actions.TryGetValue(action, out var to))
                return Error.NotFound("unknown_action", $"Unknown action '{action}'. Use: {string.Join(", ", Actions.Keys)}.").ToProblem();
            if (to == OrderStatus.Rejected && string.IsNullOrWhiteSpace(req.Reason))
                return Error.Validation("reason_required", "Tell the customer why the order was rejected.").ToProblem();

            await using var conn = await db.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var result = await transitions.ApplyAsync(conn, tx, id, to, me.Id, req.Reason, order =>
            {
                if (!me.ActsFor(PartnerKinds.Pharmacy, order.PharmacyId)) return Error.NotFound("order_not_found", "Order not found.");
                if (to == OrderStatus.Completed && order.Fulfilment != "pickup")
                    return Error.Conflict("not_pickup", "Delivery orders are completed by the rider handover.");
                if (to == OrderStatus.Completed && req.PickupCode != order.PickupCode)
                    return Error.Validation("pickup_code_wrong", "The pickup code does not match. Ask the customer to show it from the app.");
                return null;
            }, ct);
            if (!result.IsSuccess) return result.Error!.ToProblem();
            await tx.CommitAsync(ct);
            return Results.NoContent();
        }).WithSummary("accept | reject (reason) | preparing | ready | collected (pickupCode)");
    }
}
