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

namespace HealthMarket.Modules.Refills;

public sealed record RefillItem(Guid ProductId, int Qty);
public sealed record RefillAddress(string Line1, string? Landmark, double Lat, double Lng);
/// <param name="MaxPriceIncreasePercent">Charge automatically only if the price rose by at most this much since the last refill (default 10).</param>
public sealed record CreatePlan(Guid PharmacyId, Guid? PrescriptionId, RefillItem[] Items, short IntervalDays, DateOnly FirstRunOn,
                                Guid PaymentAuthorizationId, RefillAddress DeliveryAddress, int? MaxPriceIncreasePercent);
/// <param name="HoldReason">Set when a refill could not go ahead and needs the patient: prescription_invalid, price_increase,
/// payment_failed, payment_method_unavailable, out_of_stock, pharmacy_unavailable.</param>
public sealed record PlanDto(Guid Id, Guid PharmacyId, string PharmacyName, Guid? PrescriptionId, IReadOnlyList<PlanItem> Items, short IntervalDays,
                             DateOnly NextRunOn, string Status, string? HoldReason, long? LastSubtotalKobo, int MaxPriceIncreasePercent,
                             Guid PaymentAuthorizationId, string DeliveryLine, DateTimeOffset CreatedAt);
public sealed record PlanItem(Guid ProductId, string Name, int Qty);
public sealed record RunDto(DateOnly RunOn, string Status, short Attempts, Guid? OrderId, string? LastError, DateTimeOffset UpdatedAt);
public sealed record ChangePaymentMethod(Guid PaymentAuthorizationId);

internal sealed class CreatePlanValidator : AbstractValidator<CreatePlan>
{
    public CreatePlanValidator()
    {
        RuleFor(x => x.Items).NotEmpty().Must(i => i.Length <= 10);
        RuleForEach(x => x.Items).ChildRules(i => i.RuleFor(r => r.Qty).InclusiveBetween(1, 100));
        RuleFor(x => x.IntervalDays).InclusiveBetween((short)7, (short)180);
        RuleFor(x => x.FirstRunOn).GreaterThan(_ => DateOnly.FromDateTime(DateTime.UtcNow));
        RuleFor(x => x.DeliveryAddress.Line1).NotEmpty();
        RuleFor(x => x.DeliveryAddress.Lat).Latitude();
        RuleFor(x => x.DeliveryAddress.Lng).Longitude();
        RuleFor(x => x.MaxPriceIncreasePercent).InclusiveBetween(0, 100).When(x => x.MaxPriceIncreasePercent is not null);
    }
}

