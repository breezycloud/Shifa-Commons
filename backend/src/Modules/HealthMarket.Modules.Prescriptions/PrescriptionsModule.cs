using Dapper;
using FluentValidation;
using HealthMarket.BuildingBlocks;
using HealthMarket.BuildingBlocks.Auditing;
using HealthMarket.BuildingBlocks.Auth;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.BuildingBlocks.Http;
using HealthMarket.BuildingBlocks.Messaging;
using HealthMarket.BuildingBlocks.Modules;
using HealthMarket.BuildingBlocks.Results;
using HealthMarket.BuildingBlocks.Storage;
using HealthMarket.BuildingBlocks.Validation;
using HealthMarket.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HealthMarket.Modules.Prescriptions;

public sealed record PrescriptionDto(Guid Id, string Status, string Source, Guid? PharmacyId, string? PatientNote, string? PrescriberName,
    string? Facility, DateOnly? IssuedOn, DateOnly? ValidUntil, short RefillsAllowed, short RefillsUsed, string? ReviewReason,
    DateTimeOffset CreatedAt, string? ForLabel);
public sealed record QueueItem(Guid Id, Guid PatientId, string Status, string? PatientNote, DateTimeOffset CreatedAt, string? ForLabel);
public sealed record ReviewItem(string WrittenName, Guid? ProductId, string? Dosage, int? Quantity);
public sealed record ApproveRx(string PrescriberName, string? PrescriberLicence, string? Facility, DateOnly IssuedOn,
                               DateOnly ValidUntil, short RefillsAllowed, ReviewItem[] Items);
public sealed record DeclineRx(string Reason);

internal sealed class ApproveValidator : AbstractValidator<ApproveRx>
{
    public ApproveValidator()
    {
        RuleFor(x => x.PrescriberName).NotEmpty().MaximumLength(120);
        RuleFor(x => x.ValidUntil).GreaterThanOrEqualTo(x => x.IssuedOn);
        RuleFor(x => x.ValidUntil).Must((x, v) => v <= x.IssuedOn.AddMonths(12)).WithMessage("A prescription can be valid for at most 12 months.");
        RuleFor(x => x.IssuedOn).LessThanOrEqualTo(_ => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(1)));
        RuleFor(x => x.RefillsAllowed).InclusiveBetween((short)0, (short)12);
        RuleFor(x => x.Items).NotEmpty();
        RuleForEach(x => x.Items).ChildRules(i => i.RuleFor(r => r.WrittenName).NotEmpty().MaximumLength(200));
    }
}

internal sealed class DeclineValidator : AbstractValidator<DeclineRx>
{
    public DeclineValidator() => RuleFor(x => x.Reason).NotEmpty().MaximumLength(500);
}

