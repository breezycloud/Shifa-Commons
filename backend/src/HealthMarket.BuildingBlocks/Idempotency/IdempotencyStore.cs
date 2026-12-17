using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using HealthMarket.BuildingBlocks.Data;
using Microsoft.AspNetCore.Http;

namespace HealthMarket.BuildingBlocks.Idempotency;

public abstract record IdempotencyStart
{
    /// <summary>First time this key is seen: do the work, then call CompleteAsync.</summary>
    public sealed record Started : IdempotencyStart;
    /// <summary>Same key, same request, already finished: return the stored response.</summary>
    public sealed record Replay(string ResponseJson) : IdempotencyStart;
    /// <summary>Same key reused for a different request, or the original is still running.</summary>
    public sealed record Conflict(string Reason) : IdempotencyStart;
}

/// <summary>
/// Client-supplied <c>Idempotency-Key</c> protection for money-moving and order-creating calls.
/// Keys are scoped per user and expire after 24 hours.
/// </summary>
public interface IIdempotencyStore
{
    Task<IdempotencyStart> TryStartAsync(Guid userId, string key, object request, CancellationToken ct);
    Task CompleteAsync(Guid userId, string key, object response, CancellationToken ct);
    Task AbandonAsync(Guid userId, string key, CancellationToken ct);
}

internal sealed class IdempotencyStore(IDbConnectionFactory db) : IIdempotencyStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<IdempotencyStart> TryStartAsync(Guid userId, string key, object request, CancellationToken ct)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(request, request.GetType(), Json)));
        await using var conn = await db.OpenAsync(ct);

        var inserted = await conn.ExecuteAsync(new CommandDefinition("""
            INSERT INTO platform.idempotency_key (user_id, key, request_hash)
            VALUES (@userId, @key, @hash)
            ON CONFLICT (user_id, key) DO NOTHING
            """, new { userId, key, hash }, cancellationToken: ct));
        if (inserted == 1) return new IdempotencyStart.Started();

        var existing = await conn.QuerySingleAsync<(byte[] RequestHash, string? Response)>(new CommandDefinition("""
            SELECT request_hash, response::text FROM platform.idempotency_key WHERE user_id = @userId AND key = @key
            """, new { userId, key }, cancellationToken: ct));

        if (!existing.RequestHash.AsSpan().SequenceEqual(hash))
            return new IdempotencyStart.Conflict("This Idempotency-Key was already used for a different request.");
        return existing.Response is null
            ? new IdempotencyStart.Conflict("The original request with this Idempotency-Key is still being processed.")
            : new IdempotencyStart.Replay(existing.Response);
    }

    public async Task CompleteAsync(Guid userId, string key, object response, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE platform.idempotency_key SET response = @json::jsonb WHERE user_id = @userId AND key = @key",
            new { userId, key, json = JsonSerializer.Serialize(response, response.GetType(), Json) }, cancellationToken: ct));
    }

    public async Task AbandonAsync(Guid userId, string key, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            "DELETE FROM platform.idempotency_key WHERE user_id = @userId AND key = @key AND response IS NULL",
            new { userId, key }, cancellationToken: ct));
    }
}

public static class IdempotencyHeader
{
    public const string Name = "Idempotency-Key";

    public static string? Read(HttpContext http)
    {
        var value = http.Request.Headers[Name].ToString();
        return value.Length is >= 8 and <= 100 ? value : null;
    }
}
