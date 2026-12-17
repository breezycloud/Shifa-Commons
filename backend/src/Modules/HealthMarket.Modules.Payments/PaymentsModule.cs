using System.Text.Json;
using Dapper;
using HealthMarket.BuildingBlocks;
using HealthMarket.BuildingBlocks.Auditing;
using HealthMarket.BuildingBlocks.Auth;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.BuildingBlocks.Http;
using HealthMarket.BuildingBlocks.Idempotency;
using HealthMarket.BuildingBlocks.Messaging;
using HealthMarket.BuildingBlocks.Modules;
using HealthMarket.BuildingBlocks.Results;
using HealthMarket.BuildingBlocks.Security;
using HealthMarket.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HealthMarket.Modules.Payments;

public sealed record PaymentStarted(
    Guid PaymentId, string Reference, string AuthorizationUrl, long AmountKobo,
    string Status = "initialized", long SubsidyKobo = 0, long TotalKobo = 0);
/// <param name="SaveCard">Customer ticked "save this card for refills". Stored only with this explicit consent.</param>
/// <param name="VoucherCode">Optional public-health / NGO sponsor voucher code applied to this payment.</param>
public sealed record PayRequest(bool SaveCard = false, string? VoucherCode = null);
public sealed record PaymentMethod(Guid Id, string Kind, string Label, DateTimeOffset CreatedAt);
public sealed record MandateStarted(string Reference, string RedirectUrl);
public sealed record MandateState(string Reference, string Status, Guid? PaymentAuthorizationId);
public sealed record RefundRow(Guid Id, string PayableKind, Guid PayableId, long AmountKobo, string Status, string Reason, string? LastError, DateTimeOffset CreatedAt);
public sealed record WebhookRow(long Id, string EventKey, string? Error, DateTimeOffset ReceivedAt);

public sealed class PaymentsModule : IModule
{
    private bool _fake;

    public string Name => "payments";

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection(PaymentsOptions.Section);
        var provider = section.GetValue<string>(nameof(PaymentsOptions.Gateway)) ?? "paystack";
        _fake = provider == "fake";
        var programMode = provider == "program";

        var options = services.AddOptions<PaymentsOptions>().Bind(section)
            .Validate(o => o.Gateway is "paystack" or "flutterwave" or "fake" or "program", "Payments:Gateway must be paystack, flutterwave, fake or program.");
        services.AddSingleton<ProviderCredentials>();
        services.AddSingleton<ActiveProvider>();
        services.AddHostedService(sp => sp.GetRequiredService<ActiveProvider>());
        services.AddScoped<GatewayRegistry>();

        // The test and program gateways run without external card-processor keys; real providers remain available in the admin console.
        services.AddSingleton<FakeGateway>();
        services.AddScoped<ProgramGateway>();
        services.AddScoped<IPaymentGateway, ActiveGateway>();

        // Needed to take real payments: where the customer lands after paying and a domain for the placeholder email phone-only
        // customers get. (A development server fills both in itself.) The API keys are not required here: the platform admin enters them
        // in the console (stored encrypted), and keys in the server's settings are used until then. A key that is present must be well formed.
        if (!_fake && !programMode)
            options
                .Validate(o => Uri.TryCreate(o.CallbackUrl, UriKind.Absolute, out _), "Payments:CallbackUrl must be an absolute URL.")
                .Validate(o => o.PlaceholderEmailDomain.Contains('.') && !o.PlaceholderEmailDomain.Contains('@'),
                    "Payments:PlaceholderEmailDomain must be a domain the deploying organization controls, e.g. patients.example.org.");
        options
            .Validate(o => o.PaystackSecretKey.Length == 0 || ProviderCredentials.ValidKey("paystack", o.PaystackSecretKey), "Payments:PaystackSecretKey must be a Paystack secret key (sk_live_... or sk_test_...).")
            .Validate(o => o.MandateCallbackUrl.Length == 0 || Uri.TryCreate(o.MandateCallbackUrl, UriKind.Absolute, out _), "Payments:MandateCallbackUrl must be an absolute URL.")
            .Validate(o => o.FlutterwaveSecretKey.Length == 0 || ProviderCredentials.ValidKey("flutterwave", o.FlutterwaveSecretKey), "Payments:FlutterwaveSecretKey must be a Flutterwave secret key (FLWSECK_… or FLWSECK_TEST-…).")
            .Validate(o => Uri.TryCreate(o.FlutterwaveBaseUrl, UriKind.Absolute, out var u) && u.Scheme == "https", "Payments:FlutterwaveBaseUrl must be an https URL.")
            .Validate(o => o.FlutterwaveSecretKey.Length == 0 || o.FlutterwaveWebhookHash.Length >= 16, "Payments:FlutterwaveWebhookHash must be the secret hash set on the Flutterwave dashboard (at least 16 characters).")
            .ValidateOnStart();

