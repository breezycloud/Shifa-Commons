using System.Net;
using System.Text;
using System.Text.Json;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.BuildingBlocks.Security;
using HealthMarket.Contracts;
using HealthMarket.Modules.Payments;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace HealthMarket.IntegrationTests;

/// <summary>
/// The Flutterwave gateway against canned answers shaped like the published v3 documentation
/// (https://developer.flutterwave.com/docs), plus the switch that chooses between Paystack and Flutterwave.
/// </summary>
[Collection(nameof(ApiCollection))]
public sealed class FlutterwaveGatewayTests(ApiFactory api)
{
    private sealed record Call(HttpMethod Method, string PathAndQuery, string Body, string? Auth = null);

    /// <summary>Answers each request from a table keyed "METHOD path" (query ignored unless the key has one), and records what was sent.</summary>
    private sealed class Stub : HttpMessageHandler
    {
        public List<Call> Calls { get; } = [];
        public Dictionary<string, (HttpStatusCode Status, string Json)> Routes { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            var pq = request.RequestUri!.PathAndQuery;
            Calls.Add(new Call(request.Method, pq, body, request.Headers.Authorization?.ToString()));
            var withQuery = $"{request.Method} {pq}";
            var pathOnly = $"{request.Method} {request.RequestUri.AbsolutePath}";
            var hit = Routes.TryGetValue(withQuery, out var r) ? r : Routes.TryGetValue(pathOnly, out r) ? r : (HttpStatusCode.NotFound, """{"status":"error","message":"not stubbed","data":null}""");
            return new HttpResponseMessage(hit.Item1) { Content = new StringContent(hit.Item2, Encoding.UTF8, "application/json") };
        }
    }

    private (FlutterwaveGateway Gateway, Stub Stub) Make(string hash = "a-long-random-secret-hash")
    {
        var stub = new Stub();
        var opts = new PaymentsOptions { Gateway = "flutterwave", FlutterwaveSecretKey = "FLWSECK_TEST-abc", FlutterwaveWebhookHash = hash };
        var db = api.Services.GetRequiredService<IDbConnectionFactory>();
        var crypto = api.Services.GetRequiredService<IFieldEncryption>();
        var credentials = new ProviderCredentials(Options.Create(opts), db, crypto);
        var http = new HttpClient(new BearerKeyHandler("flutterwave", credentials) { InnerHandler = stub });
        FlutterwaveGateway.Configure(http, opts);
        return (new FlutterwaveGateway(http, credentials, db, crypto), stub);
    }

    private static string Verify(string status, string txRef = "HM-abc", decimal amount = 25058.5m, string currency = "NGN", string? token = "flw-t1nf-abc-m03k") => """
        {"status":"success","message":"Transaction fetched successfully","data":{"id":285959875,"tx_ref":"TXREF","amount":AMOUNT,
         "currency":"CURRENCY","status":"STATUS","created_at":"2026-11-09T10:00:00.000Z",
         "card":{"last_4digits":"2643","type":"MASTERCARD","token":TOKEN}}}
        """.Replace("TXREF", txRef).Replace("AMOUNT", amount.ToString(System.Globalization.CultureInfo.InvariantCulture)).Replace("CURRENCY", currency)
           .Replace("STATUS", status).Replace("TOKEN", token is null ? "null" : "\"" + token + "\"");

    [Fact]
    public async Task A_checkout_is_started_in_naira_with_the_platforms_commission_as_a_flat_split()
    {
        var (gw, stub) = Make();
        stub.Routes["POST /v3/payments"] = (HttpStatusCode.OK, """{"status":"success","message":"Hosted Link","data":{"link":"https://checkout.flutterwave.com/v3/hosted/pay/flwlnk-01"}}""");
        var init = await gw.InitializeAsync(new InitializeCharge("HM-abc", "u@customers.example.com", 2_505_850, "RS_VENDOR", 250_585, "https://api.example.com/api/v1/payments/return"), default);
        Assert.Equal("https://checkout.flutterwave.com/v3/hosted/pay/flwlnk-01", init.AuthorizationUrl);

        var sent = JsonDocument.Parse(stub.Calls.Single().Body).RootElement;
        Assert.Equal("HM-abc", sent.GetProperty("tx_ref").GetString());
        Assert.Equal(25058.5m, sent.GetProperty("amount").GetDecimal());   // naira, not kobo
        Assert.Equal("NGN", sent.GetProperty("currency").GetString());
        Assert.Equal("u@customers.example.com", sent.GetProperty("customer").GetProperty("email").GetString());
        var split = sent.GetProperty("subaccounts")[0];
        Assert.Equal("RS_VENDOR", split.GetProperty("id").GetString());
        Assert.Equal("flat", split.GetProperty("transaction_charge_type").GetString());
        Assert.Equal(2505.85m, split.GetProperty("transaction_charge").GetDecimal());
        Assert.Equal("Bearer FLWSECK_TEST-abc", stub.Calls.Single().Auth);
    }

