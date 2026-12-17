using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using FluentValidation;
using HealthMarket.BuildingBlocks.Auth;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.BuildingBlocks.Http;
using HealthMarket.BuildingBlocks.Idempotency;
using HealthMarket.BuildingBlocks.Messaging;
using HealthMarket.BuildingBlocks.Paging;
using HealthMarket.BuildingBlocks.Results;
using HealthMarket.BuildingBlocks.Validation;
using HealthMarket.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;

namespace HealthMarket.Modules.Orders.Endpoints;

public sealed record OrderLine(Guid ProductId, int Qty);
/// <param name="DependantId">Optional: order for someone the patient cares for. The pharmacist sees who the medicine is for.</param>
public sealed record CreateOrder(Guid PharmacyId, OrderLine[] Items, string Fulfilment, DeliveryAddress? DeliveryAddress, Guid? PrescriptionId,
                                Guid? DependantId = null);
public sealed record CancelOrder(string? Reason);
/// <param name="DeliveryAddress">Optional corrected address (e.g. after "wrong address"); must be one the pharmacy delivers to.</param>
public sealed record RetryDelivery(DeliveryAddress? DeliveryAddress);

internal sealed class RetryDeliveryValidator : AbstractValidator<RetryDelivery>
{
    public RetryDeliveryValidator()
    {
        RuleFor(x => x.DeliveryAddress!.Line1).NotEmpty().MaximumLength(200).When(x => x.DeliveryAddress is not null);
        RuleFor(x => x.DeliveryAddress!.Lat).Latitude().When(x => x.DeliveryAddress is not null);
        RuleFor(x => x.DeliveryAddress!.Lng).Longitude().When(x => x.DeliveryAddress is not null);
    }
}

public sealed record OrderItemDto(Guid ProductId, string ProductName, long UnitPriceKobo, int Qty, bool RxRequired);
public sealed record OrderHistoryDto(string? FromStatus, string ToStatus, string? Note, DateTimeOffset At);
public sealed record OrderDto(
    Guid Id, Guid PharmacyId, string PharmacyName, string Status, string Fulfilment, DeliveryAddress? DeliveryAddress, Guid? PrescriptionId,
    long SubtotalKobo, long DeliveryKobo, long ServiceFeeKobo, long TotalKobo, string HandoverCode, DateTimeOffset CreatedAt,
    IReadOnlyList<OrderItemDto> Items, IReadOnlyList<OrderHistoryDto> History)
{
    /// <summary>Who the medicine is for, when the order was placed for someone the customer cares for.</summary>
    public string? ForLabel { get; init; }
    /// <summary>After a failed delivery: the package is still on its way back to the pharmacy.</summary>
    public bool AwaitingReturn { get; init; }
    /// <summary>The customer asked to send it again; it goes out once the pharmacy has it back.</summary>
    public bool RetryRequested { get; init; }
    /// <summary>When an unanswered failed delivery will be cancelled automatically.</summary>
    public DateTimeOffset? ReplyBy { get; init; }
}
public sealed record RetryResult(bool WaitingForReturn);
public sealed record OrderSummary(Guid Id, string PharmacyName, string Status, long TotalKobo, int ItemCount, DateTimeOffset CreatedAt);

internal sealed class CreateOrderValidator : AbstractValidator<CreateOrder>
{
    public CreateOrderValidator()
    {
        RuleFor(x => x.PharmacyId).NotEmpty();
        RuleFor(x => x.Items).NotEmpty().Must(i => i.Length <= 30).WithMessage("An order can have at most 30 lines.")
            .Must(i => i.Select(l => l.ProductId).Distinct().Count() == i.Length).WithMessage("Each product may appear once.");
        RuleForEach(x => x.Items).ChildRules(l => l.RuleFor(i => i.Qty).InclusiveBetween(1, 100));
        RuleFor(x => x.Fulfilment).Must(f => f is "delivery" or "pickup");
        RuleFor(x => x.DeliveryAddress).NotNull().When(x => x.Fulfilment == "delivery")
            .WithMessage("A delivery address is required for delivery orders.");
        RuleFor(x => x.DeliveryAddress!.Line1).NotEmpty().MaximumLength(200).When(x => x.DeliveryAddress is not null);
        RuleFor(x => x.DeliveryAddress!.Lat).Latitude().When(x => x.DeliveryAddress is not null);
        RuleFor(x => x.DeliveryAddress!.Lng).Longitude().When(x => x.DeliveryAddress is not null);
    }
}

