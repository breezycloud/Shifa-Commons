using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace HealthMarket.IntegrationTests;

[Collection(nameof(ApiCollection))]
public sealed class PartnerMineTests(ApiFactory api)
{
    private void RequireDatabase() => Assert.SkipUnless(api.Available, "PostgreSQL with PostGIS not reachable (set HM_TEST_PG).");

    [Fact]
    public async Task Doctors_and_labs_find_their_own_profiles_and_a_stranger_sees_none()
    {
        RequireDatabase();

        var doctor = await api.SignInAsync("+2348000000011");
        var doctors = await doctor.GetFromJsonAsync<JsonElement>("/api/v1/partner/doctors/mine");
        var dev = Assert.Single(doctors.EnumerateArray());
        Assert.Equal("Dr. Dev One", dev.GetProperty("fullName").GetString());
        Assert.Equal("active", dev.GetProperty("status").GetString());
        Assert.True(dev.GetProperty("mdcnVerified").GetBoolean());
        Assert.Contains("doctor", dev.GetProperty("roles").EnumerateArray().Select(r => r.GetString()));

        var lab = await api.SignInAsync("+2348000000021");
        var labs = await lab.GetFromJsonAsync<JsonElement>("/api/v1/partner/labs/mine");
        var mine = Assert.Single(labs.EnumerateArray());
        Assert.Equal("Sample Diagnostics Wuse", mine.GetProperty("name").GetString());
        var tests = await lab.GetFromJsonAsync<JsonElement>($"/api/v1/partner/labs/{mine.GetProperty("id").GetGuid()}/tests");
        Assert.NotEmpty(tests.EnumerateArray());
        Assert.All(tests.EnumerateArray(), t => Assert.True(t.GetProperty("priceKobo").GetInt64() > 0));

        // Someone else's lab catalogue is off limits, and a plain customer has no profiles.
        var stranger = await api.SignInAsync("+2348031110095");
        Assert.Empty((await stranger.GetFromJsonAsync<JsonElement>("/api/v1/partner/doctors/mine")).EnumerateArray());
        Assert.Empty((await stranger.GetFromJsonAsync<JsonElement>("/api/v1/partner/labs/mine")).EnumerateArray());
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.GetAsync($"/api/v1/partner/labs/{mine.GetProperty("id").GetGuid()}/tests")).StatusCode);
    }
}
