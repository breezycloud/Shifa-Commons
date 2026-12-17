using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;

namespace HealthMarket.IntegrationTests;

[Collection(nameof(ApiCollection))]
public sealed class DeliveryTrackingTests(ApiFactory api)
{
    private const string WuseCare = "0190a001-0000-7000-8000-000000000001";
    private const string Multivitamin = "0190a002-0000-7000-8000-000000000009";
    private const string Admin = "+2348000000001";
    private const string Pharmacist = "+2348000000002";
    private const string Customer = "+2348031110020";
    private const string Rider = "+2348031110021";
    private const string Stranger = "+2348031110022";

    private void RequireDatabase() => Assert.SkipUnless(api.Available, "PostgreSQL with PostGIS not reachable (set HM_TEST_PG).");

    private static HttpRequestMessage Post(string url, object body, string? idempotencyKey = null)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        if (idempotencyKey is not null) req.Headers.Add("Idempotency-Key", idempotencyKey);
        return req;
    }

    private HubConnection Hub(HttpClient signedIn) => new HubConnectionBuilder()
        .WithUrl(new Uri(api.Server.BaseAddress, "/api/v1/hubs/tracking"), o =>
        {
            o.Transports = HttpTransportType.LongPolling;   // TestServer has no WebSockets
            o.HttpMessageHandlerFactory = _ => api.Server.CreateHandler();
            o.AccessTokenProvider = () => Task.FromResult<string?>(signedIn.DefaultRequestHeaders.Authorization!.Parameter);
        })
        .Build();

    [Fact]
    public async Task Customer_follows_their_rider_live_and_strangers_cannot()
    {
        RequireDatabase();
        await api.ExecAsync("UPDATE pharmacy.listing SET stock_qty = 50 WHERE pharmacy_id = @p AND product_id = @x",
            new { p = Guid.Parse(WuseCare), x = Guid.Parse(Multivitamin) });

        // A paid delivery order the pharmacy has packed.
        var customer = await api.SignInAsync(Customer);
        var orderId = (await (await customer.SendAsync(Post("/api/v1/orders", new
        {
            pharmacyId = WuseCare, items = new[] { new { productId = Multivitamin, qty = 1 } }, fulfilment = "delivery",
            deliveryAddress = new { line1 = "Plot 9, Aminu Kano Cres", landmark = (string?)null, lat = 9.08, lng = 7.47 }
        }, "track-order-1"))).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var reference = (await (await customer.SendAsync(Post($"/api/v1/orders/{orderId}/pay", new { }, "track-pay-1"))).Content
            .ReadFromJsonAsync<JsonElement>()).GetProperty("reference").GetString();
        await api.CreateClient().PostAsync($"/api/v1/dev/payments/{reference}/succeed", null);
        await api.DrainOutboxAsync();
        var pharmacist = await api.SignInAsync(Pharmacist);
        foreach (var action in new[] { "accept", "ready" })
            Assert.Equal(HttpStatusCode.NoContent, (await pharmacist.SendAsync(Post($"/api/v1/partner/orders/{orderId}/{action}", new { }))).StatusCode);
        await api.DrainOutboxAsync();

        // Before a rider takes it: pickup and drop-off are known, the rider is not.
        var pending = await customer.GetFromJsonAsync<JsonElement>($"/api/v1/deliveries/by-order/{orderId}");
        Assert.Equal("pending", pending.GetProperty("status").GetString());
        Assert.Equal(9.08, pending.GetProperty("dropoffLat").GetDouble(), 4);
        Assert.Equal(7.47, pending.GetProperty("dropoffLng").GetDouble(), 4);
        Assert.NotEqual(0, pending.GetProperty("pickupLat").GetDouble());
        Assert.Equal(JsonValueKind.Null, pending.GetProperty("riderLat").ValueKind);

        // A rider registered by an admin goes online at the pharmacy and takes the job.
        var admin = await api.SignInAsync(Admin);
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/v1/admin/riders",
            new { phone = Rider, vehicle = "Motorcycle", plate = "ABJ-123XY", coldChain = false })).StatusCode);
        var rider = await api.SignInAsync(Rider);
        Assert.Equal(HttpStatusCode.NoContent, (await rider.PostAsJsonAsync("/api/v1/rider/status",
            new { online = true, lat = pending.GetProperty("pickupLat").GetDouble(), lng = pending.GetProperty("pickupLng").GetDouble() })).StatusCode);
        var job = (await rider.GetFromJsonAsync<JsonElement[]>("/api/v1/rider/jobs/available"))!.Single(j => j.GetProperty("orderId").GetGuid() == orderId);
        var jobId = job.GetProperty("id").GetGuid();
        Assert.Equal("Wuse Care Pharmacy", job.GetProperty("pharmacyName").GetString());
        Assert.True(job.GetProperty("tripKm").GetDouble() > 0);
        Assert.False(job.GetProperty("coldChain").GetBoolean());
        Assert.Equal("Motorcycle", (await rider.GetFromJsonAsync<JsonElement>("/api/v1/rider/me")).GetProperty("vehicle").GetString());
        Assert.Equal(HttpStatusCode.NoContent, (await rider.SendAsync(Post($"/api/v1/rider/jobs/{jobId}/accept", new { }))).StatusCode);

        // Someone else's order cannot be followed.
        await using (var stranger = Hub(await api.SignInAsync(Stranger)))
        {
            await stranger.StartAsync();
            await Assert.ThrowsAsync<HubException>(() => stranger.InvokeAsync("Join", orderId));
        }

        // The customer joins and receives the rider's next ping.
        await using var hub = Hub(customer);
        var received = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        hub.On<JsonElement>("location", e => received.TrySetResult(e));
        await hub.StartAsync();
        await hub.InvokeAsync("Join", orderId);

        Assert.Equal(HttpStatusCode.NoContent, (await rider.PostAsJsonAsync("/api/v1/rider/location", new { lat = 9.075, lng = 7.475, jobId })).StatusCode);
        var live = await received.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(orderId, live.GetProperty("orderId").GetGuid());
        Assert.Equal(9.075, live.GetProperty("lat").GetDouble(), 4);

        var assigned = await customer.GetFromJsonAsync<JsonElement>($"/api/v1/deliveries/by-order/{orderId}");
        Assert.Equal("assigned", assigned.GetProperty("status").GetString());
        Assert.Equal(7.475, assigned.GetProperty("riderLng").GetDouble(), 4);

        // The rider's own view: where to collect, where to deliver, who to call.
        var active = (await rider.GetFromJsonAsync<JsonElement[]>("/api/v1/rider/jobs/active"))!.Single();
        Assert.Equal(jobId, active.GetProperty("id").GetGuid());
        Assert.Equal("12 Aminu Kano Crescent", active.GetProperty("pharmacyAddress").GetString());
        Assert.Equal("Plot 9, Aminu Kano Cres", active.GetProperty("dropoffLine").GetString());
        Assert.Equal(Customer, active.GetProperty("customerPhone").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await (await api.SignInAsync(Stranger)).GetAsync("/api/v1/rider/jobs/active")).StatusCode);   // not a rider

        // Pickup, then the door: a wrong code is refused, the customer's code completes it.
        var code = await api.ScalarAsync<string>("SELECT handover_code FROM delivery.job WHERE id = @jobId", new { jobId });
        Assert.Equal(HttpStatusCode.NoContent, (await rider.SendAsync(Post($"/api/v1/rider/jobs/{jobId}/pickup", new { }))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await rider.PostAsJsonAsync($"/api/v1/rider/jobs/{jobId}/deliver", new { code = code == "0000" ? "1111" : "0000" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await rider.PostAsJsonAsync($"/api/v1/rider/jobs/{jobId}/deliver", new { code })).StatusCode);
        Assert.Empty((await rider.GetFromJsonAsync<JsonElement[]>("/api/v1/rider/jobs/active"))!);
        var history = (await rider.GetFromJsonAsync<JsonElement[]>("/api/v1/rider/jobs/history"))!;
        Assert.Equal(orderId, history.First().GetProperty("orderId").GetGuid());
        Assert.Equal("Wuse Care Pharmacy", history.First().GetProperty("pharmacyName").GetString());
    }

    [Fact]
    public async Task Cold_chain_orders_are_offered_only_to_riders_with_a_cold_box()
    {
        RequireDatabase();
        const string Omeprazole = "0190a002-0000-7000-8000-000000000015";
        await api.ExecAsync("UPDATE catalogue.product SET cold_chain = true WHERE id = @id", new { id = Guid.Parse(Omeprazole) });
        try
        {
            await api.ExecAsync("UPDATE pharmacy.listing SET stock_qty = 50 WHERE pharmacy_id = @p AND product_id = @x",
                new { p = Guid.Parse(WuseCare), x = Guid.Parse(Omeprazole) });
            var customer = await api.SignInAsync("+2348031110030");
            var orderId = (await (await customer.SendAsync(Post("/api/v1/orders", new
            {
                pharmacyId = WuseCare, items = new[] { new { productId = Omeprazole, qty = 1 } }, fulfilment = "delivery",
                deliveryAddress = new { line1 = "Plot 3, Gana St", landmark = (string?)null, lat = 9.085, lng = 7.49 }
            }, "cold-order-1"))).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
            var reference = (await (await customer.SendAsync(Post($"/api/v1/orders/{orderId}/pay", new { }, "cold-pay-1"))).Content
                .ReadFromJsonAsync<JsonElement>()).GetProperty("reference").GetString();
            await api.CreateClient().PostAsync($"/api/v1/dev/payments/{reference}/succeed", null);
            await api.DrainOutboxAsync();
            var pharmacist = await api.SignInAsync(Pharmacist);
            foreach (var action in new[] { "accept", "ready" })
                Assert.Equal(HttpStatusCode.NoContent, (await pharmacist.SendAsync(Post($"/api/v1/partner/orders/{orderId}/{action}", new { }))).StatusCode);
            await api.DrainOutboxAsync();
            Assert.True(await api.ScalarAsync<bool>("SELECT cold_chain FROM delivery.job WHERE order_id = @orderId", new { orderId }));

            var admin = await api.SignInAsync(Admin);
            foreach (var (phone, cold) in new[] { ("+2348031110031", false), ("+2348031110032", true) })
                await admin.PostAsJsonAsync("/api/v1/admin/riders", new { phone, vehicle = "Motorcycle", plate = (string?)null, coldChain = cold });
            async Task<bool> Offered(string phone)
            {
                var r = await api.SignInAsync(phone);
                await r.PostAsJsonAsync("/api/v1/rider/status", new { online = true, lat = 9.0781, lng = 7.4712 });
                return (await r.GetFromJsonAsync<JsonElement[]>("/api/v1/rider/jobs/available"))!.Any(j => j.GetProperty("orderId").GetGuid() == orderId);
            }
            Assert.False(await Offered("+2348031110031"));
            Assert.True(await Offered("+2348031110032"));
        }
        finally
        {
            await api.ExecAsync("UPDATE catalogue.product SET cold_chain = false WHERE id = @id", new { id = Guid.Parse(Omeprazole) });
        }
    }
}
