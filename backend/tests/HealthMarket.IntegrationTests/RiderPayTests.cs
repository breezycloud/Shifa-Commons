using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using HealthMarket.Modules.Payments;
using Microsoft.Extensions.DependencyInjection;

namespace HealthMarket.IntegrationTests;

[Collection(nameof(ApiCollection))]
public sealed class RiderPayTests(ApiFactory api)
{
    private const string WuseCare = "0190a001-0000-7000-8000-000000000001";
    private const string Ibuprofen = "0190a002-0000-7000-8000-000000000002";
    private const string Admin = "+2348000000001";
    private const string Pharmacist = "+2348000000002";
    private static readonly (double Lat, double Lng) Pharmacy = (9.0781, 7.4712);
    private static readonly (double Lat, double Lng) Door = (9.0805, 7.4685);

    private void RequireDatabase() => Assert.SkipUnless(api.Available, "PostgreSQL with PostGIS not reachable (set HM_TEST_PG).");

    private static HttpRequestMessage Post(string url, object body, string? key = null)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        if (key is not null) req.Headers.Add("Idempotency-Key", key);
        return req;
    }

    /// <summary>A paid delivery order that a newly registered rider has collected.</summary>
    private async Task<(HttpClient Rider, Guid RiderId, Guid OrderId, Guid JobId, long FeeKobo)> CollectedOrderAsync(string customerPhone, string riderPhone, string key)
    {
        await api.ExecAsync("UPDATE pharmacy.listing SET stock_qty = 50 WHERE pharmacy_id = @p AND product_id = @x", new { p = Guid.Parse(WuseCare), x = Guid.Parse(Ibuprofen) });
        var customer = await api.SignInAsync(customerPhone);
        var orderId = (await (await customer.SendAsync(Post("/api/v1/orders", new
        {
            pharmacyId = WuseCare, items = new[] { new { productId = Ibuprofen, qty = 2 } }, fulfilment = "delivery",
            deliveryAddress = new { line1 = "Plot 9, Aminu Kano Cres", landmark = "opposite Banex", lat = Door.Lat, lng = Door.Lng }
        }, $"{key}-order"))).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var reference = (await (await customer.SendAsync(Post($"/api/v1/orders/{orderId}/pay", new { }, $"{key}-pay"))).Content
            .ReadFromJsonAsync<JsonElement>()).GetProperty("reference").GetString();
        await api.CreateClient().PostAsync($"/api/v1/dev/payments/{reference}/succeed", null);
        await api.DrainOutboxAsync();
        var pharmacist = await api.SignInAsync(Pharmacist);
        foreach (var action in new[] { "accept", "ready" })
            Assert.Equal(HttpStatusCode.NoContent, (await pharmacist.SendAsync(Post($"/api/v1/partner/orders/{orderId}/{action}", new { }))).StatusCode);
        await api.DrainOutboxAsync();

        await (await api.SignInAsync(Admin)).PostAsJsonAsync("/api/v1/admin/riders", new { phone = riderPhone, vehicle = "Motorcycle", plate = (string?)null, coldChain = false });
        var rider = await api.SignInAsync(riderPhone);
        await rider.PostAsJsonAsync("/api/v1/rider/status", new { online = true, lat = Pharmacy.Lat, lng = Pharmacy.Lng });
        var jobId = await api.ScalarAsync<Guid>("SELECT id FROM delivery.job WHERE order_id = @orderId", new { orderId });
        Assert.Equal(HttpStatusCode.NoContent, (await rider.SendAsync(Post($"/api/v1/rider/jobs/{jobId}/accept", new { }))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await rider.SendAsync(Post($"/api/v1/rider/jobs/{jobId}/pickup", new { }))).StatusCode);
        await api.DrainOutboxAsync();
        var riderId = await api.ScalarAsync<Guid>("SELECT rider_id FROM delivery.job WHERE id = @jobId", new { jobId });
        var fee = await api.ScalarAsync<long>("SELECT fee_kobo FROM delivery.job WHERE id = @jobId", new { jobId });
        return (rider, riderId, orderId, jobId, fee);
    }

    private Task<long> LedgerAsync(string account, char direction) =>
        api.ScalarAsync<long>("SELECT coalesce(sum(amount_kobo), 0) FROM payments.ledger_entry WHERE account = @account AND direction = @direction::char", new { account, direction = direction.ToString() });

    [Fact]
    public async Task A_delivered_job_pays_the_rider_the_fee_and_finance_pays_it_out_in_parts()
    {
        RequireDatabase();
        _ = Gateway();
        var (rider, riderId, orderId, jobId, fee) = await CollectedOrderAsync("+2348031110070", "+2348031110071", "pay-delivered");
        Assert.True(fee > 0);

        var before = await rider.GetFromJsonAsync<JsonElement>("/api/v1/rider/earnings");
        Assert.Equal(0, before.GetProperty("balanceKobo").GetInt64());

        var code = await api.ScalarAsync<string>("SELECT handover_code FROM delivery.job WHERE id = @jobId", new { jobId });
        Assert.Equal(HttpStatusCode.NoContent, (await rider.PostAsJsonAsync($"/api/v1/rider/jobs/{jobId}/deliver", new { code })).StatusCode);
        await api.DrainOutboxAsync();

        var earned = await rider.GetFromJsonAsync<JsonElement>("/api/v1/rider/earnings");
        Assert.Equal(fee, earned.GetProperty("balanceKobo").GetInt64());   // 100% of the fee by default
        Assert.Equal(1, earned.GetProperty("rangeDeliveries").GetInt32());
        var line = Assert.Single(earned.GetProperty("entries").EnumerateArray());
        Assert.Equal(("delivery", orderId, fee), (line.GetProperty("kind").GetString(), line.GetProperty("orderId").GetGuid(), line.GetProperty("amountKobo").GetInt64()));

        // The same money is in the ledger: owed to the rider, taken out of the delivery fees collected.
        Assert.Equal(fee, await LedgerAsync($"rider:{riderId}:payable", 'C'));
        Assert.True(await LedgerAsync("platform:delivery_fees", 'D') >= fee);

        // Only finance sees balances or records payouts.
        var customer = await api.SignInAsync("+2348031110072");
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync("/api/v1/admin/rider-pay")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await rider.PostAsJsonAsync($"/api/v1/admin/rider-pay/{riderId}/payouts", new { amountKobo = 100L, reference = "SELF-PAY" })).StatusCode);

        var admin = await api.SignInAsync(Admin);
        var balances = await admin.GetFromJsonAsync<JsonElement>("/api/v1/admin/rider-pay");
        var row = balances.EnumerateArray().Single(r => r.GetProperty("userId").GetGuid() == riderId);
        Assert.Equal((fee, fee, 0L), (row.GetProperty("balanceKobo").GetInt64(), row.GetProperty("earnedKobo").GetInt64(), row.GetProperty("paidKobo").GetInt64()));

        // Paystack is not called, and nothing is marked paid, until the rider has a recipient code.
        var part = Math.Max(1, fee / 4);
        var missing = await admin.PostAsJsonAsync($"/api/v1/admin/rider-pay/{riderId}/payouts", new { amountKobo = part, reference = "TRF-0001", note = "Opay" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, missing.StatusCode);
        Assert.Equal("no_payout_account", (await missing.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        Assert.Equal(0, await api.ScalarAsync<int>("SELECT count(*)::int FROM delivery.rider_payout WHERE rider_id = @riderId", new { riderId }));
        await api.ExecAsync("UPDATE delivery.rider SET transfer_recipient = 'RCP_test0001' WHERE user_id = @riderId", new { riderId });

        // A part now, never more than is owed, then the rest. The fake gateway confirms each transfer.
        var first = await admin.PostAsJsonAsync($"/api/v1/admin/rider-pay/{riderId}/payouts", new { amountKobo = part, reference = "TRF-0001", note = "Opay" });
        var firstBody = await first.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(("paid", fee - part), (firstBody.GetProperty("status").GetString(), firstBody.GetProperty("balanceKobo").GetInt64()));
        var tooMuch = await admin.PostAsJsonAsync($"/api/v1/admin/rider-pay/{riderId}/payouts", new { amountKobo = fee, reference = "TRF-0002" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, tooMuch.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync($"/api/v1/admin/rider-pay/{riderId}/payouts", new { amountKobo = 100L, reference = "x" })).StatusCode);
        var rest = await admin.PostAsJsonAsync($"/api/v1/admin/rider-pay/{riderId}/payouts", new { reference = "TRF-0003" });
        Assert.Equal(HttpStatusCode.Created, rest.StatusCode);
        Assert.Equal(0, (await rest.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("balanceKobo").GetInt64());
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"/api/v1/admin/rider-pay/{riderId}/payouts", new { reference = "TRF-0004" })).StatusCode);
        await api.DrainOutboxAsync();

        var after = await rider.GetFromJsonAsync<JsonElement>("/api/v1/rider/earnings");
        Assert.Equal((0L, fee), (after.GetProperty("balanceKobo").GetInt64(), after.GetProperty("paidKobo").GetInt64()));
        Assert.Equal(2, after.GetProperty("payouts").GetArrayLength());
        Assert.Equal(fee, await LedgerAsync($"rider:{riderId}:payable", 'D'));   // what was owed is settled
        Assert.Contains(api.Sms.Sent, m => m.Phone == "+2348031110071" && m.Text.Contains("You were paid") && m.Text.Contains("TRF-0003"));
    }

    [Fact]
    public async Task A_failed_trip_pays_half_the_fee_and_is_a_cost_to_the_platform()
    {
        RequireDatabase();
        var (rider, riderId, _, jobId, fee) = await CollectedOrderAsync("+2348031110073", "+2348031110074", "pay-failed");

        await rider.PostAsJsonAsync("/api/v1/rider/location", new { lat = Door.Lat, lng = Door.Lng, jobId });
        Assert.Equal(HttpStatusCode.NoContent, (await rider.PostAsJsonAsync($"/api/v1/rider/jobs/{jobId}/fail", new { reason = "customer_unreachable", note = (string?)null })).StatusCode);
        await api.DrainOutboxAsync();

        var half = fee * 50 / 100;
        var earned = await rider.GetFromJsonAsync<JsonElement>("/api/v1/rider/earnings");
        Assert.Equal(half, earned.GetProperty("balanceKobo").GetInt64());
        Assert.Equal("failed_trip", Assert.Single(earned.GetProperty("entries").EnumerateArray()).GetProperty("kind").GetString());
        Assert.Equal(0, earned.GetProperty("rangeDeliveries").GetInt32());   // a failed trip is not a delivery
        Assert.Equal(half, await LedgerAsync($"rider:{riderId}:payable", 'C'));
        Assert.True(await LedgerAsync("platform:rider_pay_expense", 'D') >= half);
    }

    [Fact]
    public async Task A_payout_is_not_marked_paid_until_the_provider_confirms_it_and_the_same_reference_is_not_sent_twice()
    {
        RequireDatabase();
        var gateway = Gateway();
        var (rider, riderId, _, jobId, fee) = await CollectedOrderAsync("+2348031110075", "+2348031110076", "pay-transfer");
        var code = await api.ScalarAsync<string>("SELECT handover_code FROM delivery.job WHERE id = @jobId", new { jobId });
        Assert.Equal(HttpStatusCode.NoContent, (await rider.PostAsJsonAsync($"/api/v1/rider/jobs/{jobId}/deliver", new { code })).StatusCode);
        await api.DrainOutboxAsync();
        var admin = await api.SignInAsync(Admin);
        await api.ExecAsync("UPDATE delivery.rider SET transfer_recipient = 'RCP_test0076' WHERE user_id = @riderId", new { riderId });

        gateway.FailNextTransfer = true;
        var failed = await admin.PostAsJsonAsync($"/api/v1/admin/rider-pay/{riderId}/payouts", new { reference = "TRF-FAIL-1" });
        var failedBody = await failed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal((HttpStatusCode.Created, "failed", fee), (failed.StatusCode, failedBody.GetProperty("status").GetString(), failedBody.GetProperty("balanceKobo").GetInt64()));
        await api.DrainOutboxAsync();
        Assert.DoesNotContain(api.Sms.Sent, m => m.Text.Contains("TRF-FAIL-1"));
        Assert.Equal(0, await LedgerAsync($"rider:{riderId}:payable", 'D'));

        var started = gateway.TransfersStarted;
        var replay = await admin.PostAsJsonAsync($"/api/v1/admin/rider-pay/{riderId}/payouts", new { reference = "TRF-FAIL-1" });
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(started, gateway.TransfersStarted);

        var part = Math.Max(1, fee / 4);
        gateway.NextTransferAmount = part + 1;
        var mismatch = await admin.PostAsJsonAsync($"/api/v1/admin/rider-pay/{riderId}/payouts", new { amountKobo = part, reference = "TRF-MIS-1" });
        var mismatchBody = await mismatch.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("failed", mismatchBody.GetProperty("status").GetString());
        Assert.Equal(fee, mismatchBody.GetProperty("balanceKobo").GetInt64());

        gateway.NextTransferStatus = "pending";
        var pending = await admin.PostAsJsonAsync($"/api/v1/admin/rider-pay/{riderId}/payouts", new { reference = "TRF-PEND-1" });
        var pendingBody = await pending.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(("pending", 0L), (pendingBody.GetProperty("status").GetString(), pendingBody.GetProperty("balanceKobo").GetInt64()));
        await api.DrainOutboxAsync();
        Assert.DoesNotContain(api.Sms.Sent, m => m.Text.Contains("TRF-PEND-1"));
        Assert.Equal(0, await LedgerAsync($"rider:{riderId}:payable", 'D'));

        // The webhook body says the transfer failed. The provider, re-read, says it succeeded. Only that counts.
        gateway.CompleteTransfer("TRF-PEND-1");
        var startedAfterPending = gateway.TransfersStarted;
        await using var scope = api.Services.CreateAsyncScope();
        var processor = scope.ServiceProvider.GetRequiredService<WebhookProcessor>();
        var body = Encoding.UTF8.GetBytes("""{"event":"transfer.failed","data":{"reference":"TRF-PEND-1","id":9001,"status":"failed"}}""");
        Assert.True(await processor.ReceiveAsync(body, "paystack", CancellationToken.None));
        await api.DrainOutboxAsync();
        Assert.Equal("paid", await api.ScalarAsync<string>("SELECT status FROM delivery.rider_payout WHERE reference = 'TRF-PEND-1'"));
        Assert.Equal(startedAfterPending, gateway.TransfersStarted);
        Assert.Contains(api.Sms.Sent, m => m.Phone == "+2348031110076" && m.Text.Contains("You were paid") && m.Text.Contains("TRF-PEND-1"));
        Assert.Equal(fee, await LedgerAsync($"rider:{riderId}:payable", 'D'));

        Assert.True(await processor.ReceiveAsync(body, "paystack", CancellationToken.None));
        await api.DrainOutboxAsync();
        Assert.Equal(fee, await LedgerAsync($"rider:{riderId}:payable", 'D'));
    }

    private FakeGateway Gateway()
    {
        var gateway = api.Services.GetRequiredService<HealthMarket.Modules.Payments.FakeGateway>();
        gateway.FailNextTransfer = false;
        gateway.NextTransferStatus = "success";
        gateway.NextTransferAmount = null;
        return gateway;
    }
}
