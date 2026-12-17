using Dapper;
using FluentValidation;
using HealthMarket.BuildingBlocks.Auth;
using HealthMarket.BuildingBlocks.Storage;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.BuildingBlocks.Http;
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

namespace HealthMarket.Modules.Delivery;

public sealed record RiderStatus(bool Online, double Lat, double Lng);
public sealed record RiderPing(double Lat, double Lng, Guid? JobId);
public sealed record AvailableJob(Guid Id, Guid OrderId, double PickupLat, double PickupLng, double DropoffLat, double DropoffLng,
                                  long FeeKobo, double PickupKm, double TripKm, bool ColdChain)
{
    public string PharmacyName { get; init; } = "";
}

public sealed record RiderProfile(string Vehicle, string? Plate, bool ColdChain, string Status, bool IsOnline, DateTimeOffset? LastSeenAt);

/// <summary>A job this rider carries now, with what they need at the pharmacy and at the door.
/// Customer contact is only shown while the rider holds the job.</summary>
public sealed record ActiveJob(Guid Id, Guid OrderId, string Status, bool ColdChain, short HandoverAttempts, DateTimeOffset? AssignedAt,
                               DateTimeOffset? PickedUpAt, double PickupLat, double PickupLng, double DropoffLat, double DropoffLng,
                               string? DropoffLine, string? DropoffLandmark, double TripKm)
{
    public string PharmacyName { get; init; } = "";
    public string? PharmacyAddress { get; init; }
    public string? PharmacyPhone { get; init; }
    public string? CustomerName { get; init; }
    public string? CustomerPhone { get; init; }
}

/// <summary>A failed delivery this rider still has to take back.</summary>
public sealed record ReturnJob(Guid Id, Guid OrderId, Guid PharmacyId, DateTimeOffset FailedAt)
{
    public string PharmacyName { get; init; } = "";
    public string? PharmacyAddress { get; init; }
}

public sealed record DeliveredJob(Guid Id, Guid OrderId, Guid PharmacyId, DateTimeOffset DeliveredAt, double TripKm)
{
    public string PharmacyName { get; init; } = "";
}
public sealed record Handover(string Code);
/// <param name="Reason">customer_unreachable | customer_refused | wrong_address | other.</param>
public sealed record FailDelivery(string Reason, string? Note);

internal sealed class FailDeliveryValidator : AbstractValidator<FailDelivery>
{
    public FailDeliveryValidator()
    {
        RuleFor(x => x.Reason).Must(r => r is "customer_unreachable" or "customer_refused" or "wrong_address" or "other")
            .WithMessage("Choose why the delivery could not be completed.");
        RuleFor(x => x.Note).NotEmpty().MinimumLength(5).When(x => x.Reason is "wrong_address" or "other")
            .WithMessage("Add a short note for the customer and the team.");
        RuleFor(x => x.Note).MaximumLength(500);
    }
}
public sealed record RegisterRider(string Phone, string Vehicle, string? Plate, bool ColdChain);

/// <summary>The kinds of vehicle operations picks from when registering a rider.</summary>
public static class RiderVehicles
{
    public static readonly string[] All = ["Motorcycle", "Bicycle", "Tricycle", "Car", "Van"];
}
public sealed record RiderRow(Guid UserId, string? FullName, string? PhoneE164, string Vehicle, string? Plate, bool ColdChain, string Status,
                              bool IsOnline, DateTimeOffset? LastSeenAt, string? BankName, string? AccountLast4, string? AccountName, bool? BankNameMatches);

internal sealed class RegisterRiderValidator : AbstractValidator<RegisterRider>
{
    public RegisterRiderValidator(IOptions<HealthMarket.BuildingBlocks.DeploymentOptions> deployment)
    {
        RuleFor(x => x.Phone).MobilePhone(deployment.Value.AllowInternationalPhones);
        RuleFor(x => x.Vehicle).Must(v => RiderVehicles.All.Contains(v)).WithMessage($"Choose one of: {string.Join(", ", RiderVehicles.All)}.");
        RuleFor(x => x.Plate).MaximumLength(20);
    }
}