    [Fact]
    public async Task Without_a_vendor_account_nothing_is_split()
    {
        var (gw, stub) = Make();
        stub.Routes["POST /v3/payments"] = (HttpStatusCode.OK, """{"status":"success","data":{"link":"https://x"}}""");
        await gw.InitializeAsync(new InitializeCharge("HM-1", "u@x.ng", 100_000, null, 0, "https://cb"), default);
        Assert.False(JsonDocument.Parse(stub.Calls.Single().Body).RootElement.TryGetProperty("subaccounts", out _));
    }

    [Theory]
    [InlineData("successful", "success")]
    [InlineData("failed", "failed")]
    [InlineData("pending", "pending")]
    [InlineData("new", "pending")]
    public async Task Verification_maps_the_providers_status_and_converts_the_amount_to_kobo(string flw, string ours)
    {
        var (gw, stub) = Make();
        stub.Routes["GET /v3/transactions/verify_by_reference"] = (HttpStatusCode.OK, Verify(flw));
        var v = await gw.VerifyAsync("HM-abc", default);
        Assert.Equal(ours, v.Status);
        Assert.Equal(2_505_850, v.AmountKobo);
        Assert.Equal("flw-t1nf-abc-m03k", v.AuthorizationCode);   // the saved-card token
        Assert.True(v.Reusable);
        Assert.Equal("Mastercard •• 2643", v.CardLabel);
        Assert.Contains("tx_ref=HM-abc", stub.Calls.Single().PathAndQuery);
    }

    [Fact]
    public async Task A_payment_in_another_currency_or_for_another_reference_is_not_a_success()
    {
        var (gw, stub) = Make();
        stub.Routes["GET /v3/transactions/verify_by_reference"] = (HttpStatusCode.OK, Verify("successful", currency: "USD"));
        Assert.Equal("failed", (await gw.VerifyAsync("HM-abc", default)).Status);
        stub.Routes["GET /v3/transactions/verify_by_reference"] = (HttpStatusCode.OK, Verify("successful", txRef: "HM-other"));
        Assert.Equal("failed", (await gw.VerifyAsync("HM-abc", default)).Status);
    }

    [Fact]
    public async Task A_reference_nobody_paid_is_abandoned_not_an_error()
    {
        var (gw, stub) = Make();
        stub.Routes["GET /v3/transactions/verify_by_reference"] = (HttpStatusCode.BadRequest, """{"status":"error","message":"No transaction was found for this id","data":null}""");
        var v = await gw.VerifyAsync("HM-never", default);
        Assert.Equal("abandoned", v.Status);
        Assert.False(v.Succeeded);
        Assert.False(v.Failed);   // the customer can still pay
    }

    [Fact]
    public async Task Other_provider_errors_are_raised_so_the_caller_can_retry()
    {
        var (gw, stub) = Make();
        stub.Routes["GET /v3/transactions/verify_by_reference"] = (HttpStatusCode.InternalServerError, """{"status":"error","message":"Server busy","data":null}""");
        var ex = await Assert.ThrowsAsync<PaymentGatewayException>(() => gw.VerifyAsync("HM-abc", default));
        Assert.True(ex.Transient);
    }

