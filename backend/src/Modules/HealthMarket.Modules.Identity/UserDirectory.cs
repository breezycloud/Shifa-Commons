using Dapper;
using HealthMarket.BuildingBlocks;
using HealthMarket.BuildingBlocks.Auth;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.BuildingBlocks.Messaging;
using HealthMarket.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HealthMarket.Modules.Identity;

internal sealed class UserDirectory(IDbConnectionFactory db) : IUserDirectory
{
    public async Task<UserContact?> GetContactAsync(Guid userId, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<UserContact>(new CommandDefinition("""
            SELECT id AS user_id, phone_e164, email::text AS email, full_name
            FROM identity.app_user WHERE id = @userId AND status = 'active'
            """, new { userId }, cancellationToken: ct));
    }

    public async Task<Guid> EnsureUserByPhoneAsync(string phoneE164, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var user = await conn.QuerySingleAsync<(Guid Id, bool Created)>(new CommandDefinition("""
            INSERT INTO identity.app_user (phone_e164) VALUES (@phoneE164)
            ON CONFLICT (phone_e164) DO UPDATE SET updated_at = identity.app_user.updated_at
            RETURNING id, (xmax = 0) AS created
            """, new { phoneE164 }, tx, cancellationToken: ct));
        if (user.Created)
            await conn.ExecuteAsync(new CommandDefinition(
                "INSERT INTO identity.user_role (user_id, role) VALUES (@Id, 'customer')", new { user.Id }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return user.Id;
    }
}

internal sealed class RoleGrants(IDbConnectionFactory db) : IRoleGrants
{
    public async Task GrantAsync(Guid userId, string role, string? partnerKind, Guid? partnerId, Guid? grantedBy, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("""
            INSERT INTO identity.user_role (user_id, role, partner_kind, partner_id, granted_by)
            VALUES (@userId, @role, @partnerKind, @partnerId, @grantedBy)
            ON CONFLICT ON CONSTRAINT uq_user_role DO NOTHING
            """, new { userId, role, partnerKind, partnerId, grantedBy }, cancellationToken: ct));
    }

    public async Task RevokeAsync(Guid userId, string role, string? partnerKind, Guid? partnerId, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("""
            DELETE FROM identity.user_role
            WHERE user_id = @userId AND role = @role
              AND partner_kind IS NOT DISTINCT FROM @partnerKind AND partner_id IS NOT DISTINCT FROM @partnerId
            """, new { userId, role, partnerKind, partnerId }, cancellationToken: ct));
    }

    public async Task<IReadOnlyList<PartnerMember>> ListPartnerMembersAsync(string partnerKind, Guid partnerId, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        return (await conn.QueryAsync<PartnerMember>(new CommandDefinition("""
            SELECT u.id AS user_id, u.phone_e164, u.full_name, r.role, r.granted_at
            FROM identity.user_role r JOIN identity.app_user u ON u.id = r.user_id
            WHERE r.partner_kind = @partnerKind AND r.partner_id = @partnerId
            ORDER BY r.granted_at
            """, new { partnerKind, partnerId }, cancellationToken: ct))).AsList();
    }
}

/// <summary>When admin approves a pharmacy, its applicant becomes the owner (and superintendent pharmacist).</summary>
internal sealed class GrantPharmacyOwnerRole(IRoleGrants grants) : IIntegrationEventHandler<PharmacyApproved>
{
    public Task HandleAsync(PharmacyApproved evt, CancellationToken ct) =>
        grants.GrantAsync(evt.OwnerUserId, Roles.PharmacyOwner, PartnerKinds.Pharmacy, evt.PharmacyId, null, ct);
}

/// <summary>Removes expired one-time codes and dead refresh tokens.</summary>
internal sealed class IdentityRetention(IDbConnectionFactory db, IOptions<WorkerOptions> workers, ILogger<IdentityRetention> log)
    : PeriodicWorker(log, workers)
{
    protected override TimeSpan Interval => TimeSpan.FromHours(6);

    protected override async Task RunOnceAsync(CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("""
            DELETE FROM identity.otp_challenge WHERE created_at < now() - interval '2 days';
            DELETE FROM identity.refresh_token
            WHERE expires_at < now() - interval '7 days' OR revoked_at < now() - interval '30 days';
            """, cancellationToken: ct));
    }
}