/// <summary>Customers follow their own order's rider live. Join(orderId) checks the order is theirs.</summary>
[Microsoft.AspNetCore.Authorization.Authorize]
internal sealed class TrackingHub(IDbConnectionFactory db) : Hub
{
    public static string Group(Guid orderId) => $"order:{orderId:N}";

    public async Task Join(Guid orderId)
    {
        var me = new PrincipalUser(Context.User!);
        await using var conn = await db.OpenAsync(Context.ConnectionAborted);
        var mine = await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT EXISTS (SELECT 1 FROM delivery.job WHERE order_id = @orderId AND customer_id = @me)", new { orderId, me = me.Id },
            cancellationToken: Context.ConnectionAborted));
        if (!mine) throw new HubException("Delivery not found.");
        await Groups.AddToGroupAsync(Context.ConnectionId, Group(orderId), Context.ConnectionAborted);
    }
}

public sealed record Tracking(Guid JobId, string Status, double PickupLat, double PickupLng, double DropoffLat, double DropoffLng,
                              double? RiderLat, double? RiderLng, DateTimeOffset? RiderSeenAt, DateTimeOffset? PickedUpAt, DateTimeOffset? DeliveredAt);

internal sealed class RiderStatusValidator : AbstractValidator<RiderStatus>
{
    public RiderStatusValidator() { RuleFor(x => x.Lat).Latitude(); RuleFor(x => x.Lng).Longitude(); }
}

internal sealed class RiderPingValidator : AbstractValidator<RiderPing>
{
    public RiderPingValidator() { RuleFor(x => x.Lat).Latitude(); RuleFor(x => x.Lng).Longitude(); }
}

public sealed class DeliveryModule : IModule
{
    /// <summary>A failed delivery (other than "wrong address") must be reported this close to the drop-off.</summary>
    public const int MaxFailReportDistanceM = 300;

    /// <summary>Riders see, and are alerted to, pending jobs whose pickup is this close.</summary>
    public const int JobRadiusM = 5000;

    /// <summary>At most this many riders are alerted to one job, nearest first.</summary>
    public const int MaxRidersAlerted = 20;

