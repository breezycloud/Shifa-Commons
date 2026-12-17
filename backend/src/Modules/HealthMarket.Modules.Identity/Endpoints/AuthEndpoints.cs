using Dapper;
using FluentValidation;
using HealthMarket.BuildingBlocks.Auth;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.BuildingBlocks.Http;
using HealthMarket.BuildingBlocks.Results;
using HealthMarket.BuildingBlocks.Validation;
using HealthMarket.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace HealthMarket.Modules.Identity.Endpoints;

public sealed record OtpRequest(string Phone);
public sealed record OtpRequested(Guid ChallengeId, DateTimeOffset ExpiresAt, int ResendAfterSeconds);
public sealed record OtpVerify(Guid ChallengeId, string Phone, string Code);
public sealed record TokenPair(string AccessToken, DateTimeOffset AccessTokenExpiresAt, string RefreshToken, bool IsNewUser);
public sealed record RefreshRequest(string RefreshToken);

internal sealed class OtpRequestValidator : AbstractValidator<OtpRequest>
{
    public OtpRequestValidator(IOptions<HealthMarket.BuildingBlocks.DeploymentOptions> deployment) =>
        RuleFor(x => x.Phone).MobilePhone(deployment.Value.AllowInternationalPhones);
}

internal sealed class OtpVerifyValidator : AbstractValidator<OtpVerify>
{
    public OtpVerifyValidator(IOptions<HealthMarket.BuildingBlocks.DeploymentOptions> deployment)
    {
        RuleFor(x => x.Phone).MobilePhone(deployment.Value.AllowInternationalPhones);
        RuleFor(x => x.Code).NotEmpty().Matches(@"^\d{6}$");
    }
}

internal sealed class RefreshRequestValidator : AbstractValidator<RefreshRequest>
{
    // Anonymous endpoints: an empty or oversized body is a 400, never an error inside the handler.
    public RefreshRequestValidator() => RuleFor(x => x.RefreshToken).NotEmpty().MaximumLength(512);
}

internal static class AuthEndpoints
{
    public static void MapAuthEndpoints(this IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/auth").WithTags(Tags.Auth).RequireRateLimiting(RateLimitPolicies.Otp);

        g.MapPost("/otp/request", RequestOtp).Validate<OtpRequest>().AllowAnonymous()
            .WithSummary("Send a 6-digit sign-in code by SMS");
        g.MapPost("/otp/verify", VerifyOtp).Validate<OtpVerify>().AllowAnonymous()
            .WithSummary("Exchange the SMS code for tokens; creates the account on first sign-in");
        g.MapPost("/token/refresh", Refresh).Validate<RefreshRequest>().AllowAnonymous()
            .WithSummary("Rotate the refresh token. Reusing an old one revokes the whole session");
        g.MapPost("/logout", Logout).Validate<RefreshRequest>().AllowAnonymous();
    }

