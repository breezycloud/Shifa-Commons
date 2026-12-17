using Dapper;
using FluentValidation;
using HealthMarket.BuildingBlocks.Auditing;
using HealthMarket.BuildingBlocks.Auth;
using HealthMarket.BuildingBlocks.Storage;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.BuildingBlocks.Http;
using HealthMarket.BuildingBlocks.Messaging;
using HealthMarket.BuildingBlocks.Results;
using HealthMarket.BuildingBlocks.Validation;
using HealthMarket.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;
using Npgsql;

namespace HealthMarket.Modules.Consultations;

public sealed record DoctorApplication(string FullName, string Specialty, string MdcnFolio, string? Facility, string[] Languages, long FeeKobo, string? Bio);
public sealed record MyDoctor(Guid Id, string FullName, string Specialty, string Status, long FeeKobo, bool MdcnVerified, string[] Roles);
public sealed record ApproveDoctor(bool MdcnVerified, string? GatewaySubaccount);
internal sealed record DoctorApplicantRow(Guid OwnerUserId, string Name);
public sealed record AvailabilityWindow(short Weekday, TimeOnly StartTime, TimeOnly EndTime, short SlotMinutes);
public sealed record DoctorConsult(Guid Id, Guid PatientId, string? PatientName, DateTimeOffset StartsAt, DateTimeOffset EndsAt, string Mode,
                                   string Status, string? Reason, string? Notes, string? ForLabel = null);
public sealed record CompleteConsult(string Notes);
public sealed record DoctorCancel(string Reason);
public sealed record PrescribeItem(Guid? ProductId, string WrittenName, string? Dosage, int? Quantity);
public sealed record Prescribe(PrescribeItem[] Items, int ValidDays, short RefillsAllowed, Guid? PharmacyId);
public sealed record AdminDoctorRow(Guid Id, string FullName, string Specialty, string MdcnFolio, string Status, DateTimeOffset CreatedAt,
                                    string? Facility, string[] Languages, long FeeKobo, string? Bio, Guid UserId, string? ReviewReason, string? PayoutSummary)
{
    public string? PhoneE164 { get; init; }
}

internal sealed class DoctorApplicationValidator : AbstractValidator<DoctorApplication>
{
    public DoctorApplicationValidator()
    {
        RuleFor(x => x.FullName).NotEmpty().MaximumLength(120);
        RuleFor(x => x.Specialty).NotEmpty().MaximumLength(80);
        RuleFor(x => x.MdcnFolio).NotEmpty().MaximumLength(40);
        RuleFor(x => x.Languages).NotEmpty();
        RuleFor(x => x.FeeKobo).InclusiveBetween(0, 50_000_000);
        RuleFor(x => x.Bio).MaximumLength(2000);
    }
}

internal sealed class AvailabilityValidator : AbstractValidator<AvailabilityWindow[]>
{
    public AvailabilityValidator()
    {
        RuleFor(x => x).Must(w => w.Length <= 50);
        RuleForEach(x => x).ChildRules(w =>
        {
            w.RuleFor(a => a.Weekday).InclusiveBetween((short)0, (short)6);
            w.RuleFor(a => a.EndTime).GreaterThan(a => a.StartTime);
            w.RuleFor(a => a.SlotMinutes).InclusiveBetween((short)10, (short)120);
        });
        RuleFor(x => x).Must(NoOverlap).WithMessage("Availability windows on the same day must not overlap.");
    }

    private static bool NoOverlap(AvailabilityWindow[] w) =>
        w.GroupBy(a => a.Weekday).All(day => day.OrderBy(a => a.StartTime).Zip(day.OrderBy(a => a.StartTime).Skip(1)).All(p => p.First.EndTime <= p.Second.StartTime));
}

internal sealed class PrescribeValidator : AbstractValidator<Prescribe>
{
    public PrescribeValidator()
    {
        RuleFor(x => x.Items).NotEmpty().Must(i => i.Length <= 20);
        RuleForEach(x => x.Items).ChildRules(i => i.RuleFor(r => r.WrittenName).NotEmpty().MaximumLength(200));
        RuleFor(x => x.ValidDays).InclusiveBetween(1, 365);
        RuleFor(x => x.RefillsAllowed).InclusiveBetween((short)0, (short)12);
    }
}