    public string Name => "delivery";

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<DeliveryPayOptions>().Bind(configuration.GetSection(DeliveryPayOptions.Section))
            .Validate(o => o.RiderSharePercent is >= 0 and <= 100 && o.FailedTripSharePercent is >= 0 and <= 100, "Delivery:Pay shares must be between 0 and 100.")
            .ValidateOnStart();
        services.AddScoped<IDeliveryQuotes, DeliveryQuotes>();
        services.AddScoped<IIntegrationEventHandler<OrderReadyForPickup>, CreateDeliveryJob>();
        services.AddScoped<IIntegrationEventHandler<DeliveryReturned>, MarkJobReturned>();
        services.AddScoped<IIntegrationEventHandler<RiderPayoutResolved>, ApplyRiderPayoutResolution>();
        services.AddHostedService<RiderPayoutVerifier>();
        services.AddScoped<IPersonalData, RiderBankPersonalData>();
        services.AddValidatorsFromAssemblyContaining<DeliveryModule>(includeInternalTypes: true);
    }

    public void MapEndpoints(IEndpointRouteBuilder api)
    {
        api.MapGet("/deliveries/by-order/{orderId:guid}", Track).WithTags(Tags.Delivery).RequireAuthorization(Policies.Customer)
            .WithSummary("Live delivery status and the rider's last known position (live updates: join /hubs/tracking with the order id)");

        api.MapHub<TrackingHub>("/hubs/tracking");
        MapAdmin(api);
        RiderPayEndpoints.MapFinanceSide(api);
        RiderBankEndpoints.Map(api);

        // A registered rider sends their identity, driving licence and vehicle papers; operations reviews them.
        api.MapApplicantDocuments(ApplicantDocumentKinds.Rider, "/rider/profile", async (me, http, db, ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            return await conn.ExecuteScalarAsync<Guid?>(new CommandDefinition("SELECT user_id FROM delivery.rider WHERE user_id = @me", new { me = me.Id }, cancellationToken: ct));
        });

        var rider = api.MapGroup("/rider").WithTags(Tags.Delivery).RequireAuthorization(Policies.Rider).RequireRateLimiting(RateLimitPolicies.User);

        rider.MapPost("/status", async (RiderStatus req, ICurrentUser me, IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var n = await conn.ExecuteAsync(new CommandDefinition("""
                UPDATE delivery.rider SET is_online = @Online, last_location = ST_SetSRID(ST_MakePoint(@Lng, @Lat), 4326)::geography, last_seen_at = now()
                WHERE user_id = @me AND status = 'active'
                """, new { req.Online, req.Lat, req.Lng, me = me.Id }, cancellationToken: ct));
            return n == 0 ? Error.NotFound("rider_not_registered", "Your rider profile is not set up or is suspended.").ToProblem() : (IResult)TypedResults.NoContent();
        }).Validate<RiderStatus>();

        rider.MapPost("/location", async (RiderPing req, ICurrentUser me, IDbConnectionFactory db, IHubContext<TrackingHub> hub, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            // Only a job this rider is currently carrying is tagged and broadcast to its customer.
            var orderId = await conn.ExecuteScalarAsync<Guid?>(new CommandDefinition("""
                UPDATE delivery.rider SET last_location = ST_SetSRID(ST_MakePoint(@Lng, @Lat), 4326)::geography, last_seen_at = now()
                WHERE user_id = @me AND status = 'active';
                INSERT INTO delivery.rider_ping (rider_id, job_id, location)
                VALUES (@me, (SELECT id FROM delivery.job WHERE id = @JobId AND rider_id = @me AND status IN ('assigned', 'picked_up')),
                        ST_SetSRID(ST_MakePoint(@Lng, @Lat), 4326)::geography);
                SELECT order_id FROM delivery.job WHERE id = @JobId AND rider_id = @me AND status IN ('assigned', 'picked_up');
                """, new { req.Lat, req.Lng, req.JobId, me = me.Id }, cancellationToken: ct));
            if (orderId is { } o)
                await hub.Clients.Group(TrackingHub.Group(o)).SendAsync("location", new { orderId = o, lat = req.Lat, lng = req.Lng, at = DateTimeOffset.UtcNow }, ct);
            return TypedResults.NoContent();
        }).Validate<RiderPing>().WithSummary("Send every 5-10 s while online; customers following the order get it live");

        RiderPayEndpoints.MapRiderSide(rider);

        rider.MapGet("/me", async Task<Results<Ok<RiderProfile>, NotFound>> (ICurrentUser me, IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var p = await conn.QuerySingleOrDefaultAsync<RiderProfile>(new CommandDefinition(
                "SELECT vehicle, plate, cold_chain, status, is_online, last_seen_at FROM delivery.rider WHERE user_id = @me",
                new { me = me.Id }, cancellationToken: ct));
            return p is null ? TypedResults.NotFound() : TypedResults.Ok(p);
        });

        rider.MapGet("/jobs/active", async (ICurrentUser me, IDbConnectionFactory db, IPharmacyDirectory pharmacies, IUserDirectory users,
            CancellationToken ct) =>
        {
            List<(ActiveJob Job, Guid PharmacyId, Guid CustomerId)> rows;
            await using (var conn = await db.OpenAsync(ct))
                rows = (await conn.QueryAsync<ActiveJob, Guid, Guid, (ActiveJob, Guid, Guid)>(new CommandDefinition("""
                    SELECT j.id, j.order_id, j.status, j.cold_chain, j.handover_attempts, j.assigned_at, j.picked_up_at,
                           ST_Y(j.pickup::geometry) AS pickup_lat, ST_X(j.pickup::geometry) AS pickup_lng,
                           ST_Y(j.dropoff::geometry) AS dropoff_lat, ST_X(j.dropoff::geometry) AS dropoff_lng,
                           j.dropoff_line, j.dropoff_landmark,
                           round((ST_Distance(j.pickup, j.dropoff) / 1000)::numeric, 1)::float8 AS trip_km,
                           j.pharmacy_id, j.customer_id
                    FROM delivery.job j
                    WHERE j.rider_id = @me AND j.status IN ('assigned', 'picked_up')
                    ORDER BY j.assigned_at
                    """, new { me = me.Id }, cancellationToken: ct), (job, p, c) => (job, p, c), splitOn: "pharmacy_id,customer_id")).AsList();

            var result = new List<ActiveJob>(rows.Count);
            foreach (var (job, pharmacyId, customerId) in rows)
            {
                var pharmacy = await pharmacies.GetAsync(pharmacyId, ct);
                var customer = await users.GetContactAsync(customerId, ct);
                result.Add(job with
                {
                    PharmacyName = pharmacy?.Name ?? "Pharmacy", PharmacyAddress = pharmacy?.AddressLine, PharmacyPhone = pharmacy?.PhoneE164,
                    CustomerName = customer?.FullName?.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(),
                    CustomerPhone = customer?.PhoneE164
                });
            }
            return TypedResults.Ok(result);
        }).WithSummary("Jobs you are carrying: where to collect, where to deliver, and who to call");

        rider.MapGet("/jobs/returning", async (ICurrentUser me, IDbConnectionFactory db, IPharmacyDirectory pharmacies, CancellationToken ct) =>
        {
            List<ReturnJob> rows;
            await using (var conn = await db.OpenAsync(ct))
                rows = (await conn.QueryAsync<ReturnJob>(new CommandDefinition("""
                    SELECT id, order_id, pharmacy_id, failed_at FROM delivery.job
                    WHERE rider_id = @me AND status = 'failed' AND returned_at IS NULL
                    ORDER BY failed_at
                    """, new { me = me.Id }, cancellationToken: ct))).AsList();
            var result = new List<ReturnJob>(rows.Count);
            foreach (var r in rows)
            {
                var p = await pharmacies.GetAsync(r.PharmacyId, ct);
                result.Add(r with { PharmacyName = p?.Name ?? "Pharmacy", PharmacyAddress = p?.AddressLine });
            }
            return TypedResults.Ok(result);
        }).WithSummary("Failed deliveries to take back; each clears when the pharmacy confirms it received the package");

        rider.MapGet("/jobs/history", async (int? limit, ICurrentUser me, IDbConnectionFactory db, IPharmacyDirectory pharmacies, CancellationToken ct) =>
        {
            List<DeliveredJob> rows;
            await using (var conn = await db.OpenAsync(ct))
                rows = (await conn.QueryAsync<DeliveredJob>(new CommandDefinition("""
                    SELECT j.id, j.order_id, j.pharmacy_id, j.delivered_at,
                           round((ST_Distance(j.pickup, j.dropoff) / 1000)::numeric, 1)::float8 AS trip_km
                    FROM delivery.job j
                    WHERE j.rider_id = @me AND j.status = 'delivered'
                    ORDER BY j.delivered_at DESC
                    LIMIT @limit
                    """, new { me = me.Id, limit = Math.Clamp(limit ?? 50, 1, 200) }, cancellationToken: ct))).AsList();
            var names = new Dictionary<Guid, string>();
            foreach (var id in rows.Select(r => r.PharmacyId).Distinct())
                names[id] = (await pharmacies.GetAsync(id, ct))?.Name ?? "Pharmacy";
            return TypedResults.Ok(rows.Select(r => r with { PharmacyName = names[r.PharmacyId] }).ToList());
        }).WithSummary("Your completed deliveries, newest first");

        rider.MapGet("/jobs/available", async (ICurrentUser me, IDbConnectionFactory db, IPharmacyDirectory pharmacies, IOptions<DeliveryPayOptions> pay, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var rows = (await conn.QueryAsync<AvailableJob, Guid, (AvailableJob Job, Guid PharmacyId)>(new CommandDefinition("""
                SELECT j.id, j.order_id, ST_Y(j.pickup::geometry) AS pickup_lat, ST_X(j.pickup::geometry) AS pickup_lng,
                       ST_Y(j.dropoff::geometry) AS dropoff_lat, ST_X(j.dropoff::geometry) AS dropoff_lng,
                       (j.fee_kobo * @share / 100) AS fee_kobo,
                       round((ST_Distance(j.pickup, r.last_location) / 1000)::numeric, 1)::float8 AS pickup_km,
                       round((ST_Distance(j.pickup, j.dropoff) / 1000)::numeric, 1)::float8 AS trip_km, j.cold_chain,
                       j.pharmacy_id
                FROM delivery.rider r
                JOIN delivery.job j ON j.status = 'pending' AND ST_DWithin(j.pickup, r.last_location, @radius)
                                    AND (NOT j.cold_chain OR r.cold_chain)
                WHERE r.user_id = @me AND r.is_online AND r.status = 'active'
                ORDER BY j.pickup <-> r.last_location
                LIMIT 10
                """, new { me = me.Id, radius = JobRadiusM, share = pay.Value.RiderSharePercent }, cancellationToken: ct), (job, pharmacyId) => (job, pharmacyId), splitOn: "pharmacy_id")).AsList();
            var names = new Dictionary<Guid, string>();
            foreach (var id in rows.Select(r => r.PharmacyId).Distinct())
                names[id] = (await pharmacies.GetAsync(id, ct))?.Name ?? "Pharmacy";
            return TypedResults.Ok(rows.Select(r => r.Job with { PharmacyName = names[r.PharmacyId] }).ToList());
        }).WithSummary("Pending jobs within 5 km of the rider, nearest first. feeKobo is what the rider earns, not what the customer paid");

        rider.MapPost("/jobs/{id:guid}/accept", async (Guid id, ICurrentUser me, IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            // First rider to accept wins; the status check makes the claim atomic.
            var n = await conn.ExecuteAsync(new CommandDefinition("""
                UPDATE delivery.job SET status = 'assigned', rider_id = @me, assigned_at = now()
                WHERE id = @id AND status = 'pending'
                """, new { id, me = me.Id }, cancellationToken: ct));
            return n == 0 ? Error.Conflict("job_taken", "Another rider took this job.").ToProblem() : (IResult)TypedResults.NoContent();
        });

        rider.MapPost("/jobs/{id:guid}/pickup", async (Guid id, ICurrentUser me, IDbConnectionFactory db, IOutbox outbox, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var orderId = await conn.ExecuteScalarAsync<Guid?>(new CommandDefinition("""
                UPDATE delivery.job SET status = 'picked_up', picked_up_at = now()
                WHERE id = @id AND rider_id = @me AND status = 'assigned' RETURNING order_id
                """, new { id, me = me.Id }, tx, cancellationToken: ct));
            if (orderId is null) return Error.Conflict("not_assigned", "This job is not assigned to you or was already picked up.").ToProblem();
            await outbox.EnqueueAsync(conn, tx, new OrderPickedUp(orderId.Value, me.Id), ct);
            await tx.CommitAsync(ct);
            return (IResult)TypedResults.NoContent();
        });

        rider.MapPost("/jobs/{id:guid}/fail", async (Guid id, FailDelivery req, ICurrentUser me, IDbConnectionFactory db, IOutbox outbox, IOptions<DeliveryPayOptions> pay, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var job = await conn.QuerySingleOrDefaultAsync<(Guid OrderId, int? DistanceM, bool Fresh, long FeeKobo)>(new CommandDefinition("""
                SELECT j.order_id,
                       round(ST_Distance(r.last_location, j.dropoff))::int AS distance_m,
                       coalesce(r.last_seen_at > now() - interval '10 minutes', false) AS fresh,
                       j.fee_kobo
                FROM delivery.job j JOIN delivery.rider r ON r.user_id = j.rider_id
                WHERE j.id = @id AND j.rider_id = @me AND j.status = 'picked_up' FOR UPDATE OF j
                """, new { id, me = me.Id }, tx, cancellationToken: ct));
            if (job == default) return Error.Conflict("not_picked_up", "Only a job you have collected can be reported as not delivered.").ToProblem();

            // Wrong-address reports are exempt: the rider may not be able to find the place at all.
            if (req.Reason != "wrong_address")
            {
                if (!job.Fresh || job.DistanceM is null)
                    return Error.Unprocessable("location_unknown", "We do not have your current location. Go online with location on, then report from the address.").ToProblem();
                if (job.DistanceM > MaxFailReportDistanceM)
                    return Error.Unprocessable("too_far", $"You are about {job.DistanceM} m from the address. Report from the door (within {MaxFailReportDistanceM} m), or choose 'wrong address'.").ToProblem();
            }

            await conn.ExecuteAsync(new CommandDefinition("""
                UPDATE delivery.job SET status = 'failed', failed_reason = @Reason, failed_note = @Note, failed_at = now(), failed_distance_m = @dist
                WHERE id = @id
                """, new { id, req.Reason, req.Note, dist = job.DistanceM }, tx, cancellationToken: ct));
            await outbox.EnqueueAsync(conn, tx, new DeliveryFailed(job.OrderId, me.Id, req.Reason, req.Note), ct);
            await RiderEarnings.CreditAsync(conn, tx, outbox, me.Id, id, "failed_trip", DeliveryPayOptions.Share(job.FeeKobo, pay.Value.FailedTripSharePercent), ct);
            await tx.CommitAsync(ct);
            return (IResult)TypedResults.NoContent();
        }).Validate<FailDelivery>().WithSummary("Could not hand it over: take it back to the pharmacy; the customer is asked to retry or cancel");

        rider.MapPost("/jobs/{id:guid}/deliver", async (Guid id, Handover req, ICurrentUser me, IDbConnectionFactory db, IOutbox outbox, IOptions<DeliveryPayOptions> pay, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var job = await conn.QuerySingleOrDefaultAsync<(Guid OrderId, string Code, short Attempts, long FeeKobo)>(new CommandDefinition("""
                SELECT order_id, handover_code, handover_attempts, fee_kobo FROM delivery.job
                WHERE id = @id AND rider_id = @me AND status = 'picked_up' FOR UPDATE
                """, new { id, me = me.Id }, tx, cancellationToken: ct));
            if (job == default) return Error.Conflict("not_picked_up", "Pick up the order before completing delivery.").ToProblem();
            if (job.Attempts >= 5) return Error.Forbidden("handover_locked", "Too many wrong codes. Call support to complete this delivery.").ToProblem();

            if (!string.Equals(job.Code, req.Code, StringComparison.Ordinal))
            {
                await conn.ExecuteAsync(new CommandDefinition(
                    "UPDATE delivery.job SET handover_attempts = handover_attempts + 1 WHERE id = @id", new { id }, tx, cancellationToken: ct));
                await tx.CommitAsync(ct);
                return Error.Validation("handover_code_wrong", "That code does not match. Ask the customer to read it from the app.").ToProblem();
            }

            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE delivery.job SET status = 'delivered', delivered_at = now() WHERE id = @id", new { id }, tx, cancellationToken: ct));
            await outbox.EnqueueAsync(conn, tx, new OrderDelivered(job.OrderId, me.Id), ct);
            await RiderEarnings.CreditAsync(conn, tx, outbox, me.Id, id, "delivery", DeliveryPayOptions.Share(job.FeeKobo, pay.Value.RiderSharePercent), ct);
            await tx.CommitAsync(ct);
            return (IResult)TypedResults.NoContent();
        }).WithSummary("Complete with the 4-digit code the customer reads out at the door");
    }

    private static void MapAdmin(IEndpointRouteBuilder api)
    {
        var admin = api.MapGroup("/admin/riders").WithTags(Tags.Admin).RequireAuthorization(Policies.Admin);
        admin.MapGet("/", async (IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var rows = await conn.QueryAsync<RiderRow>(new CommandDefinition("""
                SELECT r.user_id, u.full_name, u.phone_e164, r.vehicle, r.plate, r.cold_chain, r.status, r.is_online, r.last_seen_at,
                       b.bank_name, b.account_last4, b.account_name, (b.name_matches OR b.name_accepted_at IS NOT NULL) AS bank_name_matches
                FROM delivery.rider r LEFT JOIN identity.app_user u ON u.id = r.user_id LEFT JOIN delivery.rider_bank b ON b.rider_id = r.user_id ORDER BY r.created_at
                """, cancellationToken: ct));
            return Results.Ok(rows.AsList());
        });
        admin.MapPost("/", async (RegisterRider req, ICurrentUser me, IUserDirectory users, IRoleGrants grants, IDbConnectionFactory db, CancellationToken ct) =>
        {
            var userId = await users.EnsureUserByPhoneAsync(req.Phone, ct);
            await using var conn = await db.OpenAsync(ct);
            await conn.ExecuteAsync(new CommandDefinition("""
                INSERT INTO delivery.rider (user_id, vehicle, plate, cold_chain) VALUES (@userId, @Vehicle, @Plate, @ColdChain)
                ON CONFLICT (user_id) DO UPDATE SET vehicle = EXCLUDED.vehicle, plate = EXCLUDED.plate, cold_chain = EXCLUDED.cold_chain, status = 'active'
                """, new { userId, req.Vehicle, req.Plate, req.ColdChain }, cancellationToken: ct));
            await grants.GrantAsync(userId, Roles.Rider, null, null, me.Id, ct);
            return Results.Created($"/api/v1/admin/riders/{userId}", new { userId });
        }).Validate<RegisterRider>().WithSummary("Register a vetted rider by phone; they sign in with OTP and go online");
        admin.MapPost("/{userId:guid}/suspend", async (Guid userId, IRoleGrants grants, IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var n = await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE delivery.rider SET status = 'suspended', is_online = false WHERE user_id = @userId", new { userId }, cancellationToken: ct));
            if (n == 0) return Results.NotFound();
            await grants.RevokeAsync(userId, Roles.Rider, null, null, ct);
            return Results.NoContent();
        });
    }

    private static async Task<Results<Ok<Tracking>, NotFound>> Track(Guid orderId, ICurrentUser me, IDbConnectionFactory db, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var t = await conn.QuerySingleOrDefaultAsync<Tracking>(new CommandDefinition("""
            SELECT j.id AS job_id, j.status,
                   ST_Y(j.pickup::geometry) AS pickup_lat, ST_X(j.pickup::geometry) AS pickup_lng,
                   ST_Y(j.dropoff::geometry) AS dropoff_lat, ST_X(j.dropoff::geometry) AS dropoff_lng,
                   CASE WHEN j.status IN ('assigned', 'picked_up') THEN ST_Y(r.last_location::geometry) END AS rider_lat,
                   CASE WHEN j.status IN ('assigned', 'picked_up') THEN ST_X(r.last_location::geometry) END AS rider_lng,
                   r.last_seen_at AS rider_seen_at, j.picked_up_at, j.delivered_at
            FROM delivery.job j LEFT JOIN delivery.rider r ON r.user_id = j.rider_id
            WHERE j.order_id = @orderId AND j.customer_id = @me
            """, new { orderId, me = me.Id }, cancellationToken: ct));
        return t is null ? TypedResults.NotFound() : TypedResults.Ok(t);
    }
}

