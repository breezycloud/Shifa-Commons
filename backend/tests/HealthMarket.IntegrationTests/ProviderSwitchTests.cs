using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HealthMarket.Modules.Payments;
using Microsoft.Extensions.DependencyInjection;

namespace HealthMarket.IntegrationTests;

/// <summary>Answers each request from a table keyed "METHOD /path" and records every call, so a test can see which provider was asked.</summary>
public sealed class RoutedStub : HttpMessageHandler
{
    public List<(HttpMethod Method, string PathAndQuery, string Body)> Calls { get; } = [];
    /// <summary>The Authorization header of each call, in the same order as <see cref="Calls"/>.</summary>
    public List<string?> Auth { get; } = [];
    public Dictionary<string, (HttpStatusCode Status, string Json)> Routes { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
        lock (Calls) { Calls.Add((request.Method, request.RequestUri!.PathAndQuery, body)); Auth.Add(request.Headers.Authorization?.ToString()); }
        var hit = Routes.TryGetValue($"{request.Method} {request.RequestUri.PathAndQuery}", out var r) ? r
            : Routes.TryGetValue($"{request.Method} {request.RequestUri.AbsolutePath}", out r) ? r
            : (HttpStatusCode.NotFound, """{"status":false,"message":"not stubbed","data":null}""");
        return new HttpResponseMessage(hit.Item1) { Content = new StringContent(hit.Item2, Encoding.UTF8, "application/json") };
    }
}

/// <summary>An API with both Paystack and Flutterwave set up (answers come from stubs), starting on Paystack.</summary>
public sealed class DualGatewayFactory : ApiFactory
{
    public const string PaystackKey = "sk_test_dual";
    public const string FlutterwaveHash = "dual-webhook-secret-hash";
    public RoutedStub Paystack { get; } = new();
    public RoutedStub Flutterwave { get; } = new();

    protected override IReadOnlyDictionary<string, string> ExtraSettings => new Dictionary<string, string>
    {
        ["Payments:Gateway"] = "paystack",
        ["Payments:PaystackSecretKey"] = PaystackKey,
        ["Payments:FlutterwaveSecretKey"] = "FLWSECK_TEST-dual",
        ["Payments:FlutterwaveWebhookHash"] = FlutterwaveHash,
    };

    protected override void ConfigureExtraServices(IServiceCollection services)
    {
        services.AddHttpClient<PaystackGateway>().ConfigurePrimaryHttpMessageHandler(() => Paystack);
        services.AddHttpClient<FlutterwaveGateway>().ConfigurePrimaryHttpMessageHandler(() => Flutterwave);
    }
}

/// <summary>
/// The platform admin switches the payment provider. New money follows the switch; money already in motion stays with the provider
/// it started with; webhooks from either provider are still accepted; vendors can be re-linked.
/// </summary>
public sealed class ProviderSwitchTests(DualGatewayFactory api) : IClassFixture<DualGatewayFactory>
{
    private const string Admin = "+2348000000001";
    private const string WuseCare = "0190a001-0000-7000-8000-000000000001";
    private const string Multivitamin = "0190a002-0000-7000-8000-000000000009";

    private void RequireDatabase() => Assert.SkipUnless(api.Available, "PostgreSQL with PostGIS not reachable (set HM_TEST_PG).");

