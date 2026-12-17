using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace HealthMarket.IntegrationTests;

[Collection(nameof(ApiCollection))]
public sealed class PushNotificationTests(ApiFactory api)
{
    private const string WuseCare = "0190a001-0000-7000-8000-000000000001";
    private const string Ibuprofen = "0190a002-0000-7000-8000-000000000002";
    private const string Pharmacist = "+2348000000002";
    private const string Customer = "+2348031110090";
    private const string PharmacistDevice = "test-device-token-pharmacist-0001";
    private const string CustomerDevice = "test-device-token-customer-0001";

    private void RequireDatabase() => Assert.SkipUnless(api.Available, "PostgreSQL with PostGIS not reachable (set HM_TEST_PG).");

    private static HttpRequestMessage Post(string url, object body, string? key = null)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        if (key is not null) req.Headers.Add("Idempotency-Key", key);
        return req;
    }

    [Fact]
    public async Task Registered_devices_get_pushes_with_where_to_open_and_stop_after_sign_out()
    {
        RequireDatabase();
        await api.ExecAsync("UPDATE pharmacy.listing SET stock_qty = 50 WHERE pharmacy_id = @p AND product_id = @x",
            new { p = Guid.Parse(WuseCare), x = Guid.Parse(Ibuprofen) });
        var pharmacist = await api.SignInAsync(Pharmacist);
        var customer = await api.SignInAsync(Customer);
        Assert.Equal(HttpStatusCode.NoContent, (await pharmacist.PostAsJsonAsync("/api/v1/me/devices", new { token = PharmacistDevice, platform = "web" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await customer.PostAsJsonAsync("/api/v1/me/devices", new { token = CustomerDevice, platform = "android" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await customer.PostAsJsonAsync("/api/v1/me/devices", new { token = CustomerDevice, platform = "windows" })).StatusCode);

        try
        {
            var orderId = (await (await customer.SendAsync(Post("/api/v1/orders", new
            {
                pharmacyId = WuseCare, items = new[] { new { productId = Ibuprofen, qty = 1 } }, fulfilment = "pickup"
            }, "push-order"))).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
            var reference = (await (await customer.SendAsync(Post($"/api/v1/orders/{orderId}/pay", new { }, "push-pay"))).Content
                .ReadFromJsonAsync<JsonElement>()).GetProperty("reference").GetString();
            await api.CreateClient().PostAsync($"/api/v1/dev/payments/{reference}/succeed", null);
            await api.DrainOutboxAsync();

            // The pharmacist's app opens this pharmacy's board from the message.
            var shortId = HealthMarket.Contracts.OrderReference.Of(orderId);
            var newOrder = Assert.Single(api.Push.Sent, p => p.Token == PharmacistDevice && p.Body.Contains(shortId));
            Assert.Equal(("New order", "partner_order", orderId.ToString(), WuseCare),
                (newOrder.Title, newOrder.Data["type"], newOrder.Data["id"], newOrder.Data["pharmacyId"]));
            Assert.DoesNotContain(api.Sms.Sent, m => m.Phone == Pharmacist && m.Text.Contains(shortId));   // pushed, so no text

            Assert.Equal(HttpStatusCode.NoContent, (await pharmacist.SendAsync(Post($"/api/v1/partner/orders/{orderId}/accept", new { }))).StatusCode);
            await api.DrainOutboxAsync();
            var accepted = Assert.Single(api.Push.Sent, p => p.Token == CustomerDevice && p.Body.Contains("accepted"));
            Assert.Equal(("order", orderId.ToString()), (accepted.Data["type"], accepted.Data["id"]));
            Assert.DoesNotContain(api.Sms.Sent, m => m.Phone == Customer && m.Text.Contains("accepted"));

            // Signed out: the device is forgotten and the customer is texted instead.
            Assert.Equal(HttpStatusCode.NoContent, (await customer.DeleteAsync($"/api/v1/me/devices/{CustomerDevice}")).StatusCode);
            foreach (var action in new[] { "preparing", "ready" })
                Assert.Equal(HttpStatusCode.NoContent, (await pharmacist.SendAsync(Post($"/api/v1/partner/orders/{orderId}/{action}", new { }))).StatusCode);
            await api.DrainOutboxAsync();
            Assert.DoesNotContain(api.Push.Sent, p => p.Token == CustomerDevice && p.Body.Contains("ready"));
            Assert.Contains(api.Sms.Sent, m => m.Phone == Customer && m.Text.Contains($"Order {shortId}: Your order is ready"));
        }
        finally
        {
            // Other tests expect the shared pharmacist account to be reached by SMS.
            await pharmacist.DeleteAsync($"/api/v1/me/devices/{PharmacistDevice}");
            await customer.DeleteAsync($"/api/v1/me/devices/{CustomerDevice}");
        }
    }

    [Fact]
    public async Task Nearby_free_riders_are_alerted_to_a_new_job_by_push_only()
    {
        RequireDatabase();
        await api.ExecAsync("UPDATE pharmacy.listing SET stock_qty = 50 WHERE pharmacy_id = @p AND product_id = @x",
            new { p = Guid.Parse(WuseCare), x = Guid.Parse(Ibuprofen) });
        var admin = await api.SignInAsync("+2348000000001");
        var riders = new Dictionary<string, (double Lat, double Lng)>
        {
            ["+2348031110091"] = (9.0790, 7.4720),   // ~150 m from the pharmacy: alerted
            ["+2348031110092"] = (9.1500, 7.3500),   // ~15 km away: not alerted
        };
        var clients = new Dictionary<string, HttpClient>();
        foreach (var (phone, at) in riders)
        {
            await admin.PostAsJsonAsync("/api/v1/admin/riders", new { phone, vehicle = "Motorcycle", plate = (string?)null, coldChain = false });
            var rider = clients[phone] = await api.SignInAsync(phone);
            await rider.PostAsJsonAsync("/api/v1/rider/status", new { online = true, lat = at.Lat, lng = at.Lng });
            Assert.Equal(HttpStatusCode.NoContent, (await rider.PostAsJsonAsync("/api/v1/me/devices", new { token = $"rider-device-{phone}", platform = "android" })).StatusCode);
        }

        try
        {
            async Task<(Guid OrderId, Guid JobId)> ReadyOrderAsync(string key)
            {
                var customer = await api.SignInAsync("+2348031110093");   // not Customer: its texts are checked above
                var orderId = (await (await customer.SendAsync(Post("/api/v1/orders", new
                {
                    pharmacyId = WuseCare, items = new[] { new { productId = Ibuprofen, qty = 1 } }, fulfilment = "delivery",
                    deliveryAddress = new { line1 = "Plot 9, Aminu Kano Cres", landmark = (string?)null, lat = 9.0805, lng = 7.4685 }
                }, $"{key}-order"))).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
                var reference = (await (await customer.SendAsync(Post($"/api/v1/orders/{orderId}/pay", new { }, $"{key}-pay"))).Content
                    .ReadFromJsonAsync<JsonElement>()).GetProperty("reference").GetString();
                await api.CreateClient().PostAsync($"/api/v1/dev/payments/{reference}/succeed", null);
                await api.DrainOutboxAsync();
                var pharmacist = await api.SignInAsync(Pharmacist);
                foreach (var action in new[] { "accept", "ready" })
                    Assert.Equal(HttpStatusCode.NoContent, (await pharmacist.SendAsync(Post($"/api/v1/partner/orders/{orderId}/{action}", new { }))).StatusCode);
                await api.DrainOutboxAsync();
                return (orderId, await api.ScalarAsync<Guid>("SELECT id FROM delivery.job WHERE order_id = @orderId", new { orderId }));
            }

            var first = await ReadyOrderAsync("alert-1");
            var alert = Assert.Single(api.Push.Sent, p => p.Token == "rider-device-+2348031110091" && p.Data["id"] == first.JobId.ToString());
            Assert.Equal(("New delivery nearby", "rider_job"), (alert.Title, alert.Data["type"]));
            Assert.Contains("Pickup at Wuse Care Pharmacy, 0.1 km from you.", alert.Body);
            Assert.DoesNotContain(api.Push.Sent, p => p.Token == "rider-device-+2348031110092");
            Assert.DoesNotContain(api.Sms.Sent, m => riders.ContainsKey(m.Phone) && m.Text.Contains("delivery"));   // never texted

            // A rider with a job in hand is not disturbed by the next one.
            Assert.Equal(HttpStatusCode.NoContent, (await clients["+2348031110091"].SendAsync(Post($"/api/v1/rider/jobs/{first.JobId}/accept", new { }))).StatusCode);
            var second = await ReadyOrderAsync("alert-2");
            Assert.DoesNotContain(api.Push.Sent, p => p.Data.TryGetValue("id", out var id) && id == second.JobId.ToString() && p.Token.StartsWith("rider-device-", StringComparison.Ordinal));
        }
        finally
        {
            foreach (var (phone, rider) in clients)
            {
                await rider.DeleteAsync($"/api/v1/me/devices/rider-device-{Uri.EscapeDataString(phone)}");
                await rider.PostAsJsonAsync("/api/v1/rider/status", new { online = false, lat = riders[phone].Lat, lng = riders[phone].Lng });
            }
        }
    }
}