    [Fact]
    public async Task A_refund_looks_up_flutterwaves_transaction_id_first_and_says_when_it_is_already_accepted()
    {
        var (gw, stub) = Make();
        stub.Routes["GET /v3/transactions/verify_by_reference"] = (HttpStatusCode.OK, Verify("successful"));
        stub.Routes["POST /v3/transactions/285959875/refund"] = (HttpStatusCode.OK, """{"status":"success","message":"Transaction refund initiated","data":{"id":75923,"status":"completed","amount_refunded":6900}}""");
        Assert.True(await gw.RefundAsync("HM-abc", 690_000, default));
        var post = stub.Calls.Single(c => c.Method == HttpMethod.Post);
        Assert.Equal(69m * 100m, JsonDocument.Parse(post.Body).RootElement.GetProperty("amount").GetDecimal());

        stub.Routes["POST /v3/transactions/285959875/refund"] = (HttpStatusCode.OK, """{"status":"success","data":{"id":1,"status":"processing"}}""");
        Assert.False(await gw.RefundAsync("HM-abc", 690_000, default));   // a webhook will say
    }

    [Fact]
    public async Task A_refund_below_the_minimum_is_a_provider_failure_the_refund_queue_can_show()
    {
        var (gw, stub) = Make();
        stub.Routes["GET /v3/transactions/verify_by_reference"] = (HttpStatusCode.OK, Verify("successful"));
        stub.Routes["POST /v3/transactions/285959875/refund"] = (HttpStatusCode.BadRequest, """{"status":"error","message":"Amount should be above NGN100","data":null}""");
        var ex = await Assert.ThrowsAsync<PaymentGatewayException>(() => gw.RefundAsync("HM-abc", 5_000, default));
        Assert.Contains("NGN100", ex.Message);
        Assert.False(ex.Transient);
    }

    [Fact]
    public async Task A_saved_card_is_charged_with_its_token_and_a_3ds_challenge_is_pending_not_failed()
    {
        var (gw, stub) = Make();
        stub.Routes["POST /v3/tokenized-charges"] = (HttpStatusCode.OK, """{"status":"success","message":"Charge initiated","data":{"id":2534420,"tx_ref":"HM-R-1","amount":150,"currency":"NGN","status":"pending","auth_model":"VBVSECURECODE","card":{"last_4digits":"2950","type":"MASTERCARD"}}}""");
        var v = await gw.ChargeAuthorizationAsync(new ChargeAuthorization("HM-R-1", "u@x.ng", 15_000, "flw-t1nf-abc-m03k", "RS_V", 1_500), default);
        Assert.Equal("pending", v.Status);
        var sent = JsonDocument.Parse(stub.Calls.Single().Body).RootElement;
        Assert.Equal("flw-t1nf-abc-m03k", sent.GetProperty("token").GetString());
        Assert.Equal(150m, sent.GetProperty("amount").GetDecimal());
        Assert.Equal("NG", sent.GetProperty("country").GetString());
        Assert.Equal("RS_V", sent.GetProperty("subaccounts")[0].GetProperty("id").GetString());

        stub.Routes["POST /v3/tokenized-charges"] = (HttpStatusCode.OK, """{"status":"success","data":{"id":9,"amount":150,"currency":"NGN","status":"successful"}}""");
        Assert.Equal("success", (await gw.ChargeAuthorizationAsync(new ChargeAuthorization("HM-R-2", "u@x.ng", 15_000, "t", null, 0), default)).Status);
    }

    [Fact]
    public async Task Bank_mandates_are_not_offered_and_card_tokens_need_no_cancelling()
    {
        var (gw, _) = Make();
        Assert.False(gw.SupportsMandates);
        await Assert.ThrowsAsync<PaymentGatewayException>(() => gw.InitializeMandateAsync("u@x.ng", "https://cb", default));
        await gw.DeactivateAuthorizationAsync("flw-t1nf-abc", default);   // does nothing and does not throw
    }

    [Fact]
    public async Task The_webhook_secret_hash_must_match_exactly()
    {
        var (gw, _) = Make(hash: "a-long-random-secret-hash");
        Assert.True(gw.VerifyWebhookSignature([], "a-long-random-secret-hash"));
        Assert.False(gw.VerifyWebhookSignature([], "a-long-random-secret-hasH"));
        Assert.False(gw.VerifyWebhookSignature([], ""));
        Assert.False(gw.VerifyWebhookSignature([], null));
        Assert.False(Make(hash: "").Gateway.VerifyWebhookSignature([], ""));   // no secret configured means nothing is accepted
        await Task.CompletedTask;
    }

