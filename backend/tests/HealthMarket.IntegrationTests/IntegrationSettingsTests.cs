using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HealthMarket.BuildingBlocks.Integrations;
using HealthMarket.Contracts;
using HealthMarket.Modules.Notifications;
using Microsoft.Extensions.DependencyInjection;

namespace HealthMarket.IntegrationTests;

/// <summary>An API where the Claude key is in the server's settings (the fallback), and Termii and Daily have nothing yet.</summary>
public sealed class IntegrationsFactory : ApiFactory
{
    public RoutedStub Probe { get; } = new();
    public RoutedStub Termii { get; } = new();
    public RoutedStub Daily { get; } = new();

    protected override IReadOnlyDictionary<string, string> ExtraSettings => new Dictionary<string, string>
    {
        ["Assistant:AnthropicApiKey"] = "sk-ant-from-the-server-0001",
        ["Assistant:Provider"] = "claude",
    };

    protected override void ConfigureExtraServices(IServiceCollection services)
    {
        services.AddHttpClient(IntegrationAdmin.ProbeClient).ConfigurePrimaryHttpMessageHandler(() => Probe);
        services.AddHttpClient("termii").ConfigurePrimaryHttpMessageHandler(() => Termii);
        services.AddHttpClient("daily").ConfigurePrimaryHttpMessageHandler(() => Daily);
    }
}

/// <summary>The platform admin sets up Termii (texts), Daily (video) and Claude (assistant) in the console: encrypted, checked first, used at once.</summary>
public sealed class IntegrationSettingsTests(IntegrationsFactory api) : IClassFixture<IntegrationsFactory>
{
    private const string Admin = "+2348000000001";
    private const string TermiiKey = "TLabcdefghijklmnop1234";
    private const string DailyKey = "daily-secret-key-abcdef5678";
    private const string ClaudeKey = "sk-ant-from-the-console-9999";

    private void RequireDatabase() => Assert.SkipUnless(api.Available, "PostgreSQL with PostGIS not reachable (set HM_TEST_PG).");

    private static Task<HttpResponseMessage> Save(HttpClient admin, string id, object values) => admin.PutAsJsonAsync($"/api/v1/admin/integrations/{id}", new { values });

    private static JsonElement Item(JsonElement list, string id) => list.EnumerateArray().Single(i => i.GetProperty("id").GetString() == id);

    private static JsonElement Field(JsonElement item, string name) => item.GetProperty("fields").EnumerateArray().Single(f => f.GetProperty("name").GetString() == name);

    private async Task ResetAsync()
    {
        await api.ExecAsync("DELETE FROM platform.integration_setting");
        await api.Services.GetRequiredService<IntegrationSettings>().RefreshAsync(CancellationToken.None);
        foreach (var stub in new[] { api.Probe, api.Termii, api.Daily }) { stub.Routes.Clear(); stub.Calls.Clear(); stub.Auth.Clear(); }
    }

    private static object TermiiValues(string key = TermiiKey) => new { apiKey = key, senderId = "KoraNG", baseUrl = "https://api.ng.termii.com", channel = "dnd" };

