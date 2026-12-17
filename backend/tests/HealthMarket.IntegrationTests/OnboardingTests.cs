using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace HealthMarket.IntegrationTests;

/// <summary>The welcome for new patients, and the licences and identity documents that applicants send for verification.</summary>
[Collection(nameof(ApiCollection))]
public sealed class OnboardingTests(ApiFactory api)
{
    private const string Admin = "+2348000000001";
    private void RequireDatabase() => Assert.SkipUnless(api.Available, "PostgreSQL with PostGIS not reachable (set HM_TEST_PG).");

    private static MultipartFormDataContent Upload(string kind, byte[]? bytes = null, string fileName = "licence.pdf")
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes ?? "%PDF-1.4\nLicence\n%%EOF"u8.ToArray());
        file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        form.Add(file, "file", fileName);
        form.Add(new StringContent(kind), "kind");
        return form;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage r, HttpStatusCode expect)
    {
        Assert.Equal(expect, r.StatusCode);
        var text = await r.Content.ReadAsStringAsync();
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    [Fact]
    public async Task A_new_patient_sees_the_welcome_once_and_existing_accounts_never_do()
    {
        RequireDatabase();
        var fresh = await api.SignInAsync("+2348031110970");
        Assert.False((await fresh.GetFromJsonAsync<JsonElement>("/api/v1/me")).GetProperty("onboarded").GetBoolean());

        Assert.Equal(HttpStatusCode.NoContent, (await fresh.PostAsync("/api/v1/me/onboarding/complete", null)).StatusCode);
        Assert.True((await fresh.GetFromJsonAsync<JsonElement>("/api/v1/me")).GetProperty("onboarded").GetBoolean());
        Assert.Equal(HttpStatusCode.NoContent, (await fresh.PostAsync("/api/v1/me/onboarding/complete", null)).StatusCode);   // asking again changes nothing

        // Accounts operations made (seeded staff, riders) never need the patient welcome.
        Assert.True((await (await api.SignInAsync(Admin)).GetFromJsonAsync<JsonElement>("/api/v1/me")).GetProperty("onboarded").GetBoolean());
    }

    [Fact]
    public async Task A_pharmacy_applicant_sends_licences_and_only_they_and_the_reviewer_can_see_them()
    {
        RequireDatabase();
        var owner = await api.SignInAsync("+2348031110971");
        var id = (await Json(await owner.PostAsJsonAsync("/api/v1/partner/pharmacies", new
        {
            name = "Kubwa Care Pharmacy", cacNumber = "RC7700971", pcnPremisesLicence = "PCN-FCT-T-0971", superintendentName = "Pharm. Ada Obi",
            superintendentPcnNo = "PCN-AO-0971", phone = "+2348031110971", addressLine = "Plot 3, Kubwa", area = "Kubwa", lat = 9.15, lng = 7.33, isOpen24h = false
        }), HttpStatusCode.Created)).GetString()!;
        var url = $"/api/v1/partner/pharmacies/{id}/documents";

        var empty = await Json(await owner.GetAsync(url), HttpStatusCode.OK);
        Assert.Contains("pcn_premises_licence", empty.GetProperty("kinds").EnumerateArray().Select(k => k.GetString()));
        Assert.Empty(empty.GetProperty("items").EnumerateArray());

        var sent = await Json(await owner.PostAsync(url, Upload("pcn_premises_licence", fileName: "pcn.pdf")), HttpStatusCode.Created);
        Assert.Equal("pcn_premises_licence", sent.GetProperty("kind").GetString());
        Assert.Equal("pcn.pdf", sent.GetProperty("fileName").GetString());
        Assert.Equal("application/pdf", sent.GetProperty("contentType").GetString());
        var docId = sent.GetProperty("id").GetGuid();
        Assert.Single((await Json(await owner.GetAsync(url), HttpStatusCode.OK)).GetProperty("items").EnumerateArray());

        // The owner opens it again, byte for byte.
        Assert.Equal("%PDF-1.4\nLicence\n%%EOF", await (await owner.GetAsync($"{url}/{docId}/file")).Content.ReadAsStringAsync());

        // Another signed-in person cannot list, send, open or delete.
        var stranger = await api.SignInAsync("+2348031110972");
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.PostAsync(url, Upload("cac_certificate"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync($"{url}/{docId}/file")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.DeleteAsync($"{url}/{docId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.CreateClient().GetAsync(url)).StatusCode);

        // The reviewer sees it, and every time a document is opened it is written to the audit log.
        var admin = await api.SignInAsync(Admin);
        var listed = await Json(await admin.GetAsync($"/api/v1/admin/applicant-documents?ownerKind=pharmacy&ownerId={id}"), HttpStatusCode.OK);
        Assert.Equal(docId, listed.GetProperty("items")[0].GetProperty("id").GetGuid());
        var before = await api.ScalarAsync<int>("SELECT count(*)::int FROM platform.audit_log WHERE action = 'applicant_document.view'");
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/v1/admin/applicant-documents/{docId}/file")).StatusCode);
        Assert.Equal(before + 1, await api.ScalarAsync<int>("SELECT count(*)::int FROM platform.audit_log WHERE action = 'applicant_document.view'"));
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync($"/api/v1/admin/applicant-documents?ownerKind=pharmacy&ownerId={id}")).StatusCode);

        // The owner can remove what they sent.
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"{url}/{docId}")).StatusCode);
        Assert.Empty((await Json(await owner.GetAsync(url), HttpStatusCode.OK)).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task Documents_are_checked_for_kind_type_size_and_number()
    {
        RequireDatabase();
        var owner = await api.SignInAsync("+2348031110973");
        var id = (await Json(await owner.PostAsJsonAsync("/api/v1/partner/labs", new
        {
            name = "Gwarinpa Diagnostics", mlscnLicence = "MLSCN-T-0973", addressLine = "Plot 7, Gwarinpa", phone = "+2348031110973", lat = 9.11, lng = 7.40, homeCollection = true
        }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var url = $"/api/v1/partner/labs/{id}/documents";

        Assert.Equal("document_kind", (await Json(await owner.PostAsync(url, Upload("drivers_licence")), HttpStatusCode.BadRequest)).GetProperty("code").GetString());   // a rider's kind, not a lab's
        Assert.Equal("file_type", (await Json(await owner.PostAsync(url, Upload("mlscn_licence", "<script>alert(1)</script>"u8.ToArray(), "x.pdf")), HttpStatusCode.BadRequest)).GetProperty("code").GetString());
        Assert.Equal("file_size", (await Json(await owner.PostAsync(url, Upload("mlscn_licence", [])), HttpStatusCode.BadRequest)).GetProperty("code").GetString());
        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3 };
        Assert.Equal("image/png", (await Json(await owner.PostAsync(url, Upload("mlscn_licence", png, "scan.png")), HttpStatusCode.Created)).GetProperty("contentType").GetString());

        for (var i = 1; i < 12; i++) await Json(await owner.PostAsync(url, Upload("cac_certificate")), HttpStatusCode.Created);
        Assert.Equal("too_many_documents", (await Json(await owner.PostAsync(url, Upload("cac_certificate")), HttpStatusCode.Conflict)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Doctors_and_riders_send_their_own_documents_and_erasure_removes_them()
    {
        RequireDatabase();
        const string doctorPhone = "+2348031110974", riderPhone = "+2348031110975";
        var doctor = await api.SignInAsync(doctorPhone);
        var doctorId = (await Json(await doctor.PostAsJsonAsync("/api/v1/partner/doctors",
            new { fullName = "Dr Docs", specialty = "General Practice", mdcnFolio = "MDCN-974", facility = (string?)null, languages = new[] { "en" }, feeKobo = 500_000, bio = (string?)null }),
            HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await Json(await doctor.PostAsync($"/api/v1/partner/doctors/{doctorId}/documents", Upload("mdcn_licence")), HttpStatusCode.Created);

        var admin = await api.SignInAsync(Admin);
        await Json(await admin.PostAsJsonAsync("/api/v1/admin/riders", new { phone = riderPhone, vehicle = "Motorcycle", plate = (string?)null, coldChain = false }), HttpStatusCode.Created);
        var rider = await api.SignInAsync(riderPhone);
        await Json(await rider.PostAsync("/api/v1/rider/profile/documents", Upload("id_document")), HttpStatusCode.Created);
        await Json(await rider.PostAsync("/api/v1/rider/profile/documents", Upload("drivers_licence")), HttpStatusCode.Created);
        var riderList = await Json(await rider.GetAsync("/api/v1/rider/profile/documents"), HttpStatusCode.OK);
        Assert.Equal(2, riderList.GetProperty("items").GetArrayLength());
        // A person who is not a registered rider has no rider documents.
        Assert.Equal(HttpStatusCode.NotFound, (await (await api.SignInAsync("+2348031110976")).GetAsync("/api/v1/rider/profile/documents")).StatusCode);

        // Their data export lists what they sent, and deleting the account deletes it.
        var export = await Json(await rider.GetAsync("/api/v1/me/data-export"), HttpStatusCode.OK);
        Assert.Contains("applicant_documents", export.ToString());
        Assert.Equal(2, await api.ScalarAsync<int>("SELECT count(*)::int FROM platform.applicant_document WHERE owner_kind = 'rider' AND uploaded_by = (SELECT id FROM identity.app_user WHERE phone_e164 = @p)", new { p = riderPhone }));
        await Json(await rider.PostAsJsonAsync("/api/v1/me/delete-account", new { confirm = "DELETE" }), HttpStatusCode.NoContent);
        Assert.Equal(0, await api.ScalarAsync<int>("SELECT count(*)::int FROM platform.applicant_document WHERE owner_kind = 'rider'"));
    }
}
