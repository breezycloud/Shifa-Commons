using System.Data;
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
using HttpResults = Microsoft.AspNetCore.Http.Results;

namespace HealthMarket.BuildingBlocks.Storage;

/// <summary>What the reviewer said last about an application, shown to the applicant.</summary>
public sealed record ApplicationReviewDto(string Decision, string? Reason, IReadOnlyList<string> DocumentKinds, DateTimeOffset At);

public sealed record RequestChanges(string Reason, string[]? DocumentKinds);
public sealed record RejectApplication(string Reason);
public sealed record ReopenApplication(string Reason);

internal sealed class RequestChangesValidator : AbstractValidator<RequestChanges>
{
    public RequestChangesValidator()
    {
        RuleFor(x => x.Reason).NotEmpty().MinimumLength(5).MaximumLength(500);
        RuleFor(x => x.DocumentKinds).Must(k => k is null || k.Length <= 6);
    }
}

internal sealed class RejectApplicationValidator : AbstractValidator<RejectApplication>
{
    public RejectApplicationValidator() => RuleFor(x => x.Reason).NotEmpty().MinimumLength(5).MaximumLength(500);
}

internal sealed class ReopenApplicationValidator : AbstractValidator<ReopenApplication>
{
    public ReopenApplicationValidator() => RuleFor(x => x.Reason).NotEmpty().MinimumLength(5).MaximumLength(500);
}

/// <summary>
/// Moves an application to a new status if it is in one of the allowed ones, inside the caller's transaction, and returns who applied and
/// what it is called (for the message). Each module supplies this for its own table; null means the application is not in a state that allows it.
/// </summary>
public delegate Task<(Guid ApplicantUserId, string Name)?> TransitionApplication(
    IDbConnection conn, IDbTransaction tx, Guid id, string toStatus, string[] fromStatuses, CancellationToken ct);

public static class ApplicationReviews
{
    public static Task RecordAsync(IDbConnection conn, IDbTransaction tx, string ownerKind, Guid ownerId, string decision, string? reason,
        IReadOnlyList<string> documentKinds, Guid? reviewerId, CancellationToken ct) =>
        conn.ExecuteAsync(new CommandDefinition("""
            INSERT INTO platform.application_review (owner_kind, owner_id, decision, reason, doc_kinds, reviewer_id)
            VALUES (@ownerKind, @ownerId, @decision, @reason, @docKinds, @reviewerId)
            """, new { ownerKind, ownerId, decision, reason, docKinds = documentKinds.ToArray(), reviewerId }, tx, cancellationToken: ct));

    /// <summary>The last thing a reviewer asked of this applicant, or null if they have not been sent back or turned down (or have fixed it and resubmitted).</summary>
    public static async Task<ApplicationReviewDto?> OpenReviewAsync(IDbConnection conn, string ownerKind, Guid ownerId, CancellationToken ct)
    {
        var row = await conn.QuerySingleOrDefaultAsync<(string Decision, string? Reason, string[] DocKinds, DateTimeOffset At)?>(new CommandDefinition("""
            SELECT decision, reason, doc_kinds, created_at FROM platform.application_review
            WHERE owner_kind = @ownerKind AND owner_id = @ownerId ORDER BY created_at DESC, id DESC LIMIT 1
            """, new { ownerKind, ownerId }, cancellationToken: ct));
        return row is { } r && r.Decision is "needs_changes" or "rejected" ? new ApplicationReviewDto(r.Decision, r.Reason, r.DocKinds, r.At) : null;
    }

