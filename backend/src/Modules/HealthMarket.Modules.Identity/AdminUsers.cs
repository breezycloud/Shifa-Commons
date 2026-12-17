using Dapper;
using HealthMarket.BuildingBlocks.Auditing;
using HealthMarket.BuildingBlocks.Auth;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.BuildingBlocks.Http;
using HealthMarket.BuildingBlocks.Results;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace HealthMarket.Modules.Identity;

public sealed record AdminUserRow(Guid Id, string? PhoneE164, string? Email, string? FullName, string Status, string[] Roles, DateTimeOffset CreatedAt);
public sealed record SuspendUser(string Reason);
public sealed record GrantRole(string Role);

internal static class AdminUserEndpoints
{
    // Platform-wide roles an admin may grant directly. Partner roles come from approving the partner.
    private static readonly string[] GrantableRoles = [Roles.Admin, Roles.Finance, Roles.ClinicalReviewer];

    public static void MapAdminUsers(this IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/admin/users").WithTags(Tags.Admin).RequireAuthorization(Policies.Admin);

        g.MapGet("/", async (string q, IDbConnectionFactory db, CancellationToken ct) =>
        {
            if (q.Length < 4) return Error.Validation("query_too_short", "Search by at least 4 characters of a phone, email or name.").ToProblem();
            await using var conn = await db.OpenAsync(ct);
            var rows = await conn.QueryAsync<AdminUserRow>(new CommandDefinition("""
                SELECT u.id, u.phone_e164, u.email::text AS email, u.full_name, u.status,
                       coalesce(array_agg(DISTINCT r.role) FILTER (WHERE r.role IS NOT NULL), '{}') AS roles, u.created_at
                FROM identity.app_user u LEFT JOIN identity.user_role r ON r.user_id = u.id
                WHERE u.phone_e164 LIKE '%' || @q || '%' OR u.email::text ILIKE '%' || @q || '%' OR u.full_name ILIKE '%' || @q || '%'
                GROUP BY u.id ORDER BY u.created_at DESC LIMIT 50
                """, new { q }, cancellationToken: ct));
            return Results.Ok(rows.AsList());
        });

        g.MapPost("/{id:guid}/suspend", async (Guid id, SuspendUser req, ICurrentUser me, IDbConnectionFactory db, IAuditLog audit, IAccountStatus status, CancellationToken ct) =>
        {
            if (id == me.Id) return Error.Conflict("self_suspend", "You cannot suspend your own account.").ToProblem();
            await using var conn = await db.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var n = await conn.ExecuteAsync(new CommandDefinition("""
                UPDATE identity.app_user SET status = 'suspended', updated_at = now() WHERE id = @id AND status = 'active';
                UPDATE identity.refresh_token SET revoked_at = now() WHERE user_id = @id AND revoked_at IS NULL;
                """, new { id }, tx, cancellationToken: ct));
            if (n == 0) return Results.NotFound();
            await audit.WriteAsync(conn, tx, new AuditEntry(me.Id, "user.suspend", "user", id.ToString(), After: req), ct);
            await tx.CommitAsync(ct);
            status.Forget(id);
            return Results.NoContent();
        }).WithSummary("Blocks sign-in, token refresh and (for staff and riders) every request, within 30 seconds at most");

        g.MapPost("/{id:guid}/reactivate", async (Guid id, ICurrentUser me, IDbConnectionFactory db, IAuditLog audit, IAccountStatus status, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var n = await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE identity.app_user SET status = 'active', updated_at = now() WHERE id = @id AND status = 'suspended'", new { id }, tx, cancellationToken: ct));
            if (n == 0) return Results.NotFound();
            await audit.WriteAsync(conn, tx, new AuditEntry(me.Id, "user.reactivate", "user", id.ToString()), ct);
            await tx.CommitAsync(ct);
            status.Forget(id);
            return Results.NoContent();
        });

        g.MapPost("/{id:guid}/roles", async (Guid id, GrantRole req, ICurrentUser me, IDbConnectionFactory db, IAuditLog audit, CancellationToken ct) =>
        {
            if (!GrantableRoles.Contains(req.Role))
                return Error.Validation("role_not_grantable", $"Only {string.Join(", ", GrantableRoles)} can be granted here.").ToProblem();
            await using var conn = await db.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            await conn.ExecuteAsync(new CommandDefinition("""
                INSERT INTO identity.user_role (user_id, role, granted_by) SELECT id, @Role, @me FROM identity.app_user WHERE id = @id AND status = 'active'
                ON CONFLICT ON CONSTRAINT uq_user_role DO NOTHING
                """, new { id, req.Role, me = me.Id }, tx, cancellationToken: ct));
            await audit.WriteAsync(conn, tx, new AuditEntry(me.Id, "user.role.grant", "user", id.ToString(), After: req), ct);
            await tx.CommitAsync(ct);
            return Results.NoContent();
        }).WithSummary("Grant admin, finance or clinical_reviewer");

        g.MapDelete("/{id:guid}/roles/{role}", async (Guid id, string role, ICurrentUser me, IDbConnectionFactory db, IAuditLog audit, CancellationToken ct) =>
        {
            if (!GrantableRoles.Contains(role))
                return Error.Validation("role_not_grantable", $"Only {string.Join(", ", GrantableRoles)} can be removed here.").ToProblem();
            if (id == me.Id && role == Roles.Admin) return Error.Conflict("self_demote", "You cannot remove your own admin role.").ToProblem();
            await using var conn = await db.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var n = await conn.ExecuteAsync(new CommandDefinition(
                "DELETE FROM identity.user_role WHERE user_id = @id AND role = @role AND partner_id IS NULL", new { id, role }, tx, cancellationToken: ct));
            if (n == 0) return Results.NotFound();
            await audit.WriteAsync(conn, tx, new AuditEntry(me.Id, "user.role.revoke", "user", id.ToString(), After: new { role }), ct);
            await tx.CommitAsync(ct);
            return Results.NoContent();
        }).WithSummary("Remove admin, finance or clinical_reviewer; takes effect when their access token expires (at most 15 minutes)");
    }
}
