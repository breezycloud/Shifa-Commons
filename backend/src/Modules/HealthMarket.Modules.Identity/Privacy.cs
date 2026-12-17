using Dapper;
using HealthMarket.BuildingBlocks.Auditing;
using HealthMarket.BuildingBlocks.Auth;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.BuildingBlocks.Http;
using HealthMarket.BuildingBlocks.Results;
using HealthMarket.BuildingBlocks.Security;
using HealthMarket.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace HealthMarket.Modules.Identity;

public sealed record DeleteAccount(string Confirm);

/// <summary>
/// NDPA 2023 rights of access and erasure. Export gathers every module's data about the caller.
/// Erasure deletes or anonymises it; payments, ledger, prescriptions and clinical notes are kept
/// where the law requires, no longer linked to a name, phone or email.
/// </summary>
internal static class PrivacyEndpoints
{
    public static void MapPrivacy(this IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/me").WithTags(Tags.Me).RequireAuthorization(Policies.Customer).RequireRateLimiting(RateLimitPolicies.User);

        g.MapGet("/data-export", async (ICurrentUser me, IEnumerable<IPersonalData> areas, CancellationToken ct) =>
        {
            var export = new Dictionary<string, object?> { ["exportedAt"] = DateTimeOffset.UtcNow, ["userId"] = me.Id };
            foreach (var area in areas.OrderBy(a => a.Area)) export[area.Area] = await area.ExportAsync(me.Id, ct);
            return Results.Ok(export);
        }).WithSummary("Everything we hold about you, as JSON (NDPA right of access)");

        g.MapPost("/delete-account", async (DeleteAccount req, ICurrentUser me, IEnumerable<IPersonalData> areas, IDbConnectionFactory db,
            IAuditLog audit, CancellationToken ct) =>
        {
            if (req.Confirm != "DELETE") return Error.Validation("confirm_required", "Send {\"confirm\":\"DELETE\"} to delete your account.").ToProblem();
            var ordered = areas.OrderBy(a => a.Area == "identity" ? 1 : 0).ToList();   // identity last: others may still need contact details
            foreach (var area in ordered)
                if (await area.OpenObligationAsync(me.Id, ct) is { } reason)
                    return Error.Conflict("open_obligations", reason).ToProblem();

            foreach (var area in ordered) await area.EraseAsync(me.Id, ct);

            await using var conn = await db.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            await audit.WriteAsync(conn, tx, new AuditEntry(me.Id, "account.erase", "user", me.Id.ToString()), ct);
            await tx.CommitAsync(ct);
            return Results.NoContent();
        }).WithSummary("Delete your account (NDPA right to erasure). Records the law requires us to keep are anonymised");
    }
}

internal sealed class IdentityPersonalData(IDbConnectionFactory db, IFieldEncryption crypto) : IPersonalData
{
    public string Area => "identity";

    public async Task<object?> ExportAsync(Guid userId, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        using var multi = await conn.QueryMultipleAsync(new CommandDefinition("""
            SELECT phone_e164, email::text AS email, full_name, date_of_birth, sex::text AS sex, created_at FROM identity.app_user WHERE id = @userId;
            SELECT label, line1, landmark, area, ST_Y(location::geometry) AS lat, ST_X(location::geometry) AS lng FROM identity.address WHERE user_id = @userId;
            SELECT full_name, relationship, date_of_birth, sex::text AS sex FROM identity.dependant WHERE user_id = @userId;
            SELECT purpose, granted, version, at FROM identity.consent WHERE user_id = @userId ORDER BY at;
            SELECT role, partner_kind, partner_id, granted_at FROM identity.user_role WHERE user_id = @userId;
            """, new { userId }, cancellationToken: ct));
        var account = await multi.ReadSingleOrDefaultAsync();
        var addresses = await multi.ReadAsync();
        var dependants = await multi.ReadAsync();
        var consents = await multi.ReadAsync();
        var roles = await multi.ReadAsync();
        var health = await HealthProfileEndpoints.LoadAsync(userId, db, crypto, ct);
        return new { account, addresses, dependants, consents, roles, healthProfile = health };
    }

    public Task<string?> OpenObligationAsync(Guid userId, CancellationToken ct) => Task.FromResult<string?>(null);

    public async Task EraseAsync(Guid userId, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("""
            DELETE FROM identity.address WHERE user_id = @userId;
            DELETE FROM identity.dependant WHERE user_id = @userId;
            DELETE FROM identity.health_profile WHERE user_id = @userId;
            DELETE FROM identity.refresh_token WHERE user_id = @userId;
            DELETE FROM identity.user_role WHERE user_id = @userId;
            DELETE FROM identity.otp_challenge WHERE phone_e164 = (SELECT phone_e164 FROM identity.app_user WHERE id = @userId);
            -- The row stays (other records reference the id); every identifying field is removed.
            -- CHECK (phone or email) is satisfied with a non-routable placeholder email.
            UPDATE identity.app_user
            SET phone_e164 = NULL, email = ('erased-' || id || '@invalid')::citext, full_name = NULL, date_of_birth = NULL, sex = NULL,
                status = 'deleted', updated_at = now()
            WHERE id = @userId;
            """, new { userId }, cancellationToken: ct));
        // Consent history is kept as proof of what was agreed (legal obligation), keyed only by the anonymous id.
    }
}
