using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace HealthMarket.IntegrationTests;

[Collection(nameof(ApiCollection))]
public sealed class MarketplaceFlowTests(ApiFactory api)
{
    // Fictional sample data from Scripts/Seed (IDs are fixed).
    private const string WuseCare = "0190a001-0000-7000-8000-000000000001";
    private const string JabiLakeside = "0190a001-0000-7000-8000-000000000002";
    private const string Paracetamol = "0190a002-0000-7000-8000-000000000001";
    private const string Amlodipine = "0190a002-0000-7000-8000-000000000006";
    private const string Multivitamin = "0190a002-0000-7000-8000-000000000009";
    private const string Pharmacist = "+2348000000002";
    private static readonly object Address = new { line1 = "Plot 14, Adetokunbo Ademola Cres", landmark = "near Sheraton", lat = 9.07, lng = 7.485 };

    private void RequireDatabase() => Assert.SkipUnless(api.Available, "PostgreSQL with PostGIS not reachable (set HM_TEST_PG).");

    /// <summary>Sample stock levels are pseudo-random; tests that buy something set their own.</summary>
    private Task StockAsync(string pharmacy, string product, int qty) =>
        api.ExecAsync("UPDATE pharmacy.listing SET stock_qty = @qty WHERE pharmacy_id = @p AND product_id = @x",
            new { qty, p = Guid.Parse(pharmacy), x = Guid.Parse(product) });

