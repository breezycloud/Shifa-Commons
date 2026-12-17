using Dapper;
using HealthMarket.BuildingBlocks.Data;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HealthMarket.BuildingBlocks.Messaging;

/// <summary>
/// Daily upkeep that must not depend on deployments happening: keeps monthly partitions three
/// months ahead (otherwise rows fall into the DEFAULT partition and later partition creation
/// fails), drops expired GPS partitions, and trims idempotency keys and delivered outbox rows.
/// Financial (ledger) and audit partitions are never dropped here.
/// </summary>
internal sealed class PlatformMaintenance(IDbConnectionFactory db, IOptions<WorkerOptions> workers, ILogger<PlatformMaintenance> log)
    : PeriodicWorker(log, workers)
{
    protected override TimeSpan Interval => TimeSpan.FromHours(6);

    protected override async Task RunOnceAsync(CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("""
            SELECT platform.ensure_monthly_partitions('platform.audit_log', 3);
            SELECT platform.ensure_monthly_partitions('payments.ledger_entry', 3);
            SELECT platform.ensure_monthly_partitions('delivery.rider_ping', 3);
            """, cancellationToken: ct));

        var dropped = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT platform.drop_partitions_older_than('delivery.rider_ping', 3)", cancellationToken: ct));
        if (dropped > 0) log.LogInformation("Dropped {Count} rider GPS partitions older than 3 months", dropped);

        await conn.ExecuteAsync(new CommandDefinition("""
            DELETE FROM platform.idempotency_key WHERE created_at < now() - interval '2 days';
            DELETE FROM platform.outbox WHERE processed_at < now() - interval '14 days';
            """, cancellationToken: ct));
    }
}
