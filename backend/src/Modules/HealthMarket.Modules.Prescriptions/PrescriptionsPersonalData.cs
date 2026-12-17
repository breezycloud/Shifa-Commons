using Dapper;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.BuildingBlocks.Storage;
using HealthMarket.Contracts;
using Microsoft.Extensions.Options;

namespace HealthMarket.Modules.Prescriptions;

public sealed class PrivacyOptions
{
    public const string Section = "Privacy";
    /// <summary>
    /// Whether erasure also deletes uploaded prescription images and lab result files. Pharmacy and
    /// laboratory record-keeping rules may require keeping them; this is the deploying operator's legal decision.
    /// </summary>
    public bool DeleteClinicalFilesOnErasure { get; set; }
}

internal sealed class PrescriptionsPersonalData(IDbConnectionFactory db, ISecureFileStore files, IOptions<PrivacyOptions> privacy) : IPersonalData
{
    public string Area => "prescriptions";

    public async Task<object?> ExportAsync(Guid userId, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        return (await conn.QueryAsync(new CommandDefinition("""
            SELECT p.id, p.status, p.source, p.prescriber_name, p.facility, p.issued_on, p.valid_until, p.refills_allowed, p.refills_used, p.created_at, p.for_label,
                   (SELECT json_agg(json_build_object('name', i.written_name, 'dosage', i.dosage, 'quantity', i.quantity))
                    FROM rx.prescription_item i WHERE i.prescription_id = p.id) AS items
            FROM rx.prescription p WHERE p.patient_id = @userId ORDER BY p.created_at
            """, new { userId }, cancellationToken: ct))).AsList();
    }

    public Task<string?> OpenObligationAsync(Guid userId, CancellationToken ct) => Task.FromResult<string?>(null);

    public async Task EraseAsync(Guid userId, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE rx.prescription SET patient_note = NULL, for_dependant_id = NULL, for_label = NULL WHERE patient_id = @userId", new { userId }, cancellationToken: ct));
        if (!privacy.Value.DeleteClinicalFilesOnErasure) return;
        var keys = (await conn.QueryAsync<string>(new CommandDefinition("""
            SELECT file_key FROM rx.prescription WHERE patient_id = @userId AND file_key IS NOT NULL AND status <> 'approved'
            """, new { userId }, cancellationToken: ct))).AsList();
        foreach (var key in keys) await files.DeleteAsync(key, ct);
    }
}