        // Each request carries whatever key is current. Never auto-retry POSTs (refunds, charges, transfers): a retried one could pay out twice.
        services.AddHttpClient<PaystackGateway>((sp, http) => PaystackGateway.Configure(http, sp.GetRequiredService<IOptions<PaymentsOptions>>().Value))
            .AddHttpMessageHandler(sp => new BearerKeyHandler("paystack", sp.GetRequiredService<ProviderCredentials>()))
            .AddStandardResilienceHandler(o => o.Retry.DisableForUnsafeHttpMethods());
        services.AddHttpClient<FlutterwaveGateway>((sp, http) => FlutterwaveGateway.Configure(http, sp.GetRequiredService<IOptions<PaymentsOptions>>().Value))
            .AddHttpMessageHandler(sp => new BearerKeyHandler("flutterwave", sp.GetRequiredService<ProviderCredentials>()))
            .AddStandardResilienceHandler(o => o.Retry.DisableForUnsafeHttpMethods());
        // Used once, to check a key the admin typed before it is saved.
        services.AddHttpClient("keyprobe", http => http.Timeout = TimeSpan.FromSeconds(20));

        services.AddScoped<PayableSources>();
        services.AddScoped<ChargeProcessor>();
        services.AddScoped<Refunds>();
        services.AddScoped<Mandates>();
        services.AddScoped<WebhookProcessor>();
        services.AddScoped<IRiderPayoutTransfers, RiderPayoutTransfers>();
        services.AddScoped<IBankAccounts, BankAccounts>();
        services.AddScoped<IRecurringCharges, RecurringCharges>();
        services.AddScoped<IPersonalData, PaymentsPersonalData>();
        services.AddScoped<IIntegrationEventHandler<OrderStatusChanged>, RefundCancelledOrders>();
        services.AddScoped<IIntegrationEventHandler<PayableCancelled>, RefundCancelledBookings>();
        services.AddScoped<IIntegrationEventHandler<RiderEarned>, MirrorRiderPay>();
        services.AddScoped<IIntegrationEventHandler<RiderPaidOut>, MirrorRiderPay>();
        services.AddHostedService<MandateVerifier>();
        services.AddScoped<Reconciler>();
        services.AddHostedService<DailyReconciliation>();
        services.AddHostedService<PaymentsRetention>();
    }

    public void MapEndpoints(IEndpointRouteBuilder api)
    {
        foreach (var (route, kind) in new[] { ("/orders/{id:guid}/pay", PayableKinds.Order), ("/consults/{id:guid}/pay", PayableKinds.Consult),
                                              ("/lab-bookings/{id:guid}/pay", PayableKinds.Lab) })
            api.MapPost(route, (Guid id, PayRequest? req, HttpContext http, ICurrentUser me, IIdempotencyStore idempotency, PayableSources payables,
                    IPaymentGateway gateway, GatewayRegistry gateways, ChargeProcessor charges, IDbConnectionFactory db,
                    IOptions<PaymentsOptions> options, IOptions<DeploymentOptions> deployment, TimeProvider clock, CancellationToken ct) =>
                    PayAsync(kind, id, req, http, me, idempotency, payables, gateway, gateways, charges, db, options.Value, deployment.Value, clock, ct))
                .WithTags(Tags.Payments).RequireAuthorization(Policies.Customer).RequireRateLimiting(RateLimitPolicies.User)
                .WithSummary($"Start payment for an unpaid {kind}. Requires an Idempotency-Key header");

        var methods = api.MapGroup("/payment-methods").WithTags(Tags.Payments).RequireAuthorization(Policies.Customer).RequireRateLimiting(RateLimitPolicies.User);
        methods.MapGet("/", async (ICurrentUser me, IDbConnectionFactory db, GatewayRegistry registry, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var rows = await conn.QueryAsync<PaymentMethod>(new CommandDefinition("""
                SELECT id, kind, label, created_at FROM payments.payment_authorization
                WHERE user_id = @me AND revoked_at IS NULL AND reusable AND gateway = @gateway ORDER BY created_at DESC
                """, new { me = me.Id, gateway = registry.ActiveName }, cancellationToken: ct));
            return TypedResults.Ok(rows.AsList());
        }).WithSummary("Saved cards and bank mandates usable for refill plans");

        methods.MapDelete("/{id:guid}", async Task<Results<NoContent, NotFound>> (Guid id, ICurrentUser me, IDbConnectionFactory db,
            GatewayRegistry gateways, IFieldEncryption crypto, ILoggerFactory logs, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var removed = await conn.QuerySingleOrDefaultAsync<(byte[] Enc, string Gateway)?>(new CommandDefinition("""
                UPDATE payments.payment_authorization SET revoked_at = now()
                WHERE id = @id AND user_id = @me AND revoked_at IS NULL RETURNING authorization_enc, gateway
                """, new { id, me = me.Id }, cancellationToken: ct));
            if (removed is null) return TypedResults.NotFound();
            try { await gateways.Get(removed.Value.Gateway).DeactivateAuthorizationAsync(crypto.Decrypt(removed.Value.Enc), ct); }
            catch (PaymentGatewayException ex)
            {
                // Already unusable on our side (revoked); log so finance can deactivate at the provider manually.
                logs.CreateLogger("Payments.Methods").LogError(ex, "Provider deactivation failed for payment method {Id}", id);
            }
            return TypedResults.NoContent();
        }).WithSummary("Remove a saved card or mandate here and at the payment provider");

        methods.MapPost("/mandates", async (ICurrentUser me, Mandates mandates, IPaymentGateway gateway, CancellationToken ct) =>
        {
            if (!gateway.SupportsMandates)
                return Error.Unprocessable("mandates_unavailable", "Bank direct debit is not available right now. Pay with a card to save it for refills.").ToProblem();
            try { return Results.Ok(await mandates.StartAsync(me.Id, ct)); }
            catch (PaymentGatewayException ex) { return Error.Unavailable("gateway_unavailable", $"The payment provider did not respond. Try again. ({ex.Message})").ToProblem(); }
        }).WithSummary("Set up a bank direct-debit mandate for refills; open redirectUrl to approve it with your bank");

        methods.MapGet("/mandates/{reference}", async Task<Results<Ok<MandateState>, NotFound>> (string reference, ICurrentUser me, Mandates mandates, CancellationToken ct) =>
            await mandates.CheckAsync(reference, me.Id, ct) is { } state ? TypedResults.Ok(state) : TypedResults.NotFound())
            .WithSummary("Call after returning from the bank; checks with the provider if still pending");

        // One endpoint per provider, each answering only when that provider is the one switched on (the fake gateway answers the Paystack one in tests).
        MapWebhook(api, "paystack", "x-paystack-signature");
        MapWebhook(api, "flutterwave", "verif-hash");

        api.MapReturnPages();
        api.MapFinanceEndpoints();
        VoucherService.MapEndpoints(api);
        ProviderAdmin.Map(api);

        var finance = api.MapGroup("/admin/payments").WithTags(Tags.Admin).RequireAuthorization(Policies.Finance);
        finance.MapGet("/refunds", async (string? status, IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var rows = await conn.QueryAsync<RefundRow>(new CommandDefinition("""
                SELECT id, payable_kind, payable_id, amount_kobo, status, reason, last_error, created_at FROM payments.refund
                WHERE (@status::text IS NULL AND status <> 'succeeded') OR status = @status
                ORDER BY created_at LIMIT 200
                """, new { status }, cancellationToken: ct));
            return TypedResults.Ok(rows.AsList());
        }).WithSummary("Refunds not yet confirmed by the provider (or filter by status)");

        finance.MapPost("/refunds/{id:guid}/retry", async (Guid id, ICurrentUser me, IDbConnectionFactory db, Refunds refunds, IAuditLog audit, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var r = await conn.QuerySingleOrDefaultAsync<(string Kind, Guid PayableId, long Amount, string Reason)>(new CommandDefinition(
                "SELECT payable_kind, payable_id, amount_kobo, reason FROM payments.refund WHERE id = @id AND status = 'failed'", new { id }, cancellationToken: ct));
            if (r == default) return Error.Conflict("not_failed", "Only failed refunds can be retried.").ToProblem();
            try { await refunds.RequestAsync(r.Kind, r.PayableId, r.Amount, r.Reason, ct); }
            catch (PaymentGatewayException ex) { return Error.Unavailable("gateway_unavailable", ex.Message).ToProblem(); }
            await using var tx = await conn.BeginTransactionAsync(ct);
            await audit.WriteAsync(conn, tx, new AuditEntry(me.Id, "refund.retry", "refund", id.ToString()), ct);
            await tx.CommitAsync(ct);
            return Results.NoContent();
        });

        finance.MapGet("/webhooks/failed", async (IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var rows = await conn.QueryAsync<WebhookRow>(new CommandDefinition("""
                SELECT id, event_key, error, received_at FROM payments.webhook_inbox
                WHERE processed_at IS NULL ORDER BY received_at LIMIT 200
                """, cancellationToken: ct));
            return TypedResults.Ok(rows.AsList());
        });

        finance.MapPost("/webhooks/{id:long}/reprocess", async (long id, WebhookProcessor webhooks, CancellationToken ct) =>
            await webhooks.ReprocessAsync(id, ct) ? Results.NoContent() : Error.Conflict("reprocess_failed", "Still failing; see the error on the webhook.").ToProblem());

        if (_fake)
        {
            var dev = api.MapGroup("/dev").WithTags("Development").AllowAnonymous();
            dev.MapPost("/payments/{reference}/succeed", async (string reference, GatewayRegistry gateways, ChargeProcessor processor, CancellationToken ct) =>
            {
                ((FakeGateway)gateways.Get("fake")).Complete(reference);
                await processor.ChargeSucceededAsync(reference, ct);
                return TypedResults.NoContent();
            }).WithSummary("Fake gateway only: simulate a successful checkout");
            dev.MapPost("/refunds/{reference}/processed", async (string reference, ChargeProcessor processor, CancellationToken ct) =>
            {
                await processor.RefundSucceededAsync(reference, ct);
                return TypedResults.NoContent();
            }).WithSummary("Fake gateway only: simulate the provider's refund.processed webhook");
            dev.MapPost("/mandates/{reference}/activate", async (string reference, GatewayRegistry gateways, Mandates mandates, CancellationToken ct) =>
            {
                ((FakeGateway)gateways.Get("fake")).ActivateMandate(reference);
                await mandates.ActivateIfApprovedAsync(reference, ct);
                return TypedResults.NoContent();
            }).WithSummary("Fake gateway only: simulate the bank approving a mandate");
        }
    }

    private static void MapWebhook(IEndpointRouteBuilder api, string provider, string signatureHeader) =>
        api.MapPost($"/webhooks/{provider}", async (HttpRequest request, GatewayRegistry gateways, WebhookProcessor webhooks, CancellationToken ct) =>
        {
            // Each provider's webhook is checked by that provider's own gateway, whichever one is switched on: late events for money
            // that moved before a switch still have to be accepted. A provider that is not set up here answers 404.
            // (A development server with no Paystack keys lets the test gateway answer the Paystack address.)
            var target = gateways.Configured.Contains(provider) ? provider : gateways.HasFake && provider == "paystack" ? "fake" : null;
            if (target is null) return Results.NotFound();
            var gateway = gateways.Get(target);
            using var buffer = new MemoryStream();
            await request.Body.CopyToAsync(buffer, ct);
            var body = buffer.ToArray();
            if (!gateway.VerifyWebhookSignature(body, request.Headers[signatureHeader])) return Results.Unauthorized();
            return await webhooks.ReceiveAsync(body, provider, ct) ? Results.Ok() : Results.StatusCode(StatusCodes.Status500InternalServerError);
        }).WithTags(Tags.Payments).AllowAnonymous().ExcludeFromDescription();

    private static async Task<IResult> PayAsync(
        string kind, Guid id, PayRequest? req, HttpContext http, ICurrentUser me, IIdempotencyStore idempotency, PayableSources payables,
        IPaymentGateway gateway, GatewayRegistry gateways, ChargeProcessor charges, IDbConnectionFactory db,
        PaymentsOptions o, DeploymentOptions deployment, TimeProvider clock, CancellationToken ct)
    {
        var key = IdempotencyHeader.Read(http);
        if (key is null) return Error.Validation("idempotency_key_required", "Send an Idempotency-Key header (8-100 characters).").ToProblem();

        var payable = await payables.GetAsync(kind, id, ct);
        if (payable is null || payable.CustomerId != me.Id) return Error.NotFound($"{kind}_not_found", "Not found.").ToProblem();
        if (!payable.AwaitingPayment) return Error.Conflict("not_payable", $"This {kind} is '{payable.Status}' and cannot be paid.").ToProblem();

        var voucherCode = string.IsNullOrWhiteSpace(req?.VoucherCode) ? null : VoucherService.Normalize(req.VoucherCode);
        switch (await idempotency.TryStartAsync(me.Id, key, new { kind, id, saveCard = req?.SaveCard ?? false, voucherCode }, ct))
        {
            case IdempotencyStart.Replay r: return TypedResults.Text(r.ResponseJson, "application/json");
            case IdempotencyStart.Conflict c: return Error.Conflict("idempotency_conflict", c.Reason).ToProblem();
        }

        try
        {
            var zeroCommission = deployment.IsCommons && !deployment.ChargeVendorCommissionInCommons;
            (long Commission, long PlatformShare) split;
            long subsidyKobo = 0;
            await using (var read = await db.OpenAsync(ct))
            {
                if (voucherCode is not null)
                {
                    var v = await VoucherService.ValidateAsync(read, voucherCode, payable.TotalKobo, clock.GetUtcNow(), ct);
                    if (!v.IsSuccess)
                    {
                        await idempotency.AbandonAsync(me.Id, key, ct);
                        return v.Error!.ToProblem();
                    }
                    subsidyKobo = v.Value.SubsidyKobo;
                }
                split = await Commission.ForPayableAsync(read, payable, ct, zeroCommission);
            }

            var (commission, platformShare) = split;
            var dueKobo = Math.Max(0L, payable.TotalKobo - subsidyKobo);
            var effectiveGateway = dueKobo == 0 ? gateways.Get("program") : gateway;
            var paymentId = Guid.CreateVersion7();
            var reference = $"HM-{paymentId:N}";
            var callback = string.IsNullOrWhiteSpace(o.CallbackUrl)
                ? $"{http.Request.Scheme}://{http.Request.Host}/api/v1/payments/return"
                : o.CallbackUrl;
            var init = await effectiveGateway.InitializeAsync(new InitializeCharge(
                reference, o.CustomerEmail(me.Id), dueKobo,
                Subaccounts.UsableBy(effectiveGateway.Name, payable.VendorSubaccount), Math.Min(dueKobo, platformShare), callback), ct);

            await using (var conn = await db.OpenAsync(ct))
            {
                await using var tx = await conn.BeginTransactionAsync(ct);
                if (voucherCode is not null)
                {
                    var redeemed = await VoucherService.RedeemAsync(conn, tx, voucherCode, payable.Kind, payable.Id, me.Id, payable.TotalKobo, clock.GetUtcNow(), ct);
                    if (!redeemed.IsSuccess)
                    {
                        await tx.RollbackAsync(ct);
                        await idempotency.AbandonAsync(me.Id, key, ct);
                        return redeemed.Error!.ToProblem();
                    }
                    subsidyKobo = redeemed.Value;
                    dueKobo = Math.Max(0L, payable.TotalKobo - subsidyKobo);
                }

                await conn.ExecuteAsync(new CommandDefinition("""
                    INSERT INTO payments.payment (id, payable_kind, payable_id, order_id, customer_id, vendor_kind, vendor_id, pharmacy_id, gateway,
                                                  reference, status, amount_kobo, commission_kobo, voucher_code, subsidy_kobo, authorization_url, save_authorization)
                    VALUES (@paymentId, @Kind, @Id, @orderId, @CustomerId, @VendorKind, @VendorId, @pharmacyId, @gateway,
                            @reference, 'initialized', @dueKobo, @commission, @voucherCode, @subsidyKobo, @url, @save)
                    """, new
                {
                    paymentId, payable.Kind, payable.Id, payable.CustomerId, payable.VendorKind, payable.VendorId, dueKobo, commission,
                    voucherCode, subsidyKobo,
                    orderId = kind == PayableKinds.Order ? payable.Id : (Guid?)null,
                    pharmacyId = payable.VendorKind == "pharmacy" ? payable.VendorId : (Guid?)null,
                    gateway = effectiveGateway.Name, reference, url = init.AuthorizationUrl, save = req?.SaveCard ?? false
                }, tx, cancellationToken: ct));
                await tx.CommitAsync(ct);
            }

            var status = "initialized";
            if (effectiveGateway.Name == "program")
                status = await charges.ReconcileAsync(reference, new VerifiedCharge("success", dueKobo, null, false, null), ct);

            var response = new PaymentStarted(paymentId, reference, init.AuthorizationUrl, dueKobo, status, subsidyKobo, payable.TotalKobo);
            await idempotency.CompleteAsync(me.Id, key, response, ct);
            return TypedResults.Ok(response);
        }
        catch (PaymentGatewayException ex)
        {
            await idempotency.AbandonAsync(me.Id, key, ct);
            return Error.Unavailable("gateway_unavailable", $"The payment provider did not respond. Try again. ({ex.Message})").ToProblem();
        }
    }
}

