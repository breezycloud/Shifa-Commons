using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HealthMarket.Modules.Payments;
using HealthMarket.Modules.Refills;
using Microsoft.Extensions.DependencyInjection;

namespace HealthMarket.IntegrationTests;

[Collection(nameof(ApiCollection))]
public sealed class RefillChargingTests(ApiFactory api)
{
    private const string WuseCare = "0190a001-0000-7000-8000-000000000001";
    private const string Multivitamin = "0190a002-0000-7000-8000-000000000009";
    private static readonly object Address = new { line1 = "Plot 14, Adetokunbo Ademola Cres", landmark = "near Sheraton", lat = 9.07, lng = 7.485 };

    private sealed record Setup(HttpClient Customer, Guid CustomerId, Guid PlanId, Guid PaymentMethodId)
    {
        /// <summary>SQL parameters (the record itself carries an HttpClient Dapper cannot bind).</summary>
        public object Args => new { CustomerId, PlanId, PaymentMethodId };
    }

    private RefillCharger Charger => api.Services.GetRequiredService<RefillCharger>();
    private FakeGateway Gateway => api.Services.GetRequiredService<HealthMarket.Modules.Payments.FakeGateway>();

    private static HttpRequestMessage Post(string url, object body, string? idempotencyKey = null)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        if (idempotencyKey is not null) req.Headers.Add("Idempotency-Key", idempotencyKey);
        return req;
    }

    /// <summary>Customer buys once, ticks "save card", then opts in to a 30-day refill that is due today.</summary>
    private async Task<Setup> CustomerWithDuePlanAsync(string phone, bool dueToday = true)
    {
        Assert.SkipUnless(api.Available, "PostgreSQL with PostGIS not reachable (set HM_TEST_PG).");
        await api.ExecAsync("UPDATE pharmacy.listing SET stock_qty = 100 WHERE pharmacy_id = @p AND product_id = @x",
            new { p = Guid.Parse(WuseCare), x = Guid.Parse(Multivitamin) });
        var customer = await api.SignInAsync(phone);
        var orderId = (await (await customer.SendAsync(Post("/api/v1/orders",
            new { pharmacyId = WuseCare, items = new[] { new { productId = Multivitamin, qty = 1 } }, fulfilment = "delivery", deliveryAddress = Address },
            $"first-{phone}"))).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var reference = (await (await customer.SendAsync(Post($"/api/v1/orders/{orderId}/pay", new { saveCard = true }, $"pay-{phone}")))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("reference").GetString();
        await api.CreateClient().PostAsync($"/api/v1/dev/payments/{reference}/succeed", null);
        await api.DrainOutboxAsync();

        var methods = await customer.GetFromJsonAsync<JsonElement[]>("/api/v1/payment-methods");
        var methodId = Assert.Single(methods!).GetProperty("id").GetGuid();

        var created = await customer.SendAsync(Post("/api/v1/refill-plans", new
        {
            pharmacyId = WuseCare, items = new[] { new { productId = Multivitamin, qty = 1 } }, intervalDays = 30,
            firstRunOn = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(2)), paymentAuthorizationId = methodId, deliveryAddress = Address,
            maxPriceIncreasePercent = 10
        }));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var planId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        // Fast-forward: the refill is due today (Abuja date).
        if (dueToday) await api.ExecAsync("UPDATE refills.plan SET next_run_on = (now() AT TIME ZONE 'Africa/Lagos')::date WHERE id = @planId", new { planId });
        var customerId = await api.ScalarAsync<Guid>("SELECT id FROM identity.app_user WHERE phone_e164 = @phone", new { phone });
        return new Setup(customer, customerId, planId, methodId);
    }

    private async Task<int> RunChargerAsync()
    {
        var n = await Charger.ChargeDueAsync(CancellationToken.None);
        await api.DrainOutboxAsync();
        return n;
    }

    private Task<string> RunStatusAsync(Guid planId) =>
        api.ScalarAsync<string>("SELECT status FROM refills.run WHERE plan_id = @planId ORDER BY run_on DESC LIMIT 1", new { planId });

    private async Task<string?> HoldAsync(Guid planId)
    {
        await using var conn = new Npgsql.NpgsqlConnection(api.ConnectionString);
        return await Dapper.SqlMapper.ExecuteScalarAsync<string?>(conn, "SELECT hold_reason FROM refills.plan WHERE id = @planId", new { planId });
    }

    /// <summary>Forget the retry back-off: pretend the last failed attempt was yesterday.</summary>
    private Task NextDayAsync(Guid planId) =>
        api.ExecAsync("UPDATE refills.run SET updated_at = now() - interval '21 hours' WHERE plan_id = @planId", new { planId });

    [Fact]
    public async Task Due_refill_is_ordered_charged_and_scheduled_once()
    {
        var s = await CustomerWithDuePlanAsync("+2348032220001");

        Assert.Equal(1, await RunChargerAsync());

        Assert.Equal("succeeded", await RunStatusAsync(s.PlanId));
        var orderId = await api.ScalarAsync<Guid>("SELECT order_id FROM refills.run WHERE plan_id = @PlanId", s.Args);
        Assert.Equal("placed", await api.ScalarAsync<string>("SELECT status FROM orders.customer_order WHERE id = @orderId", new { orderId }));
        Assert.Equal("refill", await api.ScalarAsync<string>("SELECT source FROM orders.customer_order WHERE id = @orderId", new { orderId }));
        Assert.Equal(30, await api.ScalarAsync<int>(
            "SELECT next_run_on - (now() AT TIME ZONE 'Africa/Lagos')::date FROM refills.plan WHERE id = @PlanId", s.Args));
        Assert.True(await api.ScalarAsync<long>("SELECT last_subtotal_kobo FROM refills.plan WHERE id = @PlanId", s.Args) > 0);

        // Running again finds nothing to do: no second order, no second charge.
        Assert.Equal(0, await RunChargerAsync());
        Assert.Equal(1, await api.ScalarAsync<int>(
            "SELECT count(*)::int FROM payments.payment WHERE order_id = @orderId AND status = 'succeeded'", new { orderId }));
    }

    [Fact]
    public async Task Card_is_saved_only_when_the_customer_asks()
    {
        var s = await CustomerWithDuePlanAsync("+2348032220002", dueToday: false);
        var orderId = (await (await s.Customer.SendAsync(Post("/api/v1/orders",
            new { pharmacyId = WuseCare, items = new[] { new { productId = Multivitamin, qty = 1 } }, fulfilment = "pickup" }, "no-save-order")))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var reference = (await (await s.Customer.SendAsync(Post($"/api/v1/orders/{orderId}/pay", new { }, "no-save-pay")))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("reference").GetString();
        await api.CreateClient().PostAsync($"/api/v1/dev/payments/{reference}/succeed", null);

        Assert.Single((await s.Customer.GetFromJsonAsync<JsonElement[]>("/api/v1/payment-methods"))!);
        var stored = await api.ScalarAsync<byte[]>("SELECT authorization_enc FROM payments.payment_authorization WHERE id = @PaymentMethodId", s.Args);
        Assert.DoesNotContain("AUTH_fake", System.Text.Encoding.UTF8.GetString(stored));   // encrypted at rest
    }

    [Fact]
    public async Task Declined_card_is_retried_on_later_days_then_held_and_recovers_with_a_new_card()
    {
        var s = await CustomerWithDuePlanAsync("+2348032220003");
        var stockBefore = await api.ScalarAsync<int>("SELECT stock_qty FROM pharmacy.listing WHERE pharmacy_id = @p AND product_id = @x",
            new { p = Guid.Parse(WuseCare), x = Guid.Parse(Multivitamin) });

        Gateway.DeclineNextCharge = true;
        Assert.Equal(1, await RunChargerAsync());
        Assert.Equal("failed", await RunStatusAsync(s.PlanId));
        Assert.Equal(stockBefore, await api.ScalarAsync<int>("SELECT stock_qty FROM pharmacy.listing WHERE pharmacy_id = @p AND product_id = @x",
            new { p = Guid.Parse(WuseCare), x = Guid.Parse(Multivitamin) }));   // declined order released its stock
        Assert.Equal(0, await RunChargerAsync());                                 // back-off: not again the same day

        for (var attempt = 2; attempt <= 3; attempt++)
        {
            await NextDayAsync(s.PlanId);
            Gateway.DeclineNextCharge = true;
            Assert.Equal(1, await RunChargerAsync());
        }
        Assert.Equal("payment_failed", await HoldAsync(s.PlanId));
        Assert.Equal("held", await RunStatusAsync(s.PlanId));
        Assert.Equal(3, await api.ScalarAsync<int>(
            "SELECT count(*)::int FROM orders.customer_order WHERE customer_id = @CustomerId AND source = 'refill' AND status = 'cancelled'", s.Args));

        // Patient confirms a payment method: the hold is released and the refill goes through.
        Assert.Equal(HttpStatusCode.NoContent, (await s.Customer.PutAsJsonAsync($"/api/v1/refill-plans/{s.PlanId}/payment-method",
            new { paymentAuthorizationId = s.PaymentMethodId })).StatusCode);
        Assert.Null(await HoldAsync(s.PlanId));
        Assert.Equal(1, await RunChargerAsync());
        Assert.Equal("succeeded", await RunStatusAsync(s.PlanId));
    }

    [Fact]
    public async Task Price_rise_beyond_the_limit_holds_without_ordering_until_the_patient_accepts()
    {
        var s = await CustomerWithDuePlanAsync("+2348032220004");
        await api.ExecAsync("UPDATE refills.plan SET last_subtotal_kobo = 500000 WHERE id = @PlanId", s.Args);   // ₦5,000 last time; now ₦11,200
        var ordersBefore = await api.ScalarAsync<int>("SELECT count(*)::int FROM orders.customer_order WHERE customer_id = @CustomerId", s.Args);

        Assert.Equal(1, await RunChargerAsync());
        Assert.Equal("price_increase", await HoldAsync(s.PlanId));
        Assert.Equal(ordersBefore, await api.ScalarAsync<int>("SELECT count(*)::int FROM orders.customer_order WHERE customer_id = @CustomerId", s.Args));

        var plan = (await s.Customer.GetFromJsonAsync<JsonElement[]>("/api/v1/refill-plans"))!.Single(p => p.GetProperty("id").GetGuid() == s.PlanId);
        Assert.Equal("price_increase", plan.GetProperty("holdReason").GetString());
        Assert.False(string.IsNullOrWhiteSpace(plan.GetProperty("pharmacyName").GetString()));
        Assert.All(plan.GetProperty("items").EnumerateArray(), i => Assert.NotEqual("Unavailable product", i.GetProperty("name").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(plan.GetProperty("deliveryLine").GetString()));

        Assert.Equal(HttpStatusCode.NoContent, (await s.Customer.PostAsync($"/api/v1/refill-plans/{s.PlanId}/resume", null)).StatusCode);
        Assert.Equal(1, await RunChargerAsync());
        Assert.Equal("succeeded", await RunStatusAsync(s.PlanId));
    }

    [Fact]
    public async Task Invalid_prescription_holds_before_anything_is_ordered_or_charged()
    {
        var s = await CustomerWithDuePlanAsync("+2348032220005");
        await api.ExecAsync("UPDATE refills.plan SET prescription_id = @rx WHERE id = @PlanId", new { s.PlanId, rx = Guid.NewGuid() });

        Assert.Equal(1, await RunChargerAsync());
        Assert.Equal("prescription_invalid", await HoldAsync(s.PlanId));
        Assert.Equal(0, await api.ScalarAsync<int>(
            "SELECT count(*)::int FROM orders.customer_order WHERE customer_id = @CustomerId AND source = 'refill'", s.Args));
    }

    [Fact]
    public async Task Removed_card_holds_the_plan_and_cancels_the_unpaid_order()
    {
        var s = await CustomerWithDuePlanAsync("+2348032220006");
        Assert.Equal(HttpStatusCode.NoContent, (await s.Customer.DeleteAsync($"/api/v1/payment-methods/{s.PaymentMethodId}")).StatusCode);

        Assert.Equal(1, await RunChargerAsync());
        Assert.Equal("payment_method_unavailable", await HoldAsync(s.PlanId));
        Assert.Equal("cancelled", await api.ScalarAsync<string>(
            "SELECT status FROM orders.customer_order WHERE customer_id = @CustomerId AND source = 'refill'", s.Args));
    }
}