public sealed class PrescriptionsModule : IModule
{
    public string Name => "prescriptions";

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<IPrescriptionValidity, PrescriptionValidity>();
        services.AddScoped<IEPrescribing, EPrescribing>();
        services.AddScoped<IPersonalData, PrescriptionsPersonalData>();
        services.Configure<PrivacyOptions>(configuration.GetSection(PrivacyOptions.Section));
        services.AddScoped<IIntegrationEventHandler<PrescriptionFilled>, RecordFill>();
        services.AddHostedService<ExpirePrescriptions>();
        services.AddValidatorsFromAssemblyContaining<PrescriptionsModule>(includeInternalTypes: true);
    }

    public void MapEndpoints(IEndpointRouteBuilder api)
    {
        var mine = api.MapGroup("/prescriptions").WithTags(Tags.Prescriptions).RequireAuthorization(Policies.Customer)
            .RequireRateLimiting(RateLimitPolicies.User);

        mine.MapPost("/", Upload).DisableAntiforgery()
            .WithSummary("Upload a photo or PDF of a prescription for a pharmacist to verify (JPEG, PNG or PDF, max 10 MB)");
        mine.MapGet("/", async (ICurrentUser me, IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var rows = await conn.QueryAsync<PrescriptionDto>(new CommandDefinition(Sql.Select + " WHERE patient_id = @me ORDER BY created_at DESC LIMIT 100",
                new { me = me.Id }, cancellationToken: ct));
            return TypedResults.Ok(rows.AsList());
        });
        mine.MapGet("/{id:guid}", async Task<Results<Ok<PrescriptionDto>, NotFound>> (Guid id, ICurrentUser me, IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var dto = await conn.QuerySingleOrDefaultAsync<PrescriptionDto>(new CommandDefinition(Sql.Select + " WHERE id = @id AND patient_id = @me",
                new { id, me = me.Id }, cancellationToken: ct));
            return dto is null ? TypedResults.NotFound() : TypedResults.Ok(dto);
        });

        // Patient, a pharmacist at the assigned pharmacy, or an admin may view the image.
        api.MapGet("/prescriptions/{id:guid}/file", DownloadFile).WithTags(Tags.Prescriptions).RequireAuthorization(Policies.Customer);

        var partner = api.MapGroup("/partner").WithTags(Tags.Partner).RequireAuthorization(Policies.PharmacyStaff);
        partner.MapGet("/pharmacies/{pharmacyId:guid}/prescriptions/queue", async Task<Results<Ok<List<QueueItem>>, ForbidHttpResult>> (
            Guid pharmacyId, ICurrentUser me, IDbConnectionFactory db, CancellationToken ct) =>
        {
            if (!me.ActsFor(PartnerKinds.Pharmacy, pharmacyId)) return TypedResults.Forbid();
            await using var conn = await db.OpenAsync(ct);
            var rows = await conn.QueryAsync<QueueItem>(new CommandDefinition("""
                SELECT id, patient_id, status, patient_note, created_at, for_label FROM rx.prescription
                WHERE pharmacy_id = @pharmacyId AND status IN ('uploaded', 'in_review') ORDER BY created_at LIMIT 200
                """, new { pharmacyId }, cancellationToken: ct));
            return TypedResults.Ok(rows.AsList());
        });

        var review = api.MapGroup("/partner/prescriptions/{id:guid}").WithTags(Tags.Partner).RequireAuthorization(Policies.Pharmacist);
        review.MapPost("/start-review", async (Guid id, ICurrentUser me, IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var row = await LockForReviewAsync(conn, tx, id, me, ct);
            if (!row.IsSuccess) return row.Error!.ToProblem();
            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE rx.prescription SET status = 'in_review', reviewed_by = @me WHERE id = @id AND status = 'uploaded'",
                new { id, me = me.Id }, tx, cancellationToken: ct));
            await tx.CommitAsync(ct);
            return Results.NoContent();
        }).WithSummary("Claim the prescription so colleagues see it is being reviewed");
        review.MapPost("/approve", Approve).Validate<ApproveRx>()
            .WithSummary("Licensed pharmacist confirms prescriber, dates, refills and the items written");
        review.MapPost("/reject", (Guid id, DeclineRx req, ICurrentUser me, IDbConnectionFactory db, IOutbox o, IAuditLog a, CancellationToken ct) =>
            Decide(id, "rejected", req.Reason, me, db, o, a, ct)).Validate<DeclineRx>();
        review.MapPost("/clarify", (Guid id, DeclineRx req, ICurrentUser me, IDbConnectionFactory db, IOutbox o, IAuditLog a, CancellationToken ct) =>
            Decide(id, "needs_clarification", req.Reason, me, db, o, a, ct)).Validate<DeclineRx>()
            .WithSummary("Ask the patient for a clearer photo or missing details");
    }

    private static async Task<IResult> Upload(
        IFormFile file, [FromForm] Guid pharmacyId, [FromForm] string? note, [FromForm] Guid? dependantId, ICurrentUser me, ISecureFileStore files,
        IPharmacyDirectory pharmacies, IDependants dependants, IDbConnectionFactory db, IOptions<FileStoreOptions> limits, CancellationToken ct)
    {
        if (file.Length == 0 || file.Length > limits.Value.MaxBytes)
            return Error.Validation("file_size", "Upload a file between 1 byte and 10 MB.").ToProblem();
        if (note?.Length > 500) return Error.Validation("note_too_long", "Keep the note under 500 characters.").ToProblem();

        await using var stream = file.OpenReadStream();
        var header = new byte[8];
        var read = await stream.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, ct);
        var contentType = HealthMarket.BuildingBlocks.Storage.FileSniffer.Detect(header.AsSpan(0, read));
        if (contentType is null) return Error.Validation("file_type", "Upload a JPEG, PNG or PDF.").ToProblem();
        stream.Position = 0;

        var pharmacy = await pharmacies.GetAsync(pharmacyId, ct);
        if (pharmacy is not { Status: "active" }) return Error.Validation("pharmacy_unavailable", "Choose an active pharmacy to review it.").ToProblem();

        DependantRef? forWhom = null;
        if (dependantId is { } depId)
        {
            forWhom = await dependants.FindAsync(me.Id, depId, ct);
            if (forWhom is null) return Error.NotFound("dependant_not_found", "That person is not on your list.").ToProblem();
        }

        var key = await files.SaveAsync(stream, contentType, ct);
        await using var conn = await db.OpenAsync(ct);
        var id = await conn.ExecuteScalarAsync<Guid>(new CommandDefinition("""
            INSERT INTO rx.prescription (patient_id, file_key, content_type, pharmacy_id, patient_note, for_dependant_id, for_label)
            VALUES (@me, @key, @contentType, @pharmacyId, @note, @forId, @forLabel) RETURNING id
            """, new { me = me.Id, key, contentType, pharmacyId, note, forId = forWhom?.Id, forLabel = forWhom?.Label(DateOnly.FromDateTime(DateTime.UtcNow)) }, cancellationToken: ct));
        return TypedResults.Created($"/api/v1/prescriptions/{id}", new { id, status = "uploaded" });
    }

    private static async Task<IResult> DownloadFile(Guid id, ICurrentUser me, ISecureFileStore files, IDbConnectionFactory db, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var rx = await conn.QuerySingleOrDefaultAsync<(Guid PatientId, Guid? PharmacyId, string? FileKey)>(new CommandDefinition(
            "SELECT patient_id, pharmacy_id, file_key FROM rx.prescription WHERE id = @id", new { id }, cancellationToken: ct));
        var allowed = rx != default && (rx.PatientId == me.Id || me.IsInRole(Roles.Admin)
            || (rx.PharmacyId is { } p && me.ActsFor(PartnerKinds.Pharmacy, p)));
        if (!allowed) return TypedResults.NotFound();

        if (rx.FileKey is null) return TypedResults.NotFound();   // e-prescription: no uploaded image
        var opened = await files.OpenAsync(rx.FileKey, ct);
        if (opened is null) return TypedResults.NotFound();
        return TypedResults.Stream(opened.Value.Content, opened.Value.ContentType);
    }

    private static async Task<IResult> Approve(Guid id, ApproveRx req, ICurrentUser me, IDbConnectionFactory db, IOutbox outbox, IAuditLog audit, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var row = await LockForReviewAsync(conn, tx, id, me, ct);
        if (!row.IsSuccess) return row.Error!.ToProblem();

        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE rx.prescription
            SET status = 'approved', prescriber_name = @PrescriberName, prescriber_licence = @PrescriberLicence, facility = @Facility,
                issued_on = @IssuedOn, valid_until = @ValidUntil, refills_allowed = @RefillsAllowed,
                reviewed_by = @reviewer, reviewed_at = now(), review_reason = NULL
            WHERE id = @id;
            DELETE FROM rx.prescription_item WHERE prescription_id = @id;
            INSERT INTO rx.prescription_item (prescription_id, line, product_id, written_name, dosage, quantity)
            SELECT @id, x.ord::smallint, x.product_id, x.written_name, x.dosage, x.quantity
            FROM unnest(@productIds::uuid[], @names::text[], @dosages::text[], @quantities::int[]) WITH ORDINALITY
                 AS x(product_id, written_name, dosage, quantity, ord);
            """, new
        {
            id, reviewer = me.Id, req.PrescriberName, req.PrescriberLicence, req.Facility, req.IssuedOn, req.ValidUntil, req.RefillsAllowed,
            productIds = req.Items.Select(i => i.ProductId).ToArray(),
            names = req.Items.Select(i => i.WrittenName).ToArray(),
            dosages = req.Items.Select(i => i.Dosage).ToArray(),
            quantities = req.Items.Select(i => i.Quantity).ToArray()
        }, tx, cancellationToken: ct));

        await audit.WriteAsync(conn, tx, new AuditEntry(me.Id, "prescription.approve", "prescription", id.ToString(), row.Value, req), ct);
        await outbox.EnqueueAsync(conn, tx, new PrescriptionReviewed(id, row.Value.PatientId, "approved", null), ct);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> Decide(Guid id, string status, string reason, ICurrentUser me, IDbConnectionFactory db,
        IOutbox outbox, IAuditLog audit, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var row = await LockForReviewAsync(conn, tx, id, me, ct);
        if (!row.IsSuccess) return row.Error!.ToProblem();

        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE rx.prescription SET status = @status, review_reason = @reason, reviewed_by = @reviewer, reviewed_at = now() WHERE id = @id
            """, new { id, status, reason, reviewer = me.Id }, tx, cancellationToken: ct));
        await audit.WriteAsync(conn, tx, new AuditEntry(me.Id, $"prescription.{status}", "prescription", id.ToString(), row.Value, new { reason }), ct);
        await outbox.EnqueueAsync(conn, tx, new PrescriptionReviewed(id, row.Value.PatientId, status, reason), ct);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    private sealed record ReviewRow(Guid PatientId, Guid? PharmacyId, string Status);

    private static async Task<Result<ReviewRow>> LockForReviewAsync(Npgsql.NpgsqlConnection conn, Npgsql.NpgsqlTransaction tx, Guid id, ICurrentUser me, CancellationToken ct)
    {
        var row = await conn.QuerySingleOrDefaultAsync<ReviewRow>(new CommandDefinition(
            "SELECT patient_id, pharmacy_id, status FROM rx.prescription WHERE id = @id FOR UPDATE", new { id }, tx, cancellationToken: ct));
        // Must be a licensed pharmacist (or the superintendent owner) AT this pharmacy, not merely staff here.
        if (row is null || row.PharmacyId is not { } p || !me.HasPartnerRole(PartnerKinds.Pharmacy, p, Roles.PharmacyOwner, Roles.Pharmacist))
            return Error.NotFound("prescription_not_found", "Prescription not found.");
        if (row.Status is not ("uploaded" or "in_review" or "needs_clarification"))
            return Error.Conflict("already_reviewed", $"This prescription is already '{row.Status}'.");
        return row;
    }

    private static class Sql
    {
        public const string Select = """
            SELECT id, status, source, pharmacy_id, patient_note, prescriber_name, facility, issued_on, valid_until,
                   refills_allowed, refills_used, review_reason, created_at, for_label
            FROM rx.prescription
            """;
    }
}

