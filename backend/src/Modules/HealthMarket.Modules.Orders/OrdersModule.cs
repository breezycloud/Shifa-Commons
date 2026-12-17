using Dapper;
using FluentValidation;
using HealthMarket.BuildingBlocks;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.BuildingBlocks.Messaging;
using HealthMarket.BuildingBlocks.Modules;
using HealthMarket.BuildingBlocks.Results;
using HealthMarket.Contracts;
using HealthMarket.Modules.Orders.Endpoints;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HealthMarket.Modules.Orders;

public sealed class OrdersModule : IModule
{
    public string Name => "orders";

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<OrdersOptions>(configuration.GetSection(OrdersOptions.Section));
        services.AddScoped<OrderTransitions>();
        services.AddScoped<IOrderPayments, OrderPayments>();
        services.AddScoped<IOrderPlacement, OrderPlacement>();
        services.AddScoped<IPayableSource, OrderPayableSource>();
        services.AddScoped<IPersonalData, OrdersPersonalData>();
        services.AddScoped<IIntegrationEventHandler<OrderPaid>, MarkOrderPlaced>();
        services.AddScoped<IIntegrationEventHandler<OrderPickedUp>, MarkOutForDelivery>();
        services.AddScoped<IIntegrationEventHandler<OrderDelivered>, MarkDelivered>();
        services.AddScoped<IIntegrationEventHandler<DeliveryFailed>, MarkDeliveryFailed>();
        services.AddHostedService<UnpaidOrderExpiry>();
        services.AddSingleton<UnansweredFailedDeliveries>();
        services.AddHostedService(sp => sp.GetRequiredService<UnansweredFailedDeliveries>());
        services.AddHostedService<AutoCompleteDelivered>();
        services.AddValidatorsFromAssemblyContaining<OrdersModule>(includeInternalTypes: true);
    }

    public void MapEndpoints(IEndpointRouteBuilder api)
    {
        api.MapCustomerOrderEndpoints();
        api.MapPartnerOrderEndpoints();
        api.MapAfterDeliveryEndpoints();
    }
}

public sealed class OrdersOptions
{
    public const string Section = "Orders";
    public int ServiceFeeBps { get; set; } = 150;            // 1.5%
    public long ServiceFeeCapKobo { get; set; } = 50_000;    // ₦500
    public int PaymentWindowMinutes { get; set; } = 30;
    /// <summary>A failed delivery the customer neither re-sends nor cancels is cancelled (full refund) after this long. Client policy.</summary>
    public int FailedDeliveryReplyHours { get; set; } = 48;

    /// <summary>
    /// Hours before that cancellation to remind the customer. 0 means the lead time has not been chosen:
    /// no reminder is sent, and cancellation is unchanged. A value is used only when it is greater than 0
    /// and less than <see cref="FailedDeliveryReplyHours"/>.
    /// </summary>
    public int FailedDeliveryReminderLeadHours { get; set; }
}

internal sealed class OrderPayments(IDbConnectionFactory db) : IOrderPayments
{
    public async Task<OrderPaymentInfo?> GetAsync(Guid orderId, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<OrderPaymentInfo>(new CommandDefinition("""
            SELECT id AS order_id, customer_id, pharmacy_id, status, subtotal_kobo, delivery_kobo, service_fee_kobo, total_kobo
            FROM orders.customer_order WHERE id = @orderId
            """, new { orderId }, cancellationToken: ct));
    }
}

internal sealed class OrderPayableSource(IOrderPayments orders, IPharmacyDirectory pharmacies) : IPayableSource
{
    public string Kind => PayableKinds.Order;

    public async Task<PayableInfo?> GetAsync(Guid id, CancellationToken ct)
    {
        var o = await orders.GetAsync(id, ct);
        if (o is null) return null;
        var pharmacy = await pharmacies.GetAsync(o.PharmacyId, ct);
        return new PayableInfo(Kind, o.OrderId, o.CustomerId, "pharmacy", o.PharmacyId, pharmacy?.GatewaySubaccount, o.Status,
            AwaitingPayment: o.Status == OrderStatus.PendingPayment, o.SubtotalKobo, o.DeliveryKobo, o.ServiceFeeKobo, o.TotalKobo);
    }
}