/// <summary>Stores every signed webhook before acting on it, so failures can be retried by the provider or by finance.</summary>
internal sealed class WebhookProcessor(IDbConnectionFactory db, ChargeProcessor charges, Mandates mandates, IRiderPayoutTransfers transfers, IOutbox outbox, ILogger<WebhookProcessor> log)
{
    /// <returns>false when processing failed (the provider will redeliver).</returns>
    public async Task<bool> ReceiveAsync(byte[] body, string provider, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(body);
        var (evt, reference, id) = Describe(provider, doc.RootElement);
        var eventKey = $"{evt}:{reference}:{id}";

        await using var conn = await db.OpenAsync(ct);
        var inboxId = await conn.ExecuteScalarAsync<long?>(new CommandDefinition("""
            INSERT INTO payments.webhook_inbox (gateway, event_key, payload) VALUES (@gateway, @eventKey, @payload::jsonb)
            ON CONFLICT (gateway, event_key) DO UPDATE SET received_at = now() WHERE payments.webhook_inbox.processed_at IS NULL
            RETURNING id
            """, new { gateway = provider, eventKey, payload = System.Text.Encoding.UTF8.GetString(body) }, cancellationToken: ct));
        if (inboxId is null) return true;   // already processed
        return await ProcessAsync(inboxId.Value, evt, reference, ct);
    }

