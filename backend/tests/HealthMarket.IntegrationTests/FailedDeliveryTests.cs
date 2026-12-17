using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace HealthMarket.IntegrationTests;

[Collection(nameof(ApiCollection))]
public sealed class FailedDeliveryTests(ApiFactory api)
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

    private async Task<string> OrderStatusAsync(Guid orderId) =>
        await api.ScalarAsync<string>("SELECT status FROM orders.customer_order WHERE id = @orderId", new { orderId });

    /// <summary>A paid delivery order that a newly registered rider has collected.</summary>
    private async Task<(HttpClient Customer, HttpClient Rider, Guid OrderId, Guid JobId)> CollectedOrderAsync(string customerPhone, string riderPhone, string key)
    {
        await api.ExecAsync("UPDATE pharmacy.listing SET stock_qty = 50 WHERE pharmacy_id = @p AND product_id = @x",
            new { p = Guid.Parse(WuseCare), x = Guid.Parse(Ibuprofen) });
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
        Assert.Equal("out_for_delivery", await OrderStatusAsync(orderId));
        return (customer, rider, orderId, jobId);
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage res) =>
        (await res.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("code", out var c) ? c.GetString() : null;

    [Fact]
    public async Task Rider_reports_from_the_door_and_the_customer_sends_it_again_to_a_corrected_address()
    {
        RequireDatabase();
        var (customer, rider, orderId, jobId) = await CollectedOrderAsync("+2348031110040", "+2348031110041", "fail-retry");

        // Still at the pharmacy (~400 m away): not accepted as "unreachable".
        var far = await rider.PostAsJsonAsync($"/api/v1/rider/jobs/{jobId}/fail", new { reason = "customer_unreachable", note = (string?)null });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, far.StatusCode);
        Assert.Equal("too_far", await CodeAsync(far));
        // "Other" needs a note.
        Assert.Equal(HttpStatusCode.BadRequest, (await rider.PostAsJsonAsync($"/api/v1/rider/jobs/{jobId}/fail", new { reason = "other", note = "" })).StatusCode);

        await rider.PostAsJsonAsync("/api/v1/rider/location", new { lat = Door.Lat, lng = Door.Lng, jobId });
        Assert.Equal(HttpStatusCode.NoContent, (await rider.PostAsJsonAsync($"/api/v1/rider/jobs/{jobId}/fail", new { reason = "customer_unreachable", note = (string?)null })).StatusCode);
        await api.DrainOutboxAsync();

        var order = await customer.GetFromJsonAsync<JsonElement>($"/api/v1/orders/{orderId}");
        Assert.Equal("delivery_failed", order.GetProperty("status").GetString());
        Assert.Equal("The rider could not reach you at the address.", order.GetProperty("history").EnumerateArray().Last().GetProperty("note").GetString());
        Assert.Empty((await rider.GetFromJsonAsync<JsonElement[]>("/api/v1/rider/jobs/active"))!);
        // Customer and pharmacy are told; the pharmacist holds two roles there but gets one text.
        var shortId = HealthMarket.Contracts.OrderReference.Of(orderId);
        Assert.Single(api.Sms.Sent, m => m.Phone == "+2348031110040" && m.Text.Contains($"Order {shortId}: We could not deliver"));
        Assert.Single(api.Sms.Sent, m => m.Phone == Pharmacist && m.Text.Contains($"Order {shortId} could not be delivered"));
        Assert.Contains((await (await api.SignInAsync(Pharmacist)).GetFromJsonAsync<JsonElement[]>($"/api/v1/partner/pharmacies/{WuseCare}/orders"))!,
            o => o.GetProperty("id").GetGuid() == orderId && o.GetProperty("status").GetString() == "delivery_failed");

        // The rider is reminded to take it back (from the server, so it survives an app restart).
        Assert.Contains((await rider.GetFromJsonAsync<JsonElement[]>("/api/v1/rider/jobs/returning"))!, j => j.GetProperty("orderId").GetGuid() == orderId);

        // Outside the delivery area is refused; a corrected nearby address is accepted but waits for the package.
        var outside = await customer.PostAsJsonAsync($"/api/v1/orders/{orderId}/retry-delivery",
            new { deliveryAddress = new { line1 = "Lagos", landmark = (string?)null, lat = 6.5244, lng = 3.3792 } });
        Assert.Equal("out_of_delivery_area", await CodeAsync(outside));
        var retry = await customer.PostAsJsonAsync($"/api/v1/orders/{orderId}/retry-delivery",
            new { deliveryAddress = new { line1 = "Plot 11, Aminu Kano Cres", landmark = "blue gate", lat = 9.0809, lng = 7.4690 } });
        Assert.True((await retry.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("waitingForReturn").GetBoolean());
        await api.DrainOutboxAsync();
        Assert.Equal("delivery_failed", await OrderStatusAsync(orderId));
        Assert.Equal("failed", await api.ScalarAsync<string>("SELECT status FROM delivery.job WHERE id = @jobId", new { jobId }));   // no new rider yet
        var mine = await customer.GetFromJsonAsync<JsonElement>($"/api/v1/orders/{orderId}");
        Assert.True(mine.GetProperty("retryRequested").GetBoolean());
        Assert.Equal(JsonValueKind.Null, mine.GetProperty("replyBy").ValueKind);   // answered: no auto-cancel

        // The pharmacy confirms it is back: out it goes again.
        var pharmacist = await api.SignInAsync(Pharmacist);
        var board = (await pharmacist.GetFromJsonAsync<JsonElement[]>($"/api/v1/partner/pharmacies/{WuseCare}/orders"))!.Single(o => o.GetProperty("id").GetGuid() == orderId);
        Assert.True(board.GetProperty("awaitingReturn").GetBoolean());
        Assert.True(board.GetProperty("retryRequested").GetBoolean());
        Assert.Equal(HttpStatusCode.NoContent, (await pharmacist.SendAsync(Post($"/api/v1/partner/orders/{orderId}/returned", new { }))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await pharmacist.SendAsync(Post($"/api/v1/partner/orders/{orderId}/returned", new { }))).StatusCode);
        await api.DrainOutboxAsync();

        Assert.DoesNotContain((await rider.GetFromJsonAsync<JsonElement[]>("/api/v1/rider/jobs/returning"))!, j => j.GetProperty("orderId").GetGuid() == orderId);
        Assert.Equal("ready", await OrderStatusAsync(orderId));
        var job = await api.ScalarAsync<string>(
            "SELECT status || '|' || coalesce(rider_id::text, '-') || '|' || dropoff_line || '|' || handover_attempts FROM delivery.job WHERE id = @jobId", new { jobId });
        Assert.Equal("pending|-|Plot 11, Aminu Kano Cres|0", job);
        Assert.Equal(1, await api.ScalarAsync<int>("SELECT count(*)::int FROM delivery.job WHERE order_id = @orderId", new { orderId }));
    }

    [Fact]
    public async Task Cancelling_after_a_failed_delivery_refunds_in_full_and_restocks()
    {
        RequireDatabase();
        var (customer, rider, orderId, jobId) = await CollectedOrderAsync("+2348031110042", "+2348031110043", "fail-cancel");
        var stockBefore = await api.ScalarAsync<int>("SELECT stock_qty FROM pharmacy.listing WHERE pharmacy_id = @p AND product_id = @x",
            new { p = Guid.Parse(WuseCare), x = Guid.Parse(Ibuprofen) });

        // Wrong address is allowed from anywhere, with a note.
        Assert.Equal(HttpStatusCode.NoContent, (await rider.PostAsJsonAsync($"/api/v1/rider/jobs/{jobId}/fail",
            new { reason = "wrong_address", note = "No Plot 9 on this street" })).StatusCode);
        await api.DrainOutboxAsync();
        Assert.Equal("delivery_failed", await OrderStatusAsync(orderId));

        Assert.Equal(HttpStatusCode.NoContent, (await customer.PostAsJsonAsync($"/api/v1/orders/{orderId}/cancel", new { reason = "Not needed any more" })).StatusCode);
        await api.DrainOutboxAsync();

        Task<int> Stock() => api.ScalarAsync<int>("SELECT stock_qty FROM pharmacy.listing WHERE pharmacy_id = @p AND product_id = @x",
            new { p = Guid.Parse(WuseCare), x = Guid.Parse(Ibuprofen) });
        Assert.Equal("cancelled", await OrderStatusAsync(orderId));
        Assert.Equal(stockBefore, await Stock());   // still with the rider: not on the shelf yet

        var pharmacist = await api.SignInAsync(Pharmacist);
        Assert.Contains((await pharmacist.GetFromJsonAsync<JsonElement[]>($"/api/v1/partner/pharmacies/{WuseCare}/orders"))!,
            o => o.GetProperty("id").GetGuid() == orderId && o.GetProperty("status").GetString() == "cancelled" && o.GetProperty("awaitingReturn").GetBoolean());
        Assert.Equal(HttpStatusCode.NoContent, (await pharmacist.SendAsync(Post($"/api/v1/partner/orders/{orderId}/returned", new { }))).StatusCode);
        await api.DrainOutboxAsync();
        Assert.Equal(stockBefore + 2, await Stock());
        Assert.Equal("cancelled", await OrderStatusAsync(orderId));
        var total = await api.ScalarAsync<long>("SELECT total_kobo FROM orders.customer_order WHERE id = @orderId", new { orderId });
        Assert.Equal(total, await api.ScalarAsync<long>("SELECT amount_kobo FROM payments.refund WHERE order_id = @orderId", new { orderId }));   // delivery fee included
    }

    [Fact]
    public async Task Customers_cannot_use_retry_to_move_an_order_along()
    {
        RequireDatabase();
        await api.ExecAsync("UPDATE pharmacy.listing SET stock_qty = 50 WHERE pharmacy_id = @p AND product_id = @x",
            new { p = Guid.Parse(WuseCare), x = Guid.Parse(Ibuprofen) });
        var customer = await api.SignInAsync("+2348031110044");
        var orderId = (await (await customer.SendAsync(Post("/api/v1/orders", new
        {
            pharmacyId = WuseCare, items = new[] { new { productId = Ibuprofen, qty = 1 } }, fulfilment = "delivery",
            deliveryAddress = new { line1 = "Plot 9", landmark = (string?)null, lat = Door.Lat, lng = Door.Lng }
        }, "retry-guard-order"))).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var reference = (await (await customer.SendAsync(Post($"/api/v1/orders/{orderId}/pay", new { }, "retry-guard-pay"))).Content
            .ReadFromJsonAsync<JsonElement>()).GetProperty("reference").GetString();
        await api.CreateClient().PostAsync($"/api/v1/dev/payments/{reference}/succeed", null);
        await api.DrainOutboxAsync();
        foreach (var action in new[] { "accept", "preparing" })
            await (await api.SignInAsync(Pharmacist)).SendAsync(Post($"/api/v1/partner/orders/{orderId}/{action}", new { }));

        var res = await customer.PostAsJsonAsync($"/api/v1/orders/{orderId}/retry-delivery", new { deliveryAddress = (object?)null });
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Equal("preparing", await OrderStatusAsync(orderId));
    }

    [Fact]
    public async Task Unanswered_failed_deliveries_are_cancelled_after_the_reply_window_and_answered_ones_are_not()
    {
        RequireDatabase();
        var (silent, rider1, silentOrder, silentJob) = await CollectedOrderAsync("+2348031110045", "+2348031110046", "fail-silent");
        var (answered, rider2, answeredOrder, answeredJob) = await CollectedOrderAsync("+2348031110047", "+2348031110048", "fail-answered");
        foreach (var (r, job) in new[] { (rider1, silentJob), (rider2, answeredJob) })
            Assert.Equal(HttpStatusCode.NoContent, (await r.PostAsJsonAsync($"/api/v1/rider/jobs/{job}/fail", new { reason = "wrong_address", note = "Gate number missing" })).StatusCode);
        await api.DrainOutboxAsync();
        await answered.PostAsJsonAsync($"/api/v1/orders/{answeredOrder}/retry-delivery", new { deliveryAddress = (object?)null });

        var replyBy = (await silent.GetFromJsonAsync<JsonElement>($"/api/v1/orders/{silentOrder}")).GetProperty("replyBy").GetDateTimeOffset();
        Assert.InRange(replyBy - DateTimeOffset.UtcNow, TimeSpan.FromHours(47.9), TimeSpan.FromHours(48.1));   // Orders:FailedDeliveryReplyHours default

        await api.ExecAsync("UPDATE orders.customer_order SET delivery_failed_at = now() - interval '49 hours' WHERE id = ANY(@ids)",
            new { ids = new[] { silentOrder, answeredOrder } });
        var worker = api.Services.GetRequiredService<HealthMarket.Modules.Orders.UnansweredFailedDeliveries>();
        Assert.True(await worker.CancelDueAsync(CancellationToken.None) >= 1);
        await api.DrainOutboxAsync();

        Assert.Equal("cancelled", await OrderStatusAsync(silentOrder));
        Assert.Equal("delivery_failed", await OrderStatusAsync(answeredOrder));   // waiting for the package, not abandoned
        var total = await api.ScalarAsync<long>("SELECT total_kobo FROM orders.customer_order WHERE id = @silentOrder", new { silentOrder });
        Assert.Equal(total, await api.ScalarAsync<long>("SELECT amount_kobo FROM payments.refund WHERE order_id = @silentOrder", new { silentOrder }));
        Assert.Contains(api.Sms.Sent, m => m.Phone == "+2348031110045" && m.Text.Contains("cancelled. A full refund is on its way"));
    }

    [Fact]
    public async Task A_customer_is_reminded_before_an_unanswered_failed_delivery_is_cancelled()
    {
        RequireDatabase();
        var (_, rider, orderId, jobId) = await CollectedOrderAsync("+2348031110052", "+2348031110053", "fail-remind");
        Assert.Equal(HttpStatusCode.NoContent, (await rider.PostAsJsonAsync($"/api/v1/rider/jobs/{jobId}/fail", new { reason = "wrong_address", note = "Gate number missing" })).StatusCode);
        await api.DrainOutboxAsync();

        var worker = api.Services.GetRequiredService<HealthMarket.Modules.Orders.UnansweredFailedDeliveries>();
        await api.ExecAsync("UPDATE orders.customer_order SET delivery_failed_at = now() - interval '49 hours' WHERE id = @orderId", new { orderId });

        // The lead is unset in configuration, so the production path sends nothing.
        Assert.Equal(0, await worker.RemindDueAsync(CancellationToken.None));
        // And a cancellation that requires a reminder already sent does not cancel yet.
        Assert.Equal(0, await worker.CancelDueAsync(CancellationToken.None, requirePriorReminder: true, remindedBefore: DateTimeOffset.UtcNow));
        Assert.Equal("delivery_failed", await OrderStatusAsync(orderId));

        // An answer (re-send) is not reminded.
        await api.ExecAsync("UPDATE orders.customer_order SET retry_requested = true WHERE id = @orderId", new { orderId });
        Assert.Equal(0, await worker.RemindDueAsync(CancellationToken.None, hoursBeforeCancel: 24));
        await api.ExecAsync("UPDATE orders.customer_order SET retry_requested = false WHERE id = @orderId", new { orderId });

        Assert.Equal(1, await worker.RemindDueAsync(CancellationToken.None, hoursBeforeCancel: 24));
        await api.DrainOutboxAsync();
        Assert.Contains(api.Sms.Sent, m => m.Phone == "+2348031110052" && m.Text.Contains("refund you in full"));
        Assert.Equal("delivery_failed", await OrderStatusAsync(orderId));
        Assert.Equal(0, await worker.RemindDueAsync(CancellationToken.None, hoursBeforeCancel: 24));

        // The pass that sent the reminder does not also cancel it: the cutoff is the time that pass started.
        Assert.Equal(0, await worker.CancelDueAsync(CancellationToken.None, requirePriorReminder: true, remindedBefore: DateTimeOffset.UtcNow.AddMinutes(-5)));
        Assert.Equal("delivery_failed", await OrderStatusAsync(orderId));

        await api.ExecAsync("UPDATE orders.customer_order SET cancel_reminded_at = now() - interval '1 hour' WHERE id = @orderId", new { orderId });
        Assert.True(await worker.CancelDueAsync(CancellationToken.None, requirePriorReminder: true, remindedBefore: DateTimeOffset.UtcNow) >= 1);
        await api.DrainOutboxAsync();
        Assert.Equal("cancelled", await OrderStatusAsync(orderId));
        var total = await api.ScalarAsync<long>("SELECT total_kobo FROM orders.customer_order WHERE id = @orderId", new { orderId });
        Assert.Equal(total, await api.ScalarAsync<long>("SELECT amount_kobo FROM payments.refund WHERE order_id = @orderId", new { orderId }));
    }
}
