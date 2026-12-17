using Dapper;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.Contracts;

namespace HealthMarket.Modules.Identity;

internal sealed class Dependants(IDbConnectionFactory db) : IDependants
{
    public async Task<DependantRef?> FindAsync(Guid ownerId, Guid dependantId, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<DependantRef>(new CommandDefinition(
            "SELECT id, full_name, relationship, date_of_birth FROM identity.dependant WHERE id = @dependantId AND user_id = @ownerId",
            new { ownerId, dependantId }, cancellationToken: ct));
    }
}
