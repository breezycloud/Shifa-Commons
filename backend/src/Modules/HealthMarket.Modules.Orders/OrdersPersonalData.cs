using Dapper;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.Contracts;

namespace HealthMarket.Modules.Orders;

/// <summary>Orders are sales records (kept for tax and pharmacy audit); erasure removes the delivery address snapshot.</summary>
internal sealed class OrdersPersonalData(IDbConnectionFactory db) : IPersonalData
{
    public string Area => "orders";

    public async Task<object?> ExportAsync(Guid userId, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        return (await conn.QueryAsync(new CommandDefinition("""
            SELECT o.id, o.status, o.fulfilment, o.delivery_address, o.total_kobo, o.created_at, o.for_label,
                   (SELECT json_agg(json_build_object('product', i.product_name, 'qty', i.qty, 'unitPriceKobo', i.unit_price_kobo))
                    FROM orders.order_item i WHERE i.order_id = o.id) AS items
            FROM orders.customer_order o WHERE o.customer_id = @userId ORDER BY o.created_at
            """, new { userId }, cancellationToken: ct))).AsList();
    }

    public async Task<string?> OpenObligationAsync(Guid userId, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var open = await conn.ExecuteScalarAsync<int>(new CommandDefinition("""
            SELECT count(*)::int FROM orders.customer_order
            WHERE customer_id = @userId AND status IN ('placed', 'accepted', 'preparing', 'ready', 'out_for_delivery', 'delivered', 'disputed')
            """, new { userId }, cancellationToken: ct));
        return open > 0 ? $"You have {open} order(s) in progress. Wait until they are completed or cancelled." : null;
    }

    public async Task EraseAsync(Guid userId, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE orders.customer_order SET delivery_address = NULL, for_dependant_id = NULL, for_label = NULL WHERE customer_id = @userId;
            UPDATE orders.rating SET comment = NULL WHERE customer_id = @userId;
            UPDATE orders.dispute SET reason = '[erased]' WHERE order_id IN (SELECT id FROM orders.customer_order WHERE customer_id = @userId);
            UPDATE orders.customer_order SET status = 'cancelled', cancel_reason = 'Account deleted' WHERE customer_id = @userId AND status = 'pending_payment';
            """, new { userId }, cancellationToken: ct));
    }
}
