using Dapper;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.Contracts;

namespace HealthMarket.Modules.Consultations;

/// <summary>Consult notes and chat are clinical records (kept); erasure removes the free-text reason and cancels future holds.</summary>
internal sealed class ConsultPersonalData(IDbConnectionFactory db) : IPersonalData
{
    public string Area => "consultations";

    public async Task<object?> ExportAsync(Guid userId, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        return (await conn.QueryAsync(new CommandDefinition("""
            SELECT b.id, d.full_name AS doctor, b.starts_at, b.mode, b.status, b.reason, b.notes, b.fee_kobo, b.for_label,
                   (SELECT json_agg(json_build_object('from', m.sender_role, 'body', m.body, 'at', m.created_at) ORDER BY m.id)
                    FROM consult.message m WHERE m.booking_id = b.id) AS messages
            FROM consult.booking b JOIN consult.doctor d ON d.id = b.doctor_id WHERE b.patient_id = @userId ORDER BY b.starts_at
            """, new { userId }, cancellationToken: ct))).AsList();
    }

    public async Task<string?> OpenObligationAsync(Guid userId, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var open = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT count(*)::int FROM consult.booking WHERE patient_id = @userId AND status IN ('confirmed', 'in_progress')", new { userId }, cancellationToken: ct));
        return open > 0 ? "You have upcoming or ongoing consults. Cancel them first (refund rules apply)." : null;
    }

    public async Task EraseAsync(Guid userId, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE consult.booking SET reason = NULL, for_dependant_id = NULL, for_label = NULL WHERE patient_id = @userId;
            UPDATE consult.booking SET status = 'cancelled', cancel_reason = 'Account deleted' WHERE patient_id = @userId AND status = 'pending_payment';
            """, new { userId }, cancellationToken: ct));
    }
}