    private static async Task<Results<Accepted<OtpRequested>, ProblemHttpResult>> RequestOtp(
        OtpRequest req, IDbConnectionFactory db, OtpCodes codes, ISmsSender sms, IOptions<IdentityOptions> options,
        TimeProvider clock, ILoggerFactory loggers, CancellationToken ct)
    {
        var o = options.Value;
        var now = clock.GetUtcNow();
        await using var conn = await db.OpenAsync(ct);

        var recent = await conn.QuerySingleAsync<(int LastHour, DateTimeOffset? Latest)>(new CommandDefinition("""
            SELECT count(*)::int, max(created_at)
            FROM identity.otp_challenge
            WHERE phone_e164 = @phone AND created_at > @since
            """, new { phone = req.Phone, since = now.AddHours(-1) }, cancellationToken: ct));

        if (recent.LastHour >= o.OtpMaxPerHour)
            return Error.Conflict("otp_limit", "Too many codes requested. Try again in an hour.").ToProblem();
        if (recent.Latest is { } latest && (now - latest).TotalSeconds < o.OtpResendSeconds)
            return Error.Conflict("otp_cooldown", $"Wait {o.OtpResendSeconds - (int)(now - latest).TotalSeconds}s before requesting another code.").ToProblem();

        var code = codes.NewCode();
        var id = Guid.CreateVersion7();
        var expires = now.AddMinutes(o.OtpTtlMinutes);
        await conn.ExecuteAsync(new CommandDefinition("""
            INSERT INTO identity.otp_challenge (id, phone_e164, code_hash, expires_at) VALUES (@id, @phone, @hash, @expires)
            """, new { id, phone = req.Phone, hash = codes.Hash(req.Phone, code), expires }, cancellationToken: ct));

        try
        {
            await sms.SendAsync(req.Phone, $"Your {o.BrandName} code is {code}. It expires in {o.OtpTtlMinutes} minutes. Never share it.", ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // The text did not go out (provider down or slow). Forget the code so the person is not locked out by the resend
            // cool-down or charged an attempt for a message they never received, and say so plainly instead of a bare 500.
            loggers.CreateLogger("HealthMarket.Identity.Otp").LogWarning(ex, "Sign-in code SMS could not be sent");
            await conn.ExecuteAsync(new CommandDefinition("DELETE FROM identity.otp_challenge WHERE id = @id", new { id }, cancellationToken: CancellationToken.None));
            return Error.Unavailable("sms_unavailable", "We could not send your code just now. Please try again in a moment.").ToProblem();
        }
        return TypedResults.Accepted((string?)null, new OtpRequested(id, expires, o.OtpResendSeconds));
    }

    private sealed record Challenge(byte[] CodeHash, DateTimeOffset ExpiresAt, short Attempts, DateTimeOffset? ConsumedAt);

    private static async Task<Results<Ok<TokenPair>, ProblemHttpResult>> VerifyOtp(
        OtpVerify req, IDbConnectionFactory db, OtpCodes codes, ITokenService tokens, IOptions<IdentityOptions> options,
        IOptions<JwtOptions> jwt, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        await using var conn = await db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        var ch = await conn.QuerySingleOrDefaultAsync<Challenge>(new CommandDefinition("""
            SELECT code_hash, expires_at, attempts, consumed_at
            FROM identity.otp_challenge WHERE id = @ChallengeId AND phone_e164 = @Phone
            FOR UPDATE
            """, req, tx, cancellationToken: ct));

        if (ch is null || ch.ConsumedAt is not null || ch.ExpiresAt < now)
            return Error.Validation("otp_invalid", "This code has expired. Request a new one.").ToProblem();
        if (ch.Attempts >= options.Value.OtpMaxAttempts)
            return Error.Validation("otp_locked", "Too many wrong attempts. Request a new code.").ToProblem();

        if (!OtpCodes.Matches(ch.CodeHash, codes.Hash(req.Phone, req.Code)))
        {
            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE identity.otp_challenge SET attempts = attempts + 1 WHERE id = @ChallengeId", req, tx, cancellationToken: ct));
            await tx.CommitAsync(ct);
            return Error.Validation("otp_wrong", "That code is not right. Check the SMS and try again.").ToProblem();
        }

        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE identity.otp_challenge SET consumed_at = now() WHERE id = @ChallengeId", req, tx, cancellationToken: ct));

        // xmax = 0 is true only for a freshly inserted row.
        var user = await conn.QuerySingleAsync<(Guid Id, string Status, bool Created)>(new CommandDefinition("""
            INSERT INTO identity.app_user (phone_e164, onboarded_at) VALUES (@Phone, NULL)
            ON CONFLICT (phone_e164) DO UPDATE SET updated_at = now()
            RETURNING id, status, (xmax = 0) AS created
            """, req, tx, cancellationToken: ct));

        if (user.Status != "active")
            return Error.Forbidden("account_suspended", "This account is suspended. Contact support.").ToProblem();
        if (user.Created)
            await conn.ExecuteAsync(new CommandDefinition(
                "INSERT INTO identity.user_role (user_id, role) VALUES (@Id, 'customer')", new { user.Id }, tx, cancellationToken: ct));

        var pair = await IssueAsync(conn, tx, user.Id, Guid.CreateVersion7(), tokens, jwt.Value, now, ct);
        await tx.CommitAsync(ct);
        return TypedResults.Ok(pair with { IsNewUser = user.Created });
    }

    private sealed record StoredRefresh(Guid Id, Guid UserId, Guid FamilyId, DateTimeOffset ExpiresAt, DateTimeOffset? RevokedAt);

    private static async Task<Results<Ok<TokenPair>, UnauthorizedHttpResult>> Refresh(
        RefreshRequest req, IDbConnectionFactory db, ITokenService tokens, IOptions<JwtOptions> jwt, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        await using var conn = await db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        var stored = await conn.QuerySingleOrDefaultAsync<StoredRefresh>(new CommandDefinition("""
            SELECT t.id, t.user_id, t.family_id, t.expires_at, t.revoked_at
            FROM identity.refresh_token t JOIN identity.app_user u ON u.id = t.user_id AND u.status = 'active'
            WHERE t.token_hash = @hash
            FOR UPDATE OF t
            """, new { hash = OtpCodes.HashRefresh(req.RefreshToken) }, tx, cancellationToken: ct));

        if (stored is null) return TypedResults.Unauthorized();
        if (stored.RevokedAt is not null)
        {
            // A rotated token came back: assume theft and end every session in this family.
            await RevokeFamilyAsync(conn, tx, stored.FamilyId, ct);
            await tx.CommitAsync(ct);
            return TypedResults.Unauthorized();
        }
        if (stored.ExpiresAt < now) return TypedResults.Unauthorized();

        var pair = await IssueAsync(conn, tx, stored.UserId, stored.FamilyId, tokens, jwt.Value, now, ct);
        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE identity.refresh_token SET revoked_at = now(),
                replaced_by = (SELECT id FROM identity.refresh_token WHERE token_hash = @newHash)
            WHERE id = @id
            """, new { id = stored.Id, newHash = OtpCodes.HashRefresh(pair.RefreshToken) }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return TypedResults.Ok(pair);
    }

    private static async Task<NoContent> Logout(RefreshRequest req, IDbConnectionFactory db, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE identity.refresh_token SET revoked_at = now()
            WHERE family_id = (SELECT family_id FROM identity.refresh_token WHERE token_hash = @hash) AND revoked_at IS NULL
            """, new { hash = OtpCodes.HashRefresh(req.RefreshToken) }, cancellationToken: ct));
        return TypedResults.NoContent();
    }

    private static Task RevokeFamilyAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid familyId, CancellationToken ct) =>
        conn.ExecuteAsync(new CommandDefinition(
            "UPDATE identity.refresh_token SET revoked_at = now() WHERE family_id = @familyId AND revoked_at IS NULL",
            new { familyId }, tx, cancellationToken: ct));

    internal static async Task<IReadOnlyCollection<RoleGrant>> LoadGrantsAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid userId, CancellationToken ct) =>
        (await conn.QueryAsync<RoleGrant>(new CommandDefinition(
            "SELECT role, partner_kind, partner_id FROM identity.user_role WHERE user_id = @userId",
            new { userId }, tx, cancellationToken: ct))).AsList();

    private static async Task<TokenPair> IssueAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, Guid familyId,
        ITokenService tokens, JwtOptions jwt, DateTimeOffset now, CancellationToken ct)
    {
        var grants = await LoadGrantsAsync(conn, tx, userId, ct);
        var (access, accessExpires) = tokens.CreateAccessToken(userId, grants);
        var (refresh, refreshHash) = OtpCodes.NewRefreshToken();
        await conn.ExecuteAsync(new CommandDefinition("""
            INSERT INTO identity.refresh_token (id, user_id, family_id, token_hash, expires_at)
            VALUES (@id, @userId, @familyId, @refreshHash, @expires)
            """, new { id = Guid.CreateVersion7(), userId, familyId, refreshHash, expires = now.AddDays(jwt.RefreshTokenDays) }, tx, cancellationToken: ct));
        return new TokenPair(access, accessExpires, refresh, IsNewUser: false);
    }
}