/// <summary>Consult e-prescriptions: approved at issue by the verified prescribing doctor, audited like any review.</summary>
internal sealed class EPrescribing(IDbConnectionFactory db, IOutbox outbox, IAuditLog audit,
    IOptions<HealthMarket.BuildingBlocks.DeploymentOptions> deployment) : IEPrescribing
{
    public async Task<Guid> IssueAsync(EPrescription p, CancellationToken ct)
    {
        var tz = deployment.Value.ResolveTimeZone().Id;
        await using var conn = await db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var id = await conn.ExecuteScalarAsync<Guid>(new CommandDefinition("""
            INSERT INTO rx.prescription (patient_id, status, source, pharmacy_id, prescriber_name, prescriber_licence, facility,
                                         issued_on, valid_until, refills_allowed, reviewed_by, reviewed_at, issuing_doctor_id, consult_id)
            VALUES (@PatientId, 'approved', 'e_prescription', @PharmacyId, @DoctorName, @MdcnFolio, @Facility,
                    (now() AT TIME ZONE @tz)::date, @ValidUntil, @RefillsAllowed, @DoctorUserId, now(), @DoctorId, @ConsultId)
            RETURNING id
            """, new { p.PatientId, p.PharmacyId, p.DoctorName, p.MdcnFolio, p.Facility, p.ValidUntil, p.RefillsAllowed, p.DoctorUserId, p.DoctorId, p.ConsultId, tz },
            tx, cancellationToken: ct));
        await conn.ExecuteAsync(new CommandDefinition("""
            INSERT INTO rx.prescription_item (prescription_id, line, product_id, written_name, dosage, quantity)
            SELECT @id, x.ord::smallint, x.product_id, x.written_name, x.dosage, x.quantity
            FROM unnest(@productIds::uuid[], @names::text[], @dosages::text[], @quantities::int[]) WITH ORDINALITY
                 AS x(product_id, written_name, dosage, quantity, ord)
            """, new
        {
            id,
            productIds = p.Items.Select(i => i.ProductId).ToArray(), names = p.Items.Select(i => i.WrittenName).ToArray(),
            dosages = p.Items.Select(i => i.Dosage).ToArray(), quantities = p.Items.Select(i => i.Quantity).ToArray()
        }, tx, cancellationToken: ct));
        await audit.WriteAsync(conn, tx, new AuditEntry(p.DoctorUserId, "prescription.e_issue", "prescription", id.ToString(),
            After: new { p.ConsultId, p.DoctorId, p.ValidUntil, p.RefillsAllowed, items = p.Items }), ct);
        await outbox.EnqueueAsync(conn, tx, new PrescriptionReviewed(id, p.PatientId, "approved", null), ct);
        await tx.CommitAsync(ct);
        return id;
    }
}

