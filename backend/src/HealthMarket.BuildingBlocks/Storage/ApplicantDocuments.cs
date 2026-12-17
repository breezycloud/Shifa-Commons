using Dapper;
using HealthMarket.BuildingBlocks.Auditing;
using HealthMarket.BuildingBlocks.Auth;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.BuildingBlocks.Http;
using HealthMarket.BuildingBlocks.Results;
using HealthMarket.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;

using HttpResults = Microsoft.AspNetCore.Http.Results;

namespace HealthMarket.BuildingBlocks.Storage;

/// <summary>The kinds of document each applicant sends for verification. Owners are pharmacies, labs, doctors and riders.</summary>
public static class ApplicantDocumentKinds
{
    public const string Pharmacy = "pharmacy", Lab = "lab", Doctor = "doctor", Rider = "rider";

    private static readonly Dictionary<string, string[]> Kinds = new()
    {
        [Pharmacy] = ["cac_certificate", "pcn_premises_licence", "superintendent_licence"],
        [Lab] = ["mlscn_licence", "cac_certificate", "lead_scientist_licence"],
        [Doctor] = ["mdcn_licence", "practising_certificate", "id_document"],
        [Rider] = ["id_document", "drivers_licence", "vehicle_papers"],
    };

    public static IReadOnlyList<string> For(string ownerKind) => Kinds.TryGetValue(ownerKind, out var k) ? k : [];
    public static bool Valid(string ownerKind, string kind) => For(ownerKind).Contains(kind);

    /// <summary>The first documents of each list are what a reviewer needs to decide; the rest are helpful extras.</summary>
    public static IReadOnlyList<string> Required(string ownerKind) => For(ownerKind).Take(ownerKind == Rider ? 2 : ownerKind == Doctor ? 1 : 2).ToList();
}

public sealed record ApplicantDocumentDto(Guid Id, string OwnerKind, Guid OwnerId, string Kind, string FileName, string ContentType, long SizeBytes,
                                          DateTimeOffset UploadedAt);

public sealed record ApplicantDocumentList(IReadOnlyList<string> Kinds, IReadOnlyList<string> Required, IReadOnlyList<ApplicantDocumentDto> Items,
                                          ApplicationReviewDto? Review = null);

/// <summary>Decides whether the signed-in person may manage documents for the owner named in the route, and returns the owner's id.</summary>
public delegate Task<Guid?> ResolveDocumentOwner(ICurrentUser me, HttpContext http, IDbConnectionFactory db, CancellationToken ct);

public static class ApplicantDocumentEndpoints
{
    private const int MaxPerOwner = 12;

    private const string Columns = "id, owner_kind AS ownerkind, owner_id AS ownerid, doc_kind AS kind, file_name AS filename, content_type AS contenttype, size_bytes AS sizebytes, created_at AS uploadedat";

