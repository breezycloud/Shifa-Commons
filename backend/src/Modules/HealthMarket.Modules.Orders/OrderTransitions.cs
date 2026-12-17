using System.Text.Json;
using Dapper;
using HealthMarket.BuildingBlocks.Messaging;
using HealthMarket.BuildingBlocks.Results;
using HealthMarket.Contracts;
using Npgsql;

namespace HealthMarket.Modules.Orders;

public sealed record DeliveryAddress(string Line1, string? Landmark, double Lat, double Lng);

/// <param name="AwaitingReturn">A failed delivery's package is still on its way back to the pharmacy.</param>
internal sealed record OrderRow(Guid Id, Guid CustomerId, Guid PharmacyId, string Status, string Fulfilment, Guid? RxId,
                                string? DeliveryAddress, long DeliveryKobo, string PickupCode, bool AwaitingReturn, bool RetryRequested);

/// <summary>
/// Every status change goes through here: row lock, legality check, history, stock release
/// and integration events, all in the caller's transaction.
/// </summary>
internal sealed class OrderTransitions(IOutbox outbox, IStockReservations stock, IProductCatalogue catalogue)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<Result<OrderRow>> ApplyAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid orderId, string to,
        Guid? actorId, string? note, Func<OrderRow, Error?>? authorize, CancellationToken ct)
    {
        var order = await conn.QuerySingleOrDefaultAsync<OrderRow>(new CommandDefinition("""
            SELECT id, customer_id, pharmacy_id, status, fulfilment, rx_id, delivery_address::text AS delivery_address,
                   delivery_kobo, pickup_code, awaiting_return, retry_requested
            FROM orders.customer_order WHERE id = @orderId FOR UPDATE
            """, new { orderId }, tx, cancellationToken: ct));
        if (order is null) return Error.NotFound("order_not_found", "Order not found.");
        if (authorize?.Invoke(order) is { } denied) return denied;
        if (order.Status == to) return order;   // idempotent repeat
        if (!OrderStatus.CanMove(order.Status, to))
            return Error.Conflict("invalid_transition", $"An order that is '{order.Status}' cannot become '{to}'.");

        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE orders.customer_order
            SET status = @to, updated_at = now(), cancel_reason = CASE WHEN @releases THEN @note ELSE cancel_reason END
            WHERE id = @orderId;
            INSERT INTO orders.status_history (order_id, from_status, to_status, actor_id, note)
            VALUES (@orderId, @from, @to, @actorId, @note);
            """, new { orderId, to, from = order.Status, actorId, note, releases = OrderStatus.ReleasesStock(to) }, tx, cancellationToken: ct));

        // A package still travelling back after a failed delivery is restocked when the pharmacy receives it.
        if (OrderStatus.ReleasesStock(to) && !order.AwaitingReturn)
            await ReleaseStockAsync(conn, tx, order, ct);

        var wasPaid = order.Status != OrderStatus.PendingPayment;
        await outbox.EnqueueAsync(conn, tx, new OrderStatusChanged(orderId, order.CustomerId, order.PharmacyId, order.Status, to, wasPaid), ct);

        if (to == OrderStatus.Placed && order.RxId is { } rxId)
            await outbox.EnqueueAsync(conn, tx, new PrescriptionFilled(rxId, orderId), ct);

        if (to == OrderStatus.Ready && order.Fulfilment == "delivery" && order.DeliveryAddress is not null)
        {
            var addr = JsonSerializer.Deserialize<DeliveryAddress>(order.DeliveryAddress, Json)!;
            // Cold-chain items (e.g. insulin, some vaccines) may only go with riders who carry a cold box.
            var productIds = (await conn.QueryAsync<Guid>(new CommandDefinition(
                "SELECT product_id FROM orders.order_item WHERE order_id = @orderId", new { orderId }, tx, cancellationToken: ct))).ToArray();
            var coldChain = (await catalogue.GetAsync(productIds, ct)).Values.Any(p => p.ColdChain);
            await outbox.EnqueueAsync(conn, tx, new OrderReadyForPickup(
                orderId, order.PharmacyId, order.CustomerId, addr.Lat, addr.Lng, order.DeliveryKobo, order.PickupCode, coldChain,
                addr.Line1, addr.Landmark), ct);
        }

        return order with { Status = to };
    }

    public async Task ReleaseStockAsync(NpgsqlConnection conn, NpgsqlTransaction tx, OrderRow order, CancellationToken ct)
    {
        var lines = (await conn.QueryAsync<StockLine>(new CommandDefinition(
            "SELECT product_id, qty FROM orders.order_item WHERE order_id = @Id", order, tx, cancellationToken: ct))).AsList();
        await stock.ReleaseAsync(conn, tx, order.PharmacyId, lines, ct);
    }
}
