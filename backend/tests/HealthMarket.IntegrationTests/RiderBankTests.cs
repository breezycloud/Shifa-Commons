using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HealthMarket.Modules.Payments;
using Microsoft.Extensions.DependencyInjection;

namespace HealthMarket.IntegrationTests;

/// <summary>A rider enters their own payout account: the bank names the owner, the rider confirms, it is stored encrypted and set up for payouts.</summary>
[Collection(nameof(ApiCollection))]
public sealed class RiderBankTests(ApiFactory api)
{
    private const string Admin = "+2348000000001";
    private void RequireDatabase() => Assert.SkipUnless(api.Available, "PostgreSQL with PostGIS not reachable (set HM_TEST_PG).");

    private FakeGateway Gateway() => api.Services.GetRequiredService<HealthMarket.Modules.Payments.FakeGateway>();

    private async Task<(HttpClient Rider, Guid Id)> RiderAsync(string phone)
    {
        var admin = await api.SignInAsync(Admin);
        var id = (await (await admin.PostAsJsonAsync("/api/v1/admin/riders", new { phone, vehicle = "Motorcycle", plate = (string?)null, coldChain = false })).Content
            .ReadFromJsonAsync<JsonElement>()).GetProperty("userId").GetGuid();
        return (await api.SignInAsync(phone), id);
    }

    [Fact]
    public async Task A_rider_checks_confirms_and_saves_their_account_and_only_the_last_four_digits_are_ever_shown()
    {
        RequireDatabase();
        var (rider, id) = await RiderAsync("+2348031110991");
        await rider.PutAsJsonAsync("/api/v1/me", new { fullName = "Chidi Okafor" });

        var banks = await rider.GetFromJsonAsync<JsonElement[]>("/api/v1/rider/banks");
        Assert.Contains(banks!, b => b.GetProperty("code").GetString() == "058");
        Assert.Equal(HttpStatusCode.NotFound, (await rider.GetAsync("/api/v1/rider/bank")).StatusCode);

        // The bank says whose account it is; a name that shares nothing with the rider's profile is flagged, one that shares a name is not.
        Gateway().NextAccountName = "OKAFOR CHIDI EMEKA";
        var ok = await rider.PostAsJsonAsync("/api/v1/rider/bank/check", new { bankCode = "058", accountNumber = "0123454521" });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var check = await ok.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("OKAFOR CHIDI EMEKA", check.GetProperty("accountName").GetString());
        Assert.True(check.GetProperty("nameMatches").GetBoolean());

        Gateway().NextAccountName = "OKAFOR CHIDI EMEKA";
        var saved = await rider.PutAsJsonAsync("/api/v1/rider/bank", new { bankCode = "058", accountNumber = "0123454521", accountName = "OKAFOR CHIDI EMEKA" });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var mine = await rider.GetFromJsonAsync<JsonElement>("/api/v1/rider/bank");
        Assert.Equal("Guaranty Trust Bank", mine.GetProperty("bankName").GetString());
        Assert.Equal("4521", mine.GetProperty("accountLast4").GetString());
        Assert.DoesNotContain("0123454521", mine.ToString());

        // Stored encrypted; payouts use the recipient Paystack gave.
        Assert.DoesNotContain("0123454521", await api.ScalarAsync<string>("SELECT encode(account_enc, 'escape') FROM delivery.rider_bank WHERE rider_id = @id", new { id }));
        Assert.Equal("RCP_fake0584521", await api.ScalarAsync<string>("SELECT transfer_recipient FROM delivery.rider WHERE user_id = @id", new { id }));

        // Operations see the bank and last four digits, and whether the name looks like the rider's.
        var row = (await (await api.SignInAsync(Admin)).GetFromJsonAsync<JsonElement[]>("/api/v1/admin/riders"))!.Single(r => r.GetProperty("userId").GetGuid() == id);
        Assert.Equal("4521", row.GetProperty("accountLast4").GetString());
        Assert.True(row.GetProperty("bankNameMatches").GetBoolean());
        Assert.DoesNotContain("0123454521", row.ToString());

        // The export names the account without the number; removing it clears the recipient.
        var export = (await rider.GetStringAsync("/api/v1/me/data-export"));
        Assert.Contains("rider_bank", export);
        Assert.DoesNotContain("0123454521", export);
        Assert.Equal(HttpStatusCode.NoContent, (await rider.DeleteAsync("/api/v1/rider/bank")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await rider.GetAsync("/api/v1/rider/bank")).StatusCode);
        Assert.Equal(0, await api.ScalarAsync<int>("SELECT count(*)::int FROM delivery.rider WHERE user_id = @id AND transfer_recipient IS NOT NULL", new { id }));
    }

