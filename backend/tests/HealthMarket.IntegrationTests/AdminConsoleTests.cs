using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace HealthMarket.IntegrationTests;

[Collection(nameof(ApiCollection))]
public sealed class AdminConsoleTests(ApiFactory api)
{
    private const string WuseCare = "0190a001-0000-7000-8000-000000000001";
    private const string Paracetamol = "0190a002-0000-7000-8000-000000000001";
    private const string Admin = "+2348000000001";
    private const string Pharmacist = "+2348000000002";

    private void RequireDatabase() => Assert.SkipUnless(api.Available, "PostgreSQL with PostGIS not reachable (set HM_TEST_PG).");

    private static HttpRequestMessage Post(string url, object body, string? key = null)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        if (key is not null) req.Headers.Add("Idempotency-Key", key);
        return req;
    }

    [Fact]
    public async Task Support_finds_an_order_by_reference_or_phone_and_sees_it_end_to_end()
    {
        RequireDatabase();
        await api.ExecAsync("UPDATE pharmacy.listing SET stock_qty = 50 WHERE pharmacy_id = @p AND product_id = @x",
            new { p = Guid.Parse(WuseCare), x = Guid.Parse(Paracetamol) });
        const string phone = "+2348031110060";
        var customer = await api.SignInAsync(phone);
        await customer.PutAsJsonAsync("/api/v1/me", new { fullName = "Hauwa Musa", email = (string?)null, dateOfBirth = (string?)null, sex = (string?)null });
        var orderId = (await (await customer.SendAsync(Post("/api/v1/orders", new
        {
            pharmacyId = WuseCare, items = new[] { new { productId = Paracetamol, qty = 2 } }, fulfilment = "pickup"
        }, "admin-view-order"))).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var reference = (await (await customer.SendAsync(Post($"/api/v1/orders/{orderId}/pay", new { }, "admin-view-pay"))).Content
            .ReadFromJsonAsync<JsonElement>()).GetProperty("reference").GetString();
        await api.CreateClient().PostAsync($"/api/v1/dev/payments/{reference}/succeed", null);
        await api.DrainOutboxAsync();
        await (await api.SignInAsync(Pharmacist)).SendAsync(Post($"/api/v1/partner/orders/{orderId}/accept", new { }));

        var admin = await api.SignInAsync(Admin);
        var shortRef = HealthMarket.Contracts.OrderReference.Of(orderId);
        Assert.Matches("^#[0-9A-F]{6}$", shortRef);
        foreach (var q in new[] { shortRef, shortRef.ToLowerInvariant().TrimStart('#'), "0803 111 0060" })
        {
            var hits = (await admin.GetFromJsonAsync<JsonElement[]>($"/api/v1/admin/orders?q={Uri.EscapeDataString(q)}"))!;
            var hit = hits.Single(h => h.GetProperty("id").GetGuid() == orderId);
            Assert.Equal(shortRef, hit.GetProperty("reference").GetString());
            Assert.Equal("Hauwa Musa", hit.GetProperty("customerName").GetString());
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/v1/admin/orders?q=xy")).StatusCode);

        var view = await admin.GetFromJsonAsync<JsonElement>($"/api/v1/admin/orders/{orderId}");
        var head = view.GetProperty("order");
        Assert.Equal("accepted", head.GetProperty("status").GetString());
        Assert.Equal("Wuse Care Pharmacy", head.GetProperty("pharmacyName").GetString());
        Assert.Equal(phone, head.GetProperty("customerPhone").GetString());
        Assert.Equal(2, view.GetProperty("items").EnumerateArray().Single().GetProperty("qty").GetInt32());
        Assert.Contains(view.GetProperty("history").EnumerateArray(), h => h.GetProperty("toStatus").GetString() == "accepted"
            && h.GetProperty("actorName").GetString() == "Dev Pharmacist (Wuse Care)");
        Assert.Equal("succeeded", view.GetProperty("payments").EnumerateArray().Single().GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, view.GetProperty("delivery").ValueKind);   // pickup order

        // Customers and pharmacists cannot use the support console.
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync($"/api/v1/admin/orders/{orderId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await (await api.SignInAsync(Pharmacist)).GetAsync("/api/v1/admin/metrics/today")).StatusCode);
    }

    [Fact]
    public async Task Overview_counts_what_needs_attention_and_queues_carry_verification_details()
    {
        RequireDatabase();
        var applicant = await api.SignInAsync("+2348031110061");
        await applicant.PostAsJsonAsync("/api/v1/partner/pharmacies", new
        {
            name = "Lugbe Care Pharmacy", cacNumber = "RC7700061", pcnPremisesLicence = "PCN-FCT-T-0061", superintendentName = "Pharm. Ada Obi",
            superintendentPcnNo = "PCN-AO-0061", phone = "+2348031110061", addressLine = "Plot 3, Airport Road", area = "Lugbe", lat = 8.98, lng = 7.38, isOpen24h = false
        });
        var admin = await api.SignInAsync(Admin);

        var metrics = await admin.GetFromJsonAsync<JsonElement>("/api/v1/admin/metrics/today");
        Assert.True(metrics.GetProperty("pendingPharmacies").GetInt32() >= 1);
        foreach (var field in new[] { "pendingDoctors", "pendingLabs", "openDisputes", "failedRefunds", "reconciliationIssues", "failedEvents", "awaitingReturn" })
            Assert.True(metrics.TryGetProperty(field, out var v) && v.GetInt32() >= 0, field);

        var queue = (await admin.GetFromJsonAsync<JsonElement[]>("/api/v1/admin/pharmacies"))!.Single(p => p.GetProperty("name").GetString() == "Lugbe Care Pharmacy");
        Assert.Equal("RC7700061", queue.GetProperty("cacNumber").GetString());
        Assert.Equal("Pharm. Ada Obi", queue.GetProperty("superintendentName").GetString());
        Assert.Equal("Plot 3, Airport Road", queue.GetProperty("addressLine").GetString());
        Assert.Equal(8.98, queue.GetProperty("lat").GetDouble(), 3);

        // Finance-only staff can list vendors for statements but not the admin-only queues.
        var financePhone = "+2348031110063";
        var finance = await api.SignInAsync(financePhone);
        var financeId = (await finance.GetFromJsonAsync<JsonElement>("/api/v1/me")).GetProperty("id").GetGuid();
        await admin.PostAsJsonAsync($"/api/v1/admin/users/{financeId}/roles", new { role = "finance" });
        finance = await api.RefreshAsync(financePhone);
        Assert.Contains((await finance.GetFromJsonAsync<JsonElement[]>("/api/v1/admin/vendors?kind=pharmacy"))!,
            v => v.GetProperty("name").GetString() == "Wuse Care Pharmacy");
        Assert.DoesNotContain((await finance.GetFromJsonAsync<JsonElement[]>("/api/v1/admin/vendors?kind=pharmacy"))!,
            v => v.GetProperty("name").GetString() == "Lugbe Care Pharmacy");   // pending applications are not vendors yet
        Assert.Equal(HttpStatusCode.Forbidden, (await finance.GetAsync("/api/v1/admin/pharmacies")).StatusCode);
    }

    [Fact]
    public async Task Platform_roles_can_be_granted_and_removed_but_not_your_own_admin()
    {
        RequireDatabase();
        var admin = await api.SignInAsync(Admin);
        var target = await api.SignInAsync("+2348031110062");
        var targetId = (await target.GetFromJsonAsync<JsonElement>("/api/v1/me")).GetProperty("id").GetGuid();
        var adminId = (await admin.GetFromJsonAsync<JsonElement>("/api/v1/me")).GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync($"/api/v1/admin/users/{targetId}/roles", new { role = "finance" })).StatusCode);
        Task<int> Roles() => api.ScalarAsync<int>("SELECT count(*)::int FROM identity.user_role WHERE user_id = @targetId AND role = 'finance'", new { targetId });
        Assert.Equal(1, await Roles());
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/v1/admin/users/{targetId}/roles/finance")).StatusCode);
        Assert.Equal(0, await Roles());
        Assert.Equal(HttpStatusCode.NotFound, (await admin.DeleteAsync($"/api/v1/admin/users/{targetId}/roles/finance")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"/api/v1/admin/users/{adminId}/roles/admin")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.DeleteAsync($"/api/v1/admin/users/{targetId}/roles/pharmacist")).StatusCode);
    }
}