/// <summary>Order placement for the refill engine: same validation, pricing and stock rules as the app.</summary>
internal sealed class OrderPlacement(
    IDbConnectionFactory db, IProductCatalogue catalogue, IPrescriptionValidity prescriptions, IDeliveryQuotes quotes,
    IStockReservations stock, IOutbox outbox, OrderTransitions transitions, IOptions<OrdersOptions> options) : IOrderPlacement
{
    public async Task<OrderPlacementResult> PlaceAsync(OrderPlacementRequest r, CancellationToken ct)
    {
        // Caller-chosen id makes placement idempotent: a retry returns the order already created.
        var existing = await ExistingAsync(r.OrderId, r.CustomerId, ct);
        if (existing is not null) return existing;

        var req = new CreateOrder(r.PharmacyId, r.Lines.Select(l => new OrderLine(l.ProductId, l.Qty)).ToArray(), "delivery",
            new DeliveryAddress(r.DeliveryAddress.Line1, r.DeliveryAddress.Landmark, r.DeliveryAddress.Lat, r.DeliveryAddress.Lng), r.PrescriptionId);
        Result<Guid> created;
        try
        {
            created = await CustomerOrderEndpoints.CreateCoreAsync(req, r.OrderId, r.CustomerId, catalogue, prescriptions, quotes, stock, outbox, db, ct,
                new CustomerOrderEndpoints.Placement("refill", r.PaymentWindow, r.MaxSubtotalKobo), options.Value);
        }
        catch (Npgsql.PostgresException ex) when (ex.SqlState == Npgsql.PostgresErrorCodes.UniqueViolation)
        {
            // A concurrent retry won the race; report its order.
            return await ExistingAsync(r.OrderId, r.CustomerId, ct) ?? throw new InvalidOperationException("Order vanished after conflict.", ex);
        }
        if (!created.IsSuccess) return new OrderPlacementResult(null, 0, 0, created.Error!.Code, created.Error.Message);
        return (await ExistingAsync(r.OrderId, r.CustomerId, ct))!;
    }

    public async Task CancelUnpaidAsync(Guid orderId, string reason, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var result = await transitions.ApplyAsync(conn, tx, orderId, OrderStatus.Cancelled, null, reason,
            o => o.Status == OrderStatus.PendingPayment ? null : Error.Conflict("not_unpaid", "Only unpaid orders are cancelled here."), ct);
        if (result.IsSuccess) await tx.CommitAsync(ct);
    }

    private async Task<OrderPlacementResult?> ExistingAsync(Guid orderId, Guid customerId, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var row = await conn.QuerySingleOrDefaultAsync<(long Subtotal, long Total)>(new CommandDefinition(
            "SELECT subtotal_kobo, total_kobo FROM orders.customer_order WHERE id = @orderId AND customer_id = @customerId",
            new { orderId, customerId }, cancellationToken: ct));
        return row == default ? null : new OrderPlacementResult(orderId, row.Subtotal, row.Total, null, null);
    }
}

/// <summary>Applies a system-driven transition from an integration event. Repeats are no-ops.</summary>
internal abstract class SystemTransition<TEvent>(IDbConnectionFactory db, OrderTransitions transitions, ILogger logger)
    : IIntegrationEventHandler<TEvent> where TEvent : IIntegrationEvent
{
    protected abstract (Guid OrderId, string To, Guid? Actor) Map(TEvent evt);

    public async Task HandleAsync(TEvent evt, CancellationToken ct)
    {
        var (orderId, to, actor) = Map(evt);
        await using var conn = await db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        // No note: the timeline shows the status itself; internal event names are not for customers.
        var result = await transitions.ApplyAsync(conn, tx, orderId, to, actor, null, null, ct);
        if (!result.IsSuccess)
        {
            // e.g. payment landed after the order expired: finance must refund. Surfaced, not retried forever.
            logger.LogWarning("Order {OrderId}: {Event} could not move it to {To}: {Code}", orderId, typeof(TEvent).Name, to, result.Error!.Code);
            return;
        }
        await tx.CommitAsync(ct);
    }
}

internal sealed class MarkOrderPlaced(IDbConnectionFactory db, OrderTransitions t, ILogger<MarkOrderPlaced> l) : SystemTransition<OrderPaid>(db, t, l)
{
    protected override (Guid, string, Guid?) Map(OrderPaid e) => (e.OrderId, OrderStatus.Placed, null);
}

