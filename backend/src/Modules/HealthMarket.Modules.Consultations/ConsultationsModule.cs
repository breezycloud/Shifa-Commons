using Dapper;
using FluentValidation;
using HealthMarket.BuildingBlocks.Auth;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.BuildingBlocks.Http;
using HealthMarket.BuildingBlocks.Integrations;
using HealthMarket.BuildingBlocks.Messaging;
using HealthMarket.BuildingBlocks.Modules;
using HealthMarket.BuildingBlocks.Results;
using HealthMarket.BuildingBlocks.Validation;
using HealthMarket.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;

namespace HealthMarket.Modules.Consultations;

public sealed record DoctorCard(Guid Id, string FullName, string Specialty, string MdcnFolio, bool Verified, string? Facility,
                                string[] Languages, long FeeKobo, decimal Rating)
{
    /// <summary>Consult modes that can be booked now (video only while a video service is usable).</summary>
    public string[] Modes { get; init; } = [];
}
/// <param name="DependantId">Optional: book for someone the patient cares for (a child, a parent). The doctor sees who it is for.</param>
public sealed record BookConsult(Guid DoctorId, DateTimeOffset StartsAt, string Mode, string? Reason, Guid? DependantId = null);
public sealed record ConsultDto(Guid Id, Guid DoctorId, string DoctorName, string Specialty, DateTimeOffset StartsAt, DateTimeOffset EndsAt,
                                string Mode, string Status, long FeeKobo, string? Reason, string? Notes, DateTimeOffset? ExpiresAt, string? ForLabel = null)
{
    /// <summary>When chat and video open for this consult (Consultations:JoinMinutesBefore before the start).</summary>
    public DateTimeOffset JoinOpensAt { get; init; }
}
public sealed record CancelConsult(string? Reason);
public sealed record PostMessage(string Body);
public sealed record ChatMessage(long Id, Guid SenderUserId, string SenderRole, string Body, DateTimeOffset CreatedAt);
/// <param name="Provider">"daily": open RoomUrl with Token. "builtin": start the in-app call with Call.</param>
public sealed record VideoAccess(string Provider, string? RoomUrl, string? Token, DateTimeOffset ExpiresAt, BuiltInCall? Call = null);
/// <summary>What the app needs for the built-in call: who this person is in it, the servers that help the two apps reach each other
/// (relay passwords are short-lived and personal), and the most data the picture may use.</summary>
public sealed record BuiltInCall(string Role, IReadOnlyList<IceServer> IceServers, int MaxVideoKbps, bool Relay);

internal sealed class BookValidator : AbstractValidator<BookConsult>
{
    public BookValidator()
    {
        RuleFor(x => x.Mode).Must(m => m is "chat" or "video" or "in_person");
        RuleFor(x => x.StartsAt).GreaterThan(_ => DateTimeOffset.UtcNow.AddMinutes(SlotService.MinLeadMinutes))
            .WithMessage($"Pick a time at least {SlotService.MinLeadMinutes} minutes from now.");
        RuleFor(x => x.Reason).MaximumLength(1000);
    }
}

internal sealed class PostMessageValidator : AbstractValidator<PostMessage>
{
    public PostMessageValidator() => RuleFor(x => x.Body).NotEmpty().MaximumLength(4000);
}

public sealed class ConsultationsModule : IModule
{
    public string Name => "consultations";

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection(ConsultationsOptions.Section);
        var options = services.AddOptions<ConsultationsOptions>().Bind(section)
            .Validate(o => o.FullRefundHoursBefore >= 0 && o.LateCancelRefundPercent is >= 0 and <= 100, "Consultations refund policy values are out of range.");
        options.ValidateOnStart();

