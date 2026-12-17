using System.Collections.Concurrent;
using System.Data;
using System.Text.Json;
using Dapper;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HealthMarket.BuildingBlocks.Messaging;

public interface IIntegrationEventHandler<in TEvent> where TEvent : IIntegrationEvent
{
    Task HandleAsync(TEvent evt, CancellationToken ct);
}

/// <summary>
/// Writes events in the caller's transaction so state change and event commit together.
/// The <see cref="OutboxDispatcher"/> delivers them afterwards (at-least-once: handlers must be idempotent).
/// </summary>
public interface IOutbox
{
    Task EnqueueAsync(IDbConnection connection, IDbTransaction transaction, IIntegrationEvent evt, CancellationToken ct);
}

internal sealed class Outbox : IOutbox
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public Task EnqueueAsync(IDbConnection connection, IDbTransaction transaction, IIntegrationEvent evt, CancellationToken ct) =>
        connection.ExecuteAsync(new CommandDefinition(
            "INSERT INTO platform.outbox (type, payload) VALUES (@type, @payload::jsonb)",
            new { type = evt.GetType().Name, payload = JsonSerializer.Serialize(evt, evt.GetType(), Json) },
            transaction, cancellationToken: ct));
}

public sealed class OutboxOptions
{
    public bool Enabled { get; set; } = true;
    public int BatchSize { get; set; } = 50;
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(2);
    public int MaxAttempts { get; set; } = 10;
}

internal sealed class OutboxDispatcher(
    IDbConnectionFactory db,
    IServiceScopeFactory scopes,
    IOptions<OutboxOptions> options,
    ILogger<OutboxDispatcher> log) : BackgroundService
{
    private static readonly ConcurrentDictionary<string, Type?> Types = new();

    private sealed record Row(long Id, string Type, string Payload, int Attempts);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled) return;
        while (!stoppingToken.IsCancellationRequested)
        {
            var handled = 0;
            try { handled = await DispatchBatchAsync(stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogError(ex, "Outbox batch failed"); }

            if (handled == 0)
                await Task.Delay(options.Value.PollInterval, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    internal async Task<int> DispatchBatchAsync(CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        // SKIP LOCKED lets several API instances dispatch concurrently without double-claiming rows.
        var rows = (await conn.QueryAsync<Row>(new CommandDefinition("""
            SELECT id, type, payload::text AS payload, attempts
            FROM platform.outbox
            WHERE processed_at IS NULL AND attempts < @max AND available_at <= now()
            ORDER BY id
            LIMIT @batch
            FOR UPDATE SKIP LOCKED
            """, new { max = options.Value.MaxAttempts, batch = options.Value.BatchSize }, tx, cancellationToken: ct))).AsList();

        foreach (var row in rows)
        {
            try
            {
                await DeliverAsync(conn, tx, row, ct);
                await conn.ExecuteAsync(new CommandDefinition(
                    "UPDATE platform.outbox SET processed_at = now() WHERE id = @Id", row, tx, cancellationToken: ct));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogWarning(ex, "Outbox message {Id} ({Type}) failed on attempt {Attempt}", row.Id, row.Type, row.Attempts + 1);
                // Exponential backoff: 2^attempts seconds, capped at 1 hour.
                await conn.ExecuteAsync(new CommandDefinition("""
                    UPDATE platform.outbox
                    SET attempts = attempts + 1, last_error = left(@error, 2000),
                        available_at = now() + make_interval(secs => least(3600, power(2, attempts + 1)))
                    WHERE id = @id
                    """, new { id = row.Id, error = ex.Message }, tx, cancellationToken: ct));
            }
        }

        await tx.CommitAsync(ct);
        return rows.Count;
    }

    private async Task DeliverAsync(System.Data.IDbConnection conn, System.Data.IDbTransaction tx, Row row, CancellationToken ct)
    {
        var type = Types.GetOrAdd(row.Type, name =>
            typeof(IIntegrationEvent).Assembly.GetTypes().FirstOrDefault(t => t.Name == name && typeof(IIntegrationEvent).IsAssignableFrom(t)));
        if (type is null)
        {
            log.LogError("Unknown outbox event type {Type}; marking processed", row.Type);
            return;
        }

        var evt = JsonSerializer.Deserialize(row.Payload, type, Outbox.Json)!;
        var handlerType = typeof(IIntegrationEventHandler<>).MakeGenericType(type);

        var done = (await conn.QueryAsync<string>(new CommandDefinition(
            "SELECT handler FROM platform.outbox_handled WHERE outbox_id = @Id", row, tx, cancellationToken: ct))).ToHashSet();

        await using var scope = scopes.CreateAsyncScope();
        foreach (var handler in scope.ServiceProvider.GetServices(handlerType))
        {
            var name = handler!.GetType().FullName!;
            if (done.Contains(name)) continue;   // succeeded on an earlier attempt
            var task = (Task)handlerType.GetMethod(nameof(IIntegrationEventHandler<IIntegrationEvent>.HandleAsync))!
                .Invoke(handler, [evt, ct])!;
            await task;
            // Recorded in the dispatcher's transaction, which commits even when a later handler fails.
            await conn.ExecuteAsync(new CommandDefinition(
                "INSERT INTO platform.outbox_handled (outbox_id, handler) VALUES (@id, @name) ON CONFLICT DO NOTHING",
                new { id = row.Id, name }, tx, cancellationToken: ct));
        }
    }
}
