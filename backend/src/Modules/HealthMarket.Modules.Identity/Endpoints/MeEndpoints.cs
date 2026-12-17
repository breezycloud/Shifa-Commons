using Dapper;
using FluentValidation;
using HealthMarket.BuildingBlocks.Auth;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.BuildingBlocks.Http;
using HealthMarket.BuildingBlocks.Results;
using HealthMarket.BuildingBlocks.Validation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Npgsql;

namespace HealthMarket.Modules.Identity.Endpoints;

public sealed record MeDto(Guid Id, string? Phone, string? Email, string? FullName, DateOnly? DateOfBirth, string? Sex, string[] Roles, bool Onboarded);
public sealed record UpdateMe(string? FullName, string? Email, DateOnly? DateOfBirth, string? Sex);
public sealed record AddressDto(Guid Id, string Label, string Line1, string? Landmark, string? Area, double Lat, double Lng, bool IsDefault);
public sealed record NewAddress(string Label, string Line1, string? Landmark, string? Area, double Lat, double Lng, bool IsDefault);
public sealed record ConsentChange(string Purpose, bool Granted, string Version);
public sealed record ConsentState(string Purpose, bool Granted, string Version, DateTimeOffset At);
public sealed record DependantDto(Guid Id, string FullName, string Relationship, DateOnly? DateOfBirth, string? Sex);
public sealed record NewDependant(string FullName, string Relationship, DateOnly? DateOfBirth, string? Sex);

internal sealed class UpdateMeValidator : AbstractValidator<UpdateMe>
{
    public UpdateMeValidator()
    {
        RuleFor(x => x.FullName).MaximumLength(120);
        RuleFor(x => x.Email).EmailAddress().When(x => x.Email is not null);
        RuleFor(x => x.Sex).Must(s => s is null or "F" or "M" or "X");
        RuleFor(x => x.DateOfBirth).LessThan(DateOnly.FromDateTime(DateTime.UtcNow)).When(x => x.DateOfBirth is not null);
    }
}

internal sealed class NewAddressValidator : AbstractValidator<NewAddress>
{
    public NewAddressValidator()
    {
        RuleFor(x => x.Label).NotEmpty().MaximumLength(40);
        RuleFor(x => x.Line1).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Landmark).MaximumLength(200);
        RuleFor(x => x.Lat).Latitude();
        RuleFor(x => x.Lng).Longitude();
    }
}

internal sealed class ConsentChangeValidator : AbstractValidator<ConsentChange>
{
    private static readonly string[] Purposes = ["health_data_processing", "ai_profile_context", "share_with_doctor", "marketing"];

    public ConsentChangeValidator()
    {
        RuleFor(x => x.Purpose).Must(p => Purposes.Contains(p)).WithMessage($"Purpose must be one of: {string.Join(", ", Purposes)}.");
        RuleFor(x => x.Version).NotEmpty().MaximumLength(20);
    }
}

internal sealed class NewDependantValidator : AbstractValidator<NewDependant>
{
    public NewDependantValidator()
    {
        RuleFor(x => x.FullName).NotEmpty().MaximumLength(120);
        RuleFor(x => x.Relationship).NotEmpty().MaximumLength(40);
        RuleFor(x => x.Sex).Must(s => s is null or "F" or "M" or "X");
    }
}

internal static class MeEndpoints
{
    public static void MapMeEndpoints(this IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/me").WithTags(Tags.Me).RequireAuthorization(Policies.Customer).RequireRateLimiting(RateLimitPolicies.User);

        g.MapGet("/", GetMe);
        g.MapPut("/", UpdateMe).Validate<UpdateMe>();
        g.MapPost("/onboarding/complete", CompleteOnboarding).WithSummary("The patient has been through the welcome (or chose to skip it); it is not shown again");
        g.MapGet("/addresses", ListAddresses);
        g.MapPost("/addresses", AddAddress).Validate<NewAddress>();
        g.MapDelete("/addresses/{id:guid}", DeleteAddress);
        g.MapGet("/dependants", ListDependants);
        g.MapPost("/dependants", AddDependant).Validate<NewDependant>();
        g.MapDelete("/dependants/{id:guid}", DeleteDependant);
        g.MapGet("/consents", ListConsents).WithSummary("Where each consent stands now: the latest choice per purpose");
        g.MapPost("/consents", RecordConsent).Validate<ConsentChange>()
            .WithSummary("Grant or withdraw consent (NDPA 2023). Each change is kept as history");
    }

    private static async Task<Results<Ok<MeDto>, NotFound>> GetMe(ICurrentUser me, IDbConnectionFactory db, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var dto = await conn.QuerySingleOrDefaultAsync<MeDto>(new CommandDefinition("""
            SELECT u.id, u.phone_e164 AS phone, u.email::text AS email, u.full_name, u.date_of_birth, u.sex::text AS sex,
                   coalesce(array_agg(DISTINCT r.role) FILTER (WHERE r.role IS NOT NULL), '{}') AS roles,
                   (u.onboarded_at IS NOT NULL) AS onboarded
            FROM identity.app_user u LEFT JOIN identity.user_role r ON r.user_id = u.id
            WHERE u.id = @id
            GROUP BY u.id
            """, new { id = me.Id }, cancellationToken: ct));
        return dto is null ? TypedResults.NotFound() : TypedResults.Ok(dto);
    }

    private static async Task<IResult> CompleteOnboarding(ICurrentUser me, IDbConnectionFactory db, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE identity.app_user SET onboarded_at = coalesce(onboarded_at, now()) WHERE id = @id", new { id = me.Id }, cancellationToken: ct));
        return TypedResults.NoContent();
    }

