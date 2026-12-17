using System.Text.Json;
using Dapper;
using FluentValidation;
using HealthMarket.BuildingBlocks;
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
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HealthMarket.Modules.Labs;

public sealed record LabTest(Guid Id, Guid LabId, string LabName, string Name, string SampleType, short FastingHours,
                             short TurnaroundHours, long PriceKobo, bool IsPackage, bool HomeCollection);
public sealed record CollectionAddress(string Line1, string? Landmark, double Lat, double Lng);
/// <param name="DependantId">Optional: book for someone the patient cares for. The lab sees who the sample is from.</param>
public sealed record BookLab(Guid LabId, Guid[] TestIds, string Mode, DateTimeOffset WindowStart, DateTimeOffset WindowEnd, CollectionAddress? Address,
                           Guid? DependantId = null);
public sealed record LabBookingDto(Guid Id, Guid LabId, string LabName, string Mode, DateTimeOffset WindowStart, DateTimeOffset WindowEnd,
                                   string Status, long TotalKobo, string Tests, DateTimeOffset? ExpiresAt, string? ForLabel = null);
public sealed record LabResultDto(Guid Id, string ContentType, DateTimeOffset ReleasedAt);
public sealed record CancelLab(string? Reason);

public sealed class LabsOptions
{
    public const string Section = "Labs";
    public int HoldMinutes { get; set; } = 30;
    /// <summary>Cancellations at least this many hours before the collection window get a full refund. Client policy.</summary>
    public int FullRefundHoursBefore { get; set; } = 6;
}

internal sealed class BookLabValidator : AbstractValidator<BookLab>
{
    public BookLabValidator()
    {
        RuleFor(x => x.TestIds).NotEmpty().Must(t => t.Length <= 20 && t.Distinct().Count() == t.Length);
        RuleFor(x => x.Mode).Must(m => m is "home" or "walk_in");
        RuleFor(x => x.Address).NotNull().When(x => x.Mode == "home").WithMessage("Home collection needs an address.");
        RuleFor(x => x.WindowEnd).GreaterThan(x => x.WindowStart);
        RuleFor(x => x).Must(x => x.WindowEnd - x.WindowStart <= TimeSpan.FromHours(4)).WithMessage("A collection window can be at most 4 hours.");
        RuleFor(x => x.WindowStart).GreaterThan(_ => DateTimeOffset.UtcNow.AddHours(1)).WithMessage("Book at least one hour ahead.");
        RuleFor(x => x.Address!.Line1).NotEmpty().MaximumLength(200).When(x => x.Address is not null);
        RuleFor(x => x.Address!.Lat).Latitude().When(x => x.Address is not null);
        RuleFor(x => x.Address!.Lng).Longitude().When(x => x.Address is not null);
    }
}