internal sealed class MarkOutForDelivery(IDbConnectionFactory db, OrderTransitions t, ILogger<MarkOutForDelivery> l) : SystemTransition<OrderPickedUp>(db, t, l)
{
    protected override (Guid, string, Guid?) Map(OrderPickedUp e) => (e.OrderId, OrderStatus.OutForDelivery, e.RiderId);
}

internal sealed class MarkDelivered(IDbConnectionFactory db, OrderTransitions t, ILogger<MarkDelivered> l) : SystemTransition<OrderDelivered>(db, t, l)
{
    protected override (Guid, string, Guid?) Map(OrderDelivered e) => (e.OrderId, OrderStatus.Delivered, e.RiderId);
}

/// <summary>Records why the rider could not deliver, in words the customer sees on the timeline.</summary>
internal sealed class MarkDeliveryFailed(IDbConnectionFactory db, OrderTransitions transitions, ILogger<MarkDeliveryFailed> log)
    : IIntegrationEventHandler<DeliveryFailed>
{
    public static string Explain(string reason, string? note) => reason switch
    {
        "customer_unreachable" => "The rider could not reach you at the address.",
        "customer_refused" => "The delivery was refused at the door.",
        "wrong_address" => "The rider could not find the address." + (string.IsNullOrWhiteSpace(note) ? "" : $" Rider's note: {note}"),
        _ => string.IsNullOrWhiteSpace(note) ? "The rider could not complete the delivery." : $"The rider could not complete the delivery: {note}",
    };

    public async Task HandleAsync(DeliveryFailed e, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var result = await transitions.ApplyAsync(conn, tx, e.OrderId, OrderStatus.DeliveryFailed, e.RiderId, Explain(e.Reason, e.Note), null, ct);
        if (!result.IsSuccess)
        {
            log.LogWarning("Order {OrderId}: failed delivery could not be recorded: {Code}", e.OrderId, result.Error!.Code);
            return;
        }
        // The package is with the rider again until the pharmacy confirms it is back.
        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE orders.customer_order
            SET awaiting_return = true, retry_requested = false, returned_at = NULL, delivery_failed_at = now()
            WHERE id = @OrderId
            """, e, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
    }
}

/// <summary>Cancels failed deliveries the customer has not answered (re-send or cancel) in time; the cancellation refunds in full.</summary>
internal sealed class UnansweredFailedDeliveries(
    IDbConnectionFactory db, IServiceScopeFactory scopes, IOutbox outbox, TimeProvider clock, IOptions<OrdersOptions> options, IOptions<WorkerOptions> workers,
    ILogger<UnansweredFailedDeliveries> logger) : PeriodicWorker(logger, workers)
{
    protected override TimeSpan Interval => TimeSpan.FromMinutes(10);

    protected override async Task RunOnceAsync(CancellationToken ct)
    {
        var reply = options.Value.FailedDeliveryReplyHours;
        var lead = options.Value.FailedDeliveryReminderLeadHours;
        var configured = lead > 0 && lead < reply;
        if (lead > 0 && !configured)
            logger.LogError("Orders:FailedDeliveryReminderLeadHours is {Lead}, which is not between 1 and FailedDeliveryReplyHours ({Reply}) exclusive. No reminder is sent, and cancellation is unchanged.", lead, reply);
        // Captured before the reminder so this pass cannot cancel an order it has just reminded.
        var started = clock.GetUtcNow();
        if (configured)
            await RemindDueAsync(ct, lead);
        await CancelDueAsync(ct, requirePriorReminder: configured, remindedBefore: configured ? started : null);
    }

    /// <summary>
    /// Reminds customers whose failed delivery is inside the lead window and has not been reminded.
    /// <paramref name="hoursBeforeCancel"/> overrides the configured lead (tests). Returns how many reminders were queued.
    /// </summary>
    internal async Task<int> RemindDueAsync(CancellationToken ct, int? hoursBeforeCancel = null)
    {
        var reply = options.Value.FailedDeliveryReplyHours;
        var lead = hoursBeforeCancel ?? options.Value.FailedDeliveryReminderLeadHours;
        if (lead <= 0 || lead >= reply) return 0;
        var elapsed = reply - lead;

        await using var conn = await db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var due = (await conn.QueryAsync<DueReminder>(new CommandDefinition("""
            SELECT id, customer_id, delivery_failed_at AS failed_at
            FROM orders.customer_order
            WHERE status = 'delivery_failed' AND NOT retry_requested AND cancel_reminded_at IS NULL
              AND delivery_failed_at < now() - make_interval(hours => @elapsed)
            ORDER BY delivery_failed_at LIMIT 200
            FOR UPDATE SKIP LOCKED
            """, new { elapsed }, tx, cancellationToken: ct))).AsList();

        var remindedAt = clock.GetUtcNow();
        var sent = 0;
        foreach (var row in due)
        {
            var marked = await conn.ExecuteAsync(new CommandDefinition("""
                UPDATE orders.customer_order SET cancel_reminded_at = @remindedAt
                WHERE id = @Id AND cancel_reminded_at IS NULL
                """, new { remindedAt, row.Id }, tx, cancellationToken: ct));
            if (marked == 0) continue;
            await outbox.EnqueueAsync(conn, tx, new FailedDeliveryCancelReminder(row.Id, row.CustomerId, row.FailedAt.AddHours(reply)), ct);
            sent++;
        }
        await tx.CommitAsync(ct);
        if (sent > 0) logger.LogInformation("Reminded {Count} customers before cancelling an unanswered failed delivery", sent);
        return sent;
    }

    /// <returns>How many orders were cancelled.</returns>
    internal async Task<int> CancelDueAsync(CancellationToken ct, bool requirePriorReminder = false, DateTimeOffset? remindedBefore = null)
    {
        await using var scope = scopes.CreateAsyncScope();
        var transitions = scope.ServiceProvider.GetRequiredService<OrderTransitions>();
        var hours = options.Value.FailedDeliveryReplyHours;
        var cutoff = remindedBefore ?? (requirePriorReminder ? clock.GetUtcNow() : DateTimeOffset.MaxValue);
        await using var conn = await db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        var due = (await conn.QueryAsync<Guid>(new CommandDefinition("""
            SELECT id FROM orders.customer_order
            WHERE status = 'delivery_failed' AND NOT retry_requested
              AND delivery_failed_at < now() - make_interval(hours => @hours)
              AND (NOT @requirePriorReminder OR (cancel_reminded_at IS NOT NULL AND cancel_reminded_at < @cutoff))
            ORDER BY delivery_failed_at LIMIT 200
            FOR UPDATE SKIP LOCKED
            """, new { hours, requirePriorReminder, cutoff }, tx, cancellationToken: ct))).AsList();

        foreach (var id in due)
            await transitions.ApplyAsync(conn, tx, id, OrderStatus.Cancelled, null,
                $"Cancelled automatically: no reply within {hours} hours of the failed delivery. Refunded in full.", null, ct);
        await tx.CommitAsync(ct);
        if (due.Count > 0) logger.LogInformation("Cancelled {Count} unanswered failed deliveries", due.Count);
        return due.Count;
    }

    private sealed record DueReminder(Guid Id, Guid CustomerId, DateTimeOffset FailedAt);
}

/// <summary>Expires orders left unpaid past their own payment window (expires_at) and puts their stock back.</summary>
internal sealed class UnpaidOrderExpiry(
    IDbConnectionFactory db, IServiceScopeFactory scopes, IOptions<WorkerOptions> workers,
    ILogger<UnpaidOrderExpiry> logger) : PeriodicWorker(logger, workers)
{
    protected override TimeSpan Interval => TimeSpan.FromMinutes(1);

    protected override async Task RunOnceAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var transitions = scope.ServiceProvider.GetRequiredService<OrderTransitions>();
        await using var conn = await db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        var due = (await conn.QueryAsync<Guid>(new CommandDefinition("""
            SELECT id FROM orders.customer_order
            WHERE status = 'pending_payment' AND expires_at < now()
            ORDER BY expires_at LIMIT 200
            FOR UPDATE SKIP LOCKED
            """, transaction: tx, cancellationToken: ct))).AsList();

        foreach (var id in due)
            await transitions.ApplyAsync(conn, tx, id, OrderStatus.Expired, null, "Payment window elapsed", null, ct);
        await tx.CommitAsync(ct);
        if (due.Count > 0) logger.LogInformation("Expired {Count} unpaid orders", due.Count);
    }
}