    /// <summary>
    /// Maps list, upload, view and delete for the applicant who owns the thing being verified. [resolve] is the module's own ownership check,
    /// so one person can never reach another's documents.
    /// </summary>
    public static void MapApplicantDocuments(this IEndpointRouteBuilder api, string ownerKind, string prefix, ResolveDocumentOwner resolve)
    {
        var g = api.MapGroup(prefix).WithTags(Tags.Partner).RequireAuthorization(Policies.Customer).RequireRateLimiting(RateLimitPolicies.User);

        g.MapGet("/documents", async (HttpContext http, ICurrentUser me, IDbConnectionFactory db, CancellationToken ct) =>
        {
            if (await resolve(me, http, db, ct) is not { } ownerId) return HttpResults.NotFound();
            await using var conn = await db.OpenAsync(ct);
            var rows = await conn.QueryAsync<ApplicantDocumentDto>(new CommandDefinition(
                $"SELECT {Columns} FROM platform.applicant_document WHERE owner_kind = @ownerKind AND owner_id = @ownerId ORDER BY created_at DESC",
                new { ownerKind, ownerId }, cancellationToken: ct));
            var review = ownerKind == ApplicantDocumentKinds.Rider ? null : await ApplicationReviews.OpenReviewAsync(conn, ownerKind, ownerId, ct);
            return HttpResults.Ok(new ApplicantDocumentList(ApplicantDocumentKinds.For(ownerKind), ApplicantDocumentKinds.Required(ownerKind), rows.AsList(), review));
        }).WithSummary("The documents sent so far, which kinds are asked for, and anything the reviewer asked to be fixed");

        g.MapPost("/documents", async (IFormFile file, [FromForm] string kind, HttpContext http, ICurrentUser me, IDbConnectionFactory db,
            ISecureFileStore files, IOptions<FileStoreOptions> limits, CancellationToken ct) =>
        {
            if (await resolve(me, http, db, ct) is not { } ownerId) return HttpResults.NotFound();
            if (!ApplicantDocumentKinds.Valid(ownerKind, kind ?? ""))
                return Error.Validation("document_kind", $"Choose one of: {string.Join(", ", ApplicantDocumentKinds.For(ownerKind))}.").ToProblem();
            if (file.Length == 0 || file.Length > limits.Value.MaxBytes)
                return Error.Validation("file_size", "Send a file between 1 byte and 10 MB.").ToProblem();

            await using var stream = file.OpenReadStream();
            var contentType = await FileSniffer.DetectAsync(stream, ct);
            if (contentType is null) return Error.Validation("file_type", "Send a JPEG, PNG or PDF.").ToProblem();

            await using var conn = await db.OpenAsync(ct);
            var held = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT count(*)::int FROM platform.applicant_document WHERE owner_kind = @ownerKind AND owner_id = @ownerId", new { ownerKind, ownerId }, cancellationToken: ct));
            if (held >= MaxPerOwner) return Error.Conflict("too_many_documents", $"You can keep up to {MaxPerOwner} documents. Remove one first.").ToProblem();

            var key = await files.SaveAsync(stream, contentType, ct);
            var name = Path.GetFileName(file.FileName ?? "document");
            if (name.Length > 120) name = name[^120..];
            var dto = await conn.QuerySingleAsync<ApplicantDocumentDto>(new CommandDefinition($"""
                INSERT INTO platform.applicant_document (owner_kind, owner_id, doc_kind, file_key, content_type, file_name, size_bytes, uploaded_by)
                VALUES (@ownerKind, @ownerId, @kind, @key, @contentType, @name, @size, @me)
                RETURNING {Columns}
                """, new { ownerKind, ownerId, kind, key, contentType, name, size = file.Length, me = me.Id }, cancellationToken: ct));
            return HttpResults.Created($"{http.Request.Path}/{dto.Id}", dto);
        }).DisableAntiforgery().WithSummary("Send a licence or identity document (JPEG, PNG or PDF, up to 10 MB) for verification");

        g.MapGet("/documents/{docId:guid}/file", async (Guid docId, HttpContext http, ICurrentUser me, IDbConnectionFactory db, ISecureFileStore files, CancellationToken ct) =>
        {
            if (await resolve(me, http, db, ct) is not { } ownerId) return HttpResults.NotFound();
            await using var conn = await db.OpenAsync(ct);
            var key = await conn.QuerySingleOrDefaultAsync<string>(new CommandDefinition(
                "SELECT file_key FROM platform.applicant_document WHERE id = @docId AND owner_kind = @ownerKind AND owner_id = @ownerId",
                new { docId, ownerKind, ownerId }, cancellationToken: ct));
            if (key is null) return HttpResults.NotFound();
            var opened = await files.OpenAsync(key, ct);
            return opened is null ? HttpResults.NotFound() : HttpResults.Stream(opened.Value.Content, opened.Value.ContentType);
        });

        g.MapDelete("/documents/{docId:guid}", async (Guid docId, HttpContext http, ICurrentUser me, IDbConnectionFactory db, ISecureFileStore files, CancellationToken ct) =>
        {
            if (await resolve(me, http, db, ct) is not { } ownerId) return HttpResults.NotFound();
            await using var conn = await db.OpenAsync(ct);
            var key = await conn.QuerySingleOrDefaultAsync<string>(new CommandDefinition(
                "DELETE FROM platform.applicant_document WHERE id = @docId AND owner_kind = @ownerKind AND owner_id = @ownerId RETURNING file_key",
                new { docId, ownerKind, ownerId }, cancellationToken: ct));
            if (key is null) return HttpResults.NotFound();
            await files.DeleteAsync(key, ct);
            return HttpResults.NoContent();
        }).WithSummary("Remove a document you sent");
    }

