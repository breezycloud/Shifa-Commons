using Dapper;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.Contracts;

namespace HealthMarket.Modules.Notifications;

internal sealed class NotificationsPersonalData(IDbConnectionFactory db) : IPersonalData
{
    public string Area => "notifications";

    public async Task<object?> ExportAsync(Guid userId, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var devices = (await conn.QueryAsync(new CommandDefinition(
            "SELECT platform, created_at, last_seen_at FROM notify.device WHERE user_id = @userId", new { userId }, cancellationToken: ct))).AsList();
        var settings = await Notifier.LoadSettingsAsync(conn, userId, ct);
        return new { devices, settings };
    }

    public Task<string?> OpenObligationAsync(Guid userId, CancellationToken ct) => Task.FromResult<string?>(null);

    public async Task EraseAsync(Guid userId, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("DELETE FROM notify.device WHERE user_id = @userId; DELETE FROM notify.preference WHERE user_id = @userId", new { userId }, cancellationToken: ct));
    }
}