internal static class CustomerOrderEndpoints
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static void MapCustomerOrderEndpoints(this IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/orders").WithTags(Tags.Orders).RequireAuthorization(Policies.Customer).RequireRateLimiting(RateLimitPolicies.User);

        g.MapPost("/", Create).Validate<CreateOrder>()
            .WithSummary("Create an order and reserve stock. Requires an Idempotency-Key header. Unpaid orders expire");
        g.MapGet("/", List);
        g.MapGet("/{id:guid}", Get);
        g.MapPost("/{id:guid}/cancel", Cancel);
        g.MapPost("/{id:guid}/retry-delivery", Retry).Validate<RetryDelivery>()
            .WithSummary("After a failed delivery: send it again (no extra fee), optionally to a corrected address");
    }

    private static async Task<IResult> Retry(Guid id, RetryDelivery req, ICurrentUser me, IDbConnectionFactory db, IDeliveryQuotes quotes,
        OrderTransitions transitions, IOptions<OrdersOptions> options, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        // Only a failed delivery may be sent again; "ready" is otherwise the pharmacy's to set.
        var order = await conn.QuerySingleOrDefaultAsync<(Guid PharmacyId, string Status, bool AwaitingReturn)>(new CommandDefinition(
            "SELECT pharmacy_id, status, awaiting_return FROM orders.customer_order WHERE id = @id AND customer_id = @me FOR UPDATE",
            new { id, me = me.Id }, tx, cancellationToken: ct));
        if (order == default) return Error.NotFound("order_not_found", "Order not found.").ToProblem();
        if (order.Status != OrderStatus.DeliveryFailed)
            return Error.Conflict("invalid_transition", $"An order that is '{order.Status}' cannot be sent again.").ToProblem();
        if (req.DeliveryAddress is { } address)
        {
            if (await quotes.QuoteAsync(order.PharmacyId, address.Lat, address.Lng, ct) is null)
                return Error.Unprocessable("out_of_delivery_area", "This pharmacy does not deliver to that address.").ToProblem();
            // Same paid delivery fee: the retry is on us.
            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE orders.customer_order SET delivery_address = @address::jsonb WHERE id = @id",
                new { id, address = JsonSerializer.Serialize(address, Json) }, tx, cancellationToken: ct));
        }
        if (order.AwaitingReturn)
        {
            // Riders collect from the pharmacy: it goes out again once the pharmacy confirms the package is back.
            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE orders.customer_order SET retry_requested = true WHERE id = @id", new { id }, tx, cancellationToken: ct));
            await conn.ExecuteAsync(new CommandDefinition("""
                INSERT INTO orders.status_history (order_id, from_status, to_status, actor_id, note)
                VALUES (@id, 'delivery_failed', 'delivery_failed', @me, 'You asked us to deliver again. It goes out as soon as the pharmacy has it back.')
                """, new { id, me = me.Id }, tx, cancellationToken: ct));
            await tx.CommitAsync(ct);
            return TypedResults.Ok(new RetryResult(WaitingForReturn: true));
        }
        var result = await transitions.ApplyAsync(conn, tx, id, OrderStatus.Ready, me.Id,
            req.DeliveryAddress is null ? "Customer asked to deliver again" : "Customer asked to deliver again to a corrected address",
            o => o.CustomerId == me.Id ? null : Error.NotFound("order_not_found", "Order not found."), ct);
        if (!result.IsSuccess) return result.Error!.ToProblem();
        await tx.CommitAsync(ct);
        return TypedResults.Ok(new RetryResult(WaitingForReturn: false));
    }

    private static async Task<IResult> Create(
        CreateOrder req, HttpContext http, ICurrentUser me, IIdempotencyStore idempotency, IProductCatalogue catalogue,
        IPrescriptionValidity prescriptions, IDeliveryQuotes quotes, IStockReservations stock, IOutbox outbox,
        IDbConnectionFactory db, IOptions<OrdersOptions> options, IDependants dependants, CancellationToken ct)
    {
        var key = IdempotencyHeader.Read(http);
        if (key is null) return Error.Validation("idempotency_key_required", "Send an Idempotency-Key header (8-100 characters).").ToProblem();

        switch (await idempotency.TryStartAsync(me.Id, key, req, ct))
        {
            case IdempotencyStart.Replay r:
                return TypedResults.Text(r.ResponseJson, "application/json", statusCode: StatusCodes.Status201Created);
            case IdempotencyStart.Conflict c:
                return Error.Conflict("idempotency_conflict", c.Reason).ToProblem();
        }

        var result = await CreateCoreAsync(req, Guid.CreateVersion7(), me.Id, catalogue, prescriptions, quotes, stock, outbox, db, ct,
            new Placement("app", TimeSpan.FromMinutes(options.Value.PaymentWindowMinutes), MaxSubtotalKobo: null), options.Value, dependants);
        if (!result.IsSuccess)
        {
            await idempotency.AbandonAsync(me.Id, key, ct);   // let the client retry the same key after fixing the problem
            return result.Error!.ToProblem();
        }

        var dto = await LoadAsync(db, result.Value, me.Id, ct);
        await idempotency.CompleteAsync(me.Id, key, dto!, ct);
        return TypedResults.Created($"/api/v1/orders/{dto!.Id}", dto);
    }

    /// <summary>How an order is being placed: by the customer in the app, or by the refill engine.</summary>
    internal sealed record Placement(string Source, TimeSpan PaymentWindow, long? MaxSubtotalKobo);

    internal static async Task<Result<Guid>> CreateCoreAsync(
        CreateOrder req, Guid orderId, Guid customerId, IProductCatalogue catalogue, IPrescriptionValidity prescriptions, IDeliveryQuotes quotes,
        IStockReservations stock, IOutbox outbox, IDbConnectionFactory db, CancellationToken ct, Placement placement, OrdersOptions options,
        IDependants? dependants = null)
    {
        DependantRef? forWhom = null;
        if (req.DependantId is { } depId)
        {
            forWhom = dependants is null ? null : await dependants.FindAsync(customerId, depId, ct);
            if (forWhom is null) return Error.NotFound("dependant_not_found", "That person is not on your list.");
        }

        var products = await catalogue.GetAsync(req.Items.Select(i => i.ProductId).ToArray(), ct);
        var missing = req.Items.FirstOrDefault(i => !products.TryGetValue(i.ProductId, out var p) || !p.IsActive);
        if (missing is not null) return Error.Validation("product_unavailable", $"Product {missing.ProductId} is not available.");

        if (req.Items.Any(i => products[i.ProductId].RxRequired))
        {
            if (req.PrescriptionId is null)
                return Error.Unprocessable("prescription_required", "This order contains prescription-only medicine. Attach an approved prescription.");
            var check = await prescriptions.CheckAsync(req.PrescriptionId.Value, customerId, ct);
            if (!check.IsValid) return Error.Unprocessable("prescription_invalid", check.Problem ?? "The prescription cannot be used.");
        }

        long deliveryKobo = 0;
        if (req.Fulfilment == "delivery")
        {
            var quote = await quotes.QuoteAsync(req.PharmacyId, req.DeliveryAddress!.Lat, req.DeliveryAddress.Lng, ct);
            if (quote is null) return Error.Unprocessable("out_of_delivery_area", "This pharmacy does not deliver to that address. Choose pickup or a closer pharmacy.");
            deliveryKobo = quote.FeeKobo;
        }

        await using var conn = await db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        var reserved = await stock.ReserveAsync(conn, tx, req.PharmacyId,
            req.Items.Select(i => new StockLine(i.ProductId, i.Qty)).ToList(), ct);
        if (reserved is null)
        {
            await tx.RollbackAsync(ct);
            return Error.Conflict("out_of_stock", "One or more items are out of stock at this pharmacy. Refresh and try again.");
        }

        var subtotal = reserved.Sum(r => r.UnitPriceKobo * r.Qty);
        if (placement.MaxSubtotalKobo is { } max && subtotal > max)
        {
            await tx.RollbackAsync(ct);
            return Error.Unprocessable("price_above_limit", $"Current price {subtotal} kobo is above the approved limit of {max} kobo.");
        }
        var serviceFee = ServiceFee.Compute(subtotal, options.ServiceFeeBps, options.ServiceFeeCapKobo);
        var pickupCode = RandomNumberGenerator.GetInt32(0, 10_000).ToString("D4", System.Globalization.CultureInfo.InvariantCulture);

        await conn.ExecuteAsync(new CommandDefinition("""
            INSERT INTO orders.customer_order (id, customer_id, pharmacy_id, status, fulfilment, delivery_address, rx_id,
                                               subtotal_kobo, delivery_kobo, service_fee_kobo, pickup_code, source, expires_at, for_dependant_id, for_label)
            VALUES (@orderId, @customerId, @PharmacyId, 'pending_payment', @Fulfilment, @address::jsonb, @PrescriptionId,
                    @subtotal, @deliveryKobo, @serviceFee, @pickupCode, @source, now() + @window, @forId, @forLabel);
            INSERT INTO orders.order_item (order_id, product_id, product_name, unit_price_kobo, qty, rx_required)
            SELECT @orderId, x.product_id, x.name, x.price, x.qty, x.rx
            FROM unnest(@productIds::uuid[], @names::text[], @prices::bigint[], @qtys::int[], @rx::bool[]) AS x(product_id, name, price, qty, rx);
            INSERT INTO orders.status_history (order_id, from_status, to_status, actor_id) VALUES (@orderId, NULL, 'pending_payment', @customerId);
            """, new
        {
            orderId, customerId, req.PharmacyId, req.Fulfilment, req.PrescriptionId, subtotal, deliveryKobo, serviceFee, pickupCode,
            source = placement.Source, window = placement.PaymentWindow, forId = forWhom?.Id, forLabel = forWhom?.Label(DateOnly.FromDateTime(DateTime.UtcNow)),
            address = req.DeliveryAddress is null ? null : JsonSerializer.Serialize(req.DeliveryAddress, Json),
            productIds = reserved.Select(r => r.ProductId).ToArray(),
            names = reserved.Select(r => products[r.ProductId].Name).ToArray(),
            prices = reserved.Select(r => r.UnitPriceKobo).ToArray(),
            qtys = reserved.Select(r => r.Qty).ToArray(),
            rx = reserved.Select(r => products[r.ProductId].RxRequired).ToArray()
        }, tx, cancellationToken: ct));

        await outbox.EnqueueAsync(conn, tx, new OrderPlaced(orderId, customerId, req.PharmacyId, subtotal + deliveryKobo + serviceFee), ct);
        await tx.CommitAsync(ct);
        return orderId;
    }

    private static async Task<Ok<Page<OrderSummary>>> List(string? cursor, int? limit, ICurrentUser me, IDbConnectionFactory db, CancellationToken ct)
    {
        var take = Math.Clamp(limit ?? 20, 1, 50);
        var c = Cursor.Decode(cursor);
        await using var conn = await db.OpenAsync(ct);
        var rows = (await conn.QueryAsync<OrderSummary>(new CommandDefinition("""
            SELECT o.id, ph.name AS pharmacy_name, o.status, o.total_kobo,
                   (SELECT count(*)::int FROM orders.order_item i WHERE i.order_id = o.id) AS item_count, o.created_at
            FROM orders.customer_order o
            JOIN pharmacy.pharmacy ph ON ph.id = o.pharmacy_id
            WHERE o.customer_id = @me
              AND (@at::timestamptz IS NULL OR (o.created_at, o.id) < (@at, @id))
            ORDER BY o.created_at DESC, o.id DESC
            LIMIT @take
            """, new { me = me.Id, at = c?.At, id = c?.Id ?? Guid.Empty, take = take + 1 }, cancellationToken: ct))).AsList();

        string? next = null;
        if (rows.Count > take)
        {
            rows.RemoveAt(take);
            next = new Cursor(rows[^1].CreatedAt, rows[^1].Id).Encode();
        }
        return TypedResults.Ok(new Page<OrderSummary>(rows, next));
    }

    private static async Task<Results<Ok<OrderDto>, NotFound>> Get(Guid id, ICurrentUser me, IDbConnectionFactory db, IOptions<OrdersOptions> options,
        CancellationToken ct)
    {
        var dto = await LoadAsync(db, id, me.Id, ct, options.Value.FailedDeliveryReplyHours);
        return dto is null ? TypedResults.NotFound() : TypedResults.Ok(dto);
    }

    private static async Task<IResult> Cancel(Guid id, CancelOrder req, ICurrentUser me, IDbConnectionFactory db, OrderTransitions transitions, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var result = await transitions.ApplyAsync(conn, tx, id, OrderStatus.Cancelled, me.Id, req.Reason ?? "Cancelled by customer",
            o => o.CustomerId == me.Id ? null : Error.NotFound("order_not_found", "Order not found."), ct);
        if (!result.IsSuccess) return result.Error!.ToProblem();
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    private sealed record OrderHead(Guid Id, Guid PharmacyId, string PharmacyName, string Status, string Fulfilment, string? DeliveryAddress,
                                    Guid? RxId, long SubtotalKobo, long DeliveryKobo, long ServiceFeeKobo, long TotalKobo, string PickupCode,
                                    DateTimeOffset CreatedAt, bool AwaitingReturn, bool RetryRequested, DateTimeOffset? DeliveryFailedAt, string? ForLabel);

    internal static async Task<OrderDto?> LoadAsync(IDbConnectionFactory db, Guid id, Guid customerId, CancellationToken ct, int? replyHours = null)
    {
        await using var conn = await db.OpenAsync(ct);
        using var multi = await conn.QueryMultipleAsync(new CommandDefinition("""
            SELECT o.id, o.pharmacy_id, ph.name AS pharmacy_name, o.status, o.fulfilment, o.delivery_address::text AS delivery_address,
                   o.rx_id, o.subtotal_kobo, o.delivery_kobo, o.service_fee_kobo, o.total_kobo, o.pickup_code, o.created_at,
                   o.awaiting_return, o.retry_requested, o.delivery_failed_at, o.for_label
            FROM orders.customer_order o JOIN pharmacy.pharmacy ph ON ph.id = o.pharmacy_id
            WHERE o.id = @id AND o.customer_id = @customerId;
            SELECT product_id, product_name, unit_price_kobo, qty, rx_required FROM orders.order_item WHERE order_id = @id ORDER BY product_name;
            SELECT from_status, to_status, note, at FROM orders.status_history WHERE order_id = @id ORDER BY at;
            """, new { id, customerId }, cancellationToken: ct));

        var head = await multi.ReadSingleOrDefaultAsync<OrderHead>();
        if (head is null) return null;
        var items = (await multi.ReadAsync<OrderItemDto>()).AsList();
        var history = (await multi.ReadAsync<OrderHistoryDto>()).AsList();
        return new OrderDto(head.Id, head.PharmacyId, head.PharmacyName, head.Status, head.Fulfilment,
            head.DeliveryAddress is null ? null : JsonSerializer.Deserialize<DeliveryAddress>(head.DeliveryAddress, Json),
            head.RxId, head.SubtotalKobo, head.DeliveryKobo, head.ServiceFeeKobo, head.TotalKobo, head.PickupCode, head.CreatedAt, items, history)
        {
            ForLabel = head.ForLabel,
            AwaitingReturn = head.AwaitingReturn,
            RetryRequested = head.RetryRequested,
            ReplyBy = head.Status == OrderStatus.DeliveryFailed && !head.RetryRequested && head.DeliveryFailedAt is { } at && replyHours is { } h
                ? at.AddHours(h) : null
        };
    }
}

public static class ServiceFee
{
    /// <summary>Basis points of subtotal, rounded half-up to the kobo, capped.</summary>
    public static long Compute(long subtotalKobo, int bps, long capKobo) =>
        Math.Min(capKobo, (subtotalKobo * bps + 5_000) / 10_000);
}