    [Fact]
    public async Task Only_the_platform_admin_sees_and_changes_integrations_and_secrets_are_never_returned()
    {
        RequireDatabase();
        await ResetAsync();
        var customer = await api.SignInAsync("+2348031180001");
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync("/api/v1/admin/integrations")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Save(customer, "termii", TermiiValues())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.DeleteAsync("/api/v1/admin/integrations/termii")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.CreateClient().GetAsync("/api/v1/admin/integrations")).StatusCode);

        var admin = await api.SignInAsync(Admin);
        var text = await admin.GetStringAsync("/api/v1/admin/integrations");
        var list = JsonDocument.Parse(text).RootElement;
        Assert.Equal(["termii", "sms_webhook", "video", "daily", "assistant", "openai_compatible", "anthropic"],
            list.EnumerateArray().Select(i => i.GetProperty("id").GetString()));
        Assert.False(Item(list, "termii").GetProperty("configured").GetBoolean());
        Assert.False(Item(list, "daily").GetProperty("configured").GetBoolean());
        var claude = Item(list, "anthropic");
        Assert.True(claude.GetProperty("configured").GetBoolean());                                      // from the server's settings
        Assert.Equal("server", Field(claude, "apiKey").GetProperty("source").GetString());
        Assert.Equal("…0001", Field(claude, "apiKey").GetProperty("hint").GetString());
        Assert.DoesNotContain("sk-ant-from-the-server", text);                                           // never the key
    }

    [Fact]
    public async Task Values_are_checked_for_shape_and_completeness_before_anything_is_sent()
    {
        RequireDatabase();
        await ResetAsync();
        var admin = await api.SignInAsync(Admin);
        Assert.Equal(HttpStatusCode.NotFound, (await Save(admin, "stripe", new { apiKey = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Save(admin, "termii", new { })).StatusCode);                                          // nothing to save
        Assert.Equal(HttpStatusCode.BadRequest, (await Save(admin, "termii", new { apiKey = TermiiKey })).StatusCode);                       // sender and base address missing
        Assert.Equal(HttpStatusCode.BadRequest, (await Save(admin, "termii", new { apiKey = TermiiKey, senderId = "K", baseUrl = "https://x.ng" })).StatusCode);   // sender too short
        Assert.Equal(HttpStatusCode.BadRequest, (await Save(admin, "termii", new { apiKey = TermiiKey, senderId = "KoraNG", baseUrl = "http://x.ng" })).StatusCode); // not https
        Assert.Equal(HttpStatusCode.BadRequest, (await Save(admin, "termii", new { apiKey = TermiiKey, senderId = "KoraNG", baseUrl = "https://x.ng", channel = "whatsapp" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Save(admin, "termii", new { nonsense = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Save(admin, "anthropic", new { apiKey = "not-an-anthropic-key" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Save(admin, "anthropic", new { apiKey = ClaudeKey, model = "gpt-5" })).StatusCode);
        Assert.Empty(api.Probe.Calls);                                                                    // none of these reached a provider
        Assert.Equal(0, await api.ScalarAsync<int>("SELECT count(*)::int FROM platform.integration_setting"));
    }

    [Fact]
    public async Task A_key_the_service_rejects_is_not_saved()
    {
        RequireDatabase();
        await ResetAsync();
        var admin = await api.SignInAsync(Admin);
        api.Probe.Routes["GET /api/get-balance"] = (HttpStatusCode.Unauthorized, """{"message":"Invalid API key"}""");
        var res = await Save(admin, "termii", TermiiValues());
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Contains("did not accept this API key", await res.Content.ReadAsStringAsync());
        Assert.Equal(0, await api.ScalarAsync<int>("SELECT count(*)::int FROM platform.integration_setting"));
    }

    [Fact]
    public async Task Termii_is_saved_encrypted_shown_by_its_last_four_characters_and_used_for_the_very_next_text()
    {
        RequireDatabase();
        await ResetAsync();
        var admin = await api.SignInAsync(Admin);
        var settings = api.Services.GetRequiredService<IIntegrationSettings>();
        var termii = api.Services.GetRequiredService<TermiiSmsSender>();
        Assert.False(settings.IsConfigured("termii"));

        api.Probe.Routes["GET /api/get-balance"] = (HttpStatusCode.OK, """{"balance":1250,"currency":"NGN","user":"Kora"}""");
        var saved = await Save(admin, "termii", TermiiValues());
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var body = await saved.Content.ReadAsStringAsync();
        Assert.DoesNotContain(TermiiKey, body);
        Assert.Contains("Credit left: NGN 1250", body);
        var state = JsonDocument.Parse(body).RootElement.GetProperty("state");
        Assert.True(state.GetProperty("configured").GetBoolean());
        Assert.Equal("…1234", Field(state, "apiKey").GetProperty("hint").GetString());
        Assert.Equal("KoraNG", Field(state, "senderId").GetProperty("value").GetString());               // not secret: shown
        Assert.Equal("database", Field(state, "apiKey").GetProperty("source").GetString());
        Assert.Contains("api_key=" + TermiiKey, api.Probe.Calls.Single().PathAndQuery);                  // the new key was what Termii was asked about

        Assert.DoesNotContain("abcdefghijklmnop", await api.ScalarAsync<string>("SELECT string_agg(encode(value_enc, 'escape'), ' ') FROM platform.integration_setting"));
        Assert.DoesNotContain(TermiiKey, await api.ScalarAsync<string>("SELECT coalesce(string_agg(after::text, ' '), '') FROM platform.audit_log WHERE action = 'integration.saved'"));
        Assert.True(await api.ScalarAsync<int>("SELECT count(*)::int FROM platform.audit_log WHERE action = 'integration.saved'") >= 1);

        // The next text goes through Termii with the saved settings.
        api.Termii.Routes["POST /api/sms/send"] = (HttpStatusCode.OK, """{"code":"ok","message_id":"1"}""");
        await termii.SendAsync("+2348031234567", "Your Kora code is 123456", CancellationToken.None);
        var sent = JsonDocument.Parse(api.Termii.Calls.Single().Body).RootElement;
        Assert.Equal("2348031234567", sent.GetProperty("to").GetString());
        Assert.Equal("KoraNG", sent.GetProperty("from").GetString());
        Assert.Equal(TermiiKey, sent.GetProperty("api_key").GetString());
        Assert.Equal("dnd", sent.GetProperty("channel").GetString());

        // Replacing just the key keeps the sender and address.
        api.Probe.Calls.Clear();
        Assert.Equal(HttpStatusCode.OK, (await Save(admin, "termii", new { apiKey = "TLzzzzzzzzzzzzzzzzzz9876" })).StatusCode);
        Assert.Equal("KoraNG", settings.Get("termii", "senderId"));
        Assert.Equal("TLzzzzzzzzzzzzzzzzzz9876", settings.Get("termii", "apiKey"));

        // And the check button asks Termii again with what is in force.
        var check = await (await admin.PostAsync("/api/v1/admin/integrations/termii/check", null)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(check.GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task The_configured_sender_uses_the_log_until_termii_is_set_up_then_termii_then_the_log_again()
    {
        RequireDatabase();
        await ResetAsync();
        var admin = await api.SignInAsync(Admin);
        var sender = ActivatorUtilities.CreateInstance<ConfiguredSmsSender>(api.Services,
            api.Services.GetRequiredService<TermiiSmsSender>(), api.Services.GetRequiredService<LoggingSmsSender>());
        api.Termii.Routes["POST /api/sms/send"] = (HttpStatusCode.OK, """{"code":"ok"}""");

        await sender.SendAsync("+2348031234567", "hello", CancellationToken.None);
        Assert.Empty(api.Termii.Calls);                                                                   // a development server with no Termii: the log

        api.Probe.Routes["GET /api/get-balance"] = (HttpStatusCode.OK, """{"balance":10,"currency":"NGN"}""");
        Assert.Equal(HttpStatusCode.OK, (await Save(admin, "termii", TermiiValues())).StatusCode);
        await sender.SendAsync("+2348031234567", "hello", CancellationToken.None);
        Assert.Single(api.Termii.Calls);                                                                  // now it goes out for real

        Assert.Equal(HttpStatusCode.OK, (await admin.DeleteAsync("/api/v1/admin/integrations/termii")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync("/api/v1/admin/integrations/termii")).StatusCode);   // nothing left to remove
        await sender.SendAsync("+2348031234567", "hello", CancellationToken.None);
        Assert.Single(api.Termii.Calls);                                                                  // back to the log
    }

    [Fact]
    public async Task Video_appears_for_patients_once_the_daily_key_is_set_and_goes_when_it_is_removed()
    {
        RequireDatabase();
        await ResetAsync();
        var admin = await api.SignInAsync(Admin);

        async Task<string[]> Modes() => (await api.CreateClient().GetFromJsonAsync<JsonElement[]>("/api/v1/doctors"))![0].GetProperty("modes").EnumerateArray().Select(m => m.GetString()!).ToArray();
        Assert.DoesNotContain("video", await Modes());

        api.Probe.Routes["GET /v1/rooms"] = (HttpStatusCode.OK, """{"total_count":0,"data":[]}""");
        var saved = await Save(admin, "daily", new { apiKey = DailyKey });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Contains("video", await Modes());
        Assert.Equal($"Bearer {DailyKey}", api.Probe.Auth.Single());

        // Rooms are created with the saved key.
        api.Daily.Routes["POST /v1/rooms"] = (HttpStatusCode.OK, """{"name":"consult-1","url":"https://kora.daily.co/consult-1"}""");
        using (var scope = api.Services.CreateAsyncScope())
        {
            var daily = scope.ServiceProvider.GetRequiredService<HealthMarket.Modules.Consultations.DailyVideo>();
            var room = await daily.EnsureRoomAsync("consult-1", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddHours(1), CancellationToken.None);
            Assert.Equal("https://kora.daily.co/consult-1", room.Url);
        }
        Assert.Equal($"Bearer {DailyKey}", api.Daily.Auth.Last());

        Assert.Equal(HttpStatusCode.OK, (await admin.DeleteAsync("/api/v1/admin/integrations/daily")).StatusCode);
        Assert.DoesNotContain("video", await Modes());
    }

    [Fact]
    public async Task A_key_saved_in_the_console_wins_over_the_servers_and_removing_it_goes_back_to_the_servers()
    {
        RequireDatabase();
        await ResetAsync();
        var admin = await api.SignInAsync(Admin);
        var settings = api.Services.GetRequiredService<IIntegrationSettings>();
        Assert.Equal("sk-ant-from-the-server-0001", settings.Get("anthropic", "apiKey"));
        Assert.Equal("claude-opus-5-5", settings.Get("anthropic", "model"));                              // the default, until changed

        api.Probe.Routes["GET /v1/models"] = (HttpStatusCode.OK, """{"data":[]}""");
        var saved = await Save(admin, "anthropic", new { apiKey = ClaudeKey, model = "claude-sonnet-5-5" });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal(ClaudeKey, settings.Get("anthropic", "apiKey"));
        Assert.Equal("claude-sonnet-5-5", settings.Get("anthropic", "model"));
        var state = JsonDocument.Parse(await saved.Content.ReadAsStringAsync()).RootElement.GetProperty("state");
        Assert.Equal("database", Field(state, "apiKey").GetProperty("source").GetString());
        Assert.Equal("…9999", Field(state, "apiKey").GetProperty("hint").GetString());

        Assert.Equal(HttpStatusCode.OK, (await admin.DeleteAsync("/api/v1/admin/integrations/anthropic")).StatusCode);
        Assert.Equal("sk-ant-from-the-server-0001", settings.Get("anthropic", "apiKey"));
        Assert.True(settings.IsConfigured("anthropic"));
    }

    [Fact]
    public async Task OpenAi_compatible_and_sms_webhook_enforce_https_unless_local_docker_is_opted_in()
    {
        RequireDatabase();
        await ResetAsync();
        var admin = await api.SignInAsync(Admin);

        Assert.Equal(HttpStatusCode.BadRequest, (await Save(admin, "openai_compatible",
            new { baseUrl = "http://public-llm.example.com/v1", model = "llama3.2:3b" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Save(admin, "sms_webhook",
            new { webhookUrl = "http://169.254.169.254/latest", allowInsecureLocal = "true" })).StatusCode);

        api.Probe.Routes["GET /v1/models"] = (HttpStatusCode.OK, """{"data":[{"id":"llama3.2:3b"}]}""");
        var localAi = await Save(admin, "openai_compatible",
            new { baseUrl = "http://ollama:11434/v1", model = "llama3.2:3b", allowInsecureLocal = "true" });
        Assert.Equal(HttpStatusCode.OK, localAi.StatusCode);

        api.Probe.Routes["HEAD /sms"] = (HttpStatusCode.OK, "");
        var hook = await Save(admin, "sms_webhook",
            new { webhookUrl = "https://relay.example.org/sms", signingSecret = "1234567890abcdef" });
        Assert.Equal(HttpStatusCode.OK, hook.StatusCode);
    }
}