internal sealed class DeliveryQuotes(IPharmacyDirectory pharmacies, IDbConnectionFactory db) : IDeliveryQuotes
{
    public async Task<DeliveryQuote?> QuoteAsync(Guid pharmacyId, double lat, double lng, CancellationToken ct)
    {
        var pharmacy = await pharmacies.GetAsync(pharmacyId, ct);
        if (pharmacy is not { Status: "active" }) return null;

        // Straight-line distance x 1.3 approximates Abuja road distance. Swap for a routing API when budget allows.
        var km = Math.Round(Geo.HaversineKm(pharmacy.Lat, pharmacy.Lng, lat, lng) * 1.3, 1);
        await using var conn = await db.OpenAsync(ct);
        var band = await conn.QueryFirstOrDefaultAsync<(long FeeKobo, int EtaMinutes)>(new CommandDefinition("""
            SELECT fee_kobo, eta_minutes FROM delivery.fee_band
            WHERE region_id = @RegionId AND max_km >= @km ORDER BY max_km LIMIT 1
            """, new { pharmacy.RegionId, km }, cancellationToken: ct));
        return band == default ? null : new DeliveryQuote(band.FeeKobo, band.EtaMinutes, km);
    }
}

internal sealed class MarkJobReturned(IDbConnectionFactory db) : IIntegrationEventHandler<DeliveryReturned>
{
    public async Task HandleAsync(DeliveryReturned e, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE delivery.job SET returned_at = now() WHERE order_id = @OrderId AND status = 'failed' AND returned_at IS NULL", e, cancellationToken: ct));
    }
}