    public async Task<bool> ReprocessAsync(long inboxId, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var row = await conn.QuerySingleOrDefaultAsync<(string Payload, string Gateway)?>(new CommandDefinition(
            "SELECT payload::text, gateway FROM payments.webhook_inbox WHERE id = @inboxId AND processed_at IS NULL", new { inboxId }, cancellationToken: ct));
        if (row is null) return true;
        using var doc = JsonDocument.Parse(row.Value.Payload);
        var (evt, reference, _) = Describe(row.Value.Gateway, doc.RootElement);
        return await ProcessAsync(inboxId, evt, reference, ct);
    }

    private async Task<bool> ProcessAsync(long inboxId, string evt, string? reference, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        try
        {
            switch (evt)
            {
                case "charge.success" when reference is not null: await charges.ChargeSucceededAsync(reference, ct); break;
                case "refund.processed" when reference is not null: await charges.RefundSucceededAsync(reference, ct); break;
                case "direct_debit.authorization.active" when reference is not null: await mandates.ActivateIfApprovedAsync(reference, ct); break;
                case "transfer.success" or "transfer.failed" or "transfer.reversed" when reference is not null:
                    await PublishTransferAsync(reference, ct); break;
            }
            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE payments.webhook_inbox SET processed_at = now(), error = NULL WHERE id = @inboxId", new { inboxId }, cancellationToken: ct));
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError(ex, "Webhook {InboxId} ({Event}) failed", inboxId, evt);
            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE payments.webhook_inbox SET error = left(@error, 2000) WHERE id = @inboxId", new { inboxId, error = ex.Message }, cancellationToken: ct));
            return false;
        }
    }