        // Video is on once Daily's API key is set: in the operations console (stored encrypted) or the server's settings. No key, no video
        // option for patients; the key can be added or changed at run time.
        services.AddHttpClient(DailyVideo.HttpClientName, http => http.Timeout = TimeSpan.FromSeconds(15));
        services.AddScoped<DailyVideo>();
        services.AddScoped<SlotService>();
        services.AddScoped<IPersonalData, ConsultPersonalData>();
        services.AddScoped<IPayableSource, ConsultPayableSource>();
        services.AddScoped<IIntegrationEventHandler<PayablePaid>, ConfirmPaidConsult>();
        services.AddHostedService<ConsultHousekeeping>();
        services.AddValidatorsFromAssemblyContaining<ConsultationsModule>(includeInternalTypes: true);
    }

    public void MapEndpoints(IEndpointRouteBuilder api)
    {
        var pub = api.MapGroup("/doctors").WithTags(Tags.Consultations).AllowAnonymous().RequireRateLimiting(RateLimitPolicies.Search);
        pub.MapGet("/", async (string? specialty, IDbConnectionFactory db, IIntegrationSettings integrations, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var rows = await conn.QueryAsync<DoctorCard>(new CommandDefinition("""
                SELECT id, full_name, specialty, mdcn_folio, mdcn_verified_at IS NOT NULL AS verified, facility, languages, fee_kobo, rating_avg AS rating
                FROM consult.doctor WHERE status = 'active' AND (@specialty::text IS NULL OR specialty = @specialty)
                ORDER BY rating_avg DESC, full_name LIMIT 50
                """, new { specialty }, cancellationToken: ct));
            string[] modes = VideoProviders.Current(integrations) is not null ? ["video", "chat", "in_person"] : ["chat", "in_person"];
            return TypedResults.Ok(rows.Select(d => d with { Modes = modes }).ToList());
        });
        pub.MapGet("/{id:guid}/slots", async (Guid id, DateOnly date, SlotService slots, CancellationToken ct) =>
            TypedResults.Ok(await slots.FreeSlotsAsync(id, date, ct)))
            .WithSummary("Free slots for one day (Abuja time), from the doctor's weekly availability minus bookings");

        var g = api.MapGroup("/consults").WithTags(Tags.Consultations).RequireAuthorization(Policies.Customer).RequireRateLimiting(RateLimitPolicies.User);
        g.MapPost("/", Book).Validate<BookConsult>()
            .WithSummary("Hold a slot (unpaid holds expire). Pay with POST /consults/{id}/pay");
        g.MapGet("/", async (ICurrentUser me, IDbConnectionFactory db, IOptions<ConsultationsOptions> options, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var rows = await conn.QueryAsync<ConsultDto>(new CommandDefinition(Sql.Dto + " WHERE b.patient_id = @me ORDER BY b.starts_at DESC LIMIT 100",
                new { me = me.Id }, cancellationToken: ct));
            return TypedResults.Ok(rows.Select(r => WithJoin(r, options.Value)).ToList());
        });
        g.MapGet("/{id:guid}", async Task<Results<Ok<ConsultDto>, NotFound>> (Guid id, ICurrentUser me, IDbConnectionFactory db,
            IOptions<ConsultationsOptions> options, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var dto = await conn.QuerySingleOrDefaultAsync<ConsultDto>(new CommandDefinition(Sql.Dto + " WHERE b.id = @id AND b.patient_id = @me",
                new { id, me = me.Id }, cancellationToken: ct));
            return dto is null ? TypedResults.NotFound() : TypedResults.Ok(WithJoin(dto, options.Value));
        });
        g.MapGet("/{id:guid}/cancel-preview", async (Guid id, ICurrentUser me, IDbConnectionFactory db, IOptions<ConsultationsOptions> options, TimeProvider clock, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var b = await conn.QuerySingleOrDefaultAsync<BookingRow>(new CommandDefinition(
                Bookings.SelectRow + " WHERE b.id = @id AND b.patient_id = @me", new { id, me = me.Id }, cancellationToken: ct));
            if (b is null) return Error.NotFound("consult_not_found", "Consult not found.").ToProblem();
            if (b.Status is not ("pending_payment" or "confirmed"))
                return Error.Conflict("not_cancellable", $"A consult that is '{b.Status}' cannot be cancelled.").ToProblem();
            var refund = RefundFor(b, options.Value, clock);
            return Results.Ok(new { refundKobo = refund, full = b.Status == "confirmed" && refund == b.FeeKobo, paid = b.Status == "confirmed", feeKobo = b.FeeKobo });
        }).WithSummary("What the patient would be refunded if they cancelled now, so they can decide before they do");
        g.MapPost("/{id:guid}/cancel", PatientCancel)
            .WithSummary("Full refund if cancelled early enough (policy in settings); otherwise the late-cancellation policy applies");

        // Chat and video are shared by both participants (patient or the booked doctor).
        var shared = api.MapGroup("/consults/{id:guid}").WithTags(Tags.Consultations).RequireAuthorization(Policies.Customer).RequireRateLimiting(RateLimitPolicies.User);
        shared.MapGet("/messages", Messages);
        shared.MapPost("/messages", Post).Validate<PostMessage>();
        shared.MapPost("/video", Video).WithSummary("How to join the video call, from 10 minutes before the start: Daily's room and a personal token, or the built-in call's servers");

        api.MapHub<ConsultHub>("/hubs/consult");
        api.MapDoctorEndpoints();
    }

    private static async Task<IResult> Book(BookConsult req, ICurrentUser me, SlotService slots, IDbConnectionFactory db, IDependants dependants,
        IOptions<ConsultationsOptions> options, IOptions<HealthMarket.BuildingBlocks.DeploymentOptions> deployment, IIntegrationSettings integrations, TimeProvider clock, CancellationToken ct)
    {
        var o = options.Value;
        if (req.Mode == "video" && VideoProviders.Current(integrations) is null)
            return Error.Unprocessable("video_unavailable", "Video consults are not available yet. Choose chat or in person.").ToProblem();

        DependantRef? forWhom = null;
        if (req.DependantId is { } depId)
        {
            forWhom = await dependants.FindAsync(me.Id, depId, ct);
            if (forWhom is null) return Error.NotFound("dependant_not_found", "That person is not on your list.").ToProblem();
        }

        var free = await slots.FreeSlotsAsync(req.DoctorId, ConsultTime.LocalDate(req.StartsAt, deployment.Value.ResolveTimeZone()), ct);
        var slot = free.FirstOrDefault(s => s.StartsAt == req.StartsAt);
        if (slot is null) return Error.Conflict("slot_unavailable", "That time is not an open slot. Refresh the doctor's availability.").ToProblem();

        await using var conn = await db.OpenAsync(ct);
        var fee = await conn.ExecuteScalarAsync<long?>(new CommandDefinition(
            "SELECT fee_kobo FROM consult.doctor WHERE id = @DoctorId AND status = 'active'", req, cancellationToken: ct));
        if (fee is null) return Error.NotFound("doctor_not_found", "Doctor not found.").ToProblem();

        try
        {
            var expires = clock.GetUtcNow().AddMinutes(o.HoldMinutes);
            var id = await conn.ExecuteScalarAsync<Guid>(new CommandDefinition("""
                INSERT INTO consult.booking (doctor_id, patient_id, starts_at, ends_at, mode, fee_kobo, reason, expires_at, for_dependant_id, for_label)
                VALUES (@DoctorId, @me, @StartsAt, @EndsAt, @Mode, @fee, @Reason, @expires, @forId, @forLabel) RETURNING id
                """, new
            {
                req.DoctorId, me = me.Id, slot.StartsAt, slot.EndsAt, req.Mode, fee, req.Reason, expires,
                forId = forWhom?.Id, forLabel = forWhom?.Label(DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime))
            }, cancellationToken: ct));
            return TypedResults.Created($"/api/v1/consults/{id}", new { id, status = "pending_payment", feeKobo = fee, expiresAt = expires });
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.ExclusionViolation)
        {
            return Error.Conflict("slot_taken", "That time was just booked. Pick another slot.").ToProblem();
        }
    }

    /// <summary>What a patient gets back if they cancel now: nothing was paid before payment, then in full or the late-cancellation share.</summary>
    private static long RefundFor(BookingRow b, ConsultationsOptions o, TimeProvider clock) =>
        b.Status != "confirmed" ? 0
        : b.StartsAt - clock.GetUtcNow() >= TimeSpan.FromHours(o.FullRefundHoursBefore) ? b.FeeKobo
        : b.FeeKobo * o.LateCancelRefundPercent / 100;

    private static async Task<IResult> PatientCancel(Guid id, CancelConsult req, ICurrentUser me, IDbConnectionFactory db, IOutbox outbox,
        IOptions<ConsultationsOptions> options, TimeProvider clock, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var b = await conn.QuerySingleOrDefaultAsync<BookingRow>(new CommandDefinition(
            Bookings.SelectRow + " WHERE b.id = @id AND b.patient_id = @me FOR UPDATE OF b", new { id, me = me.Id }, tx, cancellationToken: ct));
        if (b is null) return Error.NotFound("consult_not_found", "Consult not found.").ToProblem();
        if (b.Status is not ("pending_payment" or "confirmed"))
            return Error.Conflict("not_cancellable", $"A consult that is '{b.Status}' cannot be cancelled.").ToProblem();

        var refund = RefundFor(b, options.Value, clock);
        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE consult.booking SET status = 'cancelled', cancelled_by = @me, cancel_reason = @reason, refund_kobo = @refund WHERE id = @id
            """, new { id, me = me.Id, reason = req.Reason ?? "Cancelled by patient", refund }, tx, cancellationToken: ct));
        if (b.Status == "confirmed")
        {
            await outbox.EnqueueAsync(conn, tx, new PayableCancelled(PayableKinds.Consult, id, refund, "Consult cancelled by patient"), ct);
            await outbox.EnqueueAsync(conn, tx, new ConsultCancelled(id, b.PatientId, b.DoctorUserId, b.StartsAt, "patient", refund), ct);
        }
        await tx.CommitAsync(ct);
        return Results.Ok(new { refundKobo = refund });
    }

    private static async Task<Results<Ok<List<ChatMessage>>, NotFound>> Messages(Guid id, long? after, ICurrentUser me, IDbConnectionFactory db, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var b = await conn.QuerySingleOrDefaultAsync<BookingRow>(new CommandDefinition(Bookings.SelectRow + " WHERE b.id = @id", new { id }, cancellationToken: ct));
        if (b is null || Bookings.RoleOf(b, me) is null) return TypedResults.NotFound();
        var rows = await conn.QueryAsync<ChatMessage>(new CommandDefinition("""
            SELECT id, sender_user_id, sender_role, body, created_at FROM consult.message
            WHERE booking_id = @id AND id > coalesce(@after, 0) ORDER BY id LIMIT 500
            """, new { id, after }, cancellationToken: ct));
        return TypedResults.Ok(rows.AsList());
    }

    private static async Task<IResult> Post(Guid id, PostMessage req, ICurrentUser me, IDbConnectionFactory db, IOutbox outbox,
        IHubContext<ConsultHub> hub, IOptions<ConsultationsOptions> options, TimeProvider clock, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var b = await conn.QuerySingleOrDefaultAsync<BookingRow>(new CommandDefinition(Bookings.SelectRow + " WHERE b.id = @id", new { id }, cancellationToken: ct));
        var role = b is null ? null : Bookings.RoleOf(b, me);
        if (b is null || role is null) return Error.NotFound("consult_not_found", "Consult not found.").ToProblem();
        var opensAt = b.StartsAt.AddMinutes(-options.Value.JoinMinutesBefore);
        if (b.Status is not ("confirmed" or "in_progress") || clock.GetUtcNow() < opensAt)
            return Error.Conflict("chat_closed", $"Chat opens at {opensAt:u} for confirmed consults.").ToProblem();

        await using var tx = await conn.BeginTransactionAsync(ct);
        var msg = await conn.QuerySingleAsync<ChatMessage>(new CommandDefinition("""
            INSERT INTO consult.message (booking_id, sender_user_id, sender_role, body) VALUES (@id, @me, @role, @Body)
            RETURNING id, sender_user_id, sender_role, body, created_at
            """, new { id, me = me.Id, role, req.Body }, tx, cancellationToken: ct));
        var recipient = role == "patient" ? b.DoctorUserId : b.PatientId;
        await outbox.EnqueueAsync(conn, tx, new ConsultMessagePosted(id, msg.Id, me.Id, recipient), ct);
        await tx.CommitAsync(ct);
        await hub.Clients.Group(ConsultHub.Group(id)).SendAsync("message", msg, ct);
        return TypedResults.Created($"/api/v1/consults/{id}/messages/{msg.Id}", msg);
    }

    private static async Task<IResult> Video(Guid id, ICurrentUser me, IDbConnectionFactory db, DailyVideo daily, IUserDirectory users,
        IOptions<ConsultationsOptions> options, IIntegrationSettings integrations, TimeProvider clock, CancellationToken ct)
    {
        var o = options.Value;

        await using var conn = await db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        // Row lock: concurrent joins by both participants pick the service and create the room once.
        var b = await conn.QuerySingleOrDefaultAsync<BookingRow>(new CommandDefinition(
            Bookings.SelectRow + " WHERE b.id = @id FOR UPDATE OF b", new { id }, tx, cancellationToken: ct));
        var role = b is null ? null : Bookings.RoleOf(b, me);
        if (b is null || role is null) return Error.NotFound("consult_not_found", "Consult not found.").ToProblem();
        if (b.Mode != "video") return Error.Conflict("not_video", "This consult is not a video consult.").ToProblem();
        var now = clock.GetUtcNow();
        var opensAt = b.StartsAt.AddMinutes(-o.JoinMinutesBefore);
        var closesAt = b.EndsAt.AddMinutes(30);
        if (b.Status is not ("confirmed" or "in_progress") || now < opensAt || now > closesAt)
            return Error.Conflict("video_closed", $"The video room is open from {opensAt:u} to {closesAt:u} for confirmed consults.").ToProblem();

        var room = await conn.QuerySingleAsync<(string? Provider, string? Name, string? Url)>(new CommandDefinition(
            "SELECT video_provider, video_room_name, video_room_url FROM consult.booking WHERE id = @id", new { id }, tx, cancellationToken: ct));
        // The first person in fixes the service for this consult, so a switch in the console never splits the two people across services.
        // If that service can no longer be used (its key was removed), the call moves to the one in force now.
        var provider = room.Provider is { } started && VideoProviders.Usable(integrations, started) ? started : VideoProviders.Current(integrations);
        if (provider is null) return Error.Unprocessable("video_unavailable", "Video consults are not available right now.").ToProblem();
        if (provider != room.Provider)
            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE consult.booking SET video_provider = @provider WHERE id = @id", new { id, provider }, tx, cancellationToken: ct));

        if (provider == VideoProviders.BuiltIn)
        {
            await tx.CommitAsync(ct);
            var kbps = int.TryParse(integrations.Get(IntegrationCatalog.Video, "maxVideoKbps"), out var k) ? Math.Clamp(k, 150, 1500) : 500;
            return TypedResults.Ok(new VideoAccess(provider, null, null, closesAt,
                new BuiltInCall(role, VideoRelay.IceServers(integrations, me.Id, closesAt), kbps, VideoRelay.HasRelay(integrations))));
        }

        if (room.Name is null)
        {
            var (name, url) = await daily.EnsureRoomAsync($"consult-{id:N}", opensAt, closesAt, ct);
            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE consult.booking SET video_room_name = @name, video_room_url = @url WHERE id = @id", new { id, name, url }, tx, cancellationToken: ct));
            room = (provider, name, url);
        }
        await tx.CommitAsync(ct);

        var display = (await users.GetContactAsync(me.Id, ct))?.FullName ?? (role == "doctor" ? "Doctor" : "Patient");
        var token = await daily.TokenAsync(room.Name!, me.Id, display, isOwner: role == "doctor", closesAt, ct);
        return TypedResults.Ok(new VideoAccess(provider, room.Url!, token, closesAt));
    }

    private static ConsultDto WithJoin(ConsultDto d, ConsultationsOptions o) => d with { JoinOpensAt = d.StartsAt.AddMinutes(-o.JoinMinutesBefore) };

    internal static class Sql
    {
        public const string Dto = """
            SELECT b.id, b.doctor_id, d.full_name AS doctor_name, d.specialty, b.starts_at, b.ends_at, b.mode, b.status, b.fee_kobo,
                   b.reason, b.notes, b.expires_at, b.for_label
            FROM consult.booking b JOIN consult.doctor d ON d.id = b.doctor_id
            """;
    }
}
