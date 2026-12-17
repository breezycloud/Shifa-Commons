using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HealthMarket.Modules.Payments;
using Microsoft.Extensions.DependencyInjection;

namespace HealthMarket.IntegrationTests;

/// <summary>An API with no payment keys in its settings at all: the platform admin enters them in the console.</summary>
public sealed class KeylessGatewayFactory : ApiFactory
{
    public RoutedStub Paystack { get; } = new();
    public RoutedStub Flutterwave { get; } = new();
    public RoutedStub Probe { get; } = new();

    protected override IReadOnlyDictionary<string, string> ExtraSettings => new Dictionary<string, string> { ["Payments:Gateway"] = "paystack" };

    protected override void ConfigureExtraServices(IServiceCollection services)
    {
        services.AddHttpClient<PaystackGateway>().ConfigurePrimaryHttpMessageHandler(() => Paystack);
        services.AddHttpClient<FlutterwaveGateway>().ConfigurePrimaryHttpMessageHandler(() => Flutterwave);
        services.AddHttpClient("keyprobe").ConfigurePrimaryHttpMessageHandler(() => Probe);
    }
}

/// <summary>The platform admin enters, replaces and removes the payment providers' API keys in the console. They are stored encrypted, checked with the provider first, and used at once.</summary>
public sealed class ProviderKeysTests(KeylessGatewayFactory api) : IClassFixture<KeylessGatewayFactory>
{
    private const string Admin = "+2348000000001";
    private const string WuseCare = "0190a001-0000-7000-8000-000000000001";
    private const string Multivitamin = "0190a002-0000-7000-8000-000000000009";
    private const string PaystackKey1 = "sk_test_AAAAAAAAAAAAAAAA1111";
    private const string PaystackKey2 = "sk_test_BBBBBBBBBBBBBBBB2222";
    private const string FlwKey = "FLWSECK_TEST-CCCCCCCCCCCCCCCC3333-X";
    private const string FlwHash = "a-long-random-flutterwave-hash";

    private void RequireDatabase() => Assert.SkipUnless(api.Available, "PostgreSQL with PostGIS not reachable (set HM_TEST_PG).");

