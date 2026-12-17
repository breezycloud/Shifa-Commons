using Dapper;
using FluentValidation;
using HealthMarket.BuildingBlocks.Auth;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.BuildingBlocks.Http;
using HealthMarket.BuildingBlocks.Security;
using HealthMarket.BuildingBlocks.Validation;
using HealthMarket.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace HealthMarket.Modules.Identity;

public sealed record HealthProfileDto(string? Allergies, string? Conditions, string? Medications, string? BloodGroup, string? Genotype, DateTimeOffset? UpdatedAt);

internal sealed class HealthProfileValidator : AbstractValidator<HealthProfileDto>
{
    private static readonly string[] BloodGroups = ["A+", "A-", "B+", "B-", "AB+", "AB-", "O+", "O-"];
    private static readonly string[] Genotypes = ["AA", "AS", "AC", "SS", "SC", "CC"];

    public HealthProfileValidator()
    {
        RuleFor(x => x.Allergies).MaximumLength(2000);
        RuleFor(x => x.Conditions).MaximumLength(2000);
        RuleFor(x => x.Medications).MaximumLength(2000);
        RuleFor(x => x.BloodGroup).Must(b => b is null || BloodGroups.Contains(b));
        RuleFor(x => x.Genotype).Must(g => g is null || Genotypes.Contains(g));
    }
}

/// <summary>Free-text health details are encrypted per field (AES-256-GCM); only the patient reads them back.</summary>
internal static class HealthProfileEndpoints
{
    private sealed record Row(byte[]? AllergiesEnc, byte[]? ConditionsEnc, byte[]? MedicationsEnc, string? BloodGroup, string? Genotype, DateTimeOffset UpdatedAt);

    public static void MapHealthProfile(this IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/me/health-profile").WithTags(Tags.Me).RequireAuthorization(Policies.Customer).RequireRateLimiting(RateLimitPolicies.User);

        g.MapGet("/", async (ICurrentUser me, IDbConnectionFactory db, IFieldEncryption crypto, CancellationToken ct) =>
            Results.Ok(await LoadAsync(me.Id, db, crypto, ct) ?? new HealthProfileDto(null, null, null, null, null, null)));

        g.MapPut("/", async (HealthProfileDto req, ICurrentUser me, IDbConnectionFactory db, IFieldEncryption crypto, CancellationToken ct) =>
        {
            byte[]? Enc(string? v) => string.IsNullOrWhiteSpace(v) ? null : crypto.Encrypt(v.Trim());
            await using var conn = await db.OpenAsync(ct);
            await conn.ExecuteAsync(new CommandDefinition("""
                INSERT INTO identity.health_profile (user_id, allergies_enc, conditions_enc, medications_enc, blood_group, genotype)
                VALUES (@me, @a, @c, @m, @BloodGroup, @Genotype)
                ON CONFLICT (user_id) DO UPDATE SET allergies_enc = EXCLUDED.allergies_enc, conditions_enc = EXCLUDED.conditions_enc,
                    medications_enc = EXCLUDED.medications_enc, blood_group = EXCLUDED.blood_group, genotype = EXCLUDED.genotype, updated_at = now()
                """, new { me = me.Id, a = Enc(req.Allergies), c = Enc(req.Conditions), m = Enc(req.Medications), req.BloodGroup, req.Genotype },
                cancellationToken: ct));
            return Results.NoContent();
        }).Validate<HealthProfileDto>().WithSummary("Replace your health profile. Shared with the assistant only if you grant ai_profile_context consent");
    }

    internal static async Task<HealthProfileDto?> LoadAsync(Guid userId, IDbConnectionFactory db, IFieldEncryption crypto, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var r = await conn.QuerySingleOrDefaultAsync<Row>(new CommandDefinition("""
            SELECT allergies_enc, conditions_enc, medications_enc, blood_group, genotype, updated_at FROM identity.health_profile WHERE user_id = @userId
            """, new { userId }, cancellationToken: ct));
        string? Dec(byte[]? v) => v is null ? null : crypto.Decrypt(v);
        return r is null ? null : new HealthProfileDto(Dec(r.AllergiesEnc), Dec(r.ConditionsEnc), Dec(r.MedicationsEnc), r.BloodGroup, r.Genotype, r.UpdatedAt);
    }
}

internal sealed class HealthContextProvider(IDbConnectionFactory db, IFieldEncryption crypto) : IHealthContext
{
    public async Task<HealthContext?> GetForAssistantAsync(Guid userId, CancellationToken ct)
    {
        await using (var conn = await db.OpenAsync(ct))
        {
            var granted = await conn.ExecuteScalarAsync<bool?>(new CommandDefinition("""
                SELECT granted FROM identity.consent WHERE user_id = @userId AND purpose = 'ai_profile_context' ORDER BY at DESC LIMIT 1
                """, new { userId }, cancellationToken: ct));
            if (granted != true) return null;
        }
        var p = await HealthProfileEndpoints.LoadAsync(userId, db, crypto, ct);
        return p is null ? null : new HealthContext(p.Allergies, p.Conditions, p.Medications, p.BloodGroup, p.Genotype);
    }
}
