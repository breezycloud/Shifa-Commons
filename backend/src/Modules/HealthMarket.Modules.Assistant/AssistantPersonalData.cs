using Dapper;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.Contracts;

namespace HealthMarket.Modules.Assistant;

internal sealed class AssistantPersonalData(IDbConnectionFactory db) : IPersonalData
{
    public string Area => "assistant";

    public async Task<object?> ExportAsync(Guid userId, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        return (await conn.QueryAsync(new CommandDefinition("""
            SELECT c.id AS conversation_id, m.role, m.content, m.created_at
            FROM assistant.conversation c JOIN assistant.message m ON m.conversation_id = c.id
            WHERE c.user_id = @userId ORDER BY c.created_at, m.id
            """, new { userId }, cancellationToken: ct))).AsList();
    }

    public Task<string?> OpenObligationAsync(Guid userId, CancellationToken ct) => Task.FromResult<string?>(null);

    public async Task EraseAsync(Guid userId, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("""
            DELETE FROM assistant.conversation WHERE user_id = @userId;
            DELETE FROM assistant.daily_usage WHERE user_id = @userId;
            """, new { userId }, cancellationToken: ct));
    }
}
