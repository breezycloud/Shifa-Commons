using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HealthMarket.Modules.Payments;
using Microsoft.Extensions.DependencyInjection;

namespace HealthMarket.IntegrationTests;

/// <summary>Vendors enter their own payout account; the provider's subaccount is created from it and payments read its code.</summary>
[Collection(nameof(ApiCollection))]
public sealed class VendorPayoutTests(ApiFactory api)
{
    private const string Admin = "+2348000000001";
    private void RequireDatabase() => Assert.SkipUnless(api.Available, "PostgreSQL with PostGIS not reachable (set HM_TEST_PG).");
    private FakeGateway Gateway() => api.Services.GetRequiredService<HealthMarket.Modules.Payments.FakeGateway>();

    private static async Task<JsonElement> Json(HttpResponseMessage r, HttpStatusCode expected)
    {
        Assert.Equal(expected, r.StatusCode);
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<(HttpClient Owner, Guid Id)> PharmacyAsync(string phone, string n)
    {
        var c = await api.SignInAsync(phone);
        var id = Guid.Parse((await Json(await c.PostAsJsonAsync("/api/v1/partner/pharmacies", new
        {
            name = $"Payout Care {n}", cacNumber = $"RC97100{n}", pcnPremisesLicence = $"PCN-PO-{n}", superintendentName = "Pharm. Ada Obi",
            superintendentPcnNo = $"PCN-PP-{n}", phone, addressLine = "Plot 3, Kubwa", area = "Kubwa", lat = 9.15, lng = 7.33, isOpen24h = false
        }), HttpStatusCode.Created)).GetString()!);
        return (c, id);
    }

    [Fact]
    public async Task A_pharmacy_saves_its_account_and_payments_then_settle_to_the_subaccount_created_from_it()
    {
        RequireDatabase();
        var (owner, id) = await PharmacyAsync("+2348031120971", "01");
        var url = $"/api/v1/partner/pharmacies/{id}/payout-account";
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync(url)).StatusCode);

        Gateway().NextAccountName = "PAYOUT CARE 01 PHARMACY";
        var check = await Json(await owner.PostAsJsonAsync(url + "/check", new { bankCode = "058", accountNumber = "0123456789" }), HttpStatusCode.OK);
        Assert.True(check.GetProperty("nameMatches").GetBoolean());

        Gateway().NextAccountName = "PAYOUT CARE 01 PHARMACY";
        var saved = await Json(await owner.PutAsJsonAsync(url, new { bankCode = "058", accountNumber = "0123456789", accountName = "PAYOUT CARE 01 PHARMACY" }), HttpStatusCode.OK);
        Assert.True(saved.GetProperty("settling").GetBoolean());
        Assert.DoesNotContain("0123456789", saved.ToString());

        var code = await api.ScalarAsync<string>("SELECT gateway_subaccount FROM pharmacy.pharmacy WHERE id = @id", new { id });
        Assert.StartsWith("ACCT_fake0586789", code);
        Assert.Contains(Gateway().SubaccountCalls, c => c.StartsWith("create " + code) && c.EndsWith(" 10")); // pharmacy commission 10%
        Assert.DoesNotContain("0123456789", await api.ScalarAsync<string>("SELECT encode(account_enc, 'escape') FROM platform.vendor_payout_account WHERE owner_id = @id", new { id }));

        // Changing the account updates the same subaccount rather than creating another.
        Gateway().NextAccountName = "PAYOUT CARE 01 PHARMACY";
        await Json(await owner.PutAsJsonAsync(url, new { bankCode = "044", accountNumber = "0123450001", accountName = "PAYOUT CARE 01 PHARMACY" }), HttpStatusCode.OK);
        Assert.Contains(Gateway().SubaccountCalls, c => c.StartsWith("update " + code + " 044 0001"));
        Assert.Equal(code, await api.ScalarAsync<string>("SELECT gateway_subaccount FROM pharmacy.pharmacy WHERE id = @id", new { id }));

