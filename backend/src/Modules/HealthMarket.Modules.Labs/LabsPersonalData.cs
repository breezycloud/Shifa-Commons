using Dapper;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.Contracts;

namespace HealthMarket.Modules.Labs;

internal sealed class LabsPersonalData(IDbConnectionFactory db) : IPersonalData
{
    public string Area => "labs";

    public async Task<object?> ExportAsync(Guid userId, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        return (await conn.QueryAsync(new CommandDefinition("""
            SELECT b.id, l.name AS lab, b.mode, b.window_start, b.status, b.total_kobo, b.address, b.for_label,
                   (SELECT json_agg(r.id) FROM lab.result r WHERE r.booking_id = b.id) AS result_ids
            FROM lab.booking b JOIN lab.lab l ON l.id = b.lab_id WHERE b.patient_id = @userId ORDER BY b.created_at
            """, new { userId }, cancellationToken: ct))).AsList();
    }

    public async Task<string?> OpenObligationAsync(Guid userId, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var open = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT count(*)::int FROM lab.booking WHERE patient_id = @userId AND status IN ('confirmed', 'sample_collected', 'processing')",
            new { userId }, cancellationToken: ct));
        return open > 0 ? "You have lab tests in progress. Wait for your results first." : null;
    }

    public async Task EraseAsync(Guid userId, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE lab.booking SET address = NULL, for_dependant_id = NULL, for_label = NULL WHERE patient_id = @userId;
            UPDATE lab.booking SET status = 'cancelled', cancel_reason = 'Account deleted' WHERE patient_id = @userId AND status = 'pending_payment';
            """, new { userId }, cancellationToken: ct));
    }
}