internal static class DoctorEndpoints
{
    private static async Task<Guid?> OwnerOf(ICurrentUser me, HttpContext http, IDbConnectionFactory db, CancellationToken ct)
    {
        var id = Guid.Parse((string)http.Request.RouteValues["doctorId"]!);
        await using var conn = await db.OpenAsync(ct);
        return await conn.ExecuteScalarAsync<Guid?>(new CommandDefinition("SELECT id FROM consult.doctor WHERE id = @id AND user_id = @me", new { id, me = me.Id }, cancellationToken: ct));
    }

    private static readonly VendorPayoutHooks PayoutHooks = new(OwnerOf,
        async (conn, id, ct) => await conn.QuerySingleOrDefaultAsync<(string, Guid)?>(new CommandDefinition("SELECT full_name, user_id FROM consult.doctor WHERE id = @id", new { id }, cancellationToken: ct)),
        (conn, tx, id, code, ct) => conn.ExecuteAsync(new CommandDefinition("UPDATE consult.doctor SET gateway_subaccount = @code WHERE id = @id", new { id, code }, tx, cancellationToken: ct)));

    private static async Task<(Guid ApplicantUserId, string Name)?> Transition(System.Data.IDbConnection conn, System.Data.IDbTransaction tx, Guid id,
        string toStatus, string[] fromStatuses, CancellationToken ct)
    {
        var row = await conn.QuerySingleOrDefaultAsync<DoctorApplicantRow>(new CommandDefinition(
            "UPDATE consult.doctor SET status = @toStatus WHERE id = @id AND status = ANY(@fromStatuses) RETURNING user_id AS owner_user_id, full_name AS name",
            new { id, toStatus, fromStatuses }, tx, cancellationToken: ct));
        return row is null ? null : (row.OwnerUserId, row.Name);
    }

