using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace HealthMarket.IntegrationTests;

[Collection(nameof(ApiCollection))]
public sealed class DependantsInUseTests(ApiFactory api)
{
    private const string WuseCare = "0190a001-0000-7000-8000-000000000001";
    private const string Ibuprofen = "0190a002-0000-7000-8000-000000000002";
    private const string Lab = "0190a003-0000-7000-8000-000000000001";
    private const string Pharmacist = "+2348000000002", Doctor = "+2348000000011", LabStaff = "+2348000000021";

    private void RequireDatabase() => Assert.SkipUnless(api.Available, "PostgreSQL with PostGIS not reachable (set HM_TEST_PG).");

    private static HttpRequestMessage Post(string url, object body, string? key = null)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        if (key is not null) req.Headers.Add("Idempotency-Key", key);
        return req;
    }

    /// <summary>A patient with one dependant: a child who turned eight a month ago.</summary>
    private async Task<(HttpClient Patient, Guid DependantId, string ExpectedLabel)> PatientWithChildAsync(string phone)
    {
        var patient = await api.SignInAsync(phone);
        var born = DateOnly.FromDateTime(DateTime.UtcNow).AddYears(-8).AddDays(-30);
        var created = await patient.PostAsJsonAsync("/api/v1/me/dependants",
            new { fullName = "Chidi Okonkwo", relationship = "Child", dateOfBirth = born.ToString("yyyy-MM-dd"), sex = "M" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return (patient, (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid(), "Chidi Okonkwo, child, 8 yrs");
    }

    private async Task PayAsync(HttpClient patient, string kind, Guid id, string key)
    {
        var reference = (await (await patient.SendAsync(Post($"/api/v1/{kind}/{id}/pay", new { }, key))).Content
            .ReadFromJsonAsync<JsonElement>()).GetProperty("reference").GetString();
        await api.CreateClient().PostAsync($"/api/v1/dev/payments/{reference}/succeed", null);
        await api.DrainOutboxAsync();
    }

    [Fact]
    public async Task A_consult_booked_for_a_child_tells_the_doctor_who_it_is_for_and_keeps_it_after_the_person_is_removed()
    {
        RequireDatabase();
        var (patient, dependantId, label) = await PatientWithChildAsync("+2348031110901");
        var doctor = await api.SignInAsync(Doctor);
        var doctorId = (await doctor.GetFromJsonAsync<JsonElement>("/api/v1/partner/doctors/mine")).EnumerateArray().First().GetProperty("id").GetGuid();

        // The last free slot in the next week, so other tests' bookings do not get in the way.
        JsonElement? slot = null;
        var day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(1);
        for (var i = 0; i < 7 && slot is null; i++, day = day.AddDays(1))
        {
            var slots = await patient.GetFromJsonAsync<JsonElement>($"/api/v1/doctors/{doctorId}/slots?date={day:yyyy-MM-dd}");
            if (slots.GetArrayLength() > 0) slot = slots[slots.GetArrayLength() - 1];
        }
        Assert.NotNull(slot);
        var booked = await patient.PostAsJsonAsync("/api/v1/consults",
            new { doctorId, startsAt = slot.Value.GetProperty("startsAt"), mode = "chat", reason = "Fever since yesterday", dependantId });
        Assert.Equal(HttpStatusCode.Created, booked.StatusCode);
        var consultId = (await booked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Assert.Equal(label, (await patient.GetFromJsonAsync<JsonElement>($"/api/v1/consults/{consultId}")).GetProperty("forLabel").GetString());

        await PayAsync(patient, "consults", consultId, "dep-consult-pay");

        var range = $"from={day.AddDays(-10):yyyy-MM-dd}&to={day:yyyy-MM-dd}";
        JsonElement Seen(JsonElement list) => list.EnumerateArray().Single(c => c.GetProperty("id").GetGuid() == consultId);
        Assert.Equal(label, Seen(await doctor.GetFromJsonAsync<JsonElement>($"/api/v1/partner/doctors/{doctorId}/consults?{range}")).GetProperty("forLabel").GetString());

        // Removing the person later does not rewrite what the doctor was told.
        Assert.Equal(HttpStatusCode.NoContent, (await patient.DeleteAsync($"/api/v1/me/dependants/{dependantId}")).StatusCode);
        Assert.Equal(label, Seen(await doctor.GetFromJsonAsync<JsonElement>($"/api/v1/partner/doctors/{doctorId}/consults?{range}")).GetProperty("forLabel").GetString());
    }

    [Fact]
    public async Task An_order_for_a_child_tells_the_pharmacist_who_the_medicine_is_for()
    {
        RequireDatabase();
        await api.ExecAsync("UPDATE pharmacy.listing SET stock_qty = 50 WHERE pharmacy_id = @p AND product_id = @x",
            new { p = Guid.Parse(WuseCare), x = Guid.Parse(Ibuprofen) });
        var (patient, dependantId, label) = await PatientWithChildAsync("+2348031110902");

        var created = await patient.SendAsync(Post("/api/v1/orders", new
        {
            pharmacyId = WuseCare, items = new[] { new { productId = Ibuprofen, qty = 1 } }, fulfilment = "pickup", deliveryAddress = (object?)null, dependantId
        }, "dep-order"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var order = await created.Content.ReadFromJsonAsync<JsonElement>();
        var orderId = order.GetProperty("id").GetGuid();
        Assert.Equal(label, order.GetProperty("forLabel").GetString());

        await PayAsync(patient, "orders", orderId, "dep-order-pay");

        var board = await (await api.SignInAsync(Pharmacist)).GetFromJsonAsync<JsonElement>($"/api/v1/partner/pharmacies/{WuseCare}/orders");
        Assert.Equal(label, board.EnumerateArray().Single(o => o.GetProperty("id").GetGuid() == orderId).GetProperty("forLabel").GetString());
    }

    private static MultipartFormDataContent Upload(Guid? dependantId)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent("%PDF-1.4\nAmoxicillin 500mg\n%%EOF"u8.ToArray());
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/pdf");
        form.Add(file, "file", "rx.pdf");
        form.Add(new StringContent(WuseCare), "pharmacyId");
        if (dependantId is { } id) form.Add(new StringContent(id.ToString()), "dependantId");
        return form;
    }

    [Fact]
    public async Task A_prescription_uploaded_for_a_child_tells_the_pharmacist_who_it_is_for_and_only_for_your_own_dependants()
    {
        RequireDatabase();
        var (patient, dependantId, label) = await PatientWithChildAsync("+2348031110906");

        var up = await patient.PostAsync("/api/v1/prescriptions", Upload(dependantId));
        Assert.Equal(HttpStatusCode.Created, up.StatusCode);
        var rxId = (await up.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        Assert.Equal(label, (await patient.GetFromJsonAsync<JsonElement>($"/api/v1/prescriptions/{rxId}")).GetProperty("forLabel").GetString());
        var queue = await (await api.SignInAsync(Pharmacist)).GetFromJsonAsync<JsonElement>($"/api/v1/partner/pharmacies/{WuseCare}/prescriptions/queue");
        Assert.Equal(label, queue.EnumerateArray().Single(q => q.GetProperty("id").GetGuid() == rxId).GetProperty("forLabel").GetString());

        // For yourself nothing is attached, and a stranger's dependant is refused.
        var own = await patient.PostAsync("/api/v1/prescriptions", Upload(null));
        var ownId = (await own.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Assert.Equal(JsonValueKind.Null, (await patient.GetFromJsonAsync<JsonElement>($"/api/v1/prescriptions/{ownId}")).GetProperty("forLabel").ValueKind);
        var stranger = await api.SignInAsync("+2348031110907");
        var refused = await stranger.PostAsync("/api/v1/prescriptions", Upload(dependantId));
        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
    }

    [Fact]
    public async Task A_lab_booking_for_a_parent_tells_the_lab_whose_sample_it_is()
    {
        RequireDatabase();
        var patient = await api.SignInAsync("+2348031110903");
        var born = DateOnly.FromDateTime(DateTime.UtcNow).AddYears(-67);
        var parent = await (await patient.PostAsJsonAsync("/api/v1/me/dependants",
            new { fullName = "Ngozi Okonkwo", relationship = "Parent", dateOfBirth = born.ToString("yyyy-MM-dd"), sex = "F" })).Content.ReadFromJsonAsync<JsonElement>();
        var testId = (await patient.GetFromJsonAsync<JsonElement>("/api/v1/labs/tests")).EnumerateArray().First().GetProperty("id").GetGuid();
        var start = DateTime.UtcNow.Date.AddDays(2).AddHours(9);

        var booked = await patient.PostAsJsonAsync("/api/v1/lab-bookings", new
        {
            labId = Lab, testIds = new[] { testId }, mode = "walk_in", windowStart = start, windowEnd = start.AddHours(1), address = (object?)null,
            dependantId = parent.GetProperty("id").GetGuid()
        });
        Assert.Equal(HttpStatusCode.Created, booked.StatusCode);
        var bookingId = (await booked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await PayAsync(patient, "lab-bookings", bookingId, "dep-lab-pay");

        var queue = await (await api.SignInAsync(LabStaff)).GetFromJsonAsync<JsonElement>($"/api/v1/partner/labs/{Lab}/bookings?date={start:yyyy-MM-dd}");
        Assert.Equal("Ngozi Okonkwo, parent, 67 yrs",
            queue.EnumerateArray().Single(b => b.GetProperty("id").GetGuid() == bookingId).GetProperty("forLabel").GetString());
    }

    [Fact]
    public async Task Nobody_can_book_or_order_for_someone_elses_dependant()
    {
        RequireDatabase();
        var (_, dependantId, _) = await PatientWithChildAsync("+2348031110904");
        var stranger = await api.SignInAsync("+2348031110905");
        await api.ExecAsync("UPDATE pharmacy.listing SET stock_qty = 50 WHERE pharmacy_id = @p AND product_id = @x",
            new { p = Guid.Parse(WuseCare), x = Guid.Parse(Ibuprofen) });

        var order = await stranger.SendAsync(Post("/api/v1/orders", new
        {
            pharmacyId = WuseCare, items = new[] { new { productId = Ibuprofen, qty = 1 } }, fulfilment = "pickup", deliveryAddress = (object?)null, dependantId
        }, "dep-stranger"));
        Assert.Equal(HttpStatusCode.NotFound, order.StatusCode);
        Assert.Equal("dependant_not_found", (await order.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());

        var testId = (await stranger.GetFromJsonAsync<JsonElement>("/api/v1/labs/tests")).EnumerateArray().First().GetProperty("id").GetGuid();
        var start = DateTime.UtcNow.Date.AddDays(2).AddHours(10);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.PostAsJsonAsync("/api/v1/lab-bookings", new
        {
            labId = Lab, testIds = new[] { testId }, mode = "walk_in", windowStart = start, windowEnd = start.AddHours(1), address = (object?)null, dependantId
        })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.PostAsJsonAsync("/api/v1/consults",
            new { doctorId = Guid.NewGuid(), startsAt = DateTime.UtcNow.AddDays(3), mode = "chat", reason = "x", dependantId })).StatusCode);
    }
}