    private static HttpRequestMessage Post(string url, object body, string key)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        req.Headers.Add("Idempotency-Key", key);
        return req;
    }

    private static Task<HttpResponseMessage> Save(HttpClient admin, string provider, string key, string? hash = null) =>
        admin.PutAsJsonAsync($"/api/v1/admin/payments/provider/{provider}/keys", new { secretKey = key, webhookHash = hash });

    private static async Task<JsonElement> StateAsync(HttpClient admin) => await admin.GetFromJsonAsync<JsonElement>("/api/v1/admin/payments/provider");

    private static JsonElement Detail(JsonElement state, string name) => state.GetProperty("providers").EnumerateArray().Single(p => p.GetProperty("name").GetString() == name);

    private async Task ResetAsync(HttpClient admin)
    {
        // Each test starts with no saved keys, no chosen provider (so Paystack, the default) and clean stubs.
        await api.ExecAsync("DELETE FROM payments.provider_credential");
        await api.ExecAsync("DELETE FROM payments.setting");
        foreach (var stub in new[] { api.Probe, api.Paystack, api.Flutterwave }) { stub.Routes.Clear(); stub.Calls.Clear(); stub.Auth.Clear(); }
        api.Paystack.Routes["GET /transaction/verify/HM-none"] = (HttpStatusCode.OK, """{"status":true,"data":{"status":"abandoned","amount":0}}""");
        api.Flutterwave.Routes["GET /v3/transactions/verify_by_reference"] = (HttpStatusCode.BadRequest, """{"status":"error","message":"No transaction was found for this id","data":null}""");
        var activeProvider = api.Services.GetRequiredService<ActiveProvider>();
        await activeProvider.RefreshAsync(CancellationToken.None);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task The_server_starts_with_no_keys_and_says_so_until_the_admin_adds_them()
    {
        RequireDatabase();
        var admin = await api.SignInAsync(Admin);
        await ResetAsync(admin);
        var state = await StateAsync(admin);
        Assert.False(state.GetProperty("canSwitch").GetBoolean());
        Assert.False(Detail(state, "paystack").GetProperty("configured").GetBoolean());
        Assert.False(Detail(state, "flutterwave").GetProperty("configured").GetBoolean());
        Assert.EndsWith("/api/v1/webhooks/paystack", Detail(state, "paystack").GetProperty("webhookUrl").GetString());

        // A customer trying to pay gets a clear unavailable answer, not a crash.
        await api.ExecAsync("UPDATE pharmacy.listing SET stock_qty = 100 WHERE pharmacy_id = @p AND product_id = @x", new { p = Guid.Parse(WuseCare), x = Guid.Parse(Multivitamin) });
        var customer = await api.SignInAsync("+2348031150001");
        var order = await customer.SendAsync(Post("/api/v1/orders", new { pharmacyId = WuseCare, items = new[] { new { productId = Multivitamin, qty = 1 } }, fulfilment = "pickup" }, "keys-order-1"));
        var orderId = (await order.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var pay = await customer.SendAsync(Post($"/api/v1/orders/{orderId}/pay", new { }, "keys-pay-1"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, pay.StatusCode);
        Assert.Contains("not set up", await pay.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Only_the_platform_admin_can_manage_keys()
    {
        RequireDatabase();
        var admin = await api.SignInAsync(Admin);
        await ResetAsync(admin);
        var customer = await api.SignInAsync("+2348031150002");
        Assert.Equal(HttpStatusCode.Forbidden, (await Save(customer, "paystack", PaystackKey1)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.DeleteAsync("/api/v1/admin/payments/provider/paystack/keys")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.CreateClient().PutAsJsonAsync("/api/v1/admin/payments/provider/paystack/keys", new { secretKey = PaystackKey1 })).StatusCode);
    }

    [Fact]
    public async Task A_key_is_checked_with_the_provider_before_it_is_saved()
    {
        RequireDatabase();
        var admin = await api.SignInAsync(Admin);
        await ResetAsync(admin);

        Assert.Equal(HttpStatusCode.BadRequest, (await Save(admin, "paystack", "not-a-key")).StatusCode);              // wrong shape: never sent anywhere
        Assert.Equal(HttpStatusCode.BadRequest, (await Save(admin, "paystack", "pk_test_publickeypublickey")).StatusCode);   // a public key is not a secret key
        Assert.Empty(api.Probe.Calls);

        api.Probe.Routes["GET /bank"] = (HttpStatusCode.Unauthorized, """{"status":false,"message":"Invalid key"}""");
        var rejected = await Save(admin, "paystack", PaystackKey1);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Contains("did not accept this key", await rejected.Content.ReadAsStringAsync());
        Assert.Equal(0, await api.ScalarAsync<int>("SELECT count(*)::int FROM payments.provider_credential"));

        api.Probe.Routes["GET /bank"] = (HttpStatusCode.BadGateway, """{"status":false}""");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await Save(admin, "paystack", PaystackKey1)).StatusCode);       // unreachable: nothing saved
        Assert.Equal(0, await api.ScalarAsync<int>("SELECT count(*)::int FROM payments.provider_credential"));
        Assert.Contains($"Bearer {PaystackKey1}", api.Probe.Auth);   // the key was what the provider was asked about
    }

    [Fact]
    public async Task A_saved_key_is_stored_encrypted_never_shown_and_used_by_the_very_next_call()
    {
        RequireDatabase();
        var admin = await api.SignInAsync(Admin);
        await ResetAsync(admin);

        api.Probe.Routes["GET /bank"] = (HttpStatusCode.OK, """{"status":true,"data":[]}""");
        var saved = await Save(admin, "paystack", PaystackKey1);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var text = await saved.Content.ReadAsStringAsync();
        Assert.DoesNotContain(PaystackKey1, text);                       // never returned
        var detail = Detail(JsonDocument.Parse(text).RootElement, "paystack");
        Assert.True(detail.GetProperty("configured").GetBoolean());
        Assert.Equal("database", detail.GetProperty("source").GetString());
        Assert.Equal("…1111", detail.GetProperty("keyHint").GetString());
        Assert.Equal("test", detail.GetProperty("mode").GetString());
        Assert.DoesNotContain("AAAAAAAAAAAAAAAA", await api.ScalarAsync<string>("SELECT encode(secret_enc, 'escape') FROM payments.provider_credential WHERE provider = 'paystack'"));
        Assert.DoesNotContain("AAAAAAAAAAAAAAAA", await api.ScalarAsync<string>("SELECT coalesce(string_agg(after::text, ' '), '') FROM platform.audit_log WHERE action = 'payments.provider_keys_saved'"));
        Assert.True(await api.ScalarAsync<int>("SELECT count(*)::int FROM platform.audit_log WHERE action = 'payments.provider_keys_saved'") >= 1);

        // A payment now works, using that key.
        await api.ExecAsync("UPDATE pharmacy.listing SET stock_qty = 100 WHERE pharmacy_id = @p AND product_id = @x", new { p = Guid.Parse(WuseCare), x = Guid.Parse(Multivitamin) });
        var customer = await api.SignInAsync("+2348031150003");
        var order = await customer.SendAsync(Post("/api/v1/orders", new { pharmacyId = WuseCare, items = new[] { new { productId = Multivitamin, qty = 1 } }, fulfilment = "pickup" }, "keys-order-2"));
        var orderId = (await order.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        api.Paystack.Routes["POST /transaction/initialize"] = (HttpStatusCode.OK, """{"status":true,"data":{"authorization_url":"https://checkout.paystack.com/x"}}""");
        Assert.Equal(HttpStatusCode.OK, (await customer.SendAsync(Post($"/api/v1/orders/{orderId}/pay", new { }, "keys-pay-2"))).StatusCode);
        Assert.Equal($"Bearer {PaystackKey1}", api.Paystack.Auth.Last());

        // Replacing the key takes effect on the next call, with no restart.
        Assert.Equal(HttpStatusCode.OK, (await Save(admin, "paystack", PaystackKey2)).StatusCode);
        var order2 = await customer.SendAsync(Post("/api/v1/orders", new { pharmacyId = WuseCare, items = new[] { new { productId = Multivitamin, qty = 1 } }, fulfilment = "pickup" }, "keys-order-3"));
        var orderId2 = (await order2.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await customer.SendAsync(Post($"/api/v1/orders/{orderId2}/pay", new { }, "keys-pay-3"))).StatusCode);
        Assert.Equal($"Bearer {PaystackKey2}", api.Paystack.Auth.Last());

        // The webhook is signed with the key now in use.
        var body = """{"event":"charge.success","data":{"reference":"HM-none","id":1}}""";
        string Sign(string key) => Convert.ToHexStringLower(HMACSHA512.HashData(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(body)));
        async Task<HttpStatusCode> Hook(string signature)
        {
            var r = new HttpRequestMessage(HttpMethod.Post, "/api/v1/webhooks/paystack") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            r.Headers.Add("x-paystack-signature", signature);
            return (await api.CreateClient().SendAsync(r)).StatusCode;
        }
        Assert.Equal(HttpStatusCode.OK, await Hook(Sign(PaystackKey2)));
        Assert.Equal(HttpStatusCode.Unauthorized, await Hook(Sign(PaystackKey1)));
    }

    [Fact]
    public async Task Flutterwave_needs_a_webhook_secret_with_its_key_and_becomes_switchable()
    {
        RequireDatabase();
        var admin = await api.SignInAsync(Admin);
        await ResetAsync(admin);
        api.Probe.Routes["GET /bank"] = (HttpStatusCode.OK, """{"status":true,"data":[]}""");
        api.Probe.Routes["GET /v3/banks/NG"] = (HttpStatusCode.OK, """{"status":"success","data":[]}""");

        Assert.Equal(HttpStatusCode.OK, (await Save(admin, "paystack", PaystackKey1)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Save(admin, "flutterwave", FlwKey)).StatusCode);                 // no webhook secret yet
        Assert.Equal(HttpStatusCode.BadRequest, (await Save(admin, "flutterwave", FlwKey, "short")).StatusCode);        // too short
        Assert.False((await StateAsync(admin)).GetProperty("canSwitch").GetBoolean());

        var saved = await Save(admin, "flutterwave", FlwKey, FlwHash);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var state = await saved.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(Detail(state, "flutterwave").GetProperty("configured").GetBoolean());
        Assert.True(Detail(state, "flutterwave").GetProperty("hasWebhookSecret").GetBoolean());
        Assert.DoesNotContain(FlwHash, state.ToString());
        Assert.True(state.GetProperty("canSwitch").GetBoolean());
        Assert.DoesNotContain("CCCCCCCCCCCCCCCC", await api.ScalarAsync<string>("SELECT encode(secret_enc, 'escape') FROM payments.provider_credential WHERE provider = 'flutterwave'"));
        Assert.DoesNotContain(FlwHash, await api.ScalarAsync<string>("SELECT encode(webhook_hash_enc, 'escape') FROM payments.provider_credential WHERE provider = 'flutterwave'"));

        // Replacing just the key keeps the webhook secret that was saved.
        Assert.Equal(HttpStatusCode.OK, (await Save(admin, "flutterwave", FlwKey)).StatusCode);
        Assert.True(Detail(await StateAsync(admin), "flutterwave").GetProperty("hasWebhookSecret").GetBoolean());

        // The switch now works, and the Flutterwave webhook uses the saved secret.
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/v1/admin/payments/provider", new { provider = "flutterwave", confirm = true })).StatusCode);
        var hook = new HttpRequestMessage(HttpMethod.Post, "/api/v1/webhooks/flutterwave") { Content = new StringContent("""{"event":"charge.completed","data":{"id":1,"tx_ref":"HM-none","status":"successful"}}""", Encoding.UTF8, "application/json") };
        hook.Headers.Add("verif-hash", FlwHash);
        Assert.Equal(HttpStatusCode.OK, (await api.CreateClient().SendAsync(hook)).StatusCode);
    }

    [Fact]
    public async Task Removing_keys_falls_back_to_the_servers_and_never_strips_the_provider_that_is_on()
    {
        RequireDatabase();
        var admin = await api.SignInAsync(Admin);
        await ResetAsync(admin);
        api.Probe.Routes["GET /bank"] = (HttpStatusCode.OK, """{"status":true,"data":[]}""");
        api.Probe.Routes["GET /v3/banks/NG"] = (HttpStatusCode.OK, """{"status":"success","data":[]}""");
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync("/api/v1/admin/payments/provider/paystack/keys")).StatusCode);   // nothing saved yet

        Assert.Equal(HttpStatusCode.OK, (await Save(admin, "paystack", PaystackKey1)).StatusCode);
        // Paystack is on and the server has no key of its own: removing would leave payments with nothing.
        var refused = await admin.DeleteAsync("/api/v1/admin/payments/provider/paystack/keys");
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("Switch to the other provider", await refused.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, (await Save(admin, "flutterwave", FlwKey, FlwHash)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/v1/admin/payments/provider", new { provider = "flutterwave", confirm = true })).StatusCode);
        var removed = await admin.DeleteAsync("/api/v1/admin/payments/provider/paystack/keys");
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        Assert.False(Detail(await removed.Content.ReadFromJsonAsync<JsonElement>(), "paystack").GetProperty("configured").GetBoolean());
        Assert.Equal(0, await api.ScalarAsync<int>("SELECT count(*)::int FROM payments.provider_credential WHERE provider = 'paystack'"));
        Assert.True(await api.ScalarAsync<int>("SELECT count(*)::int FROM platform.audit_log WHERE action = 'payments.provider_keys_removed'") >= 1);
    }
}