    /// <summary>The reviewer's side: send an application back for a fix, or close it with a reason. Both tell the applicant by message.</summary>
    public static void MapApplicationReviewAdmin(this IEndpointRouteBuilder api, string ownerKind, string prefix, TransitionApplication transition)
    {
        var g = api.MapGroup(prefix).WithTags(Tags.Admin).RequireAuthorization(Policies.Admin);

        g.MapPost("/{id:guid}/request-changes", async (Guid id, RequestChanges req, ICurrentUser me, IDbConnectionFactory db, IOutbox outbox, IAuditLog audit, CancellationToken ct) =>
        {
            var kinds = (req.DocumentKinds ?? []).Distinct().ToArray();
            if (kinds.FirstOrDefault(k => !ApplicantDocumentKinds.Valid(ownerKind, k)) is { } bad)
                return Error.Validation("document_kind", $"'{bad}' is not a document this kind of applicant sends.").ToProblem();
            return await DecideAsync(ownerKind, id, "needs_changes", ["pending", "needs_changes"], req.Reason.Trim(), kinds, me, db, outbox, audit, transition, ct);
        }).Validate<RequestChanges>().WithSummary("Send the application back asking for a specific fix. The applicant is told and can resubmit");

        g.MapPost("/{id:guid}/reject", async (Guid id, RejectApplication req, ICurrentUser me, IDbConnectionFactory db, IOutbox outbox, IAuditLog audit, CancellationToken ct) =>
            await DecideAsync(ownerKind, id, "rejected", ["pending", "needs_changes"], req.Reason.Trim(), [], me, db, outbox, audit, transition, ct))
            .Validate<RejectApplication>().WithSummary("Close the application with a reason the applicant is told");

        // A turned-down application is final for the applicant, but a reviewer can make a mistake. Reopening puts it back in the "sent back" state,
        // so the applicant is told why and can fix and resubmit; the reviewer's reason and who reopened it are kept.
        g.MapPost("/{id:guid}/reopen", async (Guid id, ReopenApplication req, ICurrentUser me, IDbConnectionFactory db, IOutbox outbox, IAuditLog audit, CancellationToken ct) =>
        {
            var result = await DecideAsync(ownerKind, id, "needs_changes", ["rejected"], req.Reason.Trim(), [], me, db, outbox, audit, transition, ct, auditAction: $"{ownerKind}.reopen");
            return result;
        }).Validate<ReopenApplication>().WithSummary("Reopen an application that was turned down, sending it back to the applicant with a note");
    }

    private static async Task<IResult> DecideAsync(string ownerKind, Guid id, string decision, string[] from, string reason, string[] kinds, ICurrentUser me,
        IDbConnectionFactory db, IOutbox outbox, IAuditLog audit, TransitionApplication transition, CancellationToken ct, string? auditAction = null)
    {
        await using var conn = await db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        if (await transition(conn, tx, id, decision, from, ct) is not { } who)
            return Error.Conflict("not_reviewable", decision == "needs_changes" && from.Length == 1 ? "Only an application that was turned down can be reopened." : "Only an application that is waiting for review can be sent back or turned down.").ToProblem();
        await RecordAsync(conn, tx, ownerKind, id, decision, reason, kinds, me.Id, ct);
        await audit.WriteAsync(conn, tx, new AuditEntry(me.Id, auditAction ?? $"{ownerKind}.{decision}", ownerKind, id.ToString(), After: new { reason, documentKinds = kinds }), ct);
        await outbox.EnqueueAsync(conn, tx, new ApplicationReviewed(ownerKind, id, who.ApplicantUserId, who.Name, decision, reason), ct);
        await tx.CommitAsync(ct);
        return HttpResults.NoContent();
    }

    /// <summary>The applicant's side: after fixing what was asked, send the application back for review.</summary>
    public static void MapApplicationResubmit(this IEndpointRouteBuilder api, string ownerKind, string prefix, ResolveDocumentOwner resolve, TransitionApplication transition)
    {
        api.MapPost($"{prefix}/resubmit", async (HttpContext http, ICurrentUser me, IDbConnectionFactory db, IAuditLog audit, CancellationToken ct) =>
        {
            if (await resolve(me, http, db, ct) is not { } ownerId) return HttpResults.NotFound();
            await using var conn = await db.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            if (await transition(conn, tx, ownerId, "pending", ["needs_changes"], ct) is null)
                return Error.Conflict("not_sent_back", "This application was not sent back for changes.").ToProblem();
            await RecordAsync(conn, tx, ownerKind, ownerId, "resubmitted", null, [], me.Id, ct);
            await audit.WriteAsync(conn, tx, new AuditEntry(me.Id, $"{ownerKind}.resubmit", ownerKind, ownerId.ToString()), ct);
            await tx.CommitAsync(ct);
            return HttpResults.NoContent();
        }).WithTags(Tags.Partner).RequireAuthorization(Policies.Customer).RequireRateLimiting(RateLimitPolicies.User)
          .WithSummary("Send the application back for review after making the changes that were asked for");
    }
}
