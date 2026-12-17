using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace HealthMarket.IntegrationTests;

/// <summary>A reviewer sends an application back for a fix or closes it; the applicant is told, can correct it, and sends it back.</summary>
[Collection(nameof(ApiCollection))]
public sealed class ApplicationReviewTests(ApiFactory api)
{
    private const string Admin = "+2348000000001";
    private void RequireDatabase() => Assert.SkipUnless(api.Available, "PostgreSQL with PostGIS not reachable (set HM_TEST_PG).");

    private static async Task<JsonElement> Json(HttpResponseMessage r, HttpStatusCode expect)
    {
        Assert.Equal(expect, r.StatusCode);
        var text = await r.Content.ReadAsStringAsync();
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    private async Task<(HttpClient Owner, Guid Id)> PharmacyAsync(string phone, string n) {
        var owner = await api.SignInAsync(phone);
        var id = Guid.Parse((await Json(await owner.PostAsJsonAsync("/api/v1/partner/pharmacies", new
        {
            name = $"Review Care {n}", cacNumber = $"RC99{n}", pcnPremisesLicence = $"PCN-RV-{n}", superintendentName = "Pharm. Ada Obi",
            superintendentPcnNo = $"PCN-AO-{n}", phone, addressLine = "Plot 3, Kubwa", area = "Kubwa", lat = 9.15, lng = 7.33, isOpen24h = false
        }), HttpStatusCode.Created)).GetString()!);
        return (owner, id);
    }

    [Fact]
    public async Task A_pharmacy_sent_back_is_told_why_fixes_it_and_resubmits()
    {
        RequireDatabase();
        var (owner, id) = await PharmacyAsync("+2348031110981", "0981");
        var admin = await api.SignInAsync(Admin);
        var docs = $"/api/v1/partner/pharmacies/{id}/documents";

        // The reviewer asks for the PCN licence again and names the document.
        var bad = await admin.PostAsJsonAsync($"/api/v1/admin/pharmacies/{id}/request-changes", new { reason = "The premises licence photo is cut off.", documentKinds = new[] { "drivers_licence" } });
        Assert.Equal("document_kind", (await Json(bad, HttpStatusCode.BadRequest)).GetProperty("code").GetString());   // a rider's kind is not a pharmacy's
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.PostAsJsonAsync($"/api/v1/admin/pharmacies/{id}/request-changes", new { reason = "I approve myself", documentKinds = Array.Empty<string>() })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync($"/api/v1/admin/pharmacies/{id}/request-changes",
            new { reason = "The premises licence photo is cut off.", documentKinds = new[] { "pcn_premises_licence" } })).StatusCode);
        await api.DrainOutboxAsync();

        // The applicant is told by text, and sees it in the app.
        Assert.Contains(api.Sms.Sent, m => m.Phone == "+2348031110981" && m.Text.Contains("The premises licence photo is cut off."));
        var review = (await Json(await owner.GetAsync(docs), HttpStatusCode.OK)).GetProperty("review");
        Assert.Equal("needs_changes", review.GetProperty("decision").GetString());
        Assert.Equal("The premises licence photo is cut off.", review.GetProperty("reason").GetString());
        Assert.Equal("pcn_premises_licence", review.GetProperty("documentKinds")[0].GetString());
        Assert.Equal("needs_changes", (await Json(await owner.GetAsync("/api/v1/partner/pharmacies/mine"), HttpStatusCode.OK))[0].GetProperty("status").GetString());
        var queue = await Json(await admin.GetAsync("/api/v1/admin/pharmacies?status=needs_changes"), HttpStatusCode.OK);
        Assert.Contains(queue.EnumerateArray(), q => q.GetProperty("id").GetGuid() == id && q.GetProperty("reviewReason").GetString()!.Contains("cut off"));

