using Dapper;
using FluentValidation;
using HealthMarket.BuildingBlocks;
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
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HealthMarket.Modules.Orders.Endpoints;

public sealed record DisputeOrder(string Reason);
public sealed record RateOrder(short Stars, string? Comment);
public sealed record ResolveDispute(string Outcome, string Note);
public sealed record DisputeRow(Guid OrderId, Guid CustomerId, Guid PharmacyId, long TotalKobo, string Reason, DateTimeOffset CreatedAt, string PharmacyName);

internal sealed class DisputeValidator : AbstractValidator<DisputeOrder>
{
    public DisputeValidator() => RuleFor(x => x.Reason).NotEmpty().MinimumLength(5).MaximumLength(2000);
}

internal sealed class RateValidator : AbstractValidator<RateOrder>
{
    public RateValidator()
    {
        RuleFor(x => x.Stars).InclusiveBetween((short)1, (short)5);
        RuleFor(x => x.Comment).MaximumLength(1000);
    }
}

internal sealed class ResolveValidator : AbstractValidator<ResolveDispute>
{
    public ResolveValidator()
    {
        RuleFor(x => x.Outcome).Must(o => o is "completed" or "refunded").WithMessage("Outcome must be completed or refunded.");
        RuleFor(x => x.Note).NotEmpty().MaximumLength(2000);
    }
}

/// <summary>What happens after the rider hands over: confirm, dispute, rate; admin resolves disputes.</summary>
internal static class AfterDeliveryEndpoints
{
    public static void MapAfterDeliveryEndpoints(this IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/orders/{id:guid}").WithTags(Tags.Orders).RequireAuthorization(Policies.Customer).RequireRateLimiting(RateLimitPolicies.User);

        g.MapPost("/confirm-received", async (Guid id, ICurrentUser me, IDbConnectionFactory db, OrderTransitions transitions, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var result = await transitions.ApplyAsync(conn, tx, id, OrderStatus.Completed, me.Id, "Customer confirmed receipt",
                o => o.CustomerId == me.Id ? null : Error.NotFound("order_not_found", "Order not found."), ct);
            if (!result.IsSuccess) return result.Error!.ToProblem();
            await tx.CommitAsync(ct);
            return Results.NoContent();
        });

        g.MapPost("/dispute", async (Guid id, DisputeOrder req, ICurrentUser me, IDbConnectionFactory db, OrderTransitions transitions, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var result = await transitions.ApplyAsync(conn, tx, id, OrderStatus.Disputed, me.Id, req.Reason,
                o => o.CustomerId == me.Id ? null : Error.NotFound("order_not_found", "Order not found."), ct);
            if (!result.IsSuccess) return result.Error!.ToProblem();
            await conn.ExecuteAsync(new CommandDefinition(
                "INSERT INTO orders.dispute (order_id, reason) VALUES (@id, @Reason) ON CONFLICT (order_id) DO NOTHING",
                new { id, req.Reason }, tx, cancellationToken: ct));
            await tx.CommitAsync(ct);
            return Results.NoContent();
        }).Validate<DisputeOrder>().WithSummary("Report a problem with a delivered order (wrong item, damaged, missing)");

        g.MapPost("/rating", async (Guid id, RateOrder req, ICurrentUser me, IDbConnectionFactory db, IOutbox outbox, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var pharmacyId = await conn.ExecuteScalarAsync<Guid?>(new CommandDefinition("""
                INSERT INTO orders.rating (order_id, customer_id, pharmacy_id, stars, comment)
                SELECT o.id, o.customer_id, o.pharmacy_id, @Stars, @Comment
                FROM orders.customer_order o WHERE o.id = @id AND o.customer_id = @me AND o.status = 'completed'
                ON CONFLICT (order_id) DO NOTHING
                RETURNING pharmacy_id
                """, new { id, me = me.Id, req.Stars, req.Comment }, tx, cancellationToken: ct));
            if (pharmacyId is null)
                return Error.Conflict("cannot_rate", "You can rate a completed order once.").ToProblem();
            await outbox.EnqueueAsync(conn, tx, new OrderRated(id, pharmacyId.Value, req.Stars), ct);
            await tx.CommitAsync(ct);
            return Results.NoContent();
        }).Validate<RateOrder>();

        var admin = api.MapGroup("/admin").WithTags(Tags.Admin).RequireAuthorization(Policies.Admin);

        admin.MapGet("/disputes", async (IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var rows = await conn.QueryAsync<DisputeRow>(new CommandDefinition("""
                SELECT d.order_id, o.customer_id, o.pharmacy_id, o.total_kobo, d.reason, d.created_at, ph.name AS pharmacy_name
                FROM orders.dispute d JOIN orders.customer_order o ON o.id = d.order_id JOIN pharmacy.pharmacy ph ON ph.id = o.pharmacy_id
                WHERE d.resolution IS NULL ORDER BY d.created_at LIMIT 200
                """, cancellationToken: ct));
            return TypedResults.Ok(rows.AsList());
        }).WithSummary("Open disputes, oldest first");

        admin.MapPost("/orders/{id:guid}/resolve-dispute", async (Guid id, ResolveDispute req, ICurrentUser me, IDbConnectionFactory db,
            OrderTransitions transitions, IAuditLog audit, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var to = req.Outcome == "refunded" ? OrderStatus.Refunded : OrderStatus.Completed;
            var result = await transitions.ApplyAsync(conn, tx, id, to, me.Id, req.Note,
                o => o.Status == OrderStatus.Disputed ? null : Error.Conflict("not_disputed", "This order is not in dispute."), ct);
            if (!result.IsSuccess) return result.Error!.ToProblem();
            await conn.ExecuteAsync(new CommandDefinition("""
                UPDATE orders.dispute SET resolution = @Outcome, resolved_by = @admin, resolved_at = now(), note = @Note WHERE order_id = @id
                """, new { id, req.Outcome, req.Note, admin = me.Id }, tx, cancellationToken: ct));
            await audit.WriteAsync(conn, tx, new AuditEntry(me.Id, $"order.dispute.{req.Outcome}", "order", id.ToString(), After: req), ct);
            await tx.CommitAsync(ct);
            return Results.NoContent();
        }).Validate<ResolveDispute>().WithSummary("refunded = full refund to the customer through the payment provider");
    }
}

/// <summary>Delivered orders nobody disputed within 48 hours are completed (pharmacy share becomes final).</summary>
internal sealed class AutoCompleteDelivered(IDbConnectionFactory db, IServiceScopeFactory scopes, IOptions<WorkerOptions> workers,
    ILogger<AutoCompleteDelivered> log) : PeriodicWorker(log, workers)
{
    protected override TimeSpan Interval => TimeSpan.FromMinutes(30);

    protected override async Task RunOnceAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var transitions = scope.ServiceProvider.GetRequiredService<OrderTransitions>();
        await using var conn = await db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var due = (await conn.QueryAsync<Guid>(new CommandDefinition("""
            SELECT id FROM orders.customer_order
            WHERE status = 'delivered' AND updated_at < now() - interval '48 hours'
            ORDER BY updated_at LIMIT 500 FOR UPDATE SKIP LOCKED
            """, transaction: tx, cancellationToken: ct))).AsList();
        foreach (var id in due)
            await transitions.ApplyAsync(conn, tx, id, OrderStatus.Completed, null, "No dispute within 48 hours", null, ct);
        await tx.CommitAsync(ct);
    }
}
