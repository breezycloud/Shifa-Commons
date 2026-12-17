using Dapper;
using HealthMarket.BuildingBlocks.Auth;
using HealthMarket.BuildingBlocks.Data;
using Microsoft.Extensions.Caching.Memory;

namespace HealthMarket.Modules.Identity;

/// <summary>Reads the account's status, remembering the answer for a short time so staff requests do not each cost a query.</summary>
internal sealed class AccountStatus(IDbConnectionFactory db, IMemoryCache cache) : IAccountStatus
{
    public TimeSpan Ttl => TimeSpan.FromSeconds(30);

    public async Task<bool> IsActiveAsync(Guid userId, CancellationToken ct)
    {
        if (cache.TryGetValue(Key(userId), out bool active)) return active;
        await using var conn = await db.OpenAsync(ct);
        active = await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT EXISTS (SELECT 1 FROM identity.app_user WHERE id = @userId AND status = 'active')", new { userId }, cancellationToken: ct));
        cache.Set(Key(userId), active, Ttl);
        return active;
    }

    public void Forget(Guid userId) => cache.Remove(Key(userId));

    private static string Key(Guid userId) => $"acct:{userId}";
}
