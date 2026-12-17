using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace HealthMarket.IntegrationTests;

/// <summary>People choose how they are reached: push on or off, and whether texts are for everything, only what matters, or nothing (sign-in codes always go).</summary>
[Collection(nameof(ApiCollection))]
public sealed class NotificationSettingsTests(ApiFactory api)
{
    private const string Admin = "+2348000000001";
    private void RequireDatabase() => Assert.SkipUnless(api.Available, "PostgreSQL with PostGIS not reachable (set HM_TEST_PG).");

    private async Task<Guid> ApplyAsync(HttpClient c, string phone, string n)
    {
        var r = await c.PostAsJsonAsync("/api/v1/partner/pharmacies", new
        {
            name = $"Notify Care {n}", cacNumber = $"RC96100{n}", pcnPremisesLicence = $"PCN-NS-{n}", superintendentName = "Pharm. Ada Obi",
            superintendentPcnNo = $"PCN-NP-{n}", phone, addressLine = "Plot 3, Kubwa", area = "Kubwa", lat = 9.15, lng = 7.33, isOpen24h = false
        });
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        return Guid.Parse((await r.Content.ReadFromJsonAsync<string>())!);
    }

    [Fact]
    public async Task Defaults_can_be_changed_and_bad_choices_are_refused()
    {
        RequireDatabase();
        var me = await api.SignInAsync("+2348031130001");
        var s = await me.GetFromJsonAsync<JsonElement>("/api/v1/me/notification-settings");
        Assert.True(s.GetProperty("push").GetBoolean());
        Assert.Equal("all", s.GetProperty("sms").GetString());

        Assert.Equal(HttpStatusCode.OK, (await me.PutAsJsonAsync("/api/v1/me/notification-settings", new { push = false, sms = "important" })).StatusCode);
        s = await me.GetFromJsonAsync<JsonElement>("/api/v1/me/notification-settings");
        Assert.False(s.GetProperty("push").GetBoolean());
        Assert.Equal("important", s.GetProperty("sms").GetString());

        Assert.Equal(HttpStatusCode.BadRequest, (await me.PutAsJsonAsync("/api/v1/me/notification-settings", new { push = true, sms = "sometimes" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.CreateClient().GetAsync("/api/v1/me/notification-settings")).StatusCode);

        // It is part of their data export, and goes when they delete their account.
        Assert.Contains("important", await me.GetStringAsync("/api/v1/me/data-export"));
    }

    [Fact]
    public async Task Texts_follow_the_choice_and_an_important_message_still_reaches_someone_who_chose_important_only()
    {
        RequireDatabase();
        var admin = await api.SignInAsync(Admin);

        // "off": an application decision is not texted
        var offPhone = "+2348031130002";
        var off = await api.SignInAsync(offPhone);
        await off.PutAsJsonAsync("/api/v1/me/notification-settings", new { push = false, sms = "off" });
        var offId = await ApplyAsync(off, offPhone, "01");
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync($"/api/v1/admin/pharmacies/{offId}/reject", new { reason = "Licence not on the register." })).StatusCode);
        await api.DrainOutboxAsync();
        Assert.DoesNotContain(api.Sms.Sent, m => m.Phone == offPhone && m.Text.Contains("pharmacy"));

        // "important": it is
        var impPhone = "+2348031130003";
        var imp = await api.SignInAsync(impPhone);
        await imp.PutAsJsonAsync("/api/v1/me/notification-settings", new { push = false, sms = "important" });
        var impId = await ApplyAsync(imp, impPhone, "02");
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync($"/api/v1/admin/pharmacies/{impId}/reject", new { reason = "Licence not on the register." })).StatusCode);
        await api.DrainOutboxAsync();
        Assert.Contains(api.Sms.Sent, m => m.Phone == impPhone && m.Text.Contains("pharmacy"));
    }
}
