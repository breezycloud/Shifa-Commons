using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HealthMarket.Modules.Payments;
using Microsoft.Extensions.DependencyInjection;

namespace HealthMarket.IntegrationTests;

/// <summary>A development server: the test gateway is the default, but Paystack and Flutterwave test keys can be entered in the console like live ones.</summary>
public sealed class DevGatewayFactory : ApiFactory
{
    public RoutedStub Paystack { get; } = new();
    public RoutedStub Probe { get; } = new();

    protected override IReadOnlyDictionary<string, string> ExtraSettings => new Dictionary<string, string> { ["Payments:Gateway"] = "fake", ["Payments:CallbackUrl"] = "" };

    protected override void ConfigureExtraServices(IServiceCollection services)
    {
        services.AddHttpClient<PaystackGateway>().ConfigurePrimaryHttpMessageHandler(() => Paystack);
        services.AddHttpClient("keyprobe").ConfigurePrimaryHttpMessageHandler(() => Probe);
    }
}

public sealed class DevServerKeysTests(DevGatewayFactory api) : IClassFixture<DevGatewayFactory>
{
    private const string Admin = "+2348000000001";
    private const string WuseCare = "0190a001-0000-7000-8000-000000000001";
    private const string Multivitamin = "0190a002-0000-7000-8000-000000000009";
    private const string TestKey = "sk_test_DEVDEVDEVDEVDEV1234";

    private void RequireDatabase() => Assert.SkipUnless(api.Available, "PostgreSQL with PostGIS not reachable (set HM_TEST_PG).");

    private static HttpRequestMessage Post(string url, object body, string key)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        req.Headers.Add("Idempotency-Key", key);
        return req;
    }

    private async Task<string> PayAsync(HttpClient customer, string tag)
    {
        await api.ExecAsync("UPDATE pharmacy.listing SET stock_qty = 100 WHERE pharmacy_id = @p AND product_id = @x", new { p = Guid.Parse(WuseCare), x = Guid.Parse(Multivitamin) });
        var order = await customer.SendAsync(Post("/api/v1/orders", new { pharmacyId = WuseCare, items = new[] { new { productId = Multivitamin, qty = 1 } }, fulfilment = "pickup" }, $"dev-order-{tag}"));
        var orderId = (await order.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var pay = await customer.SendAsync(Post($"/api/v1/orders/{orderId}/pay", new { }, $"dev-pay-{tag}"));
        Assert.Equal(HttpStatusCode.OK, pay.StatusCode);
        return (await pay.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("reference").GetString()!;
    }

    [Fact]
    public async Task On_a_development_server_test_keys_are_added_in_the_console_and_the_test_gateway_is_one_choice_among_three()
    {
        RequireDatabase();
        var admin = await api.SignInAsync(Admin);
        await api.ExecAsync("DELETE FROM payments.provider_credential");
        await api.ExecAsync("DELETE FROM payments.setting");
        await api.Services.GetRequiredService<ActiveProvider>().RefreshAsync(CancellationToken.None);

        var state = await admin.GetFromJsonAsync<JsonElement>("/api/v1/admin/payments/provider");
        Assert.Equal("fake", state.GetProperty("active").GetString());
        Assert.False(state.GetProperty("canSwitch").GetBoolean());                                    // only the test gateway has "keys"
        Assert.Equal(["paystack", "flutterwave"], state.GetProperty("providers").EnumerateArray().Select(p => p.GetProperty("name").GetString()));   // key cards are there on a dev server too

        // A test-mode Paystack key is entered, checked, and stored like any other.
        api.Probe.Routes["GET /bank"] = (HttpStatusCode.OK, """{"status":true,"data":[]}""");
        var saved = await admin.PutAsJsonAsync("/api/v1/admin/payments/provider/paystack/keys", new { secretKey = TestKey });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var after = await saved.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(after.GetProperty("canSwitch").GetBoolean());
        Assert.Equal(["fake", "paystack"], after.GetProperty("configured").EnumerateArray().Select(c => c.GetProperty("name").GetString()));
        var paystack = after.GetProperty("providers").EnumerateArray().Single(p => p.GetProperty("name").GetString() == "paystack");
        Assert.Equal("test", paystack.GetProperty("mode").GetString());
        Assert.DoesNotContain("DEVDEVDEVDEV", after.ToString());

        // Switch to Paystack's test mode: a checkout goes to Paystack (no return address is configured, so the server builds one).
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/v1/admin/payments/provider", new { provider = "paystack", confirm = true })).StatusCode);
        api.Paystack.Routes["POST /transaction/initialize"] = (HttpStatusCode.OK, """{"status":true,"data":{"authorization_url":"https://checkout.paystack.com/test"}}""");
        var customer = await api.SignInAsync("+2348031160001");
        var reference = await PayAsync(customer, "ps");
        Assert.Equal("paystack", await api.ScalarAsync<string>("SELECT gateway FROM payments.payment WHERE reference = @reference", new { reference }));
        Assert.Equal($"Bearer {TestKey}", api.Paystack.Auth.Last());
        var sent = JsonDocument.Parse(api.Paystack.Calls.Last().Body).RootElement;
        Assert.EndsWith("/api/v1/payments/return", sent.GetProperty("callback_url").GetString());

        // And back to the test gateway: no real provider is asked, and the dev "succeed" shortcut works again.
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/v1/admin/payments/provider", new { provider = "fake", confirm = true })).StatusCode);
        var callsBefore = api.Paystack.Calls.Count;
        var fakeRef = await PayAsync(customer, "fake");
        Assert.Equal("fake", await api.ScalarAsync<string>("SELECT gateway FROM payments.payment WHERE reference = @fakeRef", new { fakeRef }));
        Assert.Equal(callsBefore, api.Paystack.Calls.Count);
        Assert.Equal(HttpStatusCode.NoContent, (await api.CreateClient().PostAsync($"/api/v1/dev/payments/{fakeRef}/succeed", null)).StatusCode);

        // Cleanup for other tests in this class's server.
        await api.ExecAsync("DELETE FROM payments.provider_credential");
        await api.ExecAsync("DELETE FROM payments.setting");
        await api.Services.GetRequiredService<ActiveProvider>().RefreshAsync(CancellationToken.None);
    }
}