    [Fact]
    public void Flutterwave_events_are_translated_to_the_ones_we_already_handle()
    {
        static (string, string?, string) D(string json) { using var doc = JsonDocument.Parse(json); return WebhookProcessor.Describe("flutterwave", doc.RootElement); }
        Assert.Equal(("charge.success", "HM-abc", "285959875"), D("""{"event":"charge.completed","data":{"id":285959875,"tx_ref":"HM-abc","status":"successful","amount":100}}"""));
        Assert.Equal(("charge.failed", "HM-abc", "1"), D("""{"event":"charge.completed","data":{"id":1,"tx_ref":"HM-abc","status":"failed"}}"""));
        Assert.Equal(("transfer.success", "PAYOUT-1", "117369760"), D("""{"event":"transfer.completed","event.type":"Transfer","data":{"id":117369760,"reference":"PAYOUT-1","status":"SUCCESSFUL"}}"""));
        Assert.Equal(("transfer.failed", "PAYOUT-2", "5"), D("""{"event":"transfer.completed","data":{"id":5,"reference":"PAYOUT-2","status":"FAILED"}}"""));
        Assert.Equal(("refund.processed", "HM-abc", "89074"), D("""{"event":"refund.completed","data":{"id":89074,"tx_ref":"HM-abc","status":"completed"}}"""));
        // and Paystack's are untouched
        using var ps = JsonDocument.Parse("""{"event":"charge.success","data":{"id":9,"reference":"HM-p"}}""");
        Assert.Equal(("charge.success", "HM-p", "9"), WebhookProcessor.Describe("paystack", ps.RootElement));
    }

    [Fact]
    public async Task A_rider_payout_goes_to_the_saved_account_through_an_opaque_code_and_the_number_stays_encrypted()
    {
        var (gw, stub) = Make();
        var code = await gw.CreateRecipientAsync("TEST ACCOUNT 6789", "044", "0690000032", default);
        Assert.Matches("^RCP_[A-Za-z0-9]{1,40}$", code);   // fits the rider row's check, like a Paystack code
        Assert.DoesNotContain("0690000032", code);
        Assert.DoesNotContain("0690000032", await api.ScalarAsync<string>("SELECT encode(account_enc, 'escape') FROM payments.payout_recipient WHERE code = @code", new { code }));

        stub.Routes["POST /v3/transfers"] = (HttpStatusCode.OK, """{"status":"success","message":"Transfer Queued Successfully","data":{"id":161265,"amount":500,"status":"NEW","reference":"PAYOUT-1"}}""");
        var t = await gw.StartTransferAsync("PAYOUT-1_PMCK", 50_000, code, default);
        Assert.Equal("pending", t.Status);
        Assert.Equal(50_000, t.AmountKobo);
        var sent = JsonDocument.Parse(stub.Calls.Single().Body).RootElement;
        Assert.Equal("044", sent.GetProperty("account_bank").GetString());
        Assert.Equal("0690000032", sent.GetProperty("account_number").GetString());
        Assert.Equal(500m, sent.GetProperty("amount").GetDecimal());
        Assert.Equal("PAYOUT-1_PMCK", sent.GetProperty("reference").GetString());
    }

    [Fact]
    public async Task A_code_from_another_provider_is_refused_with_a_clear_reason_and_nothing_is_sent()
    {
        var (gw, stub) = Make();
        var ex = await Assert.ThrowsAsync<PaymentGatewayException>(() => gw.StartTransferAsync("PAYOUT-2", 50_000, "RCP_abcdefghij", default));
        Assert.Contains("different payment provider", ex.Message);
        Assert.False(ex.Transient);
        Assert.Empty(stub.Calls);
    }

    [Theory]
    [InlineData("SUCCESSFUL", "success")]
    [InlineData("FAILED", "failed")]
    [InlineData("NEW", "pending")]
    [InlineData("PENDING", "pending")]
    public async Task A_transfer_is_found_by_our_reference_and_its_status_mapped(string flw, string ours)
    {
        var (gw, stub) = Make();
        stub.Routes["GET /v3/transfers"] = (HttpStatusCode.OK, """{"status":"success","message":"Transfers fetched","meta":{"page_info":{"total_pages":1}},"data":[{"id":117369760,"reference":"PAYOUT-1","amount":2000,"status":"FLW"}]}""".Replace("FLW", flw));
        var t = await gw.FindTransferAsync("PAYOUT-1", default);
        Assert.NotNull(t);
        Assert.Equal(ours, t!.Status);
        Assert.Equal(200_000, t.AmountKobo);
        Assert.Equal("117369760", t.ProviderReference);

        stub.Routes["GET /v3/transfers"] = (HttpStatusCode.OK, """{"status":"success","data":[]}""");
        Assert.Null(await gw.FindTransferAsync("PAYOUT-X", default));
    }