internal sealed class PrescriptionValidity(IDbConnectionFactory db, TimeProvider clock,
    IOptions<HealthMarket.BuildingBlocks.DeploymentOptions> deployment) : IPrescriptionValidity
{
    private readonly TimeZoneInfo _tz = deployment.Value.ResolveTimeZone();

    private sealed record Row(Guid PatientId, string Status, DateOnly? ValidUntil, short RefillsAllowed, short RefillsUsed);

    public async Task<PrescriptionCheck> CheckAsync(Guid prescriptionId, Guid patientId, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var rx = await conn.QuerySingleOrDefaultAsync<Row>(new CommandDefinition(
            "SELECT patient_id, status, valid_until, refills_allowed, refills_used FROM rx.prescription WHERE id = @prescriptionId",
            new { prescriptionId }, cancellationToken: ct));
        return Evaluate(rx is null ? null : (rx.PatientId, rx.Status, rx.ValidUntil, rx.RefillsAllowed, rx.RefillsUsed),
            patientId, DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), _tz).DateTime));
    }

    /// <summary>Total fills = first fill + refills allowed.</summary>
    internal static PrescriptionCheck Evaluate((Guid PatientId, string Status, DateOnly? ValidUntil, short RefillsAllowed, short RefillsUsed)? rx,
        Guid patientId, DateOnly today)
    {
        if (rx is not { } r || r.PatientId != patientId) return new(false, "Prescription not found.", 0);
        if (r.Status != "approved") return new(false, $"The prescription is '{r.Status}', not approved by a pharmacist yet.", 0);
        if (r.ValidUntil is null || r.ValidUntil < today) return new(false, "The prescription has expired. Book a consult to renew it.", 0);
        var remaining = 1 + r.RefillsAllowed - r.RefillsUsed;
        return remaining > 0 ? new(true, null, remaining) : new(false, "No refills left on this prescription.", 0);
    }
}

