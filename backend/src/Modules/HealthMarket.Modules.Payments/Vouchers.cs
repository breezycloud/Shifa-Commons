using Dapper;
using FluentValidation;
using HealthMarket.BuildingBlocks.Auditing;
using HealthMarket.BuildingBlocks.Auth;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.BuildingBlocks.Http;
using HealthMarket.BuildingBlocks.Results;
using HealthMarket.BuildingBlocks.Validation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Npgsql;

namespace HealthMarket.Modules.Payments;

public sealed record CreateVoucher(string Code, string ProgramName, string DiscountKind, long Value, int? MaxUses, DateTimeOffset? ExpiresAt);
public sealed record VoucherRow(Guid Id, string Code, string ProgramName, string DiscountKind, long Value, int? MaxUses, int UsedCount,
                                DateTimeOffset? ExpiresAt, bool IsActive, DateTimeOffset CreatedAt);
public sealed record VoucherQuote(string Code, string ProgramName, long OriginalKobo, long SubsidyKobo, long DueKobo);

internal sealed class CreateVoucherValidator : AbstractValidator<CreateVoucher>
{
    public CreateVoucherValidator()
    {
        RuleFor(x => x.Code).NotEmpty().MaximumLength(40).Matches(@"^[A-Za-z0-9\-_]+$").WithMessage("Voucher code must use letters, numbers, '-' or '_'.");
        RuleFor(x => x.ProgramName).NotEmpty().MaximumLength(120);
        RuleFor(x => x.DiscountKind).Must(k => k is "full" or "fixed" or "percent").WithMessage("DiscountKind must be full, fixed, or percent.");
        RuleFor(x => x.Value).GreaterThanOrEqualTo(0);
        RuleFor(x => x.Value).InclusiveBetween(1, 100).When(x => x.DiscountKind == "percent");
        RuleFor(x => x.Value).GreaterThan(0).When(x => x.DiscountKind == "fixed");
        RuleFor(x => x.MaxUses).GreaterThan(0).When(x => x.MaxUses is not null);
    }
}

internal static class VoucherService
{
    private sealed record Row(Guid Id, string Code, string ProgramName, string DiscountKind, long Value, int? MaxUses, int UsedCount, DateTimeOffset? ExpiresAt, bool IsActive);

    public static string Normalize(string code) => code.Trim().ToUpperInvariant();

    public static long ComputeSubsidy(long totalKobo, string discountKind, long value) => discountKind switch
    {
        "full" => Math.Max(0, totalKobo),
        "fixed" => Math.Min(Math.Max(0, totalKobo), Math.Max(0, value)),
        "percent" => Math.Min(Math.Max(0, totalKobo), (Math.Max(0, totalKobo) * Math.Clamp(value, 0, 100) + 50) / 100),
        _ => 0
    };

    public static async Task<Result<(Guid VoucherId, string Code, string ProgramName, long SubsidyKobo)>> ValidateAsync(
        System.Data.IDbConnection conn, string rawCode, long totalKobo, DateTimeOffset now, CancellationToken ct)
    {
        var code = Normalize(rawCode);
        var v = await conn.QuerySingleOrDefaultAsync<Row>(new CommandDefinition("""
            SELECT id, code, program_name, discount_kind, value, max_uses, used_count, expires_at, is_active
            FROM payments.program_voucher WHERE code = @code
            """, new { code }, cancellationToken: ct));
        if (v is null || !v.IsActive)
            return Error.Unprocessable("invalid_voucher", "That voucher code is not valid or has been deactivated.");
        if (v.ExpiresAt is { } exp && exp <= now)
            return Error.Unprocessable("voucher_expired", "That voucher has expired.");
        if (v.MaxUses is { } max && v.UsedCount >= max)
            return Error.Unprocessable("voucher_exhausted", "That voucher has reached its maximum number of uses.");

        var subsidy = ComputeSubsidy(totalKobo, v.DiscountKind, v.Value);
        return (v.Id, v.Code, v.ProgramName, subsidy);
    }