    [Fact]
    public async Task A_wrong_account_a_changed_name_or_a_name_that_is_not_theirs_are_handled()
    {
        RequireDatabase();
        var (rider, id) = await RiderAsync("+2348031110992");

        // Unknown account, malformed input, and someone who is not a rider.
        var missing = await rider.PostAsJsonAsync("/api/v1/rider/bank/check", new { bankCode = "058", accountNumber = "0000000000" });
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Equal("account_not_found", (await missing.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await rider.PostAsJsonAsync("/api/v1/rider/bank/check", new { bankCode = "058", accountNumber = "12345" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await (await api.SignInAsync("+2348031110993")).GetAsync("/api/v1/rider/banks")).StatusCode);

        // The name shown to the rider must still be the bank's at the moment of saving.
        var swapped = await rider.PutAsJsonAsync("/api/v1/rider/bank", new { bankCode = "058", accountNumber = "0123450001", accountName = "SOMEONE ELSE" });
        Assert.Equal(HttpStatusCode.Conflict, swapped.StatusCode);
        Assert.Equal("name_changed", (await swapped.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        Assert.Equal(0, await api.ScalarAsync<int>("SELECT count(*)::int FROM delivery.rider_bank WHERE rider_id = @id", new { id }));

        // A rider whose profile name does not appear on the account is allowed but flagged for operations.
        await rider.PutAsJsonAsync("/api/v1/me", new { fullName = "Chidi Okafor" });
        Gateway().NextAccountName = "ADEBAYO TUNDE";
        var other = await rider.PutAsJsonAsync("/api/v1/rider/bank", new { bankCode = "044", accountNumber = "0123450002", accountName = "ADEBAYO TUNDE" });
        Assert.Equal(HttpStatusCode.OK, other.StatusCode);
        Assert.False((await other.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("nameMatches").GetBoolean());
        var row = (await (await api.SignInAsync(Admin)).GetFromJsonAsync<JsonElement[]>("/api/v1/admin/riders"))!.Single(r => r.GetProperty("userId").GetGuid() == id);
        Assert.False(row.GetProperty("bankNameMatches").GetBoolean());
    }

    [Fact]
    public async Task Checking_accounts_is_limited_so_the_bank_lookup_cannot_be_used_to_find_out_who_owns_numbers()
    {
        RequireDatabase();
        var (rider, _) = await RiderAsync("+2348031110994");
        for (var i = 0; i < 5; i++)
            Assert.Equal(HttpStatusCode.OK, (await rider.PostAsJsonAsync("/api/v1/rider/bank/check", new { bankCode = "058", accountNumber = $"01234500{i:00}" })).StatusCode);
        var sixth = await rider.PostAsJsonAsync("/api/v1/rider/bank/check", new { bankCode = "058", accountNumber = "0123450099" });
        Assert.Equal(HttpStatusCode.Conflict, sixth.StatusCode);
        Assert.Equal("too_many_checks", (await sixth.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
    }

    [Fact]
    public async Task A_rider_is_registered_with_a_vehicle_from_the_list()
    {
        RequireDatabase();
        var admin = await api.SignInAsync(Admin);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/v1/admin/riders", new { phone = "+2348031170001", vehicle = "Hoverboard", plate = (string?)null, coldChain = false })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/v1/admin/riders", new { phone = "+2348031170001", vehicle = "", plate = (string?)null, coldChain = false })).StatusCode);
        foreach (var (phone, vehicle) in new[] { ("+2348031170001", "Bicycle"), ("+2348031170002", "Tricycle"), ("+2348031170003", "Van") })
            Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/v1/admin/riders", new { phone, vehicle, plate = (string?)null, coldChain = false })).StatusCode);
    }
}
