using System.Data;
using System.Text.Json;
using Dapper;

namespace HealthMarket.BuildingBlocks.Auditing;

/// <summary>
/// Append-only audit trail for regulated actions (prescription decisions, vendor approval,
/// refunds, commission changes). Written in the caller's transaction.
/// </summary>
public interface IAuditLog
{
    Task WriteAsync(IDbConnection conn, IDbTransaction tx, AuditEntry entry, CancellationToken ct);
}

public sealed record AuditEntry(Guid? ActorId, string Action, string Entity, string EntityId, object? Before = null, object? After = null);

internal sealed class AuditLog : IAuditLog
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public Task WriteAsync(IDbConnection conn, IDbTransaction tx, AuditEntry e, CancellationToken ct) =>
        conn.ExecuteAsync(new CommandDefinition("""
            INSERT INTO platform.audit_log (actor_id, action, entity, entity_id, before, after)
            VALUES (@ActorId, @Action, @Entity, @EntityId, @before::jsonb, @after::jsonb)
            """,
            new
            {
                e.ActorId, e.Action, e.Entity, e.EntityId,
                before = e.Before is null ? null : JsonSerializer.Serialize(e.Before, Json),
                after = e.After is null ? null : JsonSerializer.Serialize(e.After, Json)
            }, tx, cancellationToken: ct));
}