    private static HttpRequestMessage Post(string url, object body, string? idempotencyKey = null)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        if (idempotencyKey is not null) req.Headers.Add("Idempotency-Key", idempotencyKey);
        return req;
    }

    [Fact]
    public async Task Search_tolerates_typos_and_only_shows_stock_nearby()
    {
        RequireDatabase();
        var client = api.CreateClient();

        var near = await client.GetFromJsonAsync<JsonElement[]>("/api/v1/products/search?q=paracetmol&lat=9.0765&lng=7.47");
        Assert.Contains(near!, h => h.GetProperty("name").GetString() == "Paracetamol");

        // Lagos is far outside every Abuja pharmacy's radius.
        var lagos = await client.GetFromJsonAsync<JsonElement[]>("/api/v1/products/search?q=paracetamol&lat=6.5244&lng=3.3792");
        Assert.Empty(lagos!);
    }

    [Fact]
    public async Task A_failed_sign_in_text_is_a_clear_503_and_does_not_lock_the_person_out()
    {
        RequireDatabase();
        var client = api.CreateClient();
        const string phone = "+2348031110950";

        api.Sms.FailFor = phone;
        try
        {
            var down = await client.PostAsJsonAsync("/api/v1/auth/otp/request", new { phone });
            Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, down.StatusCode);
            Assert.Equal("sms_unavailable", (await down.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        }
        finally { api.Sms.FailFor = null; }

        // The provider is back: the person asks again at once (no resend cool-down for a text they never got) and can sign in.
        var again = await client.PostAsJsonAsync("/api/v1/auth/otp/request", new { phone });
        Assert.Equal(System.Net.HttpStatusCode.Accepted, again.StatusCode);
        Assert.Single(api.Sms.Sent, m => m.Phone == phone);
    }

    [Fact]
    public async Task Popular_lists_over_the_counter_stock_nearby_without_a_search_term()
    {
        RequireDatabase();
        var client = api.CreateClient();

        var near = await client.GetFromJsonAsync<JsonElement[]>("/api/v1/products/popular?lat=9.0765&lng=7.47&limit=5");
        Assert.NotEmpty(near!);
        Assert.True(near!.Length <= 5);
        Assert.All(near, h => Assert.False(h.GetProperty("rxRequired").GetBoolean()));

        var lagos = await client.GetFromJsonAsync<JsonElement[]>("/api/v1/products/popular?lat=6.5244&lng=3.3792");
        Assert.Empty(lagos!);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, (await client.GetAsync("/api/v1/products/popular?lat=99&lng=7")).StatusCode);
    }

    [Fact]
    public async Task Order_is_idempotent_paid_placed_and_posted_to_a_balanced_ledger()
    {
        RequireDatabase();
        await StockAsync(WuseCare, Multivitamin, 50);
        await StockAsync(WuseCare, Paracetamol, 50);
        var customer = await api.SignInAsync("+2348031110001");
        var body = new { pharmacyId = WuseCare, items = new[] { new { productId = Multivitamin, qty = 2 }, new { productId = Paracetamol, qty = 1 } },
                         fulfilment = "delivery", deliveryAddress = Address };

        var first = await customer.SendAsync(Post("/api/v1/orders", body, "flow-order-1"));
        var replay = await customer.SendAsync(Post("/api/v1/orders", body, "flow-order-1"));
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        var order = await first.Content.ReadFromJsonAsync<JsonElement>();
        var orderId = order.GetProperty("id").GetGuid();
        Assert.Equal(orderId, (await replay.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());
        Assert.Equal(1, await api.ScalarAsync<int>("SELECT count(*)::int FROM orders.customer_order WHERE customer_id = (SELECT id FROM identity.app_user WHERE phone_e164 = '+2348031110001')"));

        var pay = await (await customer.SendAsync(Post($"/api/v1/orders/{orderId}/pay", new { }, "flow-pay-1"))).Content.ReadFromJsonAsync<JsonElement>();
        var reference = pay.GetProperty("reference").GetString();
        Assert.Equal(HttpStatusCode.NoContent, (await api.CreateClient().PostAsync($"/api/v1/dev/payments/{reference}/succeed", null)).StatusCode);
        await api.DrainOutboxAsync();

        var placed = await customer.GetFromJsonAsync<JsonElement>($"/api/v1/orders/{orderId}");
        Assert.Equal("placed", placed.GetProperty("status").GetString());

        var debits = await api.ScalarAsync<long>("SELECT sum(amount_kobo) FROM payments.ledger_entry WHERE direction = 'D'");
        var credits = await api.ScalarAsync<long>("SELECT sum(amount_kobo) FROM payments.ledger_entry WHERE direction = 'C'");
        Assert.Equal(debits, credits);
        Assert.Equal(placed.GetProperty("totalKobo").GetInt64(), await api.ScalarAsync<long>(
            "SELECT sum(amount_kobo) FROM payments.ledger_entry WHERE direction = 'D' AND txn_id = (SELECT id FROM payments.payment WHERE reference = @reference)",
            new { reference }));
    }

    [Fact]
    public async Task Concurrent_orders_never_oversell_the_last_unit()
    {
        RequireDatabase();
        await StockAsync(JabiLakeside, Paracetamol, 1);
        var customer = await api.SignInAsync("+2348031110002");

        var attempts = Enumerable.Range(0, 8).Select(i => customer.SendAsync(Post("/api/v1/orders",
            new { pharmacyId = JabiLakeside, items = new[] { new { productId = Paracetamol, qty = 1 } }, fulfilment = "pickup" }, $"race-{i:D4}-key")));
        var results = await Task.WhenAll(attempts);

        Assert.Single(results, r => r.StatusCode == HttpStatusCode.Created);
        Assert.All(results.Where(r => r.StatusCode != HttpStatusCode.Created), r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
        Assert.Equal(0, await api.ScalarAsync<int>("SELECT stock_qty FROM pharmacy.listing WHERE pharmacy_id = @p AND product_id = @x",
            new { p = Guid.Parse(JabiLakeside), x = Guid.Parse(Paracetamol) }));
    }

    [Fact]
    public async Task Prescription_only_medicine_needs_an_approved_prescription()
    {
        RequireDatabase();
        var customer = await api.SignInAsync("+2348031110003");
        var res = await customer.SendAsync(Post("/api/v1/orders",
            new { pharmacyId = WuseCare, items = new[] { new { productId = Amlodipine, qty = 1 } }, fulfilment = "pickup" }, "rx-block-1"));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, res.StatusCode);
        Assert.Equal("prescription_required", (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Pharmacist_moves_the_order_and_cannot_touch_another_pharmacy()
    {
        RequireDatabase();
        await StockAsync(WuseCare, Multivitamin, 50);
        var customer = await api.SignInAsync("+2348031110004");
        var created = await (await customer.SendAsync(Post("/api/v1/orders",
            new { pharmacyId = WuseCare, items = new[] { new { productId = Multivitamin, qty = 1 } }, fulfilment = "delivery", deliveryAddress = Address },
            "pharm-flow-1"))).Content.ReadFromJsonAsync<JsonElement>();
        var orderId = created.GetProperty("id").GetGuid();
        var reference = (await (await customer.SendAsync(Post($"/api/v1/orders/{orderId}/pay", new { }, "pharm-pay-1"))).Content
            .ReadFromJsonAsync<JsonElement>()).GetProperty("reference").GetString();
        await api.CreateClient().PostAsync($"/api/v1/dev/payments/{reference}/succeed", null);
        await api.DrainOutboxAsync();

        var pharmacist = await api.SignInAsync(Pharmacist);
        Assert.Equal(HttpStatusCode.Forbidden, (await pharmacist.GetAsync($"/api/v1/partner/pharmacies/{JabiLakeside}/orders")).StatusCode);

        // The partner app's workspace list and catalogue search.
        var mine = (await pharmacist.GetFromJsonAsync<JsonElement[]>("/api/v1/partner/pharmacies/mine"))!;
        var wuse = mine.Single(p => p.GetProperty("id").GetGuid() == Guid.Parse(WuseCare));
        Assert.Contains("pharmacist", wuse.GetProperty("roles").EnumerateArray().Select(r => r.GetString()));
        Assert.Contains("pharmacy_owner", wuse.GetProperty("roles").EnumerateArray().Select(r => r.GetString()));
        Assert.DoesNotContain(mine, p => p.GetProperty("id").GetGuid() == Guid.Parse(JabiLakeside));
        var catalogue = (await pharmacist.GetFromJsonAsync<JsonElement[]>($"/api/v1/partner/pharmacies/{WuseCare}/catalogue?q=paracetamol"))!;
        Assert.True(catalogue.Single(c => c.GetProperty("productId").GetGuid() == Guid.Parse(Paracetamol)).GetProperty("listed").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, (await pharmacist.GetAsync($"/api/v1/partner/pharmacies/{JabiLakeside}/catalogue")).StatusCode);

        foreach (var action in new[] { "accept", "ready" })
            Assert.Equal(HttpStatusCode.NoContent, (await pharmacist.SendAsync(Post($"/api/v1/partner/orders/{orderId}/{action}", new { }))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await pharmacist.SendAsync(Post($"/api/v1/partner/orders/{orderId}/accept", new { }))).StatusCode);

        await api.DrainOutboxAsync();
        Assert.Equal("pending", await api.ScalarAsync<string>("SELECT status FROM delivery.job WHERE order_id = @orderId", new { orderId }));
    }

    [Fact]
    public async Task Rejecting_a_paid_order_restocks_and_requests_a_refund()
    {
        RequireDatabase();
        await StockAsync(WuseCare, Multivitamin, 50);
        var customer = await api.SignInAsync("+2348031110005");
        var stockBefore = await api.ScalarAsync<int>("SELECT stock_qty FROM pharmacy.listing WHERE pharmacy_id = @p AND product_id = @x",
            new { p = Guid.Parse(WuseCare), x = Guid.Parse(Multivitamin) });

        var orderId = (await (await customer.SendAsync(Post("/api/v1/orders",
            new { pharmacyId = WuseCare, items = new[] { new { productId = Multivitamin, qty = 3 } }, fulfilment = "pickup" }, "reject-1")))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var reference = (await (await customer.SendAsync(Post($"/api/v1/orders/{orderId}/pay", new { }, "reject-pay-1"))).Content
            .ReadFromJsonAsync<JsonElement>()).GetProperty("reference").GetString();
        await api.CreateClient().PostAsync($"/api/v1/dev/payments/{reference}/succeed", null);
        await api.DrainOutboxAsync();

        var pharmacist = await api.SignInAsync(Pharmacist);
        Assert.Equal(HttpStatusCode.BadRequest, (await pharmacist.SendAsync(Post($"/api/v1/partner/orders/{orderId}/reject", new { }))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await pharmacist.SendAsync(Post($"/api/v1/partner/orders/{orderId}/reject", new { reason = "Out of date stock" }))).StatusCode);
        await api.DrainOutboxAsync();

        Assert.Equal(stockBefore, await api.ScalarAsync<int>("SELECT stock_qty FROM pharmacy.listing WHERE pharmacy_id = @p AND product_id = @x",
            new { p = Guid.Parse(WuseCare), x = Guid.Parse(Multivitamin) }));
        Assert.Equal("processing", await api.ScalarAsync<string>("SELECT status FROM payments.refund WHERE order_id = @orderId", new { orderId }));
    }

    [Fact]
    public async Task A_provider_that_confirms_the_refund_in_its_answer_settles_it_at_once()
    {
        RequireDatabase();
        await StockAsync(WuseCare, Multivitamin, 50);
        var customer = await api.SignInAsync("+2348031130011");
        var orderId = (await (await customer.SendAsync(Post("/api/v1/orders",
            new { pharmacyId = WuseCare, items = new[] { new { productId = Multivitamin, qty = 1 } }, fulfilment = "pickup" }, "instant-refund-1")))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var reference = (await (await customer.SendAsync(Post($"/api/v1/orders/{orderId}/pay", new { }, "instant-refund-pay-1"))).Content
            .ReadFromJsonAsync<JsonElement>()).GetProperty("reference").GetString();
        await api.CreateClient().PostAsync($"/api/v1/dev/payments/{reference}/succeed", null);
        await api.DrainOutboxAsync();

        var gateway = api.Services.GetRequiredService<HealthMarket.Modules.Payments.FakeGateway>();
        gateway.RefundsConfirmAtOnce = true;
        try
        {
            var pharmacist = await api.SignInAsync(Pharmacist);
            Assert.Equal(HttpStatusCode.NoContent, (await pharmacist.SendAsync(Post($"/api/v1/partner/orders/{orderId}/reject", new { reason = "Out of stock" }))).StatusCode);
            await api.DrainOutboxAsync();
        }
        finally { gateway.RefundsConfirmAtOnce = false; }

        Assert.Equal("succeeded", await api.ScalarAsync<string>("SELECT status FROM payments.refund WHERE order_id = @orderId", new { orderId }));
        Assert.Equal("refunded", await api.ScalarAsync<string>("SELECT status FROM payments.payment WHERE order_id = @orderId", new { orderId }));
    }

    [Fact]
    public async Task Reusing_a_rotated_refresh_token_ends_the_session()
    {
        RequireDatabase();
        var client = api.CreateClient();
        const string phone = "+2348031110008";
        var challenge = await (await client.PostAsJsonAsync("/api/v1/auth/otp/request", new { phone })).Content.ReadFromJsonAsync<ApiFactory.Challenge>();
        var tokens = await (await client.PostAsJsonAsync("/api/v1/auth/otp/verify", new { challenge!.ChallengeId, phone, code = "123456" }))
            .Content.ReadFromJsonAsync<ApiFactory.Tokens>();

        var rotated = await (await client.PostAsJsonAsync("/api/v1/auth/token/refresh", new { tokens!.RefreshToken })).Content.ReadFromJsonAsync<ApiFactory.Tokens>();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/v1/auth/token/refresh", new { tokens.RefreshToken })).StatusCode);
        // The theft response revoked the whole family, including the newest token.
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/v1/auth/token/refresh", new { rotated!.RefreshToken })).StatusCode);
    }

    [Fact]
    public async Task Wrong_otp_attempts_lock_the_code()
    {
        RequireDatabase();
        var client = api.CreateClient();
        const string phone = "+2348031110009";
        var challenge = await (await client.PostAsJsonAsync("/api/v1/auth/otp/request", new { phone })).Content.ReadFromJsonAsync<ApiFactory.Challenge>();
        for (var i = 0; i < 5; i++)
            await client.PostAsJsonAsync("/api/v1/auth/otp/verify", new { challenge!.ChallengeId, phone, code = "000000" });

        var res = await client.PostAsJsonAsync("/api/v1/auth/otp/verify", new { challenge!.ChallengeId, phone, code = "123456" });
        Assert.Equal("otp_locked", (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
    }
}
