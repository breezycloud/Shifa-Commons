using Dapper;
using FluentValidation;
using HealthMarket.BuildingBlocks.Auditing;
using HealthMarket.BuildingBlocks.Auth;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.BuildingBlocks.Http;
using HealthMarket.BuildingBlocks.Messaging;
using HealthMarket.BuildingBlocks.Results;
using HealthMarket.BuildingBlocks.Validation;
using HealthMarket.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace HealthMarket.Modules.Pharmacy.Endpoints;

public sealed record AddStaff(string Phone, string Role);

internal sealed class AddStaffValidator : AbstractValidator<AddStaff>
{
    public AddStaffValidator(Microsoft.Extensions.Options.IOptions<HealthMarket.BuildingBlocks.DeploymentOptions> deployment)
    {
        RuleFor(x => x.Phone).MobilePhone(deployment.Value.AllowInternationalPhones);
        RuleFor(x => x.Role).Must(r => r is Roles.Pharmacist or Roles.PharmacyStaff)
            .WithMessage("Role must be pharmacist (can approve prescriptions) or pharmacy_staff (fulfil only).");
    }
}

/// <summary>The owner (superintendent pharmacist) manages who works for the pharmacy.</summary>
internal static class StaffEndpoints
{
    public static void MapStaffEndpoints(this IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/partner/pharmacies/{pharmacyId:guid}/staff").WithTags(Tags.Partner).RequireAuthorization(Policies.PharmacyStaff);

        g.MapGet("/", async (Guid pharmacyId, ICurrentUser me, IRoleGrants grants, CancellationToken ct) =>
            !me.ActsFor(PartnerKinds.Pharmacy, pharmacyId)
                ? Results.Forbid()
                : Results.Ok(await grants.ListPartnerMembersAsync(PartnerKinds.Pharmacy, pharmacyId, ct)));

        g.MapPost("/", async (Guid pharmacyId, AddStaff req, ICurrentUser me, IUserDirectory users, IRoleGrants grants,
            IDbConnectionFactory db, IAuditLog audit, CancellationToken ct) =>
        {
            if (!me.HasPartnerRole(PartnerKinds.Pharmacy, pharmacyId, Roles.PharmacyOwner)) return Results.Forbid();
            var userId = await users.EnsureUserByPhoneAsync(req.Phone, ct);
            await grants.GrantAsync(userId, req.Role, PartnerKinds.Pharmacy, pharmacyId, me.Id, ct);
            await using var conn = await db.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            await audit.WriteAsync(conn, tx, new AuditEntry(me.Id, "pharmacy.staff.add", "pharmacy", pharmacyId.ToString(), After: new { userId, req.Role }), ct);
            await tx.CommitAsync(ct);
            return Results.Created($"/api/v1/partner/pharmacies/{pharmacyId}/staff/{userId}", new { userId, req.Role });
        }).Validate<AddStaff>().WithSummary("Owner adds a pharmacist or staff member by phone; they sign in with OTP");

        g.MapDelete("/{userId:guid}/{role}", async (Guid pharmacyId, Guid userId, string role, ICurrentUser me, IRoleGrants grants,
            IDbConnectionFactory db, IAuditLog audit, CancellationToken ct) =>
        {
            if (!me.HasPartnerRole(PartnerKinds.Pharmacy, pharmacyId, Roles.PharmacyOwner)) return Results.Forbid();
            if (role is not (Roles.Pharmacist or Roles.PharmacyStaff))
                return Error.Validation("role_not_removable", "Only pharmacist or pharmacy_staff roles can be removed here.").ToProblem();
            await grants.RevokeAsync(userId, role, PartnerKinds.Pharmacy, pharmacyId, ct);
            await using var conn = await db.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            await audit.WriteAsync(conn, tx, new AuditEntry(me.Id, "pharmacy.staff.remove", "pharmacy", pharmacyId.ToString(), After: new { userId, role }), ct);
            await tx.CommitAsync(ct);
            return Results.NoContent();
        }).WithSummary("Access ends when their current access token expires (at most 15 minutes)");
    }
}

/// <summary>Counts each order's rating once into the pharmacy's average.</summary>
internal sealed class CountPharmacyRating(IDbConnectionFactory db) : IIntegrationEventHandler<OrderRated>
{
    public async Task HandleAsync(OrderRated e, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("""
            WITH ins AS (
                INSERT INTO pharmacy.rating_event (order_id, pharmacy_id, stars) VALUES (@OrderId, @PharmacyId, @Stars)
                ON CONFLICT (order_id) DO NOTHING RETURNING pharmacy_id)
            UPDATE pharmacy.pharmacy p
            SET rating_avg = round(((p.rating_avg * p.rating_count) + @Stars)::numeric / (p.rating_count + 1), 1),
                rating_count = p.rating_count + 1
            FROM ins WHERE p.id = ins.pharmacy_id
            """, e, cancellationToken: ct));
    }
}