    /// <summary>Re-reads the transfer. The webhook body is not trusted for status or amount.</summary>
    private async Task PublishTransferAsync(string reference, CancellationToken ct)
    {
        var found = await transfers.FindAsync(reference, ct);
        if (found is null) return;
        await using var conn = await db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await outbox.EnqueueAsync(conn, tx, new RiderPayoutResolved(reference, found.Status, found.AmountKobo, found.ProviderReference, found.Failure), ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>
    /// Event name, the reference we key on, and the provider id, in Paystack's event vocabulary whichever provider sent it.
    /// Paystack: charge.* → data.reference; refund.processed → data.transaction_reference; direct_debit.* and transfer.* → data.reference.
    /// Flutterwave: charge.completed (data.status successful, data.tx_ref) → charge.success; transfer.completed (data.status, data.reference)
    /// → transfer.success or transfer.failed; a refund event with a completed status → refund.processed (data.tx_ref).
    /// Whatever the provider says, the handlers re-read the transaction, transfer or refund from the provider before acting.
    /// </summary>
    internal static (string Event, string? Reference, string Id) Describe(string provider, JsonElement root)
    {
        if (provider == "flutterwave") return DescribeFlutterwave(root);
        var evt = root.GetProperty("event").GetString() ?? "";
        var data = root.GetProperty("data");
        string? Prop(string name) => data.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        var reference = evt.StartsWith("refund.", StringComparison.Ordinal) ? Prop("transaction_reference") : Prop("reference");
        var id = data.TryGetProperty("id", out var idEl) ? idEl.ToString() : Prop("refund_reference") ?? Prop("authorization_code") ?? "";
        return (evt, reference, id);
    }

    private static (string Event, string? Reference, string Id) DescribeFlutterwave(JsonElement root)
    {
        var raw = root.TryGetProperty("event", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() ?? "" : "";
        var data = root.TryGetProperty("data", out var d) ? d : root;
        string? Prop(string name) => data.ValueKind == JsonValueKind.Object && data.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        var id = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("id", out var idEl) ? idEl.ToString() : "";
        var status = (Prop("status") ?? "").ToLowerInvariant();
        if (raw.StartsWith("charge.", StringComparison.Ordinal))
            return (status == "successful" ? "charge.success" : "charge.failed", Prop("tx_ref"), id);
        if (raw.StartsWith("transfer.", StringComparison.Ordinal))
            return (status == "successful" ? "transfer.success" : status == "failed" ? "transfer.failed" : "transfer.pending", Prop("reference"), id);
        if (raw.Contains("refund", StringComparison.OrdinalIgnoreCase) || root.TryGetProperty("FlwRef", out _))
            return (status.StartsWith("completed", StringComparison.Ordinal) ? "refund.processed" : "refund.pending", Prop("tx_ref") ?? Prop("reference"), id);
        return (raw, Prop("tx_ref") ?? Prop("reference"), id);
    }
}

/// <summary>Bank direct-debit mandates (Paystack Direct Debit): start, confirm, store as a reusable authorization.</summary>
internal sealed class Mandates(IDbConnectionFactory db, GatewayRegistry gateways, IFieldEncryption crypto, IOptions<PaymentsOptions> options)
{
    public async Task<MandateStarted> StartAsync(Guid userId, CancellationToken ct)
    {
        var o = options.Value;
        var gateway = gateways.Active;
        var started = await gateway.InitializeMandateAsync(o.CustomerEmail(userId), o.MandateCallbackUrl, ct);
        await using var conn = await db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("""
            INSERT INTO payments.mandate_request (reference, user_id, gateway, redirect_url) VALUES (@Reference, @userId, @gateway, @RedirectUrl)
            """, new { started.Reference, userId, gateway = gateway.Name, started.RedirectUrl }, cancellationToken: ct));
        return new MandateStarted(started.Reference, started.RedirectUrl);
    }

    public async Task<MandateState?> CheckAsync(string reference, Guid userId, CancellationToken ct)
    {
        await using (var conn = await db.OpenAsync(ct))
        {
            var owner = await conn.ExecuteScalarAsync<Guid?>(new CommandDefinition(
                "SELECT user_id FROM payments.mandate_request WHERE reference = @reference", new { reference }, cancellationToken: ct));
            if (owner != userId) return null;
        }
        await ActivateIfApprovedAsync(reference, ct);
        await using var c = await db.OpenAsync(ct);
        return await c.QuerySingleAsync<MandateState>(new CommandDefinition(
            "SELECT reference, status, payment_authorization_id FROM payments.mandate_request WHERE reference = @reference",
            new { reference }, cancellationToken: ct));
    }

    /// <summary>Verifies with the provider (never trusting a webhook body) and stores the mandate once active.</summary>
    public async Task ActivateIfApprovedAsync(string reference, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var pending = await conn.QuerySingleOrDefaultAsync<(Guid UserId, string Gateway)?>(new CommandDefinition(
            "SELECT user_id, gateway FROM payments.mandate_request WHERE reference = @reference AND status = 'pending'", new { reference }, cancellationToken: ct));
        if (pending is not { } found) return;
        var userId = found.UserId;
        var gateway = gateways.Get(found.Gateway);   // the provider the mandate was started with

        var status = await gateway.VerifyMandateAsync(reference, ct);
        if (!status.Active || status.AuthorizationCode is null) return;

        await using var tx = await conn.BeginTransactionAsync(ct);
        var fingerprint = crypto.Fingerprint(status.AuthorizationCode);
        var authorizationId = await conn.ExecuteScalarAsync<Guid?>(new CommandDefinition("""
            INSERT INTO payments.payment_authorization (user_id, gateway, kind, authorization_enc, fingerprint, label)
            VALUES (@userId, @gateway, 'mandate', @enc, @fingerprint, @label)
            ON CONFLICT (user_id, gateway, fingerprint) WHERE revoked_at IS NULL DO NOTHING
            RETURNING id
            """, new { userId, gateway = gateway.Name, enc = crypto.Encrypt(status.AuthorizationCode), fingerprint, label = $"{status.Bank ?? "Bank"} mandate" },
            tx, cancellationToken: ct));
        authorizationId ??= await conn.ExecuteScalarAsync<Guid>(new CommandDefinition("""
            SELECT id FROM payments.payment_authorization WHERE user_id = @userId AND gateway = @gateway AND fingerprint = @fingerprint AND revoked_at IS NULL
            """, new { userId, gateway = gateway.Name, fingerprint }, tx, cancellationToken: ct));
        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE payments.mandate_request SET status = 'active', resolved_at = now(), payment_authorization_id = @authorizationId
            WHERE reference = @reference AND status = 'pending'
            """, new { reference, authorizationId }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
    }
}

/// <summary>Backstop for missed webhooks: checks pending mandates with the provider; gives up after 3 days.</summary>
internal sealed class MandateVerifier(IDbConnectionFactory db, IServiceScopeFactory scopes, IOptions<WorkerOptions> workers, ILogger<MandateVerifier> log)
    : PeriodicWorker(log, workers)
{
    protected override TimeSpan Interval => TimeSpan.FromMinutes(10);

    protected override async Task RunOnceAsync(CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE payments.mandate_request SET status = 'expired', resolved_at = now() WHERE status = 'pending' AND created_at < now() - interval '3 days'",
            cancellationToken: ct));
        var pending = (await conn.QueryAsync<string>(new CommandDefinition(
            "SELECT reference FROM payments.mandate_request WHERE status = 'pending' ORDER BY created_at LIMIT 100", cancellationToken: ct))).AsList();

        await using var scope = scopes.CreateAsyncScope();
        var mandates = scope.ServiceProvider.GetRequiredService<Mandates>();
        foreach (var reference in pending)
        {
            try { await mandates.ActivateIfApprovedAsync(reference, ct); }
            catch (PaymentGatewayException ex) { log.LogWarning(ex, "Mandate {Reference} check failed", reference); }
        }
    }
}

/// <summary>Processed webhooks are evidence for disputes and audits; kept 13 months, then removed.</summary>
internal sealed class PaymentsRetention(IDbConnectionFactory db, IOptions<WorkerOptions> workers, ILogger<PaymentsRetention> log)
    : PeriodicWorker(log, workers)
{
    protected override TimeSpan Interval => TimeSpan.FromHours(12);

    protected override async Task RunOnceAsync(CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            "DELETE FROM payments.webhook_inbox WHERE processed_at < now() - interval '13 months'", cancellationToken: ct));
    }
}