    /// <summary>The reviewer's side: list an applicant's documents and open one. Every view is written to the audit log.</summary>
    public static void MapApplicantDocumentsAdmin(this IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/admin/applicant-documents").WithTags(Tags.Admin).RequireAuthorization(Policies.Admin);

        g.MapGet("/", async (string ownerKind, Guid ownerId, IDbConnectionFactory db, CancellationToken ct) =>
        {
            if (ApplicantDocumentKinds.For(ownerKind).Count == 0) return HttpResults.BadRequest();
            await using var conn = await db.OpenAsync(ct);
            var rows = await conn.QueryAsync<ApplicantDocumentDto>(new CommandDefinition(
                $"SELECT {Columns} FROM platform.applicant_document WHERE owner_kind = @ownerKind AND owner_id = @ownerId ORDER BY created_at DESC",
                new { ownerKind, ownerId }, cancellationToken: ct));
            var review = ownerKind == ApplicantDocumentKinds.Rider ? null : await ApplicationReviews.OpenReviewAsync(conn, ownerKind, ownerId, ct);
            return HttpResults.Ok(new ApplicantDocumentList(ApplicantDocumentKinds.For(ownerKind), ApplicantDocumentKinds.Required(ownerKind), rows.AsList(), review));
        }).WithSummary("Documents an applicant sent, for the verification review");

        g.MapGet("/{id:guid}/file", async (Guid id, ICurrentUser me, IDbConnectionFactory db, ISecureFileStore files, IAuditLog audit, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var row = await conn.QuerySingleOrDefaultAsync<(string FileKey, string OwnerKind, Guid OwnerId, string Kind)?>(new CommandDefinition(
                "SELECT file_key, owner_kind, owner_id, doc_kind FROM platform.applicant_document WHERE id = @id", new { id }, tx, cancellationToken: ct));
            if (row is null) return HttpResults.NotFound();
            await audit.WriteAsync(conn, tx, new AuditEntry(me.Id, "applicant_document.view", row.Value.OwnerKind, row.Value.OwnerId.ToString(),
                After: new { documentId = id, kind = row.Value.Kind }), ct);
            await tx.CommitAsync(ct);
            var opened = await files.OpenAsync(row.Value.FileKey, ct);
            return opened is null ? HttpResults.NotFound() : HttpResults.Stream(opened.Value.Content, opened.Value.ContentType);
        }).WithSummary("Open one document (audited)");
    }
}

/// <summary>Data-subject rights for what a person sent: listed in their export; erased with the account when it is their identity (doctors, riders).</summary>
internal sealed class ApplicantDocumentsPersonalData(IDbConnectionFactory db, ISecureFileStore files) : IPersonalData
{
    public string Area => "applicant_documents";

    public async Task<object?> ExportAsync(Guid userId, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        return (await conn.QueryAsync(new CommandDefinition(
            "SELECT owner_kind, doc_kind, file_name, content_type, size_bytes, created_at FROM platform.applicant_document WHERE uploaded_by = @userId ORDER BY created_at",
            new { userId }, cancellationToken: ct))).AsList();
    }

    public Task<string?> OpenObligationAsync(Guid userId, CancellationToken ct) => Task.FromResult<string?>(null);

    public async Task EraseAsync(Guid userId, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        // A doctor's or rider's identity and licence documents are theirs: delete them. A pharmacy's or lab's business licences
        // stay with the business, detached from the person who sent them.
        var keys = (await conn.QueryAsync<string>(new CommandDefinition(
            "DELETE FROM platform.applicant_document WHERE uploaded_by = @userId AND owner_kind IN ('doctor', 'rider') RETURNING file_key",
            new { userId }, cancellationToken: ct))).AsList();
        foreach (var key in keys) await files.DeleteAsync(key, ct);
        await conn.ExecuteAsync(new CommandDefinition("UPDATE platform.applicant_document SET uploaded_by = NULL WHERE uploaded_by = @userId", new { userId }, cancellationToken: ct));
    }
}