    [Fact]
    public async Task Banks_and_account_names_come_from_flutterwave_and_an_unknown_account_is_a_clear_refusal()
    {
        var (gw, stub) = Make();
        stub.Routes["GET /v3/banks/NG"] = (HttpStatusCode.OK, """{"status":"success","data":[{"id":132,"code":"044","name":"Access Bank"},{"id":1,"code":"100004","name":"Opay"},{"id":2,"code":"","name":"Broken"}]}""");
        var banks = await gw.ListBanksAsync(default);
        Assert.Equal(["044", "100004"], banks.Select(b => b.Code));

        stub.Routes["POST /v3/accounts/resolve"] = (HttpStatusCode.OK, """{"status":"success","message":"Account details fetched","data":{"account_number":"0690000032","account_name":"Pastor Bright"}}""");
        Assert.Equal("Pastor Bright", await gw.ResolveAccountAsync("044", "0690000032", default));
        stub.Routes["POST /v3/accounts/resolve"] = (HttpStatusCode.BadRequest, """{"status":"error","message":"Sorry, that account number is invalid, please check and try again","data":null}""");
        await Assert.ThrowsAsync<BankAccountException>(() => gw.ResolveAccountAsync("044", "0000000000", default));
    }

    [Fact]
    public async Task A_vendor_account_becomes_a_percentage_subaccount_and_an_existing_one_is_reused()
    {
        var (gw, stub) = Make();
        stub.Routes["POST /v3/subaccounts"] = (HttpStatusCode.OK, """{"status":"success","message":"Subaccount created","data":{"id":9530,"account_number":"0690000037","account_bank":"044","full_name":"Ibra Mili","subaccount_id":"RS_FB312AA6C2C84A13421F3079E714F2CB"}}""");
        var sub = await gw.SaveSubaccountAsync(null, "Wuse Care", "044", "0690000037", 10m, "Ada", "+2348031234567", default);
        Assert.Equal("RS_FB312AA6C2C84A13421F3079E714F2CB", sub.Code);
        Assert.Equal("Ibra Mili", sub.AccountName);
        var sent = JsonDocument.Parse(stub.Calls.Single().Body).RootElement;
        Assert.Equal("044", sent.GetProperty("account_bank").GetString());
        Assert.Equal("NG", sent.GetProperty("country").GetString());
        Assert.Equal("percentage", sent.GetProperty("split_type").GetString());
        Assert.Equal(0.1m, sent.GetProperty("split_value").GetDecimal());   // 10% as Flutterwave's fraction
        Assert.Equal("+2348031234567", sent.GetProperty("business_mobile").GetString());

        stub.Routes["POST /v3/subaccounts"] = (HttpStatusCode.BadRequest, """{"status":"error","message":"Subaccount already exists for this account","data":null}""");
        stub.Routes["GET /v3/subaccounts"] = (HttpStatusCode.OK, """{"status":"success","data":[{"id":9530,"account_number":"0690000037","subaccount_id":"RS_FB312AA6C2C84A13421F3079E714F2CB","full_name":"Ibra Mili"}]}""");
        Assert.Equal("RS_FB312AA6C2C84A13421F3079E714F2CB", (await gw.SaveSubaccountAsync(null, "Wuse Care", "044", "0690000037", 10m, null, "+2348031234567", default)).Code);

        await gw.SetSubaccountActiveAsync("RS_FB312AA6C2C84A13421F3079E714F2CB", false, default);   // nothing to switch off, and no call made
    }

