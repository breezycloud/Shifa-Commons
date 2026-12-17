using Dapper;
using FluentValidation;
using HealthMarket.BuildingBlocks.Auditing;
using HealthMarket.BuildingBlocks.Auth;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.BuildingBlocks.Http;
using HealthMarket.BuildingBlocks.Messaging;
using HealthMarket.BuildingBlocks.Results;
using HealthMarket.BuildingBlocks.Storage;
using HealthMarket.BuildingBlocks.Validation;
using HealthMarket.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;
using Npgsql;

namespace HealthMarket.Modules.Labs;

public sealed record LabApplication(string Name, string MlscnLicence, string AddressLine, string Phone, double Lat, double Lng, bool HomeCollection);
public sealed record MyLab(Guid Id, string Name, string Status, bool HomeCollection, bool IsOwner, string[] Roles);
public sealed record LabTestRow(Guid Id, string Name, string SampleType, short FastingHours, short TurnaroundHours, long PriceKobo, bool IsPackage, bool IsActive);
public sealed record ApproveLab(bool LicenceVerified, string? GatewaySubaccount);
public sealed record TestUpsert(string Name, string SampleType, short FastingHours, short TurnaroundHours, long PriceKobo, bool IsPackage, bool IsActive);
public sealed record LabQueueItem(Guid Id, Guid PatientId, string? PatientName, string? PatientPhone, string Mode, DateTimeOffset WindowStart,
                                  DateTimeOffset WindowEnd, string Status, string? Address, string Tests, Guid? PhlebotomistUserId, string? ForLabel = null);
public sealed record AssignCollector(Guid UserId);
public sealed record AddLabStaff(string Phone);
public sealed record AdminLabRow(Guid Id, string Name, string MlscnLicence, string Status, DateTimeOffset CreatedAt,
                                 string AddressLine, string? PhoneE164, bool HomeCollection, string? ReviewReason, string? PayoutSummary);
internal sealed record LabApplicantRow(Guid OwnerUserId, string Name);

internal sealed class LabApplicationValidator : AbstractValidator<LabApplication>
{
    public LabApplicationValidator(Microsoft.Extensions.Options.IOptions<HealthMarket.BuildingBlocks.DeploymentOptions> deployment)
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(120);
        RuleFor(x => x.MlscnLicence).NotEmpty().MaximumLength(40);
        RuleFor(x => x.AddressLine).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Phone).MobilePhone(deployment.Value.AllowInternationalPhones);
        RuleFor(x => x.Lat).Latitude();
        RuleFor(x => x.Lng).Longitude();
    }
}

internal sealed class TestUpsertValidator : AbstractValidator<TestUpsert>
{
    public TestUpsertValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(120);
        RuleFor(x => x.SampleType).NotEmpty().MaximumLength(40);
        RuleFor(x => x.FastingHours).InclusiveBetween((short)0, (short)24);
        RuleFor(x => x.TurnaroundHours).InclusiveBetween((short)1, (short)720);
        RuleFor(x => x.PriceKobo).GreaterThan(0);
    }
}

internal sealed class AddLabStaffValidator : AbstractValidator<AddLabStaff>
{
    public AddLabStaffValidator(Microsoft.Extensions.Options.IOptions<HealthMarket.BuildingBlocks.DeploymentOptions> deployment) =>
        RuleFor(x => x.Phone).MobilePhone(deployment.Value.AllowInternationalPhones);
}

internal static class LabPartnerEndpoints
{
    private static readonly string[] Flow = ["confirmed", "sample_collected", "processing", "results_ready"];

    private static async Task<Guid?> OwnerOf(ICurrentUser me, HttpContext http, IDbConnectionFactory db, CancellationToken ct)
    {
        var id = Guid.Parse((string)http.Request.RouteValues["labId"]!);
        await using var conn = await db.OpenAsync(ct);
        return await conn.ExecuteScalarAsync<Guid?>(new CommandDefinition("SELECT id FROM lab.lab WHERE id = @id AND owner_user_id = @me", new { id, me = me.Id }, cancellationToken: ct));
    }