internal sealed class RecordFill(IDbConnectionFactory db) : IIntegrationEventHandler<PrescriptionFilled>
{
    public async Task HandleAsync(PrescriptionFilled evt, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("""
            WITH ins AS (
                INSERT INTO rx.prescription_fill (prescription_id, order_id) VALUES (@PrescriptionId, @OrderId)
                ON CONFLICT DO NOTHING RETURNING prescription_id)
            UPDATE rx.prescription SET refills_used = refills_used + 1 WHERE id IN (SELECT prescription_id FROM ins)
            """, evt, cancellationToken: ct));
    }
}

internal sealed class ExpirePrescriptions(IDbConnectionFactory db, IOptions<WorkerOptions> workers,
    IOptions<HealthMarket.BuildingBlocks.DeploymentOptions> deployment, ILogger<ExpirePrescriptions> log)
    : PeriodicWorker(log, workers)
{
    protected override TimeSpan Interval => TimeSpan.FromHours(1);

    protected override async Task RunOnceAsync(CancellationToken ct)
    {
        var tz = deployment.Value.ResolveTimeZone().Id;
        await using var conn = await db.OpenAsync(ct);
        // Validity is a calendar date in the deployment's local timezone, not UTC.
        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE rx.prescription SET status = 'expired'
            WHERE status = 'approved' AND valid_until < (now() AT TIME ZONE @tz)::date
            """, new { tz }, cancellationToken: ct));
    }
}