    private static async Task<IResult> UpdateMe(UpdateMe req, ICurrentUser me, IDbConnectionFactory db, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        try
        {
            await conn.ExecuteAsync(new CommandDefinition("""
                UPDATE identity.app_user
                SET full_name = coalesce(@FullName, full_name), email = coalesce(@Email::citext, email),
                    date_of_birth = coalesce(@DateOfBirth, date_of_birth), sex = coalesce(@Sex, sex), updated_at = now()
                WHERE id = @id
                """, new { req.FullName, req.Email, req.DateOfBirth, req.Sex, id = me.Id }, cancellationToken: ct));
        }
        catch (PostgresException ex) when (ex.IsUniqueViolation())
        {
            return Error.Conflict("email_in_use", "That email address is already used by another account.").ToProblem();
        }
        return TypedResults.NoContent();
    }

    private static async Task<Ok<IReadOnlyList<AddressDto>>> ListAddresses(ICurrentUser me, IDbConnectionFactory db, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var rows = await conn.QueryAsync<AddressDto>(new CommandDefinition("""
            SELECT id, label, line1, landmark, area, ST_Y(location::geometry) AS lat, ST_X(location::geometry) AS lng, is_default
            FROM identity.address WHERE user_id = @id ORDER BY is_default DESC, created_at
            """, new { id = me.Id }, cancellationToken: ct));
        return TypedResults.Ok<IReadOnlyList<AddressDto>>(rows.AsList());
    }

    private static async Task<Created<AddressDto>> AddAddress(NewAddress req, ICurrentUser me, IDbConnectionFactory db, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        if (req.IsDefault)
            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE identity.address SET is_default = false WHERE user_id = @id AND is_default", new { id = me.Id }, tx, cancellationToken: ct));

        var id = await conn.ExecuteScalarAsync<Guid>(new CommandDefinition("""
            INSERT INTO identity.address (user_id, label, line1, landmark, area, location, is_default, region_id)
            VALUES (@userId, @Label, @Line1, @Landmark, @Area,
                    ST_SetSRID(ST_MakePoint(@Lng, @Lat), 4326)::geography, @IsDefault,
                    (SELECT id FROM geo.region WHERE kind = 'city' ORDER BY centre <-> ST_SetSRID(ST_MakePoint(@Lng, @Lat), 4326)::geography LIMIT 1))
            RETURNING id
            """, new { userId = me.Id, req.Label, req.Line1, req.Landmark, req.Area, req.Lat, req.Lng, req.IsDefault }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return TypedResults.Created($"/api/v1/me/addresses/{id}", new AddressDto(id, req.Label, req.Line1, req.Landmark, req.Area, req.Lat, req.Lng, req.IsDefault));
    }

    private static async Task<Results<NoContent, NotFound>> DeleteAddress(Guid id, ICurrentUser me, IDbConnectionFactory db, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var n = await conn.ExecuteAsync(new CommandDefinition(
            "DELETE FROM identity.address WHERE id = @id AND user_id = @userId", new { id, userId = me.Id }, cancellationToken: ct));
        return n == 0 ? TypedResults.NotFound() : TypedResults.NoContent();
    }

    private static async Task<Results<NoContent, NotFound>> DeleteDependant(Guid id, ICurrentUser me, IDbConnectionFactory db, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var n = await conn.ExecuteAsync(new CommandDefinition(
            "DELETE FROM identity.dependant WHERE id = @id AND user_id = @userId", new { id, userId = me.Id }, cancellationToken: ct));
        return n == 0 ? TypedResults.NotFound() : TypedResults.NoContent();
    }

    private static async Task<Ok<IReadOnlyList<DependantDto>>> ListDependants(ICurrentUser me, IDbConnectionFactory db, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var rows = await conn.QueryAsync<DependantDto>(new CommandDefinition("""
            SELECT id, full_name, relationship, date_of_birth, sex::text AS sex FROM identity.dependant WHERE user_id = @id ORDER BY created_at
            """, new { id = me.Id }, cancellationToken: ct));
        return TypedResults.Ok<IReadOnlyList<DependantDto>>(rows.AsList());
    }

    private static async Task<Created<DependantDto>> AddDependant(NewDependant req, ICurrentUser me, IDbConnectionFactory db, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var id = await conn.ExecuteScalarAsync<Guid>(new CommandDefinition("""
            INSERT INTO identity.dependant (user_id, full_name, relationship, date_of_birth, sex)
            VALUES (@userId, @FullName, @Relationship, @DateOfBirth, @Sex) RETURNING id
            """, new { userId = me.Id, req.FullName, req.Relationship, req.DateOfBirth, req.Sex }, cancellationToken: ct));
        return TypedResults.Created($"/api/v1/me/dependants/{id}", new DependantDto(id, req.FullName, req.Relationship, req.DateOfBirth, req.Sex));
    }

    private static async Task<Ok<IReadOnlyList<ConsentState>>> ListConsents(ICurrentUser me, IDbConnectionFactory db, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var rows = await conn.QueryAsync<ConsentState>(new CommandDefinition("""
            SELECT DISTINCT ON (purpose) purpose, granted, version, at
            FROM identity.consent WHERE user_id = @userId ORDER BY purpose, at DESC
            """, new { userId = me.Id }, cancellationToken: ct));
        return TypedResults.Ok<IReadOnlyList<ConsentState>>(rows.AsList());
    }

    private static async Task<NoContent> RecordConsent(ConsentChange req, ICurrentUser me, IDbConnectionFactory db, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("""
            INSERT INTO identity.consent (user_id, purpose, granted, version) VALUES (@userId, @Purpose, @Granted, @Version)
            """, new { userId = me.Id, req.Purpose, req.Granted, req.Version }, cancellationToken: ct));
        return TypedResults.NoContent();
    }
}
