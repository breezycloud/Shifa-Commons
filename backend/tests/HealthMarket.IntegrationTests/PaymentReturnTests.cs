using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HealthMarket.Modules.Payments;
using Microsoft.Extensions.DependencyInjection;

namespace HealthMarket.IntegrationTests;

[Collection(nameof(ApiCollection))]
public sealed class PaymentReturnTests(ApiFactory api)
{
    private const string WuseCare = "0190a001-0000-7000-8000-000000000001";
    private const string Ibuprofen = "0190a002-0000-7000-8000-000000000002";

    private void RequireDatabase() => Assert.SkipUnless(api.Available, "PostgreSQL with PostGIS not reachable (set HM_TEST_PG).");

    private static HttpRequestMessage Post(string url, object body, string key)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        req.Headers.Add("Idempotency-Key", key);
        return req;
    }

    /// <summary>An order with a started payment the customer has not finished: returns (order id, payment reference).</summary>
    private async Task<(Guid OrderId, string Reference)> StartedPaymentAsync(string phone, string key)
    {
        await api.ExecAsync("UPDATE pharmacy.listing SET stock_qty = 50 WHERE pharmacy_id = @p AND product_id = @x", new { p = Guid.Parse(WuseCare), x = Guid.Parse(Ibuprofen) });
        var customer = await api.SignInAsync(phone);
        var order = await (await customer.SendAsync(Post("/api/v1/orders", new
        {
            pharmacyId = WuseCare, items = new[] { new { productId = Ibuprofen, qty = 1 } }, fulfilment = "delivery",
            deliveryAddress = new { line1 = "Plot 9, Aminu Kano Cres", landmark = (string?)null, lat = 9.0805, lng = 7.4685 }
        }, $"{key}-order"))).Content.ReadFromJsonAsync<JsonElement>();
        var orderId = order.GetProperty("id").GetGuid();
        var reference = (await (await customer.SendAsync(Post($"/api/v1/orders/{orderId}/pay", new { }, $"{key}-pay"))).Content
            .ReadFromJsonAsync<JsonElement>()).GetProperty("reference").GetString()!;
        return (orderId, reference);
    }

    private async Task<string> StatusOfAsync(string phone, Guid orderId) =>
        (await (await api.SignInAsync(phone)).GetFromJsonAsync<JsonElement>($"/api/v1/orders/{orderId}")).GetProperty("status").GetString()!;

    [Fact]
    public async Task A_paid_order_returns_a_plain_confirmation_page_that_is_safe_to_serve()
    {
        RequireDatabase();
        var (_, reference) = await StartedPaymentAsync("+2348031110811", "ret-paid");
        await api.CreateClient().PostAsync($"/api/v1/dev/payments/{reference}/succeed", null);

        var res = await api.CreateClient().GetAsync($"/api/v1/payments/return?reference={reference}&trxref={reference}");
        var html = await res.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.StartsWith("text/html", res.Content.Headers.ContentType!.ToString());
        Assert.Contains("Payment received", html);
        Assert.Contains("₦", html);
        Assert.Contains("your order", html);
        Assert.DoesNotContain("http-equiv=\"refresh\"", html);   // nothing left to wait for
        Assert.Contains("no-store", res.Headers.CacheControl!.ToString());
        Assert.Contains("default-src 'none'", res.Headers.GetValues("Content-Security-Policy").Single());
        Assert.DoesNotContain("<script", html);
    }

    [Fact]
    public async Task When_the_webhook_is_late_the_page_asks_the_provider_and_catches_up()
    {
        RequireDatabase();
        const string phone = "+2348031110812";
        var (orderId, reference) = await StartedPaymentAsync(phone, "ret-late");
        Assert.Equal("pending_payment", await StatusOfAsync(phone, orderId));

        // The customer paid, but our webhook has not arrived: only the provider knows.
        (api.Services.GetRequiredService<HealthMarket.Modules.Payments.FakeGateway>()).Complete(reference);
        var html = await (await api.CreateClient().GetAsync($"/api/v1/payments/return?reference={reference}")).Content.ReadAsStringAsync();
        await api.DrainOutboxAsync();

        Assert.Contains("Payment received", html);
        Assert.Equal("placed", await StatusOfAsync(phone, orderId));
    }

    [Fact]
    public async Task While_the_payment_is_unconfirmed_the_page_keeps_checking_and_then_tells_the_customer_to_go_back()
    {
        RequireDatabase();
        var (_, reference) = await StartedPaymentAsync("+2348031110813", "ret-wait");

        var waiting = await (await api.CreateClient().GetAsync($"/api/v1/payments/return?reference={reference}&n=2")).Content.ReadAsStringAsync();
        Assert.Contains("Confirming your payment", waiting);
        Assert.Contains($"url=return?reference={reference}&amp;n=3", waiting);   // checks again in 3 seconds

        var gaveUp = await (await api.CreateClient().GetAsync($"/api/v1/payments/return?reference={reference}&n=10")).Content.ReadAsStringAsync();
        Assert.Contains("have not received your payment yet", gaveUp);
        Assert.DoesNotContain("http-equiv=\"refresh\"", gaveUp);
    }

    [Fact]
    public async Task An_unfinished_checkout_is_not_marked_failed_and_paying_it_later_still_confirms_the_order()
    {
        RequireDatabase();
        const string phone = "+2348031110814";
        var (orderId, reference) = await StartedPaymentAsync(phone, "ret-abandoned");

        // The provider calls a checkout the customer has not paid yet "abandoned". They can still pay it.
        await api.CreateClient().GetAsync($"/api/v1/payments/return?reference={reference}");
        await api.CreateClient().GetAsync($"/api/v1/payments/return?reference={reference}&n=4");
        Assert.Equal("initialized", await api.ScalarAsync<string>("SELECT status FROM payments.payment WHERE reference = @reference", new { reference }));

        await api.CreateClient().PostAsync($"/api/v1/dev/payments/{reference}/succeed", null);   // they pay, the webhook arrives
        await api.DrainOutboxAsync();
        Assert.Equal("succeeded", await api.ScalarAsync<string>("SELECT status FROM payments.payment WHERE reference = @reference", new { reference }));
        Assert.Equal("placed", await StatusOfAsync(phone, orderId));
    }

    [Fact]
    public async Task A_payment_wrongly_left_failed_is_put_right_when_the_provider_confirms_it()
    {
        RequireDatabase();
        const string phone = "+2348031110815";
        var (orderId, reference) = await StartedPaymentAsync(phone, "ret-stale");
        await api.ExecAsync("UPDATE payments.payment SET status = 'failed' WHERE reference = @reference", new { reference });   // how an earlier version could leave it

        await api.CreateClient().PostAsync($"/api/v1/dev/payments/{reference}/succeed", null);
        await api.DrainOutboxAsync();

        Assert.Equal("succeeded", await api.ScalarAsync<string>("SELECT status FROM payments.payment WHERE reference = @reference", new { reference }));
        Assert.Equal("placed", await StatusOfAsync(phone, orderId));
        Assert.True(await api.ScalarAsync<int>("SELECT count(*)::int FROM payments.ledger_entry WHERE txn_id = (SELECT id FROM payments.payment WHERE reference = @reference)", new { reference }) > 0);   // and the money is in the ledger
    }

    [Fact]
    public async Task Unknown_or_malformed_references_get_a_clean_page_and_nothing_is_echoed_back()
    {
        RequireDatabase();
        var client = api.CreateClient();

        var unknown = await client.GetAsync("/api/v1/payments/return?reference=HM-doesnotexist0000");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Contains("could not find", await unknown.Content.ReadAsStringAsync());

        foreach (var bad in new[] { "", "<script>alert(1)</script>", "x'; DROP TABLE payments.payment;--", new string('a', 500) })
        {
            var res = await client.GetAsync($"/api/v1/payments/return?reference={Uri.EscapeDataString(bad)}");
            var html = await res.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
            Assert.DoesNotContain("<script>", html);
            Assert.DoesNotContain("DROP TABLE", html);
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/v1/payments/return")).StatusCode);
    }

    [Fact]
    public async Task The_bank_approval_return_page_always_answers_and_never_fails_on_a_bad_reference()
    {
        RequireDatabase();
        var client = api.CreateClient();
        var ok = await client.GetAsync("/api/v1/payments/mandate-return?reference=MD-nothinghere123");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Contains("Thank you", await ok.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/payments/mandate-return")).StatusCode);
    }

    [Theory]
    [InlineData("kora://payment-return", "kora://payment-return")]
    [InlineData("https://app.example.ng/orders", "https://app.example.ng/orders")]
    [InlineData("javascript:alert(1)", null)]
    [InlineData("data:text/html,<script>1</script>", null)]
    [InlineData("not a url", null)]
    [InlineData("", null)]
    public void The_back_to_the_app_link_is_never_script(string configured, string? expected) =>
        Assert.Equal(expected, ReturnPages.SafeAppUrl(configured));
}