internal sealed class CreateDeliveryJob(IPharmacyDirectory pharmacies, IDbConnectionFactory db, IOutbox outbox) : IIntegrationEventHandler<OrderReadyForPickup>
{
    public async Task HandleAsync(OrderReadyForPickup e, CancellationToken ct)
    {
        var pharmacy = await pharmacies.GetAsync(e.PharmacyId, ct) ?? throw new InvalidOperationException($"Pharmacy {e.PharmacyId} not found.");
        await using var conn = await db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        // No row back when the job exists and was not failed: a redelivered event, nothing new to offer.
        var jobId = await conn.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition("""
            INSERT INTO delivery.job (order_id, pharmacy_id, customer_id, pickup, dropoff, fee_kobo, cold_chain, handover_code,
                                      dropoff_line, dropoff_landmark)
            VALUES (@OrderId, @PharmacyId, @CustomerId,
                    ST_SetSRID(ST_MakePoint(@plng, @plat), 4326)::geography,
                    ST_SetSRID(ST_MakePoint(@DropoffLng, @DropoffLat), 4326)::geography,
                    @DeliveryFeeKobo, @ColdChain, @HandoverCode, @DropoffLine, @DropoffLandmark)
            ON CONFLICT (order_id) DO UPDATE                 -- sent again after a failed delivery: back to the riders
                SET status = 'pending', rider_id = NULL, assigned_at = NULL, picked_up_at = NULL, handover_attempts = 0, returned_at = NULL,
                    dropoff = EXCLUDED.dropoff, dropoff_line = EXCLUDED.dropoff_line, dropoff_landmark = EXCLUDED.dropoff_landmark,
                    cold_chain = EXCLUDED.cold_chain, handover_code = EXCLUDED.handover_code
                WHERE delivery.job.status = 'failed'
            RETURNING id
            """, new { e.OrderId, e.PharmacyId, e.CustomerId, plat = pharmacy.Lat, plng = pharmacy.Lng, e.DropoffLat, e.DropoffLng,
                       e.DeliveryFeeKobo, e.ColdChain, e.HandoverCode, e.DropoffLine, e.DropoffLandmark }, tx, cancellationToken: ct));
        if (jobId is null) return;

