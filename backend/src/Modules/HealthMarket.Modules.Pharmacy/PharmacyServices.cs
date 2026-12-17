using System.Data;
using Dapper;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.Contracts;

namespace HealthMarket.Modules.Pharmacy;

internal sealed class PharmacyDirectory(IDbConnectionFactory db) : IPharmacyDirectory
{
    public async Task<PharmacyInfo?> GetAsync(Guid pharmacyId, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<PharmacyInfo>(new CommandDefinition("""
            SELECT id, name, status, phone_e164, ST_Y(location::geometry) AS lat, ST_X(location::geometry) AS lng,
                   region_id, gateway_subaccount, address_line
            FROM pharmacy.pharmacy WHERE id = @pharmacyId
            """, new { pharmacyId }, cancellationToken: ct));
    }
}

internal sealed class StockReservations : IStockReservations
{
    public async Task<IReadOnlyList<ReservedLine>?> ReserveAsync(IDbConnection conn, IDbTransaction tx, Guid pharmacyId,
        IReadOnlyList<StockLine> lines, CancellationToken ct)
    {
        // One statement: each row is decremented only if enough stock remains, so concurrent
        // orders can never oversell. Fewer rows back than lines means at least one line was short.
        var reserved = (await conn.QueryAsync<ReservedLine>(new CommandDefinition("""
            UPDATE pharmacy.listing l
            SET stock_qty = l.stock_qty - x.qty, updated_at = now()
            FROM unnest(@ids::uuid[], @qtys::int[]) AS x(product_id, qty)
            WHERE l.pharmacy_id = @pharmacyId
              AND l.product_id = x.product_id
              AND l.stock_qty >= x.qty
              AND EXISTS (SELECT 1 FROM pharmacy.pharmacy p WHERE p.id = @pharmacyId AND p.status = 'active')
            RETURNING l.product_id, x.qty, l.price_kobo AS unit_price_kobo
            """, new { pharmacyId, ids = lines.Select(l => l.ProductId).ToArray(), qtys = lines.Select(l => l.Qty).ToArray() },
            tx, cancellationToken: ct))).AsList();

        return reserved.Count == lines.Count ? reserved : null;
    }

    public Task ReleaseAsync(IDbConnection conn, IDbTransaction tx, Guid pharmacyId, IReadOnlyList<StockLine> lines, CancellationToken ct) =>
        conn.ExecuteAsync(new CommandDefinition("""
            UPDATE pharmacy.listing l
            SET stock_qty = l.stock_qty + x.qty, updated_at = now()
            FROM unnest(@ids::uuid[], @qtys::int[]) AS x(product_id, qty)
            WHERE l.pharmacy_id = @pharmacyId AND l.product_id = x.product_id
            """, new { pharmacyId, ids = lines.Select(l => l.ProductId).ToArray(), qtys = lines.Select(l => l.Qty).ToArray() },
            tx, cancellationToken: ct));
}