    [Fact]
    public async Task Reconciliation_lists_only_naira_payments_in_the_range_across_pages()
    {
        var (gw, stub) = Make();
        string Page(int n, string rows) => """{"status":"success","meta":{"page_info":{"total":3,"current_page":N,"total_pages":2}},"data":[ROWS]}""".Replace("N,", n + ",").Replace("ROWS", rows);
        stub.Routes["GET /v3/transactions?from=2026-11-08&to=2026-11-11&status=successful&currency=NGN&page=1"] = (HttpStatusCode.OK, Page(1,
            """{"id":1,"tx_ref":"HM-a","amount":100,"currency":"NGN","status":"successful","created_at":"2026-11-09T10:00:00.000Z"},{"id":2,"tx_ref":"HM-usd","amount":5,"currency":"USD","status":"successful","created_at":"2026-11-09T11:00:00.000Z"}"""));
        stub.Routes["GET /v3/transactions?from=2026-11-08&to=2026-11-11&status=successful&currency=NGN&page=2"] = (HttpStatusCode.OK, Page(2,
            """{"id":3,"tx_ref":"HM-b","amount":250.5,"currency":"NGN","status":"successful","created_at":"2026-11-09T12:00:00.000Z"},{"id":4,"tx_ref":"HM-outside","amount":9,"currency":"NGN","status":"successful","created_at":"2026-11-10T09:00:00.000Z"}"""));
        var got = await gw.ListSuccessfulAsync(DateTimeOffset.Parse("2026-11-09T00:00:00Z"), DateTimeOffset.Parse("2026-11-10T00:00:00Z"), default);
        Assert.Equal(["HM-a", "HM-b"], got.Select(g => g.Reference));
        Assert.Equal([10_000L, 25_050L], got.Select(g => g.AmountKobo));
    }

    // ---------------------------------------------------------------- the switch

    private static ServiceProvider Services(Dictionary<string, string?> settings)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        new PaymentsModule().AddServices(services, config);
        return services.BuildServiceProvider();
    }

    private static Dictionary<string, string?> Common => new()
    {
        ["Payments:CallbackUrl"] = "https://api.example.com/api/v1/payments/return",
        ["Payments:PlaceholderEmailDomain"] = "customers.example.com"
    };

    [Fact]
    public void Gateway_flutterwave_needs_its_own_settings_and_nothing_from_paystack()
    {
        var ok = Common;
        ok["Payments:Gateway"] = "flutterwave"; ok["Payments:FlutterwaveSecretKey"] = "FLWSECK_TEST-abc"; ok["Payments:FlutterwaveWebhookHash"] = "a-long-random-secret-hash";
        using (var sp = Services(ok))
        {
            Assert.Equal("flutterwave", sp.GetRequiredService<IOptions<PaymentsOptions>>().Value.Gateway);   // validates on first read
        }

        var noHash = Common; noHash["Payments:Gateway"] = "flutterwave"; noHash["Payments:FlutterwaveSecretKey"] = "FLWSECK_TEST-abc";
        using (var sp = Services(noHash)) Assert.Throws<OptionsValidationException>(() => sp.GetRequiredService<IOptions<PaymentsOptions>>().Value);

        var paystackKey = Common; paystackKey["Payments:Gateway"] = "flutterwave"; paystackKey["Payments:FlutterwaveSecretKey"] = "sk_test_abcdefgh"; paystackKey["Payments:FlutterwaveWebhookHash"] = "a-long-random-secret-hash";
        using (var sp = Services(paystackKey)) Assert.Throws<OptionsValidationException>(() => sp.GetRequiredService<IOptions<PaymentsOptions>>().Value);
    }

    [Fact]
    public void Gateway_paystack_still_needs_its_key_and_an_unknown_gateway_is_refused()
    {
        var ok = Common;
        ok["Payments:Gateway"] = "paystack"; ok["Payments:PaystackSecretKey"] = "sk_test_abcdefgh"; ok["Payments:MandateCallbackUrl"] = "https://api.example.com/api/v1/payments/mandate-return";
        using (var sp = Services(ok)) Assert.Equal("paystack", sp.GetRequiredService<IOptions<PaymentsOptions>>().Value.Gateway);

        var flwKeyOnly = Common; flwKeyOnly["Payments:Gateway"] = "paystack"; flwKeyOnly["Payments:FlutterwaveSecretKey"] = "FLWSECK_TEST-abc";
        using (var sp = Services(flwKeyOnly)) Assert.Throws<OptionsValidationException>(() => sp.GetRequiredService<IOptions<PaymentsOptions>>().Value);

        var unknown = Common; unknown["Payments:Gateway"] = "stripe";
        using (var sp = Services(unknown)) Assert.Throws<OptionsValidationException>(() => sp.GetRequiredService<IOptions<PaymentsOptions>>().Value);
    }
}