    private static readonly VendorPayoutHooks PayoutHooks = new(OwnerOf,
        async (conn, id, ct) => await conn.QuerySingleOrDefaultAsync<(string, Guid)?>(new CommandDefinition("SELECT name, owner_user_id FROM lab.lab WHERE id = @id", new { id }, cancellationToken: ct)),
        (conn, tx, id, code, ct) => conn.ExecuteAsync(new CommandDefinition("UPDATE lab.lab SET gateway_subaccount = @code WHERE id = @id", new { id, code }, tx, cancellationToken: ct)));

    private static async Task<(Guid ApplicantUserId, string Name)?> Transition(System.Data.IDbConnection conn, System.Data.IDbTransaction tx, Guid id,
        string toStatus, string[] fromStatuses, CancellationToken ct)
    {
        var row = await conn.QuerySingleOrDefaultAsync<LabApplicantRow>(new CommandDefinition(
            "UPDATE lab.lab SET status = @toStatus WHERE id = @id AND status = ANY(@fromStatuses) RETURNING owner_user_id, name",
            new { id, toStatus, fromStatuses }, tx, cancellationToken: ct));
        return row is null ? null : (row.OwnerUserId, row.Name);
    }

    public static void MapLabPartnerEndpoints(this IEndpointRouteBuilder api)
    {
        api.MapApplicantDocuments(ApplicantDocumentKinds.Lab, "/partner/labs/{labId:guid}", OwnerOf);
        api.MapApplicationResubmit(ApplicantDocumentKinds.Lab, "/partner/labs/{labId:guid}", OwnerOf, Transition);
        api.MapVendorPayouts(ApplicantDocumentKinds.Lab, "/partner/labs/{labId:guid}", PayoutHooks);

        var application = api.MapGroup("/partner/labs/{labId:guid}/application").WithTags(Tags.Partner).RequireAuthorization(Policies.Customer).RequireRateLimiting(RateLimitPolicies.User);
        application.MapGet("/", async (HttpContext http, ICurrentUser me, IDbConnectionFactory db, CancellationToken ct) =>
        {
            if (await OwnerOf(me, http, db, ct) is not { } id) return Results.NotFound();
            await using var conn = await db.OpenAsync(ct);
            return Results.Ok(await conn.QuerySingleAsync<LabApplication>(new CommandDefinition("""
                SELECT name, mlscn_licence, address_line, phone_e164 AS phone, ST_Y(location::geometry) AS lat, ST_X(location::geometry) AS lng, home_collection
                FROM lab.lab WHERE id = @id
                """, new { id }, cancellationToken: ct)));
        }).WithSummary("The application as it was sent");
        application.MapPut("/", async (LabApplication req, HttpContext http, ICurrentUser me, IDbConnectionFactory db, CancellationToken ct) =>
        {
            if (await OwnerOf(me, http, db, ct) is not { } id) return Results.NotFound();
            await using var conn = await db.OpenAsync(ct);
            try
            {
                var n = await conn.ExecuteAsync(new CommandDefinition("""
                    UPDATE lab.lab SET name = @Name, mlscn_licence = @MlscnLicence, address_line = @AddressLine, phone_e164 = @Phone,
                        location = ST_SetSRID(ST_MakePoint(@Lng, @Lat), 4326)::geography, home_collection = @HomeCollection
                    WHERE id = @id AND status IN ('pending', 'needs_changes')
                    """, new { id, req.Name, req.MlscnLicence, req.AddressLine, req.Phone, req.Lat, req.Lng, req.HomeCollection }, cancellationToken: ct));
                return n == 0 ? Error.Conflict("not_editable", "The application can only be changed while it is waiting for review or has been sent back.").ToProblem() : Results.NoContent();
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                return Error.Conflict("lab_exists", "A lab with this MLSCN licence is already registered.").ToProblem();
            }
        }).Validate<LabApplication>().WithSummary("Correct the application while it is waiting for review or has been sent back");

        api.MapPost("/partner/labs", async (LabApplication req, ICurrentUser me, IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            try
            {
                var id = await conn.ExecuteScalarAsync<Guid>(new CommandDefinition("""
                    INSERT INTO lab.lab (name, mlscn_licence, address_line, phone_e164, owner_user_id, home_collection, location, region_id)
                    VALUES (@Name, @MlscnLicence, @AddressLine, @Phone, @me, @HomeCollection, ST_SetSRID(ST_MakePoint(@Lng, @Lat), 4326)::geography,
                            (SELECT id FROM geo.region WHERE kind = 'city' AND is_live
                             ORDER BY centre <-> ST_SetSRID(ST_MakePoint(@Lng, @Lat), 4326)::geography LIMIT 1))
                    RETURNING id
                    """, new { req.Name, req.MlscnLicence, req.AddressLine, req.Phone, me = me.Id, req.HomeCollection, req.Lat, req.Lng }, cancellationToken: ct));
                return Results.Created($"/api/v1/partner/labs/{id}", new { id, status = "pending" });
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                return Error.Conflict("lab_exists", "A lab with this MLSCN licence is already registered.").ToProblem();
            }
        }).Validate<LabApplication>().WithTags(Tags.Partner).RequireAuthorization(Policies.Customer)
          .WithSummary("Apply to list a diagnostic lab. An admin verifies the MLSCN licence first");

        api.MapGet("/partner/labs/mine", async (ICurrentUser me, IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var rows = await conn.QueryAsync<(Guid Id, string Name, string Status, bool HomeCollection, Guid? OwnerUserId)>(new CommandDefinition("""
                SELECT id, name, status, home_collection, owner_user_id FROM lab.lab
                WHERE owner_user_id = @me OR id = ANY(@ids) ORDER BY name
                """, new { me = me.Id, ids = me.PartnerIds(PartnerKinds.Lab).ToArray() }, cancellationToken: ct));
            return Results.Ok(rows.Select(r => new MyLab(r.Id, r.Name, r.Status, r.HomeCollection, r.OwnerUserId == me.Id,
                me.ActsFor(PartnerKinds.Lab, r.Id) ? [Roles.LabStaff] : [])).ToList());
        }).WithTags(Tags.Partner).RequireAuthorization(Policies.Customer)
          .WithSummary("Labs you work at or applied for. After approval, refresh your token to pick up the lab role");

        var lab = api.MapGroup("/partner/labs/{labId:guid}").WithTags(Tags.Partner).RequireAuthorization(Policies.LabStaff)
            .AddEndpointFilter(async (ctx, next) =>
            {
                var me = new PrincipalUser(ctx.HttpContext.User);
                var labId = Guid.Parse((string)ctx.HttpContext.Request.RouteValues["labId"]!);
                return me.ActsFor(PartnerKinds.Lab, labId) ? await next(ctx) : Results.Forbid();
            });

        lab.MapGet("/tests", async (Guid labId, IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var rows = await conn.QueryAsync<LabTestRow>(new CommandDefinition("""
                SELECT id, name, sample_type, fasting_hours, turnaround_hours, price_kobo, is_package, is_active
                FROM lab.test WHERE lab_id = @labId ORDER BY is_active DESC, name
                """, new { labId }, cancellationToken: ct));
            return Results.Ok(rows.AsList());
        }).WithSummary("Your whole catalogue, including tests switched off");

        lab.MapPost("/tests", async (Guid labId, TestUpsert req, IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var id = await conn.ExecuteScalarAsync<Guid>(new CommandDefinition("""
                INSERT INTO lab.test (lab_id, name, sample_type, fasting_hours, turnaround_hours, price_kobo, is_package, is_active)
                VALUES (@labId, @Name, @SampleType, @FastingHours, @TurnaroundHours, @PriceKobo, @IsPackage, @IsActive) RETURNING id
                """, new { labId, req.Name, req.SampleType, req.FastingHours, req.TurnaroundHours, req.PriceKobo, req.IsPackage, req.IsActive }, cancellationToken: ct));
            return Results.Created($"/api/v1/partner/labs/{labId}/tests/{id}", new { id });
        }).Validate<TestUpsert>();

        lab.MapPut("/tests/{testId:guid}", async (Guid labId, Guid testId, TestUpsert req, IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var n = await conn.ExecuteAsync(new CommandDefinition("""
                UPDATE lab.test SET name = @Name, sample_type = @SampleType, fasting_hours = @FastingHours, turnaround_hours = @TurnaroundHours,
                    price_kobo = @PriceKobo, is_package = @IsPackage, is_active = @IsActive, updated_at = now()
                WHERE id = @testId AND lab_id = @labId
                """, new { labId, testId, req.Name, req.SampleType, req.FastingHours, req.TurnaroundHours, req.PriceKobo, req.IsPackage, req.IsActive },
                cancellationToken: ct));
            return n == 0 ? Results.NotFound() : Results.NoContent();
        }).Validate<TestUpsert>().WithSummary("Price changes apply to new bookings; existing bookings keep the price paid");

        lab.MapGet("/bookings", async (Guid labId, DateOnly? date, IDbConnectionFactory db, TimeProvider clock,
            Microsoft.Extensions.Options.IOptions<HealthMarket.BuildingBlocks.DeploymentOptions> deployment, CancellationToken ct) =>
        {
            var tz = deployment.Value.ResolveTimeZone();
            var day = date ?? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), tz).DateTime);
            var start = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), tz.GetUtcOffset(day.ToDateTime(TimeOnly.MinValue))).ToUniversalTime();
            await using var conn = await db.OpenAsync(ct);
            var rows = await conn.QueryAsync<LabQueueItem>(new CommandDefinition("""
                SELECT b.id, b.patient_id, u.full_name AS patient_name, u.phone_e164 AS patient_phone, b.mode, b.window_start, b.window_end, b.status,
                       b.address::text AS address,
                       coalesce((SELECT string_agg(t.name, ', ' ORDER BY t.name) FROM lab.booking_test bt JOIN lab.test t ON t.id = bt.test_id
                                 WHERE bt.booking_id = b.id), '') AS tests,
                       b.phlebotomist_user_id, b.for_label
                FROM lab.booking b LEFT JOIN identity.app_user u ON u.id = b.patient_id
                WHERE b.lab_id = @labId AND b.window_start >= @start AND b.window_start < @start + interval '1 day'
                  AND b.status IN ('confirmed', 'sample_collected', 'processing', 'results_ready')
                ORDER BY b.window_start
                """, new { labId, start }, cancellationToken: ct));
            return Results.Ok(rows.AsList());
        }).WithSummary("Paid bookings for one Abuja calendar day (default: today)");

        lab.MapGet("/staff", async (Guid labId, IRoleGrants grants, CancellationToken ct) =>
            Results.Ok(await grants.ListPartnerMembersAsync(PartnerKinds.Lab, labId, ct)));

        lab.MapPost("/staff", async (Guid labId, AddLabStaff req, ICurrentUser me, IDbConnectionFactory db, IUserDirectory users, IRoleGrants grants, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var owner = await conn.ExecuteScalarAsync<Guid?>(new CommandDefinition("SELECT owner_user_id FROM lab.lab WHERE id = @labId", new { labId }, cancellationToken: ct));
            if (owner != me.Id) return Results.Forbid();
            var userId = await users.EnsureUserByPhoneAsync(req.Phone, ct);
            await grants.GrantAsync(userId, Roles.LabStaff, PartnerKinds.Lab, labId, me.Id, ct);
            return Results.Created($"/api/v1/partner/labs/{labId}/staff/{userId}", new { userId });
        }).Validate<AddLabStaff>().WithSummary("Lab owner adds a staff member or phlebotomist by phone");

        lab.MapDelete("/staff/{userId:guid}", async (Guid labId, Guid userId, ICurrentUser me, IDbConnectionFactory db, IRoleGrants grants, IAuditLog audit, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var owner = await conn.ExecuteScalarAsync<Guid?>(new CommandDefinition("SELECT owner_user_id FROM lab.lab WHERE id = @labId", new { labId }, cancellationToken: ct));
            if (owner is null) return Results.NotFound();
            if (owner != me.Id) return Results.Forbid();
            if (userId == owner)
                return Error.Validation("role_not_removable", "The lab owner cannot be removed.").ToProblem();
            await grants.RevokeAsync(userId, Roles.LabStaff, PartnerKinds.Lab, labId, ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            await audit.WriteAsync(conn, tx, new AuditEntry(me.Id, "lab.staff.remove", "lab", labId.ToString(), After: new { userId, role = Roles.LabStaff }), ct);
            await tx.CommitAsync(ct);
            return Results.NoContent();
        }).WithSummary("Access ends when their current access token expires (at most 15 minutes)");

        var booking = api.MapGroup("/partner/lab-bookings/{id:guid}").WithTags(Tags.Partner).RequireAuthorization(Policies.LabStaff);

        booking.MapPost("/assign", async (Guid id, AssignCollector req, ICurrentUser me, IDbConnectionFactory db, IRoleGrants grants, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var labId = await LabOf(conn, id, ct);
            if (labId is null || !me.ActsFor(PartnerKinds.Lab, labId.Value)) return Results.NotFound();
            var members = await grants.ListPartnerMembersAsync(PartnerKinds.Lab, labId.Value, ct);
            if (!members.Any(m => m.UserId == req.UserId)) return Error.Validation("not_lab_staff", "Assign a member of this lab's staff.").ToProblem();
            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE lab.booking SET phlebotomist_user_id = @UserId, updated_at = now() WHERE id = @id AND status = 'confirmed'",
                new { id, req.UserId }, cancellationToken: ct));
            return Results.NoContent();
        });

        foreach (var (route, to) in new[] { ("collected", "sample_collected"), ("processing", "processing") })
            booking.MapPost($"/{route}", async (Guid id, ICurrentUser me, IDbConnectionFactory db, CancellationToken ct) =>
            {
                await using var conn = await db.OpenAsync(ct);
                var labId = await LabOf(conn, id, ct);
                if (labId is null || !me.ActsFor(PartnerKinds.Lab, labId.Value)) return Results.NotFound();
                var from = Flow[Array.IndexOf(Flow, to) - 1];
                var n = await conn.ExecuteAsync(new CommandDefinition($"""
                    UPDATE lab.booking SET status = @to, updated_at = now(){(to == "sample_collected" ? ", collected_at = now()" : "")}
                    WHERE id = @id AND status = @from
                    """, new { id, to, from }, cancellationToken: ct));
                return n == 0 ? Error.Conflict("invalid_transition", $"Only a '{from}' booking can move to '{to}'.").ToProblem() : Results.NoContent();
            });

        booking.MapPost("/results", async (Guid id, IFormFile file, ICurrentUser me, IDbConnectionFactory db, ISecureFileStore files, IOutbox outbox,
            IOptions<FileStoreOptions> limits, CancellationToken ct) =>
        {
            if (file.Length == 0 || file.Length > limits.Value.MaxBytes) return Error.Validation("file_size", "Upload a file between 1 byte and 10 MB.").ToProblem();
            await using var conn = await db.OpenAsync(ct);
            var b = await conn.QuerySingleOrDefaultAsync<(Guid LabId, Guid PatientId, string Status)>(new CommandDefinition(
                "SELECT lab_id, patient_id, status FROM lab.booking WHERE id = @id", new { id }, cancellationToken: ct));
            if (b == default || !me.ActsFor(PartnerKinds.Lab, b.LabId)) return Results.NotFound();
            if (b.Status is not ("processing" or "results_ready")) return Error.Conflict("not_processing", "Mark the sample as processing before uploading results.").ToProblem();

            await using var stream = file.OpenReadStream();
            var type = await FileSniffer.DetectAsync(stream, ct);
            if (type is null) return Error.Validation("file_type", "Upload results as PDF, JPEG or PNG.").ToProblem();
            var key = await files.SaveAsync(stream, type, ct);

            await using var tx = await conn.BeginTransactionAsync(ct);
            var resultId = await conn.ExecuteScalarAsync<Guid>(new CommandDefinition("""
                INSERT INTO lab.result (booking_id, file_key, content_type, uploaded_by) VALUES (@id, @key, @type, @me) RETURNING id
                """, new { id, key, type, me = me.Id }, tx, cancellationToken: ct));
            var first = await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE lab.booking SET status = 'results_ready', updated_at = now() WHERE id = @id AND status = 'processing'", new { id }, tx, cancellationToken: ct));
            if (first == 1) await outbox.EnqueueAsync(conn, tx, new LabResultsReady(id, b.PatientId), ct);
            await tx.CommitAsync(ct);
            return Results.Created($"/api/v1/lab-results/{resultId}/file", new { id = resultId });
        }).DisableAntiforgery().WithSummary("Upload a result document (encrypted at rest); the patient is notified once");

        var admin = api.MapGroup("/admin/labs").WithTags(Tags.Admin).RequireAuthorization(Policies.Admin);
        admin.MapGet("/", async (string? status, IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var rows = await conn.QueryAsync<AdminLabRow>(new CommandDefinition($"""
                SELECT id, name, mlscn_licence, status, created_at, address_line, phone_e164, home_collection,
                       (SELECT r.reason FROM platform.application_review r WHERE r.owner_kind = 'lab' AND r.owner_id = lab.lab.id ORDER BY r.created_at DESC, r.id DESC LIMIT 1) AS review_reason,
                       {VendorPayouts.SummarySql("lab", "lab.lab.id")} AS payout_summary
                FROM lab.lab
                WHERE status = coalesce(@status, 'pending') ORDER BY created_at LIMIT 200
                """, new { status }, cancellationToken: ct));
            return Results.Ok(rows.AsList());
        });
        api.MapApplicationReviewAdmin(ApplicantDocumentKinds.Lab, "/admin/labs", Transition);
        api.MapVendorPayoutAdmin(ApplicantDocumentKinds.Lab, "/admin/labs", PayoutHooks);
        admin.MapPost("/{id:guid}/approve", async (Guid id, ApproveLab req, ICurrentUser me, IDbConnectionFactory db, IRoleGrants grants, IOutbox outbox, IAuditLog audit, CancellationToken ct) =>
        {
            if (!req.LicenceVerified) return Error.Validation("licence_not_verified", "Confirm you verified the MLSCN licence.").ToProblem();
            await using var conn = await db.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var applicant = await conn.QuerySingleOrDefaultAsync<LabApplicantRow>(new CommandDefinition("""
                UPDATE lab.lab SET status = 'active', approved_at = now(), approved_by = @admin, gateway_subaccount = coalesce(@GatewaySubaccount, gateway_subaccount)
                WHERE id = @id AND status IN ('pending', 'needs_changes', 'suspended') RETURNING owner_user_id, name
                """, new { id, admin = me.Id, req.GatewaySubaccount }, tx, cancellationToken: ct));
            if (applicant is null) return Error.Conflict("not_pending", "Only pending or suspended labs with an owner can be approved.").ToProblem();
            var owner = (Guid?)applicant.OwnerUserId;
            await ApplicationReviews.RecordAsync(conn, tx, ApplicantDocumentKinds.Lab, id, "approved", null, [], me.Id, ct);
            await outbox.EnqueueAsync(conn, tx, new ApplicationReviewed(ApplicantDocumentKinds.Lab, id, applicant.OwnerUserId, applicant.Name, "approved", null), ct);
            await audit.WriteAsync(conn, tx, new AuditEntry(me.Id, "lab.approve", "lab", id.ToString(), After: req), ct);
            await tx.CommitAsync(ct);
            await grants.GrantAsync(owner.Value, Roles.LabStaff, PartnerKinds.Lab, id, me.Id, ct);
            return Results.NoContent();
        });
        admin.MapPost("/{id:guid}/suspend", async (Guid id, ICurrentUser me, IDbConnectionFactory db, IAuditLog audit, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var n = await conn.ExecuteAsync(new CommandDefinition("UPDATE lab.lab SET status = 'suspended' WHERE id = @id AND status = 'active'", new { id }, tx, cancellationToken: ct));
            if (n == 0) return Results.NotFound();
            await audit.WriteAsync(conn, tx, new AuditEntry(me.Id, "lab.suspend", "lab", id.ToString()), ct);
            await tx.CommitAsync(ct);
            return Results.NoContent();
        });
    }

    private static Task<Guid?> LabOf(NpgsqlConnection conn, Guid bookingId, CancellationToken ct) =>
        conn.ExecuteScalarAsync<Guid?>(new CommandDefinition("SELECT lab_id FROM lab.booking WHERE id = @bookingId", new { bookingId }, cancellationToken: ct));
}