    private static HttpRequestMessage Post(string url, object body, string key)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        req.Headers.Add("Idempotency-Key", key);
        return req;
    }

    /// <summary>Places an order for one multivitamin and starts paying for it; returns its payment reference.</summary>
    private async Task<(Guid OrderId, string Reference)> StartPaymentAsync(HttpClient customer, string tag)
    {
        await api.ExecAsync("UPDATE pharmacy.listing SET stock_qty = 100 WHERE pharmacy_id = @p AND product_id = @x", new { p = Guid.Parse(WuseCare), x = Guid.Parse(Multivitamin) });
        var order = await customer.SendAsync(Post("/api/v1/orders", new { pharmacyId = WuseCare, items = new[] { new { productId = Multivitamin, qty = 1 } }, fulfilment = "pickup" }, $"sw-order-{tag}"));
        var orderId = (await order.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var pay = await customer.SendAsync(Post($"/api/v1/orders/{orderId}/pay", new { }, $"sw-pay-{tag}"));
        Assert.Equal(HttpStatusCode.OK, pay.StatusCode);
        return (orderId, (await pay.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("reference").GetString()!);
    }

    private static async Task EnsureAsync(HttpClient admin, string provider)
    {
        var state = await admin.GetFromJsonAsync<JsonElement>("/api/v1/admin/payments/provider");
        if (state.GetProperty("active").GetString() != provider)
            Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/v1/admin/payments/provider", new { provider, confirm = true })).StatusCode);
    }

    private async Task<JsonElement> StateAsync(HttpClient admin) => await admin.GetFromJsonAsync<JsonElement>("/api/v1/admin/payments/provider");

    private static string Fill(string template, params (string Key, string Value)[] values) => values.Aggregate(template, (t, v) => t.Replace(v.Key, v.Value));

    private static string Naira(long kobo) => (kobo / 100m).ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static string PaystackSignature(string body)
    {
        var hash = HMACSHA512.HashData(Encoding.UTF8.GetBytes(DualGatewayFactory.PaystackKey), Encoding.UTF8.GetBytes(body));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    [Fact]
    public async Task Only_the_platform_admin_sees_and_changes_the_provider_and_must_confirm()
    {
        RequireDatabase();
        var admin = await api.SignInAsync(Admin);
        await EnsureAsync(admin, "paystack");
        var state = await StateAsync(admin);
        Assert.Equal("paystack", state.GetProperty("active").GetString());
        Assert.True(state.GetProperty("canSwitch").GetBoolean());
        Assert.Equal(["paystack", "flutterwave"], state.GetProperty("configured").EnumerateArray().Select(c => c.GetProperty("name").GetString()));

        var customer = await api.SignInAsync("+2348031140001");
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync("/api/v1/admin/payments/provider")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.PutAsJsonAsync("/api/v1/admin/payments/provider", new { provider = "flutterwave", confirm = true })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.CreateClient().GetAsync("/api/v1/admin/payments/provider")).StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/v1/admin/payments/provider", new { provider = "stripe", confirm = true })).StatusCode);   // not set up here
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/v1/admin/payments/provider", new { provider = "flutterwave", confirm = false })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PutAsJsonAsync("/api/v1/admin/payments/provider", new { provider = "paystack", confirm = true })).StatusCode);   // already on
        Assert.Equal("paystack", (await StateAsync(admin)).GetProperty("active").GetString());
    }

    [Fact]
    public async Task A_switch_sends_new_payments_to_the_new_provider_and_old_ones_finish_where_they_started()
    {
        RequireDatabase();
        var admin = await api.SignInAsync(Admin);
        await EnsureAsync(admin, "paystack");
        var customer = await api.SignInAsync("+2348031140002");

        // Paystack is on: a checkout starts there.
        api.Paystack.Routes["POST /transaction/initialize"] = (HttpStatusCode.OK, """{"status":true,"message":"ok","data":{"authorization_url":"https://checkout.paystack.com/abc"}}""");
        var (_, paystackRef) = await StartPaymentAsync(customer, "ps");
        Assert.Equal("paystack", await api.ScalarAsync<string>("SELECT gateway FROM payments.payment WHERE reference = @paystackRef", new { paystackRef }));

        // The admin switches.
        var switched = await admin.PutAsJsonAsync("/api/v1/admin/payments/provider", new { provider = "flutterwave", confirm = true });
        Assert.Equal(HttpStatusCode.OK, switched.StatusCode);
        var state = await switched.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("flutterwave", state.GetProperty("active").GetString());
        Assert.True(state.GetProperty("openCheckouts").GetInt32() >= 1);   // the unfinished Paystack checkout is reported
        Assert.True(await api.ScalarAsync<int>("SELECT count(*)::int FROM platform.audit_log WHERE action = 'payments.provider_switched'") >= 1);

        // A new checkout starts on Flutterwave, in naira, with our reference as tx_ref.
        api.Flutterwave.Routes["POST /v3/payments"] = (HttpStatusCode.OK, """{"status":"success","message":"Hosted Link","data":{"link":"https://checkout.flutterwave.com/v3/hosted/pay/flwlnk-1"}}""");
        var (_, flutterwaveRef) = await StartPaymentAsync(customer, "flw");
        Assert.Equal("flutterwave", await api.ScalarAsync<string>("SELECT gateway FROM payments.payment WHERE reference = @flutterwaveRef", new { flutterwaveRef }));
        var sent = JsonDocument.Parse(api.Flutterwave.Calls.Last(c => c.PathAndQuery.EndsWith("/payments")).Body).RootElement;
        Assert.Equal(flutterwaveRef, sent.GetProperty("tx_ref").GetString());
        Assert.Equal("NGN", sent.GetProperty("currency").GetString());

        // The old Paystack payment completes through Paystack even though Flutterwave is on: the return page re-checks with its own provider.
        var amount = await api.ScalarAsync<long>("SELECT amount_kobo FROM payments.payment WHERE reference = @paystackRef", new { paystackRef });
        api.Paystack.Routes[$"GET /transaction/verify/{paystackRef}"] = (HttpStatusCode.OK, Fill("""{"status":true,"data":{"status":"success","amount":AMOUNT,"authorization":{"channel":"card"}}}""", ("AMOUNT", amount.ToString())));
        var flutterwaveCallsBefore = api.Flutterwave.Calls.Count;
        var page = await api.CreateClient().GetAsync($"/api/v1/payments/return?reference={paystackRef}");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal("succeeded", await api.ScalarAsync<string>("SELECT status FROM payments.payment WHERE reference = @paystackRef", new { paystackRef }));
        Assert.Equal(flutterwaveCallsBefore, api.Flutterwave.Calls.Count);   // Flutterwave was never asked about a Paystack payment

        // The new one completes through Flutterwave's redirect (tx_ref).
        var flwAmount = await api.ScalarAsync<long>("SELECT amount_kobo FROM payments.payment WHERE reference = @flutterwaveRef", new { flutterwaveRef });
        api.Flutterwave.Routes["GET /v3/transactions/verify_by_reference"] = (HttpStatusCode.OK, Fill("""{"status":"success","data":{"id":77,"tx_ref":"REF","amount":AMT,"currency":"NGN","status":"successful"}}""", ("REF", flutterwaveRef), ("AMT", Naira(flwAmount))));
        Assert.Equal(HttpStatusCode.OK, (await api.CreateClient().GetAsync($"/api/v1/payments/return?status=successful&tx_ref={flutterwaveRef}&transaction_id=77")).StatusCode);
        Assert.Equal("succeeded", await api.ScalarAsync<string>("SELECT status FROM payments.payment WHERE reference = @flutterwaveRef", new { flutterwaveRef }));
    }

    [Fact]
    public async Task Both_providers_webhooks_are_checked_by_their_own_rules_whichever_one_is_on()
    {
        RequireDatabase();
        var admin = await api.SignInAsync(Admin);
        var customer = await api.SignInAsync("+2348031140003");
        await EnsureAsync(admin, "flutterwave");

        api.Flutterwave.Routes["POST /v3/payments"] = (HttpStatusCode.OK, """{"status":"success","data":{"link":"https://checkout.flutterwave.com/x"}}""");
        var (_, reference) = await StartPaymentAsync(customer, "hook");
        var amount = await api.ScalarAsync<long>("SELECT amount_kobo FROM payments.payment WHERE reference = @reference", new { reference });
        api.Flutterwave.Routes["GET /v3/transactions/verify_by_reference"] = (HttpStatusCode.OK, Fill("""{"status":"success","data":{"id":88,"tx_ref":"REF","amount":AMT,"currency":"NGN","status":"successful"}}""", ("REF", reference), ("AMT", Naira(amount))));
        var body = Fill("""{"event":"charge.completed","data":{"id":88,"tx_ref":"REF","status":"successful","amount":1}}""", ("REF", reference));

        var wrong = new HttpRequestMessage(HttpMethod.Post, "/api/v1/webhooks/flutterwave") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        wrong.Headers.Add("verif-hash", "not-the-hash");
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.CreateClient().SendAsync(wrong)).StatusCode);
        Assert.Equal("initialized", await api.ScalarAsync<string>("SELECT status FROM payments.payment WHERE reference = @reference", new { reference }));

        var right = new HttpRequestMessage(HttpMethod.Post, "/api/v1/webhooks/flutterwave") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        right.Headers.Add("verif-hash", DualGatewayFactory.FlutterwaveHash);
        Assert.Equal(HttpStatusCode.OK, (await api.CreateClient().SendAsync(right)).StatusCode);
        Assert.Equal("succeeded", await api.ScalarAsync<string>("SELECT status FROM payments.payment WHERE reference = @reference", new { reference }));
        Assert.Equal("flutterwave", await api.ScalarAsync<string>("SELECT gateway FROM payments.webhook_inbox ORDER BY id DESC LIMIT 1"));

        // A Paystack webhook is still accepted (late events for earlier money) but only with Paystack's signature.
        var psBody = """{"event":"charge.success","data":{"reference":"HM-unknown","id":1}}""";
        var badSig = new HttpRequestMessage(HttpMethod.Post, "/api/v1/webhooks/paystack") { Content = new StringContent(psBody, Encoding.UTF8, "application/json") };
        badSig.Headers.Add("x-paystack-signature", "deadbeef");
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.CreateClient().SendAsync(badSig)).StatusCode);
        var goodSig = new HttpRequestMessage(HttpMethod.Post, "/api/v1/webhooks/paystack") { Content = new StringContent(psBody, Encoding.UTF8, "application/json") };
        goodSig.Headers.Add("x-paystack-signature", PaystackSignature(psBody));
        Assert.Equal(HttpStatusCode.OK, (await api.CreateClient().SendAsync(goodSig)).StatusCode);
    }

    [Fact]
    public async Task A_vendors_subaccount_from_the_other_provider_is_not_sent_and_re_linking_creates_one_at_the_active_provider()
    {
        RequireDatabase();
        var admin = await api.SignInAsync(Admin);
        await EnsureAsync(admin, "paystack");

        // A pharmacy owner saves a payout account while Paystack is on.
        const string ownerPhone = "+2348031140004";
        var owner = await api.SignInAsync(ownerPhone);
        var pharmacyId = Guid.Parse((await (await owner.PostAsJsonAsync("/api/v1/partner/pharmacies", new
        {
            name = "Switch Care", cacNumber = "RC9800101", pcnPremisesLicence = "PCN-SW-1", superintendentName = "Pharm. Ada Obi",
            superintendentPcnNo = "PCN-SW-9", phone = ownerPhone, addressLine = "Plot 3, Kubwa", area = "Kubwa", lat = 9.15, lng = 7.33, isOpen24h = false
        })).Content.ReadFromJsonAsync<string>())!);
        api.Paystack.Routes["GET /bank"] = (HttpStatusCode.OK, """{"status":true,"data":[{"name":"Access Bank","code":"044","active":true}],"meta":{"next":null}}""");
        api.Paystack.Routes["GET /bank/resolve"] = (HttpStatusCode.OK, """{"status":true,"data":{"account_name":"SWITCH CARE PHARMACY"}}""");
        api.Paystack.Routes["POST /subaccount"] = (HttpStatusCode.Created, """{"status":true,"message":"Subaccount created","data":{"subaccount_code":"ACCT_old123","account_name":"SWITCH CARE PHARMACY"}}""");
        var url = $"/api/v1/partner/pharmacies/{pharmacyId}/payout-account";
        var saved = await owner.PutAsJsonAsync(url, new { bankCode = "044", accountNumber = "0690000032", accountName = "SWITCH CARE PHARMACY" });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal("ACCT_old123", await api.ScalarAsync<string>("SELECT gateway_subaccount FROM pharmacy.pharmacy WHERE id = @pharmacyId", new { pharmacyId }));
        Assert.Equal(0, (await StateAsync(admin)).GetProperty("vendorsToRelink").GetInt32());

        // The admin switches to Flutterwave: that vendor's Paystack code no longer fits.
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/v1/admin/payments/provider", new { provider = "flutterwave", confirm = true })).StatusCode);
        Assert.True((await StateAsync(admin)).GetProperty("vendorsToRelink").GetInt32() >= 1);
        Assert.Equal("ACCT_old123", await api.ScalarAsync<string>("SELECT gateway_subaccount FROM pharmacy.pharmacy WHERE id = @pharmacyId", new { pharmacyId }));

        // Payments to that vendor leave the split out until it is re-linked (the money would otherwise be refused by Flutterwave).
        await api.ExecAsync("UPDATE pharmacy.pharmacy SET status = 'active' WHERE id = @pharmacyId", new { pharmacyId });
        Assert.Null(Subaccounts.UsableBy("flutterwave", "ACCT_old123"));
        Assert.Equal("RS_new", Subaccounts.UsableBy("flutterwave", "RS_new"));
        Assert.Equal("ACCT_x", Subaccounts.UsableBy("paystack", "ACCT_x"));

        // Re-link: Flutterwave creates a subaccount from the encrypted account the vendor confirmed earlier.
        api.Flutterwave.Routes["POST /v3/subaccounts"] = (HttpStatusCode.OK, """{"status":"success","message":"Subaccount created","data":{"id":9530,"subaccount_id":"RS_NEW999","full_name":"SWITCH CARE PHARMACY"}}""");
        var relink = await admin.PostAsync("/api/v1/admin/payments/provider/relink-vendors", null);
        Assert.Equal(HttpStatusCode.OK, relink.StatusCode);
        var result = await relink.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(result.GetProperty("relinked").GetInt32() >= 1);
        Assert.Equal("RS_NEW999", await api.ScalarAsync<string>("SELECT gateway_subaccount FROM pharmacy.pharmacy WHERE id = @pharmacyId", new { pharmacyId }));
        var sentToProvider = JsonDocument.Parse(api.Flutterwave.Calls.Last(c => c.PathAndQuery.EndsWith("/subaccounts")).Body).RootElement;
        Assert.Equal("0690000032", sentToProvider.GetProperty("account_number").GetString());   // the stored (decrypted) account, never typed again
        Assert.Equal(0, (await StateAsync(admin)).GetProperty("vendorsToRelink").GetInt32());
        Assert.True(await api.ScalarAsync<int>("SELECT count(*)::int FROM platform.audit_log WHERE action = 'pharmacy.payout_account_relinked' AND entity_id = @id", new { id = pharmacyId.ToString() }) >= 1);
    }

    [Fact]
    public async Task A_payout_stays_with_the_provider_it_was_started_on_even_after_a_switch()
    {
        RequireDatabase();
        var admin = await api.SignInAsync(Admin);
        await EnsureAsync(admin, "paystack");

        api.Paystack.Routes["GET /transfer/verify/TRF-SW-1"] = (HttpStatusCode.NotFound, """{"status":false,"message":"Transfer not found"}""");
        api.Paystack.Routes["POST /transfer"] = (HttpStatusCode.OK, """{"status":true,"data":{"status":"pending","amount":50000,"transfer_code":"TRF_abc"}}""");
        using var scope = api.Services.CreateAsyncScope();
        var transfers = scope.ServiceProvider.GetRequiredService<HealthMarket.Contracts.IRiderPayoutTransfers>();
        var first = await transfers.SendOrVerifyAsync("TRF-SW-1", 50_000, "RCP_abcdefghijk", CancellationToken.None);
        Assert.Equal("pending", first.Status);
        Assert.Equal("paystack", await api.ScalarAsync<string>("SELECT gateway FROM payments.payout_transfer WHERE reference = 'TRF-SW-1'"));

        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/v1/admin/payments/provider", new { provider = "flutterwave", confirm = true })).StatusCode);
        var flutterwaveBefore = api.Flutterwave.Calls.Count;
        api.Paystack.Routes["GET /transfer/verify/TRF-SW-1"] = (HttpStatusCode.OK, """{"status":true,"data":{"status":"success","amount":50000,"transfer_code":"TRF_abc"}}""");
        var again = await transfers.SendOrVerifyAsync("TRF-SW-1", 50_000, "RCP_abcdefghijk", CancellationToken.None);
        Assert.Equal("paid", again.Status);                                      // asked Paystack, where it is
        Assert.Equal(flutterwaveBefore, api.Flutterwave.Calls.Count);            // and never sent again through Flutterwave
    }

    [Fact]
    public async Task A_rider_account_saved_for_the_previous_provider_is_flagged_so_the_rider_adds_it_again()
    {
        RequireDatabase();
        var admin = await api.SignInAsync(Admin);
        await EnsureAsync(admin, "paystack");
        const string phone = "+2348031140005";
        var created = await admin.PostAsJsonAsync("/api/v1/admin/riders", new { phone, vehicle = "Motorcycle", plate = (string?)null, coldChain = false });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var rider = await api.SignInAsync(phone);
        await rider.PutAsJsonAsync("/api/v1/me", new { fullName = "Chidi Okafor" });

        api.Paystack.Routes["GET /bank"] = (HttpStatusCode.OK, """{"status":true,"data":[{"name":"Access Bank","code":"044","active":true}],"meta":{"next":null}}""");
        api.Paystack.Routes["GET /bank/resolve"] = (HttpStatusCode.OK, """{"status":true,"data":{"account_name":"CHIDI OKAFOR"}}""");
        api.Paystack.Routes["POST /transferrecipient"] = (HttpStatusCode.Created, """{"status":true,"data":{"recipient_code":"RCP_abc123def456"}}""");
        Assert.Equal(HttpStatusCode.OK, (await rider.PutAsJsonAsync("/api/v1/rider/bank", new { bankCode = "044", accountNumber = "0690000032", accountName = "CHIDI OKAFOR" })).StatusCode);
        Assert.True((await rider.GetFromJsonAsync<JsonElement>("/api/v1/rider/bank")).GetProperty("usable").GetBoolean());

        await EnsureAsync(admin, "flutterwave");
        Assert.False((await rider.GetFromJsonAsync<JsonElement>("/api/v1/rider/bank")).GetProperty("usable").GetBoolean());   // a Paystack code cannot be paid through Flutterwave

        // Adding it again on Flutterwave makes it usable.
        api.Flutterwave.Routes["GET /v3/banks/NG"] = (HttpStatusCode.OK, """{"status":"success","data":[{"id":1,"code":"044","name":"Access Bank"}]}""");
        api.Flutterwave.Routes["POST /v3/accounts/resolve"] = (HttpStatusCode.OK, """{"status":"success","data":{"account_number":"0690000032","account_name":"CHIDI OKAFOR"}}""");
        Assert.Equal(HttpStatusCode.OK, (await rider.PutAsJsonAsync("/api/v1/rider/bank", new { bankCode = "044", accountNumber = "0690000032", accountName = "CHIDI OKAFOR" })).StatusCode);
        var again = await rider.GetFromJsonAsync<JsonElement>("/api/v1/rider/bank");
        Assert.True(again.GetProperty("usable").GetBoolean());
        Assert.StartsWith("RCP_flw", await api.ScalarAsync<string>("SELECT transfer_recipient FROM delivery.rider r JOIN identity.app_user u ON u.id = r.user_id WHERE u.phone_e164 = @phone", new { phone }));
    }
}
