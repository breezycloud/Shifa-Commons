using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace HealthMarket.IntegrationTests;

[Collection(nameof(ApiCollection))]
public sealed class ProfileTests(ApiFactory api)
{
    [Fact]
    public async Task An_email_already_used_by_another_account_is_a_conflict_not_a_server_error()
    {
        Assert.SkipUnless(api.Available, "PostgreSQL with PostGIS not reachable (set HM_TEST_PG).");
        var first = await api.SignInAsync("+2348031110801");
        var second = await api.SignInAsync("+2348031110802");
        var body = new { fullName = "Amina Bello", email = $"dup-{Guid.NewGuid():N}@example.com", dateOfBirth = (string?)null, sex = (string?)null };

        Assert.Equal(HttpStatusCode.NoContent, (await first.PutAsJsonAsync("/api/v1/me", body)).StatusCode);
        var clash = await second.PutAsJsonAsync("/api/v1/me", body);

        Assert.Equal(HttpStatusCode.Conflict, clash.StatusCode);
        Assert.Equal("email_in_use", (await clash.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        // The same person saving their own address again is not a clash.
        Assert.Equal(HttpStatusCode.NoContent, (await first.PutAsJsonAsync("/api/v1/me", body)).StatusCode);
    }

    [Fact]
    public async Task Consent_reads_back_as_the_latest_choice_for_each_purpose()
    {
        Assert.SkipUnless(api.Available, "PostgreSQL with PostGIS not reachable (set HM_TEST_PG).");
        var me = await api.SignInAsync("+2348031110803");

        await me.PostAsJsonAsync("/api/v1/me/consents", new { purpose = "ai_profile_context", granted = true, version = "1" });
        await me.PostAsJsonAsync("/api/v1/me/consents", new { purpose = "marketing", granted = true, version = "1" });
        await me.PostAsJsonAsync("/api/v1/me/consents", new { purpose = "ai_profile_context", granted = false, version = "1" });   // withdrawn

        var states = (await me.GetFromJsonAsync<JsonElement>("/api/v1/me/consents")).EnumerateArray()
            .ToDictionary(x => x.GetProperty("purpose").GetString()!, x => x.GetProperty("granted").GetBoolean());
        Assert.False(states["ai_profile_context"]);
        Assert.True(states["marketing"]);

        // Nobody else's choices show up.
        var other = await api.SignInAsync("+2348031110804");
        Assert.DoesNotContain("marketing", (await other.GetFromJsonAsync<JsonElement>("/api/v1/me/consents")).EnumerateArray()
            .Select(x => x.GetProperty("purpose").GetString()));
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.CreateClient().GetAsync("/api/v1/me/consents")).StatusCode);
    }

    [Fact]
    public async Task A_person_you_care_for_can_be_removed_by_their_owner_only()
    {
        Assert.SkipUnless(api.Available, "PostgreSQL with PostGIS not reachable (set HM_TEST_PG).");
        var me = await api.SignInAsync("+2348031110805");
        var other = await api.SignInAsync("+2348031110806");
        var created = await me.PostAsJsonAsync("/api/v1/me/dependants", new { fullName = "Chidi Bello", relationship = "Child", dateOfBirth = (string?)null, sex = (string?)null });
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync($"/api/v1/me/dependants/{id}")).StatusCode);   // not theirs
        Assert.Contains((await me.GetFromJsonAsync<JsonElement>("/api/v1/me/dependants")).EnumerateArray(), x => x.GetProperty("id").GetGuid() == id);

        Assert.Equal(HttpStatusCode.NoContent, (await me.DeleteAsync($"/api/v1/me/dependants/{id}")).StatusCode);
        Assert.DoesNotContain((await me.GetFromJsonAsync<JsonElement>("/api/v1/me/dependants")).EnumerateArray(), x => x.GetProperty("id").GetGuid() == id);
        Assert.Equal(HttpStatusCode.NotFound, (await me.DeleteAsync($"/api/v1/me/dependants/{id}")).StatusCode);
    }

    [Fact]
    public async Task The_anonymous_session_endpoints_answer_a_missing_or_empty_token_with_400_not_an_error()
    {
        Assert.SkipUnless(api.Available, "PostgreSQL with PostGIS not reachable (set HM_TEST_PG).");
        var anonymous = api.CreateClient();
        foreach (var url in new[] { "/api/v1/auth/token/refresh", "/api/v1/auth/logout" })
        {
            foreach (var body in new object[] { new { }, new { refreshToken = "" }, new { refreshToken = new string('x', 5000) } })
                Assert.Equal(HttpStatusCode.BadRequest, (await anonymous.PostAsJsonAsync(url, body)).StatusCode);
            // An unknown token is refused, still not an error.
            Assert.Contains((await anonymous.PostAsJsonAsync(url, new { refreshToken = "not-a-real-token" })).StatusCode,
                new[] { HttpStatusCode.Unauthorized, HttpStatusCode.NoContent, HttpStatusCode.OK });
        }
    }
}