        // A stranger cannot see or change it.
        var stranger = await api.SignInAsync("+2348031120972");
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.PutAsJsonAsync(url, new { bankCode = "058", accountNumber = "0123456789", accountName = "X" })).StatusCode);

        // Removing it stops settling to the vendor.
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync(url)).StatusCode);
        Assert.Equal(0, await api.ScalarAsync<int>("SELECT count(*)::int FROM pharmacy.pharmacy WHERE id = @id AND gateway_subaccount IS NOT NULL", new { id }));
        Assert.Contains(Gateway().SubaccountCalls, c => c == "deactivate " + code);
    }

    [Fact]
    public async Task An_account_in_a_different_name_is_held_until_operations_accepts_it()
    {
        RequireDatabase();
        var (owner, id) = await PharmacyAsync("+2348031120973", "02");
        var url = $"/api/v1/partner/pharmacies/{id}/payout-account";
        Gateway().NextAccountName = "SOMEONE UNRELATED";
        var saved = await Json(await owner.PutAsJsonAsync(url, new { bankCode = "058", accountNumber = "0123456788", accountName = "SOMEONE UNRELATED" }), HttpStatusCode.OK);
        Assert.False(saved.GetProperty("settling").GetBoolean());
        Assert.Equal(0, await api.ScalarAsync<int>("SELECT count(*)::int FROM pharmacy.pharmacy WHERE id = @id AND gateway_subaccount IS NOT NULL", new { id }));

        var admin = await api.SignInAsync(Admin);
        var queue = await admin.GetFromJsonAsync<JsonElement[]>("/api/v1/admin/pharmacies");
        Assert.StartsWith("check|", queue!.Single(p => p.GetProperty("id").GetGuid() == id).GetProperty("payoutSummary").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/v1/admin/pharmacies/{id}/payout-account/accept-name", null)).StatusCode);
        Assert.StartsWith("ACCT_fake", await api.ScalarAsync<string>("SELECT gateway_subaccount FROM pharmacy.pharmacy WHERE id = @id", new { id }));
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsync($"/api/v1/admin/pharmacies/{id}/payout-account/accept-name", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.PostAsync($"/api/v1/admin/pharmacies/{id}/payout-account/accept-name", null)).StatusCode);
    }

    [Fact]
    public async Task An_account_that_cannot_be_found_is_refused_and_checks_are_limited()
    {
        RequireDatabase();
        var (owner, id) = await PharmacyAsync("+2348031120974", "03");
        var url = $"/api/v1/partner/pharmacies/{id}/payout-account";
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync(url + "/check", new { bankCode = "058", accountNumber = "0000000000" })).StatusCode);
        for (var i = 0; i < 4; i++) await owner.PostAsJsonAsync(url + "/check", new { bankCode = "058", accountNumber = "0123456789" });
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(url + "/check", new { bankCode = "058", accountNumber = "0123456789" })).StatusCode);
    }

    [Fact]
    public async Task A_turned_down_application_can_be_reopened_with_a_note_and_the_applicant_is_told()
    {
        RequireDatabase();
        var (owner, id) = await PharmacyAsync("+2348031120975", "04");
        var admin = await api.SignInAsync(Admin);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"/api/v1/admin/pharmacies/{id}/reopen", new { reason = "Reviewed again, please resend." })).StatusCode); // not turned down
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync($"/api/v1/admin/pharmacies/{id}/reject", new { reason = "Licence not found on the register." })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.PostAsJsonAsync($"/api/v1/admin/pharmacies/{id}/reopen", new { reason = "Please let me in." })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync($"/api/v1/admin/pharmacies/{id}/reopen", new { reason = "" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync($"/api/v1/admin/pharmacies/{id}/reopen", new { reason = "The register was out of date. Resend your licence." })).StatusCode);
        Assert.Equal("needs_changes", (await owner.GetFromJsonAsync<JsonElement[]>("/api/v1/partner/pharmacies/mine"))![0].GetProperty("status").GetString());
        await api.DrainOutboxAsync();
        Assert.True(api.Sms.Sent.Any(m => m.Phone == "+2348031120975" && m.Text.Contains("register was out of date")), string.Join(" || ", api.Sms.Sent.Where(m => m.Phone == "+2348031120975").Select(m => m.Text)));
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PostAsync($"/api/v1/partner/pharmacies/{id}/resubmit", null)).StatusCode);
    }

    [Fact]
    public async Task A_suspended_rider_is_locked_out_at_once_not_after_the_token_expires()
    {
        RequireDatabase();
        var admin = await api.SignInAsync(Admin);
        var phone = "+2348031120976";
        var rid = (await Json(await admin.PostAsJsonAsync("/api/v1/admin/riders", new { phone, vehicle = "Motorcycle", plate = (string?)null, coldChain = false }), HttpStatusCode.Created)).GetProperty("userId").GetGuid();
        var rider = await api.SignInAsync(phone);
        var first = await rider.GetAsync("/api/v1/rider/bank");
        Assert.True(first.StatusCode == HttpStatusCode.NotFound, $"{first.StatusCode} {await first.Content.ReadAsStringAsync()} roles: {await api.ScalarAsync<string>("SELECT string_agg(role, ',') FROM identity.user_role WHERE user_id = @rid", new { rid })}");
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync($"/api/v1/admin/users/{rid}/suspend", new { reason = "Reported by a customer" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await rider.GetAsync("/api/v1/rider/bank")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/v1/admin/users/{rid}/reactivate", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await rider.GetAsync("/api/v1/rider/bank")).StatusCode);
    }

    [Fact]
    public async Task A_rider_whose_account_name_differs_is_not_paid_until_operations_accepts_it()
    {
        RequireDatabase();
        var admin = await api.SignInAsync(Admin);
        var phone = "+2348031120977";
        var rid = (await Json(await admin.PostAsJsonAsync("/api/v1/admin/riders", new { phone, vehicle = "Motorcycle", plate = (string?)null, coldChain = false }), HttpStatusCode.Created)).GetProperty("userId").GetGuid();
        var rider = await api.SignInAsync(phone);
        await rider.PutAsJsonAsync("/api/v1/me", new { fullName = "Chidi Okafor" });
        Gateway().NextAccountName = "UNRELATED PERSON";
        await Json(await rider.PutAsJsonAsync("/api/v1/rider/bank", new { bankCode = "058", accountNumber = "0123454522", accountName = "UNRELATED PERSON" }), HttpStatusCode.OK);
        Assert.False((await rider.GetFromJsonAsync<JsonElement>("/api/v1/rider/bank")).GetProperty("nameMatches").GetBoolean());

        var pay = await admin.PostAsJsonAsync($"/api/v1/admin/rider-pay/{rid}/payouts", new { reference = "TRF-NAME-1", amountKobo = 50000L });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, pay.StatusCode);
        Assert.Contains("name_unconfirmed", await pay.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/v1/admin/riders/{rid}/bank/accept-name", null)).StatusCode);
        Assert.True((await rider.GetFromJsonAsync<JsonElement>("/api/v1/rider/bank")).GetProperty("nameMatches").GetBoolean());
        var after = await admin.PostAsJsonAsync($"/api/v1/admin/rider-pay/{rid}/payouts", new { reference = "TRF-NAME-2", amountKobo = 50000L });
        Assert.DoesNotContain("name_unconfirmed", await after.Content.ReadAsStringAsync()); // now it is the balance that stops it
    }
}