        // The same rule as GET /rider/jobs, plus a recent position and no job in hand.
        var riders = (await conn.QueryAsync<RiderOffer>(new CommandDefinition("""
            SELECT r.user_id AS rider_id, round((ST_Distance(j.pickup, r.last_location) / 1000)::numeric, 1)::float8 AS pickup_km
            FROM delivery.job j
            JOIN delivery.rider r ON ST_DWithin(j.pickup, r.last_location, @radius) AND (NOT j.cold_chain OR r.cold_chain)
            WHERE j.id = @jobId AND r.is_online AND r.status = 'active' AND r.last_seen_at > now() - interval '10 minutes'
              AND NOT EXISTS (SELECT 1 FROM delivery.job busy WHERE busy.rider_id = r.user_id AND busy.status IN ('assigned', 'picked_up'))
            ORDER BY j.pickup <-> r.last_location
            LIMIT @max
            """, new { jobId, radius = DeliveryModule.JobRadiusM, max = DeliveryModule.MaxRidersAlerted }, tx, cancellationToken: ct))).AsList();
        if (riders.Count > 0)
            await outbox.EnqueueAsync(conn, tx, new DeliveryJobOffered(jobId.Value, e.OrderId, pharmacy.Name, e.ColdChain, riders), ct);
        await tx.CommitAsync(ct);
    }
}