public sealed class RefillsModule : IModule
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string Name => "refills";

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<RefillOptions>(configuration.GetSection(RefillOptions.Section));
        services.AddHostedService<RefillScheduler>();
        services.AddScoped<IPersonalData, RefillsPersonalData>();
        services.AddSingleton<RefillCharger>();
        services.AddHostedService(sp => sp.GetRequiredService<RefillCharger>());
        services.AddScoped<IIntegrationEventHandler<OrderPaid>, CompleteRefillOnPayment>();
        services.AddValidatorsFromAssemblyContaining<RefillsModule>(includeInternalTypes: true);
    }

    public void MapEndpoints(IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/refill-plans").WithTags(Tags.Refills).RequireAuthorization(Policies.Customer).RequireRateLimiting(RateLimitPolicies.User);

        g.MapPost("/", Create).Validate<CreatePlan>()
            .WithSummary("Opt in to a recurring refill. Charged automatically only after validity, stock and price checks");
        g.MapGet("/", async (ICurrentUser me, IDbConnectionFactory db, IProductCatalogue catalogue, IPharmacyDirectory pharmacies, CancellationToken ct) =>
        {
            List<PlanRow> rows;
            await using (var conn = await db.OpenAsync(ct))
                rows = (await conn.QueryAsync<PlanRow>(new CommandDefinition("""
                    SELECT id, pharmacy_id, prescription_id, items::text AS items, interval_days, next_run_on, status, hold_reason,
                           last_subtotal_kobo, max_increase_bps, payment_authorization_id, delivery_address::text AS delivery_address, created_at
                    FROM refills.plan WHERE patient_id = @me AND status <> 'cancelled' ORDER BY next_run_on
                    """, new { me = me.Id }, cancellationToken: ct))).AsList();

            var items = rows.ToDictionary(r => r.Id, r => JsonSerializer.Deserialize<RefillItem[]>(r.Items, Json)!);
            var products = await catalogue.GetAsync(items.Values.SelectMany(i => i).Select(i => i.ProductId).Distinct().ToArray(), ct);
            var names = new Dictionary<Guid, string>();
            foreach (var pharmacyId in rows.Select(r => r.PharmacyId).Distinct())
                names[pharmacyId] = (await pharmacies.GetAsync(pharmacyId, ct))?.Name ?? "Pharmacy";

            return TypedResults.Ok(rows.Select(r => new PlanDto(r.Id, r.PharmacyId, names[r.PharmacyId], r.PrescriptionId,
                items[r.Id].Select(i => new PlanItem(i.ProductId, products.TryGetValue(i.ProductId, out var p) ? p.Name : "Unavailable product", i.Qty)).ToList(),
                r.IntervalDays, r.NextRunOn, r.Status, r.HoldReason, r.LastSubtotalKobo, r.MaxIncreaseBps / 100, r.PaymentAuthorizationId,
                JsonSerializer.Deserialize<RefillAddress>(r.DeliveryAddress, Json)!.Line1, r.CreatedAt)).ToList());
        });

        g.MapGet("/{id:guid}/runs", async (Guid id, ICurrentUser me, IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var rows = await conn.QueryAsync<RunDto>(new CommandDefinition("""
                SELECT r.run_on, r.status, r.attempts, r.order_id, r.last_error, r.updated_at
                FROM refills.run r JOIN refills.plan p ON p.id = r.plan_id
                WHERE r.plan_id = @id AND p.patient_id = @me ORDER BY r.run_on DESC LIMIT 24
                """, new { id, me = me.Id }, cancellationToken: ct));
            return TypedResults.Ok(rows.AsList());
        }).WithSummary("History of each scheduled refill: charged, retried, held");

        g.MapPut("/{id:guid}/payment-method", async (Guid id, ChangePaymentMethod req, ICurrentUser me, IRecurringCharges charges,
            IDbConnectionFactory db, CancellationToken ct) =>
        {
            if (!await charges.CanChargeAsync(req.PaymentAuthorizationId, me.Id, ct))
                return Error.Validation("payment_method_invalid", "Choose a saved card or bank mandate that can be charged again.").ToProblem();
            await using var conn = await db.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var n = await conn.ExecuteAsync(new CommandDefinition("""
                UPDATE refills.plan SET payment_authorization_id = @PaymentAuthorizationId, updated_at = now() WHERE id = @id AND patient_id = @me AND status <> 'cancelled'
                """, new { id, me = me.Id, req.PaymentAuthorizationId }, tx, cancellationToken: ct));
            if (n == 0) return Error.NotFound("plan_not_found", "Refill plan not found.").ToProblem();
            await ReleaseHoldAsync(conn, tx, id, ["payment_failed", "payment_method_unavailable"], ct);
            await tx.CommitAsync(ct);
            return (IResult)TypedResults.NoContent();
        }).WithSummary("Switch card; releases a payment hold so the refill is tried again");

        // pause | resume (also releases a hold; after a price hold it accepts the new price) | cancel | skip
        g.MapPost("/{id:guid}/{action}", async (Guid id, string action, ICurrentUser me, IDbConnectionFactory db,
            IOptions<HealthMarket.BuildingBlocks.DeploymentOptions> deployment, CancellationToken ct) =>
        {
            if (action == "resume")
            {
                var tz = deployment.Value.ResolveTimeZone().Id;
                await using var c = await db.OpenAsync(ct);
                await using var tx = await c.BeginTransactionAsync(ct);
                var resumed = await c.ExecuteAsync(new CommandDefinition("""
                    UPDATE refills.plan SET status = 'active', updated_at = now(),
                        next_run_on = greatest(next_run_on, (now() AT TIME ZONE @tz)::date)
                    WHERE id = @id AND patient_id = @me AND (status = 'paused' OR (status = 'active' AND hold_reason IS NOT NULL))
                    """, new { id, me = me.Id, tz }, tx, cancellationToken: ct));
                if (resumed == 0) return Error.Conflict("plan_state", "This plan is not paused or on hold.").ToProblem();
                await ReleaseHoldAsync(c, tx, id, null, ct);
                await tx.CommitAsync(ct);
                return TypedResults.NoContent();
            }

            var sql = action switch
            {
                "pause" => "UPDATE refills.plan SET status = 'paused', updated_at = now() WHERE id = @id AND patient_id = @me AND status = 'active'",
                "cancel" => "UPDATE refills.plan SET status = 'cancelled', updated_at = now() WHERE id = @id AND patient_id = @me AND status <> 'cancelled'",
                "skip" => """
                    UPDATE refills.plan SET next_run_on = next_run_on + interval_days, last_notified_for = NULL, updated_at = now()
                    WHERE id = @id AND patient_id = @me AND status = 'active'
                    """,
                _ => null
            };
            if (sql is null) return Error.NotFound("unknown_action", "Use pause, resume, cancel or skip.").ToProblem();
            if (action == "skip") sql = sql.Replace("updated_at = now()", "hold_reason = NULL, failed_attempts = 0, updated_at = now()");
            await using var conn = await db.OpenAsync(ct);
            var n = await conn.ExecuteAsync(new CommandDefinition(sql, new { id, me = me.Id }, cancellationToken: ct));
            return n == 0 ? Error.Conflict("plan_state", $"Cannot {action} this plan in its current state.").ToProblem() : (IResult)TypedResults.NoContent();
        });
    }

    private sealed record PlanRow(Guid Id, Guid PharmacyId, Guid? PrescriptionId, string Items, short IntervalDays, DateOnly NextRunOn,
                                  string Status, string? HoldReason, long? LastSubtotalKobo, int MaxIncreaseBps, Guid PaymentAuthorizationId,
                                  string DeliveryAddress, DateTimeOffset CreatedAt);

    /// <summary>
    /// Clears a hold (optionally only for the given reasons) and forgets the failed/held run for the
    /// current date so the charger tries again. After a price hold the new price becomes the baseline.
    /// </summary>
    private static Task ReleaseHoldAsync(System.Data.IDbConnection conn, System.Data.IDbTransaction tx, Guid planId, string[]? onlyReasons, CancellationToken ct) =>
        conn.ExecuteAsync(new CommandDefinition("""
            WITH released AS (
                UPDATE refills.plan
                SET last_subtotal_kobo = CASE WHEN hold_reason = 'price_increase' THEN NULL ELSE last_subtotal_kobo END,
                    hold_reason = NULL, failed_attempts = 0, updated_at = now()
                WHERE id = @planId AND hold_reason IS NOT NULL AND (@reasons::text[] IS NULL OR hold_reason = ANY(@reasons))
                RETURNING id, next_run_on)
            DELETE FROM refills.run r USING released
            WHERE r.plan_id = released.id AND r.run_on = released.next_run_on AND r.status IN ('failed', 'held')
            """, new { planId, reasons = onlyReasons }, tx, cancellationToken: ct));

    private static async Task<IResult> Create(CreatePlan req, ICurrentUser me, IProductCatalogue catalogue, IPrescriptionValidity rx,
        IPharmacyDirectory pharmacies, IRecurringCharges charges, IDbConnectionFactory db, CancellationToken ct)
    {
        var products = await catalogue.GetAsync(req.Items.Select(i => i.ProductId).ToArray(), ct);
        if (products.Count != req.Items.Length) return Error.Validation("product_unavailable", "One or more products are not in the catalogue.").ToProblem();
        if (await pharmacies.GetAsync(req.PharmacyId, ct) is not { Status: "active" })
            return Error.Validation("pharmacy_unavailable", "Choose an active pharmacy.").ToProblem();

        if (products.Values.Any(p => p.RxRequired))
        {
            if (req.PrescriptionId is null) return Error.Unprocessable("prescription_required", "Prescription-only medicine needs an approved prescription.").ToProblem();
            var check = await rx.CheckAsync(req.PrescriptionId.Value, me.Id, ct);
            if (!check.IsValid) return Error.Unprocessable("prescription_invalid", check.Problem!).ToProblem();
        }

        if (!await charges.CanChargeAsync(req.PaymentAuthorizationId, me.Id, ct)) return Error.Validation("payment_method_invalid", "Choose a saved card or bank mandate that can be charged again.").ToProblem();

        await using var conn = await db.OpenAsync(ct);
        var id = await conn.ExecuteScalarAsync<Guid>(new CommandDefinition("""
            INSERT INTO refills.plan (patient_id, prescription_id, pharmacy_id, items, interval_days, next_run_on, payment_authorization_id,
                                      delivery_address, max_increase_bps)
            VALUES (@me, @PrescriptionId, @PharmacyId, @items::jsonb, @IntervalDays, @FirstRunOn, @PaymentAuthorizationId, @address::jsonb, @bps)
            RETURNING id
            """, new
        {
            me = me.Id, bps = (req.MaxPriceIncreasePercent ?? 10) * 100, req.PrescriptionId, req.PharmacyId, req.IntervalDays, req.FirstRunOn, req.PaymentAuthorizationId,
            items = JsonSerializer.Serialize(req.Items, Json), address = JsonSerializer.Serialize(req.DeliveryAddress, Json)
        }, cancellationToken: ct));
        return TypedResults.Created($"/api/v1/refill-plans/{id}", new { id });
    }
}