        // They correct a detail, and send the application back.
        var app = await Json(await owner.GetAsync($"/api/v1/partner/pharmacies/{id}/application"), HttpStatusCode.OK);
        Assert.Equal("Kubwa", app.GetProperty("area").GetString());
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PutAsJsonAsync($"/api/v1/partner/pharmacies/{id}/application", new
        {
            name = "Review Care (corrected)", cacNumber = "RC990981", pcnPremisesLicence = "PCN-RV-0981", superintendentName = "Pharm. Ada Obi",
            superintendentPcnNo = "PCN-AO-0981", phone = "+2348031110981", addressLine = "Plot 3, Kubwa", area = "Kubwa", lat = 9.15, lng = 7.33, isOpen24h = true
        })).StatusCode);
        Assert.Equal("Review Care (corrected)", (await Json(await owner.GetAsync($"/api/v1/partner/pharmacies/{id}/application"), HttpStatusCode.OK)).GetProperty("name").GetString());
        var stranger = await api.SignInAsync("+2348031110982");
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.PostAsync($"/api/v1/partner/pharmacies/{id}/resubmit", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync($"/api/v1/partner/pharmacies/{id}/application")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PostAsync($"/api/v1/partner/pharmacies/{id}/resubmit", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsync($"/api/v1/partner/pharmacies/{id}/resubmit", null)).StatusCode);   // already with the reviewer

        Assert.Equal(JsonValueKind.Null, (await Json(await owner.GetAsync(docs), HttpStatusCode.OK)).GetProperty("review").ValueKind);
        Assert.Equal("pending", (await Json(await owner.GetAsync("/api/v1/partner/pharmacies/mine"), HttpStatusCode.OK))[0].GetProperty("status").GetString());

        // Approving then tells them the good news.
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync($"/api/v1/admin/pharmacies/{id}/approve", new { gatewaySubaccount = (string?)null })).StatusCode);
        await api.DrainOutboxAsync();
        Assert.Contains(api.Sms.Sent, m => m.Phone == "+2348031110981" && m.Text.Contains("is approved"));
        // An active pharmacy can no longer be edited as an application or sent back.
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PutAsJsonAsync($"/api/v1/partner/pharmacies/{id}/application", new
        {
            name = "Changed after approval", cacNumber = "RC990981", pcnPremisesLicence = "PCN-RV-0981", superintendentName = "X Y", superintendentPcnNo = "P", phone = "+2348031110981",
            addressLine = "Elsewhere", area = (string?)null, lat = 9.15, lng = 7.33, isOpen24h = true
        })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"/api/v1/admin/pharmacies/{id}/request-changes", new { reason = "Too late to ask now", documentKinds = Array.Empty<string>() })).StatusCode);
    }

    [Fact]
    public async Task A_rejected_application_is_closed_with_a_reason_and_cannot_be_edited_or_resubmitted()
    {
        RequireDatabase();
        var (owner, id) = await PharmacyAsync("+2348031110983", "0983");
        var admin = await api.SignInAsync(Admin);

        var short_ = await admin.PostAsJsonAsync($"/api/v1/admin/pharmacies/{id}/reject", new { reason = "no" });
        Assert.Equal(HttpStatusCode.BadRequest, short_.StatusCode);   // a reason the applicant can act on, not a word
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync($"/api/v1/admin/pharmacies/{id}/reject", new { reason = "The PCN licence has expired." })).StatusCode);
        await api.DrainOutboxAsync();
        Assert.Contains(api.Sms.Sent, m => m.Phone == "+2348031110983" && m.Text.Contains("The PCN licence has expired."));

        var review = (await Json(await owner.GetAsync($"/api/v1/partner/pharmacies/{id}/documents"), HttpStatusCode.OK)).GetProperty("review");
        Assert.Equal("rejected", review.GetProperty("decision").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsync($"/api/v1/partner/pharmacies/{id}/resubmit", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"/api/v1/admin/pharmacies/{id}/reject", new { reason = "Rejecting twice is not allowed" })).StatusCode);
        var rejected = await Json(await admin.GetAsync("/api/v1/admin/pharmacies?status=rejected"), HttpStatusCode.OK);
        Assert.Contains(rejected.EnumerateArray(), q => q.GetProperty("id").GetGuid() == id);
    }

    [Fact]
    public async Task Doctors_and_labs_can_be_sent_back_corrected_and_approved_too()
    {
        RequireDatabase();
        var admin = await api.SignInAsync(Admin);

        // Doctor
        var doctor = await api.SignInAsync("+2348031110984");
        var doctorId = (await Json(await doctor.PostAsJsonAsync("/api/v1/partner/doctors", new
        { fullName = "Dr Fixit", specialty = "General Practice", mdcnFolio = "MDCN-0984", facility = (string?)null, languages = new[] { "en" }, feeKobo = 500_000, bio = (string?)null }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync($"/api/v1/admin/doctors/{doctorId}/request-changes", new { reason = "The folio number does not match the register.", documentKinds = new[] { "mdcn_licence" } })).StatusCode);
        await api.DrainOutboxAsync();
        Assert.Contains(api.Sms.Sent, m => m.Phone == "+2348031110984" && m.Text.Contains("folio number does not match"));
        var sentBack = await Json(await admin.GetAsync("/api/v1/admin/doctors?status=needs_changes"), HttpStatusCode.OK);
        Assert.Contains(sentBack.EnumerateArray(), q => q.GetProperty("id").GetGuid() == doctorId && q.GetProperty("reviewReason").GetString()!.Contains("folio number"));
        Assert.Equal("needs_changes", (await Json(await doctor.GetAsync("/api/v1/partner/doctors/mine"), HttpStatusCode.OK))[0].GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.NoContent, (await doctor.PutAsJsonAsync($"/api/v1/partner/doctors/{doctorId}/application", new
        { fullName = "Dr Fixit", specialty = "General Practice", mdcnFolio = "MDCN-0984-B", facility = "Garki Hospital", languages = new[] { "en", "ha" }, feeKobo = 600_000, bio = "Ten years." })).StatusCode);
        var fixedApp = await Json(await doctor.GetAsync($"/api/v1/partner/doctors/{doctorId}/application"), HttpStatusCode.OK);
        Assert.Equal("MDCN-0984-B", fixedApp.GetProperty("mdcnFolio").GetString());
        Assert.Equal(2, fixedApp.GetProperty("languages").GetArrayLength());
        Assert.Equal(HttpStatusCode.NoContent, (await doctor.PostAsync($"/api/v1/partner/doctors/{doctorId}/resubmit", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync($"/api/v1/admin/doctors/{doctorId}/approve", new { mdcnVerified = true, gatewaySubaccount = (string?)null })).StatusCode);
        await api.DrainOutboxAsync();
        Assert.Contains(api.Sms.Sent, m => m.Phone == "+2348031110984" && m.Text.Contains("is approved"));

        // Lab
        var lab = await api.SignInAsync("+2348031110985");
        var labId = (await Json(await lab.PostAsJsonAsync("/api/v1/partner/labs", new
        { name = "Fixit Diagnostics", mlscnLicence = "MLSCN-0985", addressLine = "Plot 7, Gwarinpa", phone = "+2348031110985", lat = 9.11, lng = 7.40, homeCollection = false }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync($"/api/v1/admin/labs/{labId}/request-changes", new { reason = "Send the lead scientist's licence too.", documentKinds = new[] { "lead_scientist_licence" } })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await lab.PutAsJsonAsync($"/api/v1/partner/labs/{labId}/application", new
        { name = "Fixit Diagnostics", mlscnLicence = "MLSCN-0985", addressLine = "Plot 7, Gwarinpa", phone = "+2348031110985", lat = 9.11, lng = 7.40, homeCollection = true })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await lab.PostAsync($"/api/v1/partner/labs/{labId}/resubmit", null)).StatusCode);
        var labQueue = await Json(await admin.GetAsync("/api/v1/admin/labs"), HttpStatusCode.OK);
        Assert.Contains(labQueue.EnumerateArray(), q => q.GetProperty("id").GetGuid() == labId && q.GetProperty("homeCollection").GetBoolean());
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync($"/api/v1/admin/labs/{labId}/reject", new { reason = "Licence belongs to a different business." })).StatusCode);
        Assert.Equal("rejected", (await Json(await lab.GetAsync("/api/v1/partner/labs/mine"), HttpStatusCode.OK))[0].GetProperty("status").GetString());
    }
}
