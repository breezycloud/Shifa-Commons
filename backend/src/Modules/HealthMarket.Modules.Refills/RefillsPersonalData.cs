using Dapper;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.Contracts;

namespace HealthMarket.Modules.Refills;

internal sealed class RefillsPersonalData(IDbConnectionFactory db) : IPersonalData
{
    public string Area => "refills";

    public async Task<object?> ExportAsync(Guid userId, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        return (await conn.QueryAsync(new CommandDefinition("""
            SELECT id, pharmacy_id, items, interval_days, next_run_on, status, hold_reason, delivery_address, created_at
            FROM refills.plan WHERE patient_id = @userId ORDER BY created_at
            """, new { userId }, cancellationToken: ct))).AsList();
    }

    public Task<string?> OpenObligationAsync(Guid userId, CancellationToken ct) => Task.FromResult<string?>(null);

    public async Task EraseAsync(Guid userId, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE refills.plan SET status = 'cancelled', delivery_address = '{}'::jsonb, updated_at = now() WHERE patient_id = @userId
            """, new { userId }, cancellationToken: ct));
    }
}