    public static void MapDoctorEndpoints(this IEndpointRouteBuilder api)
    {
        api.MapApplicantDocuments(ApplicantDocumentKinds.Doctor, "/partner/doctors/{doctorId:guid}", OwnerOf);
        api.MapApplicationResubmit(ApplicantDocumentKinds.Doctor, "/partner/doctors/{doctorId:guid}", OwnerOf, Transition);
        api.MapVendorPayouts(ApplicantDocumentKinds.Doctor, "/partner/doctors/{doctorId:guid}", PayoutHooks);

        var application = api.MapGroup("/partner/doctors/{doctorId:guid}/application").WithTags(Tags.Partner).RequireAuthorization(Policies.Customer).RequireRateLimiting(RateLimitPolicies.User);
        application.MapGet("/", async (HttpContext http, ICurrentUser me, IDbConnectionFactory db, CancellationToken ct) =>
        {
            if (await OwnerOf(me, http, db, ct) is not { } id) return Results.NotFound();
            await using var conn = await db.OpenAsync(ct);
            return Results.Ok(await conn.QuerySingleAsync<DoctorApplication>(new CommandDefinition(
                "SELECT full_name, specialty, mdcn_folio, facility, languages, fee_kobo, bio FROM consult.doctor WHERE id = @id", new { id }, cancellationToken: ct)));
        }).WithSummary("The application as it was sent");
        application.MapPut("/", async (DoctorApplication req, HttpContext http, ICurrentUser me, IDbConnectionFactory db, CancellationToken ct) =>
        {
            if (await OwnerOf(me, http, db, ct) is not { } id) return Results.NotFound();
            await using var conn = await db.OpenAsync(ct);
            try
            {
                var n = await conn.ExecuteAsync(new CommandDefinition("""
                    UPDATE consult.doctor SET full_name = @FullName, specialty = @Specialty, mdcn_folio = @MdcnFolio, facility = @Facility,
                        languages = @Languages, fee_kobo = @FeeKobo, bio = @Bio
                    WHERE id = @id AND status IN ('pending', 'needs_changes')
                    """, new { id, req.FullName, req.Specialty, req.MdcnFolio, req.Facility, req.Languages, req.FeeKobo, req.Bio }, cancellationToken: ct));
                return n == 0 ? Error.Conflict("not_editable", "The application can only be changed while it is waiting for review or has been sent back.").ToProblem() : Results.NoContent();
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                return Error.Conflict("folio_exists", "A doctor with this MDCN folio number is already registered.").ToProblem();
            }
        }).Validate<DoctorApplication>().WithSummary("Correct the application while it is waiting for review or has been sent back");

        api.MapPost("/partner/doctors", async (DoctorApplication req, ICurrentUser me, IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            try
            {
                var id = await conn.ExecuteScalarAsync<Guid>(new CommandDefinition("""
                    INSERT INTO consult.doctor (user_id, full_name, specialty, mdcn_folio, facility, languages, fee_kobo, bio, region_id)
                    VALUES (@me, @FullName, @Specialty, @MdcnFolio, @Facility, @Languages, @FeeKobo, @Bio,
                            (SELECT id FROM geo.region WHERE kind = 'city' AND is_live ORDER BY id LIMIT 1))
                    RETURNING id
                    """, new { me = me.Id, req.FullName, req.Specialty, req.MdcnFolio, req.Facility, req.Languages, req.FeeKobo, req.Bio }, cancellationToken: ct));
                return Results.Created($"/api/v1/partner/doctors/{id}", new { id, status = "pending" });
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                return Error.Conflict("doctor_exists", "A doctor with this MDCN folio or account is already registered.").ToProblem();
            }
        }).Validate<DoctorApplication>().WithTags(Tags.Partner).RequireAuthorization(Policies.Customer)
          .WithSummary("Apply to consult on the platform. An admin verifies the MDCN folio before you can be booked");

        api.MapGet("/partner/doctors/mine", async (ICurrentUser me, IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var rows = await conn.QueryAsync<(Guid Id, string FullName, string Specialty, string Status, long FeeKobo, DateTimeOffset? Verified)>(new CommandDefinition("""
                SELECT id, full_name, specialty, status, fee_kobo, mdcn_verified_at FROM consult.doctor
                WHERE user_id = @me OR id = ANY(@ids) ORDER BY full_name
                """, new { me = me.Id, ids = me.PartnerIds(PartnerKinds.Doctor).ToArray() }, cancellationToken: ct));
            return Results.Ok(rows.Select(r => new MyDoctor(r.Id, r.FullName, r.Specialty, r.Status, r.FeeKobo, r.Verified is not null,
                me.HasPartnerRole(PartnerKinds.Doctor, r.Id, Roles.Doctor) ? [Roles.Doctor] : [])).ToList());
        }).WithTags(Tags.Partner).RequireAuthorization(Policies.Customer)
          .WithSummary("Your doctor profile(s) and application status. After approval, refresh your token to pick up the doctor role");

        var doc = api.MapGroup("/partner/doctors/{doctorId:guid}").WithTags(Tags.Partner).RequireAuthorization(Policies.Doctor)
            .AddEndpointFilter(async (ctx, next) =>
            {
                var me = new PrincipalUser(ctx.HttpContext.User);
                var doctorId = Guid.Parse((string)ctx.HttpContext.Request.RouteValues["doctorId"]!);
                return me.HasPartnerRole(PartnerKinds.Doctor, doctorId, Roles.Doctor) ? await next(ctx) : Results.Forbid();
            });

        doc.MapGet("/availability", async (Guid doctorId, IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var rows = await conn.QueryAsync<(short Weekday, TimeOnly Start, TimeOnly End, short Minutes)>(new CommandDefinition(
                "SELECT weekday, start_time, end_time, slot_minutes FROM consult.availability WHERE doctor_id = @doctorId ORDER BY weekday, start_time",
                new { doctorId }, cancellationToken: ct));
            return Results.Ok(rows.Select(r => new AvailabilityWindow(r.Weekday, r.Start, r.End, r.Minutes)));
        });

        doc.MapPut("/availability", async (Guid doctorId, AvailabilityWindow[] req, IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            await conn.ExecuteAsync(new CommandDefinition("""
                DELETE FROM consult.availability WHERE doctor_id = @doctorId;
                INSERT INTO consult.availability (doctor_id, weekday, start_time, end_time, slot_minutes)
                SELECT @doctorId, x.weekday, x.start_time, x.end_time, x.slot_minutes
                FROM unnest(@weekdays::smallint[], @starts::time[], @ends::time[], @minutes::smallint[]) AS x(weekday, start_time, end_time, slot_minutes);
                """, new
            {
                doctorId,
                weekdays = req.Select(w => w.Weekday).ToArray(), starts = req.Select(w => w.StartTime).ToArray(),
                ends = req.Select(w => w.EndTime).ToArray(), minutes = req.Select(w => w.SlotMinutes).ToArray()
            }, tx, cancellationToken: ct));
            await tx.CommitAsync(ct);
            return Results.NoContent();
        }).Validate<AvailabilityWindow[]>().WithSummary("Replace the weekly template (Abuja time). Existing bookings are kept");

        doc.MapGet("/consults", async (Guid doctorId, DateOnly? from, DateOnly? to, IDbConnectionFactory db, TimeProvider clock,
            IOptions<HealthMarket.BuildingBlocks.DeploymentOptions> deployment, CancellationToken ct) =>
        {
            var tz = deployment.Value.ResolveTimeZone();
            var start = from ?? ConsultTime.LocalDate(clock.GetUtcNow(), tz);
            var end = to ?? start.AddDays(7);
            await using var conn = await db.OpenAsync(ct);
            var rows = await conn.QueryAsync<DoctorConsult>(new CommandDefinition("""
                SELECT b.id, b.patient_id, u.full_name AS patient_name, b.starts_at, b.ends_at, b.mode, b.status, b.reason, b.notes, b.for_label
                FROM consult.booking b LEFT JOIN identity.app_user u ON u.id = b.patient_id
                WHERE b.doctor_id = @doctorId AND b.starts_at >= @fromUtc AND b.starts_at < @toUtc
                  AND b.status IN ('confirmed', 'in_progress', 'completed', 'no_show')
                ORDER BY b.starts_at
                """, new { doctorId, fromUtc = ConsultTime.ToUtc(start, TimeOnly.MinValue, tz), toUtc = ConsultTime.ToUtc(end.AddDays(1), TimeOnly.MinValue, tz) },
                cancellationToken: ct));
            return Results.Ok(rows.AsList());
        }).WithSummary("Confirmed and past consults for a date range (default: next 7 days)");

        var act = api.MapGroup("/partner/consults/{id:guid}").WithTags(Tags.Partner).RequireAuthorization(Policies.Doctor);
        act.MapPost("/start", (Guid id, ICurrentUser me, IDbConnectionFactory db, IOptions<ConsultationsOptions> o, TimeProvider clock, CancellationToken ct) =>
            Transition(id, me, db, ct, b =>
                b.Status != "confirmed" ? Error.Conflict("not_confirmed", "Only confirmed consults can start.")
                : clock.GetUtcNow() < b.StartsAt.AddMinutes(-o.Value.JoinMinutesBefore) ? Error.Conflict("too_early", "It is too early to start this consult.")
                : null,
                "UPDATE consult.booking SET status = 'in_progress', started_at = now() WHERE id = @id", null));

        act.MapPost("/complete", (Guid id, CompleteConsult req, ICurrentUser me, IDbConnectionFactory db, CancellationToken ct) =>
            Transition(id, me, db, ct, b => b.Status != "in_progress" ? Error.Conflict("not_in_progress", "Start the consult before completing it.") : null,
                "UPDATE consult.booking SET status = 'completed', completed_at = now(), notes = @Notes WHERE id = @id", req))
            .Validate<CompleteConsult>();

        act.MapPost("/no-show", (Guid id, ICurrentUser me, IDbConnectionFactory db, TimeProvider clock, CancellationToken ct) =>
            Transition(id, me, db, ct, b =>
                b.Status != "confirmed" ? Error.Conflict("not_confirmed", "Only confirmed consults can be marked no-show.")
                : clock.GetUtcNow() < b.StartsAt.AddMinutes(15) ? Error.Conflict("too_early", "Wait at least 15 minutes after the start time.")
                : null,
                "UPDATE consult.booking SET status = 'no_show' WHERE id = @id", null))
            .WithSummary("Patient did not join within 15 minutes; no refund");

        act.MapPost("/cancel", async (Guid id, DoctorCancel req, ICurrentUser me, IDbConnectionFactory db, IOutbox outbox, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var b = await conn.QuerySingleOrDefaultAsync<BookingRow>(new CommandDefinition(
                Bookings.SelectRow + " WHERE b.id = @id FOR UPDATE OF b", new { id }, tx, cancellationToken: ct));
            if (b is null || !me.HasPartnerRole(PartnerKinds.Doctor, b.DoctorId, Roles.Doctor)) return Error.NotFound("consult_not_found", "Consult not found.").ToProblem();
            if (b.Status != "confirmed") return Error.Conflict("not_confirmed", "Only confirmed consults can be cancelled by the doctor.").ToProblem();
            await conn.ExecuteAsync(new CommandDefinition("""
                UPDATE consult.booking SET status = 'cancelled', cancelled_by = @me, cancel_reason = @Reason, refund_kobo = fee_kobo WHERE id = @id
                """, new { id, me = me.Id, req.Reason }, tx, cancellationToken: ct));
            await outbox.EnqueueAsync(conn, tx, new PayableCancelled(PayableKinds.Consult, id, b.FeeKobo, "Consult cancelled by doctor"), ct);
            await outbox.EnqueueAsync(conn, tx, new ConsultCancelled(id, b.PatientId, b.DoctorUserId, b.StartsAt, "doctor", b.FeeKobo), ct);
            await tx.CommitAsync(ct);
            return Results.NoContent();
        }).WithSummary("Doctor cancels: the patient is refunded in full");

        act.MapPost("/prescriptions", async (Guid id, Prescribe req, ICurrentUser me, IDbConnectionFactory db, IEPrescribing prescribing,
            IProductCatalogue catalogue, TimeProvider clock, IOptions<HealthMarket.BuildingBlocks.DeploymentOptions> deployment, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var d = await conn.QuerySingleOrDefaultAsync<(Guid PatientId, string Status, Guid DoctorId, string FullName, string MdcnFolio, string? Facility, DateTimeOffset? Verified)>(
                new CommandDefinition("""
                    SELECT b.patient_id, b.status, d.id, d.full_name, d.mdcn_folio, d.facility, d.mdcn_verified_at
                    FROM consult.booking b JOIN consult.doctor d ON d.id = b.doctor_id WHERE b.id = @id
                    """, new { id }, cancellationToken: ct));
            if (d == default || !me.HasPartnerRole(PartnerKinds.Doctor, d.DoctorId, Roles.Doctor)) return Error.NotFound("consult_not_found", "Consult not found.").ToProblem();
            if (d.Verified is null) return Error.Forbidden("mdcn_unverified", "Your MDCN registration must be verified before you can prescribe.").ToProblem();
            if (d.Status is not ("in_progress" or "completed")) return Error.Conflict("consult_not_held", "Prescribe during or after the consult.").ToProblem();

            var productIds = req.Items.Where(i => i.ProductId is not null).Select(i => i.ProductId!.Value).Distinct().ToArray();
            if (productIds.Length > 0 && (await catalogue.GetAsync(productIds, ct)).Count != productIds.Length)
                return Error.Validation("unknown_products", "One or more products are not in the catalogue.").ToProblem();

            var rxId = await prescribing.IssueAsync(new EPrescription(d.PatientId, id, d.DoctorId, me.Id, d.FullName, d.MdcnFolio, d.Facility,
                req.Items.Select(i => new EPrescriptionItem(i.ProductId, i.WrittenName, i.Dosage, i.Quantity)).ToList(),
                ConsultTime.LocalDate(clock.GetUtcNow(), deployment.Value.ResolveTimeZone()).AddDays(req.ValidDays), req.RefillsAllowed, req.PharmacyId), ct);
            return Results.Created($"/api/v1/prescriptions/{rxId}", new { id = rxId });
        }).Validate<Prescribe>().WithSummary("Issue an e-prescription to the patient; it is usable immediately at any pharmacy");

        var admin = api.MapGroup("/admin/doctors").WithTags(Tags.Admin).RequireAuthorization(Policies.Admin);
        admin.MapGet("/", async (string? status, IDbConnectionFactory db, IUserDirectory users, CancellationToken ct) =>
        {
            List<AdminDoctorRow> rows;
            await using (var conn = await db.OpenAsync(ct))
                rows = (await conn.QueryAsync<AdminDoctorRow>(new CommandDefinition($"""
                    SELECT id, full_name, specialty, mdcn_folio, status, created_at, facility, languages, fee_kobo, bio, user_id,
                           (SELECT r.reason FROM platform.application_review r WHERE r.owner_kind = 'doctor' AND r.owner_id = consult.doctor.id ORDER BY r.created_at DESC, r.id DESC LIMIT 1) AS review_reason,
                           {VendorPayouts.SummarySql("doctor", "consult.doctor.id")} AS payout_summary
                    FROM consult.doctor
                    WHERE status = coalesce(@status, 'pending') ORDER BY created_at LIMIT 200
                    """, new { status }, cancellationToken: ct))).AsList();
            var result = new List<AdminDoctorRow>(rows.Count);
            foreach (var r in rows) result.Add(r with { PhoneE164 = (await users.GetContactAsync(r.UserId, ct))?.PhoneE164 });
            return Results.Ok(result);
        });

        api.MapApplicationReviewAdmin(ApplicantDocumentKinds.Doctor, "/admin/doctors", Transition);
        api.MapVendorPayoutAdmin(ApplicantDocumentKinds.Doctor, "/admin/doctors", PayoutHooks);
        admin.MapPost("/{id:guid}/approve", async (Guid id, ApproveDoctor req, ICurrentUser me, IDbConnectionFactory db, IRoleGrants grants,
            IOutbox outbox, IAuditLog audit, CancellationToken ct) =>
        {
            if (!req.MdcnVerified)
                return Error.Validation("mdcn_not_verified", "Confirm you verified the MDCN folio against the MDCN register.").ToProblem();
            await using var conn = await db.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var applicant = await conn.QuerySingleOrDefaultAsync<DoctorApplicantRow>(new CommandDefinition("""
                UPDATE consult.doctor SET status = 'active', mdcn_verified_at = now(), approved_at = now(), approved_by = @admin,
                    gateway_subaccount = coalesce(@GatewaySubaccount, gateway_subaccount)
                WHERE id = @id AND status IN ('pending', 'needs_changes', 'suspended') RETURNING user_id AS owner_user_id, full_name AS name
                """, new { id, admin = me.Id, req.GatewaySubaccount }, tx, cancellationToken: ct));
            if (applicant is null) return Error.Conflict("not_pending", "Only pending or suspended doctors can be approved.").ToProblem();
            var userId = (Guid?)applicant.OwnerUserId;
            await ApplicationReviews.RecordAsync(conn, tx, ApplicantDocumentKinds.Doctor, id, "approved", null, [], me.Id, ct);
            await outbox.EnqueueAsync(conn, tx, new ApplicationReviewed(ApplicantDocumentKinds.Doctor, id, applicant.OwnerUserId, applicant.Name, "approved", null), ct);
            await audit.WriteAsync(conn, tx, new AuditEntry(me.Id, "doctor.approve", "doctor", id.ToString(), After: req), ct);
            await tx.CommitAsync(ct);
            await grants.GrantAsync(userId.Value, Roles.Doctor, PartnerKinds.Doctor, id, me.Id, ct);
            return Results.NoContent();
        });

        admin.MapPost("/{id:guid}/suspend", async (Guid id, ICurrentUser me, IDbConnectionFactory db, IRoleGrants grants, IAuditLog audit, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var userId = await conn.ExecuteScalarAsync<Guid?>(new CommandDefinition(
                "UPDATE consult.doctor SET status = 'suspended' WHERE id = @id AND status = 'active' RETURNING user_id", new { id }, tx, cancellationToken: ct));
            if (userId is null) return Results.NotFound();
            await audit.WriteAsync(conn, tx, new AuditEntry(me.Id, "doctor.suspend", "doctor", id.ToString()), ct);
            await tx.CommitAsync(ct);
            await grants.RevokeAsync(userId.Value, Roles.Doctor, PartnerKinds.Doctor, id, ct);
            return Results.NoContent();
        }).WithSummary("Removes the doctor from search and revokes their access; existing bookings remain for admin follow-up");
    }

    private static async Task<IResult> Transition(Guid id, ICurrentUser me, IDbConnectionFactory db, CancellationToken ct,
        Func<BookingRow, Error?> check, string sql, object? extra)
    {
        await using var conn = await db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var b = await conn.QuerySingleOrDefaultAsync<BookingRow>(new CommandDefinition(
            Bookings.SelectRow + " WHERE b.id = @id FOR UPDATE OF b", new { id }, tx, cancellationToken: ct));
        if (b is null || !me.HasPartnerRole(PartnerKinds.Doctor, b.DoctorId, Roles.Doctor)) return Error.NotFound("consult_not_found", "Consult not found.").ToProblem();
        if (check(b) is { } error) return error.ToProblem();
        var args = new DynamicParameters(extra);
        args.Add("id", id);
        await conn.ExecuteAsync(new CommandDefinition(sql, args, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }
}

internal sealed class CompleteConsultValidator : AbstractValidator<CompleteConsult>
{
    public CompleteConsultValidator() => RuleFor(x => x.Notes).NotEmpty().MaximumLength(10_000);
}
