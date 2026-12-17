using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using HealthMarket.Modules.Assistant;
using Microsoft.Extensions.DependencyInjection;

namespace HealthMarket.IntegrationTests;

[Collection(nameof(ApiCollection))]
public sealed class ClinicalFlowTests(ApiFactory api)
{
    private const string Admin = "+2348000000001";
    private const string Pharmacist = "+2348000000002";
    private const string WuseCare = "0190a001-0000-7000-8000-000000000001";
    private const string Amlodipine = "0190a002-0000-7000-8000-000000000006";
    private const string Multivitamin = "0190a002-0000-7000-8000-000000000009";
    private static readonly TimeZoneInfo Wat = TimeZoneInfo.FindSystemTimeZoneById("Africa/Lagos");

    private void RequireDatabase() => Assert.SkipUnless(api.Available, "PostgreSQL with PostGIS not reachable (set HM_TEST_PG).");

    private static HttpRequestMessage Post(string url, object? body, string? idempotencyKey = null)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body ?? new { }) };
        if (idempotencyKey is not null) req.Headers.Add("Idempotency-Key", idempotencyKey);
        return req;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage res, HttpStatusCode expected)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == expected, $"Expected {expected}, got {(int)res.StatusCode}: {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    private async Task PayAsync(HttpClient payer, string payUrl, string key)
    {
        var pay = await Json(await payer.SendAsync(Post(payUrl, new { }, key)), HttpStatusCode.OK);
        await Json(await api.CreateClient().PostAsync($"/api/v1/dev/payments/{pay.GetProperty("reference").GetString()}/succeed", null), HttpStatusCode.NoContent);
        await api.DrainOutboxAsync();
    }

    private async Task<(Guid DoctorId, string Phone)> ApprovedDoctorAsync(string phone, string folio)
    {
        var applicant = await api.SignInAsync(phone);
        var doctorId = (await Json(await applicant.PostAsJsonAsync("/api/v1/partner/doctors",
            new { fullName = "Dr Test " + folio, specialty = "General Practice", mdcnFolio = folio, facility = "Test Clinic", languages = new[] { "en" }, feeKobo = 500_000, bio = (string?)null }),
            HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var admin = await api.SignInAsync(Admin);
        await Json(await admin.PostAsJsonAsync($"/api/v1/admin/doctors/{doctorId}/approve", new { mdcnVerified = true, gatewaySubaccount = (string?)null }), HttpStatusCode.NoContent);
        var doctor = await api.RefreshAsync(phone);   // new token carries the doctor role
        var week = Enumerable.Range(0, 7).Select(d => new { weekday = (short)d, startTime = "00:00:00", endTime = "23:30:00", slotMinutes = (short)30 });
        await Json(await doctor.PutAsJsonAsync($"/api/v1/partner/doctors/{doctorId}/availability", week), HttpStatusCode.NoContent);
        return (doctorId, phone);
    }

    private static string Tomorrow() => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, Wat).DateTime).AddDays(1).ToString("yyyy-MM-dd");

    [Fact]
    public async Task Consult_is_booked_paid_held_and_ends_in_an_e_prescription_the_patient_can_order_with()
    {
        RequireDatabase();
        var (doctorId, doctorPhone) = await ApprovedDoctorAsync("+2348034440001", "MDCN-T-0001");
        var patient = await api.SignInAsync("+2348034440002");
        var other = await api.SignInAsync("+2348034440003");

        var slots = await Json(await api.CreateClient().GetAsync($"/api/v1/doctors/{doctorId}/slots?date={Tomorrow()}"), HttpStatusCode.OK);
        var startsAt = slots[0].GetProperty("startsAt").GetDateTimeOffset();
        var card = (await Json(await api.CreateClient().GetAsync("/api/v1/doctors"), HttpStatusCode.OK)).EnumerateArray()
            .Single(d => d.GetProperty("id").GetGuid() == doctorId);
        Assert.Equal(new[] { "chat", "in_person" }, card.GetProperty("modes").EnumerateArray().Select(m => m.GetString()));   // video is off in tests

        var booking = await Json(await patient.PostAsJsonAsync("/api/v1/consults", new { doctorId, startsAt, mode = "chat", reason = "Headaches for a week" }), HttpStatusCode.Created);
        var id = booking.GetProperty("id").GetGuid();
        Assert.Equal("slot_unavailable", (await Json(await other.PostAsJsonAsync("/api/v1/consults", new { doctorId, startsAt, mode = "chat", reason = "x" }),
            HttpStatusCode.Conflict)).GetProperty("code").GetString());

        await PayAsync(patient, $"/api/v1/consults/{id}/pay", "consult-pay-1");
        var confirmed = await Json(await patient.GetAsync($"/api/v1/consults/{id}"), HttpStatusCode.OK);
        Assert.Equal("confirmed", confirmed.GetProperty("status").GetString());
        Assert.Equal(startsAt.AddMinutes(-10), confirmed.GetProperty("joinOpensAt").GetDateTimeOffset());   // JoinMinutesBefore default
        Assert.Equal(400_000, await api.ScalarAsync<long>(   // fee ₦5,000 minus the seeded 20% doctor commission
            "SELECT amount_kobo FROM payments.ledger_entry WHERE account = @a AND direction = 'C'", new { a = $"vendor:doctor:{doctorId}:payable" }));

        var doctor = await api.SignInAsync(doctorPhone);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, Wat).DateTime);
        var earnings = await Json(await doctor.GetAsync($"/api/v1/partner/doctor/{doctorId}/earnings?from={today:yyyy-MM-dd}&to={today:yyyy-MM-dd}"), HttpStatusCode.OK);
        Assert.Equal(($"vendor:doctor:{doctorId}:payable", 400_000L, 400_000L),
            (earnings.GetProperty("account").GetString(), earnings.GetProperty("creditsKobo").GetInt64(), earnings.GetProperty("netKobo").GetInt64()));
        Assert.Equal(HttpStatusCode.Forbidden, (await patient.GetAsync($"/api/v1/partner/doctor/{doctorId}/earnings?from={today:yyyy-MM-dd}&to={today:yyyy-MM-dd}")).StatusCode);
        Assert.Equal("too_early", (await Json(await doctor.SendAsync(Post($"/api/v1/partner/consults/{id}/start", null)), HttpStatusCode.Conflict)).GetProperty("code").GetString());

        await api.ExecAsync("UPDATE consult.booking SET starts_at = now() + interval '2 minutes', ends_at = now() + interval '32 minutes' WHERE id = @id", new { id });
        await Json(await doctor.SendAsync(Post($"/api/v1/partner/consults/{id}/start", null)), HttpStatusCode.NoContent);
        await Json(await patient.PostAsJsonAsync($"/api/v1/consults/{id}/messages", new { body = "Hello doctor" }), HttpStatusCode.Created);
        var messages = await Json(await doctor.GetAsync($"/api/v1/consults/{id}/messages"), HttpStatusCode.OK);
        Assert.Equal("Hello doctor", Assert.Single(messages.EnumerateArray()).GetProperty("body").GetString());

        await Json(await doctor.PostAsJsonAsync($"/api/v1/partner/consults/{id}/complete", new { notes = "Tension headache. Blood pressure 150/95." }), HttpStatusCode.NoContent);
        var rxId = (await Json(await doctor.PostAsJsonAsync($"/api/v1/partner/consults/{id}/prescriptions", new
        {
            items = new[] { new { productId = Guid.Parse(Amlodipine), writtenName = "Amlodipine 5mg", dosage = "1 tablet daily", quantity = 28 } },
            validDays = 90, refillsAllowed = (short)2, pharmacyId = (Guid?)null
        }), HttpStatusCode.Created)).GetProperty("id").GetGuid();

        await api.ExecAsync("UPDATE pharmacy.listing SET stock_qty = 50 WHERE pharmacy_id = @p AND product_id = @x", new { p = Guid.Parse(WuseCare), x = Guid.Parse(Amlodipine) });
        await Json(await patient.SendAsync(Post("/api/v1/orders", new
        {
            pharmacyId = WuseCare, items = new[] { new { productId = Amlodipine, qty = 1 } }, fulfilment = "pickup", prescriptionId = rxId
        }, "rx-order-from-consult")), HttpStatusCode.Created);
    }

    [Fact]
    public async Task Cancelling_a_paid_consult_early_refunds_in_full_and_reverses_the_ledger()
    {
        RequireDatabase();
        var (doctorId, _) = await ApprovedDoctorAsync("+2348034440011", "MDCN-T-0011");
        var patient = await api.SignInAsync("+2348034440012");
        var slots = await Json(await api.CreateClient().GetAsync($"/api/v1/doctors/{doctorId}/slots?date={Tomorrow()}"), HttpStatusCode.OK);
        var id = (await Json(await patient.PostAsJsonAsync("/api/v1/consults",
            new { doctorId, startsAt = slots[5].GetProperty("startsAt").GetDateTimeOffset(), mode = "in_person", reason = "Check-up" }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await PayAsync(patient, $"/api/v1/consults/{id}/pay", "consult-cancel-pay");

        var cancel = await Json(await patient.PostAsJsonAsync($"/api/v1/consults/{id}/cancel", new { reason = "Feeling better" }), HttpStatusCode.OK);
        Assert.Equal(500_000, cancel.GetProperty("refundKobo").GetInt64());
        await api.DrainOutboxAsync();
        Assert.Equal("processing", await api.ScalarAsync<string>("SELECT status FROM payments.refund WHERE payable_kind = 'consult' AND payable_id = @id", new { id }));

        var reference = await api.ScalarAsync<string>("SELECT reference FROM payments.payment WHERE payable_kind = 'consult' AND payable_id = @id", new { id });
        await Json(await api.CreateClient().PostAsync($"/api/v1/dev/refunds/{reference}/processed", null), HttpStatusCode.NoContent);
        Assert.Equal("refunded", await api.ScalarAsync<string>("SELECT status FROM payments.payment WHERE reference = @reference", new { reference }));
        Assert.Equal(0, await api.ScalarAsync<long>("""
            SELECT coalesce(sum(CASE WHEN direction = 'C' THEN amount_kobo ELSE -amount_kobo END), 0)
            FROM payments.ledger_entry WHERE account = @a
            """, new { a = $"vendor:doctor:{doctorId}:payable" }));
    }

    [Fact]
    public async Task Lab_booking_is_paid_collected_processed_and_the_encrypted_result_reaches_only_the_patient()
    {
        RequireDatabase();
        const string ownerPhone = "+2348034440021";
        var applicant = await api.SignInAsync(ownerPhone);
        var labId = (await Json(await applicant.PostAsJsonAsync("/api/v1/partner/labs", new
        {
            name = "Test Diagnostics", mlscnLicence = "MLSCN-T-0021", addressLine = "Plot 5, Wuse", phone = ownerPhone, lat = 9.07, lng = 7.47, homeCollection = true
        }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await Json(await (await api.SignInAsync(Admin)).PostAsJsonAsync($"/api/v1/admin/labs/{labId}/approve", new { licenceVerified = true, gatewaySubaccount = (string?)null }), HttpStatusCode.NoContent);
        var staff = await api.RefreshAsync(ownerPhone);
        var testId = (await Json(await staff.PostAsJsonAsync($"/api/v1/partner/labs/{labId}/tests", new
        {
            name = "Malaria RDT", sampleType = "blood", fastingHours = (short)0, turnaroundHours = (short)24, priceKobo = 300_000, isPackage = false, isActive = true
        }), HttpStatusCode.Created)).GetProperty("id").GetGuid();

        var patient = await api.SignInAsync("+2348034440022");
        var start = DateTimeOffset.UtcNow.AddDays(1);
        var bookingId = (await Json(await patient.PostAsJsonAsync("/api/v1/lab-bookings", new
        {
            labId, testIds = new[] { testId }, mode = "home", windowStart = start, windowEnd = start.AddHours(2),
            address = new { line1 = "Plot 14, Adetokunbo Ademola Cres", landmark = "near Sheraton", lat = 9.07, lng = 7.485 }
        }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await PayAsync(patient, $"/api/v1/lab-bookings/{bookingId}/pay", "lab-pay-1");
        Assert.Equal("confirmed", (await Json(await patient.GetAsync($"/api/v1/lab-bookings/{bookingId}"), HttpStatusCode.OK)).GetProperty("status").GetString());

        await Json(await staff.SendAsync(Post($"/api/v1/partner/lab-bookings/{bookingId}/collected", null)), HttpStatusCode.NoContent);
        await Json(await staff.SendAsync(Post($"/api/v1/partner/lab-bookings/{bookingId}/processing", null)), HttpStatusCode.NoContent);

        var pdf = "%PDF-1.4\nMalaria RDT: NEGATIVE\n%%EOF"u8.ToArray();
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(pdf);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        form.Add(file, "file", "result.pdf");
        var resultId = (await Json(await staff.PostAsync($"/api/v1/partner/lab-bookings/{bookingId}/results", form), HttpStatusCode.Created)).GetProperty("id").GetGuid();

        var results = await Json(await patient.GetAsync($"/api/v1/lab-bookings/{bookingId}/results"), HttpStatusCode.OK);
        Assert.Equal(resultId, Assert.Single(results.EnumerateArray()).GetProperty("id").GetGuid());
        Assert.Equal(pdf, await (await patient.GetAsync($"/api/v1/lab-results/{resultId}/file")).Content.ReadAsByteArrayAsync());
        var stranger = await api.SignInAsync("+2348034440023");
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync($"/api/v1/lab-results/{resultId}/file")).StatusCode);
    }

    [Fact]
    public async Task Bank_mandate_becomes_a_saved_payment_method_once_the_bank_approves()
    {
        RequireDatabase();
        var patient = await api.SignInAsync("+2348034440031");
        var started = await Json(await patient.SendAsync(Post("/api/v1/payment-methods/mandates", null)), HttpStatusCode.OK);
        var reference = started.GetProperty("reference").GetString();
        Assert.Equal("pending", (await Json(await patient.GetAsync($"/api/v1/payment-methods/mandates/{reference}"), HttpStatusCode.OK)).GetProperty("status").GetString());

        await Json(await api.CreateClient().PostAsync($"/api/v1/dev/mandates/{reference}/activate", null), HttpStatusCode.NoContent);
        Assert.Equal("active", (await Json(await patient.GetAsync($"/api/v1/payment-methods/mandates/{reference}"), HttpStatusCode.OK)).GetProperty("status").GetString());
        var methods = await Json(await patient.GetAsync("/api/v1/payment-methods"), HttpStatusCode.OK);
        Assert.Equal("mandate", Assert.Single(methods.EnumerateArray()).GetProperty("kind").GetString());
    }

    [Fact]
    public async Task Reconciliation_finds_no_gaps_between_our_records_and_the_provider()
    {
        RequireDatabase();
        await api.ExecAsync("UPDATE pharmacy.listing SET stock_qty = 50 WHERE pharmacy_id = @p AND product_id = @x", new { p = Guid.Parse(WuseCare), x = Guid.Parse(Multivitamin) });
        var customer = await api.SignInAsync("+2348034440041");
        var orderId = (await Json(await customer.SendAsync(Post("/api/v1/orders",
            new { pharmacyId = WuseCare, items = new[] { new { productId = Multivitamin, qty = 1 } }, fulfilment = "pickup" }, "recon-order")), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await PayAsync(customer, $"/api/v1/orders/{orderId}/pay", "recon-pay");
        // A started but never completed checkout must not be counted as paid.
        await Json(await customer.SendAsync(Post("/api/v1/orders", new { pharmacyId = WuseCare, items = new[] { new { productId = Multivitamin, qty = 1 } }, fulfilment = "pickup" }, "recon-order-2")), HttpStatusCode.Created);

        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, Wat).DateTime).ToString("yyyy-MM-dd");
        var run = await Json(await (await api.SignInAsync(Admin)).SendAsync(Post($"/api/v1/admin/finance/reconciliation/{today}", null)), HttpStatusCode.OK);
        Assert.True(run.GetProperty("checked").GetInt32() >= 1);
        Assert.Equal(0, run.GetProperty("issues").GetInt32());
    }

    [Fact]
    public async Task Account_export_contains_the_users_data_and_erasure_removes_identity_but_waits_for_open_orders()
    {
        RequireDatabase();
        const string phone = "+2348034440051";
        var user = await api.SignInAsync(phone);
        await Json(await user.PostAsJsonAsync("/api/v1/me/addresses", new { label = "Home", line1 = "Plot 9, Jabi", landmark = "Jabi Lake", area = "Jabi", lat = 9.067, lng = 7.423, isDefault = true }), HttpStatusCode.Created);
        await Json(await user.PutAsJsonAsync("/api/v1/me/health-profile", new { allergies = "Penicillin", conditions = "Hypertension", medications = (string?)null, bloodGroup = "O+", genotype = "AS" }), HttpStatusCode.NoContent);

        var export = await Json(await user.GetAsync("/api/v1/me/data-export"), HttpStatusCode.OK);
        Assert.Equal("Plot 9, Jabi", export.GetProperty("identity").GetProperty("addresses")[0].GetProperty("line1").GetString());
        Assert.Equal("Penicillin", export.GetProperty("identity").GetProperty("healthProfile").GetProperty("allergies").GetString());
        var stored = await api.ScalarAsync<byte[]>("SELECT allergies_enc FROM identity.health_profile hp JOIN identity.app_user u ON u.id = hp.user_id WHERE u.phone_e164 = @phone", new { phone });
        Assert.DoesNotContain("Penicillin", System.Text.Encoding.UTF8.GetString(stored));

        // An order being fulfilled blocks erasure.
        await api.ExecAsync("UPDATE pharmacy.listing SET stock_qty = 50 WHERE pharmacy_id = @p AND product_id = @x", new { p = Guid.Parse(WuseCare), x = Guid.Parse(Multivitamin) });
        var orderId = (await Json(await user.SendAsync(Post("/api/v1/orders", new { pharmacyId = WuseCare, items = new[] { new { productId = Multivitamin, qty = 1 } }, fulfilment = "pickup" }, "erase-order")),
            HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await PayAsync(user, $"/api/v1/orders/{orderId}/pay", "erase-pay");
        Assert.Equal("open_obligations", (await Json(await user.PostAsJsonAsync("/api/v1/me/delete-account", new { confirm = "DELETE" }), HttpStatusCode.Conflict)).GetProperty("code").GetString());

        await api.ExecAsync("UPDATE orders.customer_order SET status = 'completed' WHERE id = @orderId", new { orderId });
        var userId = await api.ScalarAsync<Guid>("SELECT id FROM identity.app_user WHERE phone_e164 = @phone", new { phone });
        await Json(await user.PostAsJsonAsync("/api/v1/me/delete-account", new { confirm = "DELETE" }), HttpStatusCode.NoContent);
        Assert.Equal("deleted", await api.ScalarAsync<string>("SELECT status FROM identity.app_user WHERE id = @userId", new { userId }));
        Assert.Equal(0, await api.ScalarAsync<int>("SELECT count(*)::int FROM identity.app_user WHERE phone_e164 = @phone", new { phone }));
        Assert.Equal(0, await api.ScalarAsync<int>("SELECT count(*)::int FROM identity.address WHERE user_id = @userId", new { userId }));
        Assert.Equal(1, await api.ScalarAsync<int>("SELECT count(*)::int FROM orders.customer_order WHERE customer_id = @userId", new { userId }));   // sales record kept
    }

    [Fact]
    public async Task A_failing_event_handler_is_retried_alone_and_a_rating_is_counted_once()
    {
        RequireDatabase();
        await api.ExecAsync("UPDATE pharmacy.listing SET stock_qty = 50 WHERE pharmacy_id = @p AND product_id = @x", new { p = Guid.Parse(WuseCare), x = Guid.Parse(Multivitamin) });
        var customer = await api.SignInAsync("+2348034440061");
        var order = await Json(await customer.SendAsync(Post("/api/v1/orders",
            new { pharmacyId = WuseCare, items = new[] { new { productId = Multivitamin, qty = 1 } }, fulfilment = "pickup" }, "rate-order")), HttpStatusCode.Created);
        var orderId = order.GetProperty("id").GetGuid();
        await PayAsync(customer, $"/api/v1/orders/{orderId}/pay", "rate-pay");
        var pharmacist = await api.SignInAsync(Pharmacist);
        foreach (var action in new[] { "accept", "ready" })
            await Json(await pharmacist.SendAsync(Post($"/api/v1/partner/orders/{orderId}/{action}", new { })), HttpStatusCode.NoContent);
        await Json(await pharmacist.SendAsync(Post($"/api/v1/partner/orders/{orderId}/collected", new { pickupCode = order.GetProperty("handoverCode").GetString() })), HttpStatusCode.NoContent);

        var before = await api.ScalarAsync<int>("SELECT rating_count FROM pharmacy.pharmacy WHERE id = @p", new { p = Guid.Parse(WuseCare) });
        var callsBefore = FlakyRatingHandler.Calls;
        await Json(await customer.PostAsJsonAsync($"/api/v1/orders/{orderId}/rating", new { stars = (short)4, comment = "Quick and friendly" }), HttpStatusCode.NoContent);
        await api.DrainOutboxAsync();
        Assert.Equal(before + 1, await api.ScalarAsync<int>("SELECT rating_count FROM pharmacy.pharmacy WHERE id = @p", new { p = Guid.Parse(WuseCare) }));

        // The flaky handler failed once; make the message due now and deliver again.
        await api.ExecAsync("UPDATE platform.outbox SET available_at = now() WHERE type = 'OrderRated' AND processed_at IS NULL");
        await api.DrainOutboxAsync();
        Assert.True(FlakyRatingHandler.Calls >= callsBefore + 2);
        Assert.Equal(before + 1, await api.ScalarAsync<int>("SELECT rating_count FROM pharmacy.pharmacy WHERE id = @p", new { p = Guid.Parse(WuseCare) }));
        Assert.Equal(0, await api.ScalarAsync<int>("SELECT count(*)::int FROM platform.outbox WHERE type = 'OrderRated' AND processed_at IS NULL"));
    }

    [Fact]
    public async Task Assistant_answers_emergencies_without_ai_and_retrieves_only_approved_knowledge()
    {
        RequireDatabase();
        var patient = await api.SignInAsync("+2348034440071");
        var conversation = (await Json(await patient.SendAsync(Post("/api/v1/assistant/conversations", null)), HttpStatusCode.Created)).GetProperty("id").GetGuid();

        var emergency = await Json(await patient.PostAsJsonAsync($"/api/v1/assistant/conversations/{conversation}/messages", new { text = "I have crushing chest pain" }), HttpStatusCode.OK);
        Assert.Equal("emergency", emergency.GetProperty("kind").GetString());
        // AI provider is disabled in tests: an ordinary question is declined clearly, not answered from nothing.
        await Json(await patient.PostAsJsonAsync($"/api/v1/assistant/conversations/{conversation}/messages", new { text = "What causes malaria?" }), HttpStatusCode.ServiceUnavailable);

        var admin = await api.SignInAsync(Admin);
        var docId = (await Json(await admin.PostAsJsonAsync("/api/v1/admin/assistant/documents", new
        {
            title = "Malaria basics", source = "Test source", locale = (string?)null,
            content = "# Malaria\nMalaria is caused by Plasmodium parasites spread by Anopheles mosquito bites. Fever and chills are common."
        }), HttpStatusCode.Created)).GetProperty("id").GetGuid();

        await using var scope = api.Services.CreateAsyncScope();
        var kb = scope.ServiceProvider.GetRequiredService<KnowledgeBase>();
        Assert.Empty(await kb.RetrieveAsync("what causes chills and fever", 5, CancellationToken.None));   // draft: never retrieved
        await Json(await admin.SendAsync(Post($"/api/v1/admin/assistant/documents/{docId}/approve", null)), HttpStatusCode.NoContent);
        var hits = await kb.RetrieveAsync("what causes chills and fever", 5, CancellationToken.None);
        Assert.Equal("Malaria", Assert.Single(hits).Heading);
    }

    [Fact]
    public async Task A_lab_owner_removes_staff_and_cannot_remove_themselves()
    {
        RequireDatabase();
        const string ownerPhone = "+2348034440091";
        const string nursePhone = "+2348034440092";
        var applicant = await api.SignInAsync(ownerPhone);
        var labId = (await Json(await applicant.PostAsJsonAsync("/api/v1/partner/labs", new
        {
            name = "Remove Staff Lab", mlscnLicence = "MLSCN-T-0091", addressLine = "Plot 8, Wuse", phone = ownerPhone, lat = 9.07, lng = 7.47, homeCollection = false
        }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await Json(await (await api.SignInAsync(Admin)).PostAsJsonAsync($"/api/v1/admin/labs/{labId}/approve", new { licenceVerified = true, gatewaySubaccount = (string?)null }), HttpStatusCode.NoContent);
        var owner = await api.RefreshAsync(ownerPhone);
        await Json(await owner.PostAsJsonAsync($"/api/v1/partner/labs/{labId}/staff", new { phone = nursePhone }), HttpStatusCode.Created);

        var nurseId = await api.ScalarAsync<Guid>("SELECT id FROM identity.app_user WHERE phone_e164 = @nursePhone", new { nursePhone });
        var ownerId = await api.ScalarAsync<Guid>("SELECT owner_user_id FROM lab.lab WHERE id = @labId", new { labId });
        var nurse = await api.SignInAsync(nursePhone);
        Assert.Equal(HttpStatusCode.Forbidden, (await nurse.DeleteAsync($"/api/v1/partner/labs/{labId}/staff/{ownerId}")).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/v1/partner/labs/{labId}/staff/{nurseId}")).StatusCode);
        var staff = await Json(await owner.GetAsync($"/api/v1/partner/labs/{labId}/staff"), HttpStatusCode.OK);
        Assert.DoesNotContain(staff.EnumerateArray(), m => m.GetProperty("userId").GetGuid() == nurseId);

        var refused = await Json(await owner.DeleteAsync($"/api/v1/partner/labs/{labId}/staff/{ownerId}"), HttpStatusCode.BadRequest);
        Assert.Equal("role_not_removable", refused.GetProperty("code").GetString());
        staff = await Json(await owner.GetAsync($"/api/v1/partner/labs/{labId}/staff"), HttpStatusCode.OK);
        Assert.Contains(staff.EnumerateArray(), m => m.GetProperty("userId").GetGuid() == ownerId);
    }
}