    public static async Task<Result<long>> RedeemAsync(
        System.Data.IDbConnection conn, System.Data.IDbTransaction tx, string rawCode,
        string payableKind, Guid payableId, Guid userId, long totalKobo, DateTimeOffset now, CancellationToken ct)
    {
        var code = Normalize(rawCode);
        var v = await conn.QuerySingleOrDefaultAsync<Row>(new CommandDefinition("""
            SELECT id, code, program_name, discount_kind, value, max_uses, used_count, expires_at, is_active
            FROM payments.program_voucher WHERE code = @code FOR UPDATE
            """, new { code }, tx, cancellationToken: ct));
        if (v is null || !v.IsActive)
            return Error.Unprocessable("invalid_voucher", "That voucher code is not valid or has been deactivated.");
        if (v.ExpiresAt is { } exp && exp <= now)
            return Error.Unprocessable("voucher_expired", "That voucher has expired.");

        var existing = await conn.ExecuteScalarAsync<long?>(new CommandDefinition("""
            SELECT subsidy_kobo FROM payments.voucher_redemption
            WHERE voucher_id = @id AND payable_kind = @payableKind AND payable_id = @payableId
            """, new { id = v.Id, payableKind, payableId }, tx, cancellationToken: ct));
        if (existing is not null) return existing.Value;

        if (v.MaxUses is { } max && v.UsedCount >= max)
            return Error.Unprocessable("voucher_exhausted", "That voucher has reached its maximum number of uses.");

        var subsidy = ComputeSubsidy(totalKobo, v.DiscountKind, v.Value);
        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE payments.program_voucher SET used_count = used_count + 1 WHERE id = @id;
            INSERT INTO payments.voucher_redemption (voucher_id, payable_kind, payable_id, user_id, subsidy_kobo)
            VALUES (@id, @payableKind, @payableId, @userId, @subsidy);
            """, new { id = v.Id, payableKind, payableId, userId, subsidy }, tx, cancellationToken: ct));
        return subsidy;
    }

    public static void MapEndpoints(IEndpointRouteBuilder api)
    {
        api.MapGet("/vouchers/validate", async (string code, long amountKobo, IDbConnectionFactory db, TimeProvider clock, CancellationToken ct) =>
        {
            if (amountKobo < 0) return Error.Validation("amount", "Amount must be zero or positive.").ToProblem();
            await using var conn = await db.OpenAsync(ct);
            var res = await ValidateAsync(conn, code, amountKobo, clock.GetUtcNow(), ct);
            if (!res.IsSuccess) return res.Error!.ToProblem();
            var (_, normalized, programName, subsidy) = res.Value;
            return Results.Ok(new VoucherQuote(normalized, programName, amountKobo, subsidy, Math.Max(0, amountKobo - subsidy)));
        })
        .WithTags(Tags.Payments)
        .RequireAuthorization(Policies.Customer)
        .RequireRateLimiting(RateLimitPolicies.User)
        .WithSummary("Preview a public-health voucher subsidy before starting payment");

        var g = api.MapGroup("/admin/vouchers").WithTags(Tags.Admin).RequireAuthorization(Policies.Finance);

        g.MapGet("/", async (IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var rows = await conn.QueryAsync<VoucherRow>(new CommandDefinition("""
                SELECT id, code, program_name, discount_kind, value, max_uses, used_count, expires_at, is_active, created_at
                FROM payments.program_voucher ORDER BY created_at DESC LIMIT 200
                """, cancellationToken: ct));
            return Results.Ok(rows.AsList());
        });

        g.MapPost("/", async (CreateVoucher req, ICurrentUser me, IDbConnectionFactory db, IAuditLog audit, CancellationToken ct) =>
        {
            var code = Normalize(req.Code);
            var value = req.DiscountKind == "full" ? 100 : req.Value;
            await using var conn = await db.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            Guid id;
            try
            {
                id = await conn.ExecuteScalarAsync<Guid>(new CommandDefinition("""
                    INSERT INTO payments.program_voucher (code, program_name, discount_kind, value, max_uses, expires_at, created_by)
                    VALUES (@code, @ProgramName, @DiscountKind, @value, @MaxUses, @ExpiresAt, @me)
                    RETURNING id
                    """, new { code, req.ProgramName, req.DiscountKind, value, req.MaxUses, req.ExpiresAt, me = me.Id }, tx, cancellationToken: ct));
            }
            catch (PostgresException ex) when (ex.IsUniqueViolation())
            {
                return Error.Conflict("voucher_exists", "A voucher with that code already exists.").ToProblem();
            }
            await audit.WriteAsync(conn, tx, new AuditEntry(me.Id, "voucher.create", "program_voucher", id.ToString(), After: new { code, req.ProgramName, req.DiscountKind, value }), ct);
            await tx.CommitAsync(ct);
            return Results.Created($"/api/v1/admin/vouchers/{id}", new { id, code });
        }).Validate<CreateVoucher>().WithSummary("Create a zero-commission NGO / public-health subsidy voucher");

        g.MapPost("/{id:guid}/deactivate", async (Guid id, ICurrentUser me, IDbConnectionFactory db, IAuditLog audit, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var n = await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE payments.program_voucher SET is_active = false WHERE id = @id AND is_active", new { id }, tx, cancellationToken: ct));
            if (n == 0) return Results.NotFound();
            await audit.WriteAsync(conn, tx, new AuditEntry(me.Id, "voucher.deactivate", "program_voucher", id.ToString()), ct);
            await tx.CommitAsync(ct);
            return Results.NoContent();
        });
    }
}