public sealed class LabsModule : IModule
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string Name => "labs";

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<LabsOptions>().Bind(configuration.GetSection(LabsOptions.Section))
            .Validate(o => o.HoldMinutes > 0 && o.FullRefundHoursBefore >= 0, "Labs policy values are out of range.").ValidateOnStart();
        services.AddScoped<IPayableSource, LabPayableSource>();
        services.AddScoped<IPersonalData, LabsPersonalData>();
        services.AddScoped<IIntegrationEventHandler<PayablePaid>, ConfirmPaidLabBooking>();
        services.AddHostedService<LabHousekeeping>();
        services.AddValidatorsFromAssemblyContaining<LabsModule>(includeInternalTypes: true);
    }

    public void MapEndpoints(IEndpointRouteBuilder api)
    {
        api.MapGet("/labs/tests", async (string? q, IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var rows = await conn.QueryAsync<LabTest>(new CommandDefinition("""
                SELECT t.id, t.lab_id, l.name AS lab_name, t.name, t.sample_type, t.fasting_hours, t.turnaround_hours, t.price_kobo,
                       t.is_package, l.home_collection
                FROM lab.test t JOIN lab.lab l ON l.id = t.lab_id AND l.status = 'active'
                WHERE t.is_active AND (@q::text IS NULL OR lower(t.name) % lower(@q) OR lower(t.name) LIKE '%' || lower(@q) || '%')
                ORDER BY t.is_package DESC, t.price_kobo
                LIMIT 50
                """, new { q }, cancellationToken: ct));
            return TypedResults.Ok(rows.AsList());
        }).WithTags(Tags.Labs).AllowAnonymous().RequireRateLimiting(RateLimitPolicies.Search);

        var g = api.MapGroup("/lab-bookings").WithTags(Tags.Labs).RequireAuthorization(Policies.Customer).RequireRateLimiting(RateLimitPolicies.User);
        g.MapPost("/", Book).Validate<BookLab>().WithSummary("Book tests; prices come from the lab's catalogue. Pay with POST /lab-bookings/{id}/pay");
        g.MapGet("/", async (ICurrentUser me, IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var rows = await conn.QueryAsync<LabBookingDto>(new CommandDefinition(Sql.Dto + " WHERE b.patient_id = @me ORDER BY b.created_at DESC LIMIT 50",
                new { me = me.Id }, cancellationToken: ct));
            return TypedResults.Ok(rows.AsList());
        });
        g.MapGet("/{id:guid}", async Task<Results<Ok<LabBookingDto>, NotFound>> (Guid id, ICurrentUser me, IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var dto = await conn.QuerySingleOrDefaultAsync<LabBookingDto>(new CommandDefinition(Sql.Dto + " WHERE b.id = @id AND b.patient_id = @me",
                new { id, me = me.Id }, cancellationToken: ct));
            return dto is null ? TypedResults.NotFound() : TypedResults.Ok(dto);
        });
        g.MapPost("/{id:guid}/cancel", Cancel);
        g.MapGet("/{id:guid}/results", async (Guid id, ICurrentUser me, IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var rows = await conn.QueryAsync<LabResultDto>(new CommandDefinition("""
                SELECT r.id, r.content_type, r.released_at FROM lab.result r JOIN lab.booking b ON b.id = r.booking_id
                WHERE r.booking_id = @id AND b.patient_id = @me ORDER BY r.released_at
                """, new { id, me = me.Id }, cancellationToken: ct));
            return TypedResults.Ok(rows.AsList());
        });

        api.MapGet("/lab-results/{resultId:guid}/file", async (Guid resultId, ICurrentUser me, IDbConnectionFactory db, ISecureFileStore files, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var r = await conn.QuerySingleOrDefaultAsync<(Guid PatientId, Guid LabId, string FileKey)>(new CommandDefinition("""
                SELECT b.patient_id, b.lab_id, r.file_key FROM lab.result r JOIN lab.booking b ON b.id = r.booking_id WHERE r.id = @resultId
                """, new { resultId }, cancellationToken: ct));
            var allowed = r != default && (r.PatientId == me.Id || me.ActsFor(PartnerKinds.Lab, r.LabId) || me.IsInRole(Roles.Admin));
            if (!allowed) return Results.NotFound();
            var opened = await files.OpenAsync(r.FileKey, ct);
            return opened is null ? Results.NotFound() : TypedResults.Stream(opened.Value.Content, opened.Value.ContentType);
        }).WithTags(Tags.Labs).RequireAuthorization(Policies.Customer).WithSummary("The patient, the lab, or an admin may download a result");

        api.MapLabPartnerEndpoints();
    }

    private static async Task<IResult> Book(BookLab req, ICurrentUser me, IDbConnectionFactory db, IDependants dependants, IOptions<LabsOptions> options,
        TimeProvider clock, CancellationToken ct)
    {
        DependantRef? forWhom = null;
        if (req.DependantId is { } depId)
        {
            forWhom = await dependants.FindAsync(me.Id, depId, ct);
            if (forWhom is null) return Error.NotFound("dependant_not_found", "That person is not on your list.").ToProblem();
        }

        await using var conn = await db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        var tests = (await conn.QueryAsync<(Guid Id, long PriceKobo)>(new CommandDefinition("""
            SELECT t.id, t.price_kobo FROM lab.test t JOIN lab.lab l ON l.id = t.lab_id
            WHERE t.lab_id = @LabId AND t.id = ANY(@TestIds) AND t.is_active AND l.status = 'active'
              AND (@Mode <> 'home' OR l.home_collection)
            """, new { req.LabId, req.TestIds, req.Mode }, tx, cancellationToken: ct))).AsList();
        if (tests.Count != req.TestIds.Length)
            return Error.Validation("tests_unavailable", "Some tests are not offered by this lab (or not for home collection).").ToProblem();

        var expires = clock.GetUtcNow().AddMinutes(options.Value.HoldMinutes);
        var id = await conn.ExecuteScalarAsync<Guid>(new CommandDefinition("""
            INSERT INTO lab.booking (patient_id, lab_id, mode, window_start, window_end, address, total_kobo, expires_at, for_dependant_id, for_label)
            VALUES (@me, @LabId, @Mode, @WindowStart, @WindowEnd, @address::jsonb, @total, @expires, @forId, @forLabel) RETURNING id
            """, new
        {
            me = me.Id, req.LabId, req.Mode, req.WindowStart, req.WindowEnd, total = tests.Sum(t => t.PriceKobo), expires,
            address = req.Address is null ? null : JsonSerializer.Serialize(req.Address, Json),
            forId = forWhom?.Id, forLabel = forWhom?.Label(DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime))
        }, tx, cancellationToken: ct));

        await conn.ExecuteAsync(new CommandDefinition("""
            INSERT INTO lab.booking_test (booking_id, test_id, price_kobo)
            SELECT @id, x.test_id, x.price FROM unnest(@ids::uuid[], @prices::bigint[]) AS x(test_id, price)
            """, new { id, ids = tests.Select(t => t.Id).ToArray(), prices = tests.Select(t => t.PriceKobo).ToArray() }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return TypedResults.Created($"/api/v1/lab-bookings/{id}", new { id, status = "pending_payment", totalKobo = tests.Sum(t => t.PriceKobo), expiresAt = expires });
    }

    private static async Task<IResult> Cancel(Guid id, CancelLab req, ICurrentUser me, IDbConnectionFactory db, IOutbox outbox,
        IOptions<LabsOptions> options, TimeProvider clock, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var b = await conn.QuerySingleOrDefaultAsync<(string Status, DateTimeOffset WindowStart, long TotalKobo)>(new CommandDefinition(
            "SELECT status, window_start, total_kobo FROM lab.booking WHERE id = @id AND patient_id = @me FOR UPDATE", new { id, me = me.Id }, tx, cancellationToken: ct));
        if (b == default) return Error.NotFound("lab_booking_not_found", "Booking not found.").ToProblem();
        if (b.Status is not ("pending_payment" or "confirmed"))
            return Error.Conflict("not_cancellable", $"A booking that is '{b.Status}' cannot be cancelled (the sample may already be collected).").ToProblem();

        var refund = b.Status == "confirmed" && b.WindowStart - clock.GetUtcNow() >= TimeSpan.FromHours(options.Value.FullRefundHoursBefore) ? b.TotalKobo : 0;
        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE lab.booking SET status = 'cancelled', cancelled_by = @me, cancel_reason = @reason, updated_at = now() WHERE id = @id
            """, new { id, me = me.Id, reason = req.Reason ?? "Cancelled by patient" }, tx, cancellationToken: ct));
        if (b.Status == "confirmed")
            await outbox.EnqueueAsync(conn, tx, new PayableCancelled(PayableKinds.Lab, id, refund, "Lab booking cancelled by patient"), ct);
        await tx.CommitAsync(ct);
        return Results.Ok(new { refundKobo = refund });
    }

    internal static class Sql
    {
        public const string Dto = """
            SELECT b.id, b.lab_id, l.name AS lab_name, b.mode, b.window_start, b.window_end, b.status, b.total_kobo,
                   coalesce((SELECT string_agg(t.name, ', ' ORDER BY t.name) FROM lab.booking_test bt JOIN lab.test t ON t.id = bt.test_id
                             WHERE bt.booking_id = b.id), '') AS tests,
                   b.expires_at, b.for_label
            FROM lab.booking b JOIN lab.lab l ON l.id = b.lab_id
            """;
    }
}

internal sealed class LabPayableSource(IDbConnectionFactory db, TimeProvider clock) : IPayableSource
{
    public string Kind => PayableKinds.Lab;

    public async Task<PayableInfo?> GetAsync(Guid id, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var b = await conn.QuerySingleOrDefaultAsync<(Guid Id, Guid PatientId, Guid LabId, string? Subaccount, string Status, long TotalKobo, DateTimeOffset? ExpiresAt)>(
            new CommandDefinition("""
                SELECT b.id, b.patient_id, b.lab_id, l.gateway_subaccount, b.status, b.total_kobo, b.expires_at
                FROM lab.booking b JOIN lab.lab l ON l.id = b.lab_id WHERE b.id = @id
                """, new { id }, cancellationToken: ct));
        if (b == default) return null;
        var awaiting = b.Status == "pending_payment" && b.ExpiresAt > clock.GetUtcNow();
        return new PayableInfo(Kind, b.Id, b.PatientId, "lab", b.LabId, b.Subaccount, b.Status, awaiting, b.TotalKobo, 0, 0, b.TotalKobo);
    }
}

internal sealed class ConfirmPaidLabBooking(IDbConnectionFactory db, IOutbox outbox) : IIntegrationEventHandler<PayablePaid>
{
    public async Task HandleAsync(PayablePaid e, CancellationToken ct)
    {
        if (e.Kind != PayableKinds.Lab) return;
        await using var conn = await db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var b = await conn.QuerySingleOrDefaultAsync<(string Status, Guid PatientId, Guid LabId, DateTimeOffset WindowStart, string Mode)>(new CommandDefinition(
            "SELECT status, patient_id, lab_id, window_start, mode FROM lab.booking WHERE id = @PayableId FOR UPDATE", e, tx, cancellationToken: ct));
        if (b == default) return;
        if (b.Status == "pending_payment")
        {
            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE lab.booking SET status = 'confirmed', expires_at = NULL, updated_at = now() WHERE id = @PayableId", e, tx, cancellationToken: ct));
            await outbox.EnqueueAsync(conn, tx, new LabBookingConfirmed(e.PayableId, b.PatientId, b.LabId, b.WindowStart, b.Mode), ct);
        }
        else if (b.Status is "expired" or "cancelled")
        {
            await outbox.EnqueueAsync(conn, tx, new PayableCancelled(PayableKinds.Lab, e.PayableId, e.AmountKobo, $"Payment arrived after booking was {b.Status}"), ct);
        }
        await tx.CommitAsync(ct);
    }
}

internal sealed class LabHousekeeping(IDbConnectionFactory db, IOptions<WorkerOptions> workers, ILogger<LabHousekeeping> log) : PeriodicWorker(log, workers)
{
    protected override TimeSpan Interval => TimeSpan.FromMinutes(1);

    protected override async Task RunOnceAsync(CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE lab.booking SET status = 'expired', updated_at = now() WHERE status = 'pending_payment' AND expires_at < now()", cancellationToken: ct));
    }
}