/// <summary>T-3 days: checks the prescription is still valid and tells the patient what will happen (RefillDue). T-0 is <see cref="RefillCharger"/>.</summary>
internal sealed class RefillScheduler(
    IDbConnectionFactory db, IServiceScopeFactory scopes, IOutbox outbox, IOptions<WorkerOptions> workers,
    IOptions<HealthMarket.BuildingBlocks.DeploymentOptions> deployment, ILogger<RefillScheduler> log)
    : PeriodicWorker(log, workers)
{
    private sealed record DuePlan(Guid Id, Guid PatientId, Guid? PrescriptionId, DateOnly NextRunOn);

    protected override TimeSpan Interval => TimeSpan.FromMinutes(30);

    protected override async Task RunOnceAsync(CancellationToken ct)
    {
        var tz = deployment.Value.ResolveTimeZone().Id;
        await using var scope = scopes.CreateAsyncScope();
        var rx = scope.ServiceProvider.GetRequiredService<IPrescriptionValidity>();
        await using var conn = await db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        var due = (await conn.QueryAsync<DuePlan>(new CommandDefinition("""
            SELECT id, patient_id, prescription_id, next_run_on FROM refills.plan
            WHERE status = 'active' AND hold_reason IS NULL AND next_run_on <= (now() AT TIME ZONE @tz)::date + 3
              AND last_notified_for IS DISTINCT FROM next_run_on
            ORDER BY next_run_on LIMIT 200
            FOR UPDATE SKIP LOCKED
            """, new { tz }, transaction: tx, cancellationToken: ct))).AsList();

        foreach (var plan in due)
        {
            var check = plan.PrescriptionId is { } rxId ? await rx.CheckAsync(rxId, plan.PatientId, ct) : new PrescriptionCheck(true, null, int.MaxValue);
            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE refills.plan SET last_notified_for = next_run_on WHERE id = @Id", plan, tx, cancellationToken: ct));
            await outbox.EnqueueAsync(conn, tx, new RefillDue(plan.Id, plan.PatientId, plan.NextRunOn, check.IsValid, check.Problem), ct);
        }
        await tx.CommitAsync(ct);
    }
}
