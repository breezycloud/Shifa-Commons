using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HealthMarket.BuildingBlocks.Integrations;
using HealthMarket.Contracts;
using HealthMarket.Modules.Assistant;
using HealthMarket.Modules.Notifications;
using Microsoft.Extensions.DependencyInjection;

namespace HealthMarket.IntegrationTests;

public sealed class RecordingHttpStub : HttpMessageHandler
{
    public sealed record CapturedCall(HttpMethod Method, Uri Uri, string Body, string? Signature, string? Authorization);

    private readonly Queue<Func<HttpRequestMessage, HttpResponseMessage>> _responses = new();
    public Dictionary<string, (HttpStatusCode Status, string Body)> Routes { get; } = new();
    public List<CapturedCall> Calls { get; } = [];

    public void EnqueueJson(HttpStatusCode status, object payload) =>
        _responses.Enqueue(_ => new HttpResponseMessage(status)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        });

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
        var sig = request.Headers.TryGetValues("X-Shifa-Signature", out var s) ? s.FirstOrDefault() : null;
        var auth = request.Headers.Authorization?.ToString();
        Calls.Add(new CapturedCall(request.Method, request.RequestUri!, body, sig, auth));

        if (_responses.TryDequeue(out var next))
            return next(request);

        var key = $"{request.Method.Method} {request.RequestUri!.AbsolutePath}";
        var (status, resBody) = Routes.TryGetValue(key, out var hit) ? hit : (HttpStatusCode.OK, "{}");
        return new HttpResponseMessage(status) { Content = new StringContent(resBody, Encoding.UTF8, "application/json") };
    }
}

public sealed class CommonsFactory : ApiFactory
{
    public RecordingHttpStub Probe { get; } = new();
    public RecordingHttpStub SmsWebhook { get; } = new();
    public RecordingHttpStub OpenAi { get; } = new();

    protected override IReadOnlyDictionary<string, string> ExtraSettings => new Dictionary<string, string>
    {
        ["Deployment:Mode"] = "commons",
        ["Deployment:Name"] = "Shifa Commons",
        ["Deployment:RegionName"] = "Abuja, FCT",
        ["Deployment:DemoMode"] = "true",
        ["Payments:Gateway"] = "program",
        ["Orders:ServiceFeeBps"] = "0",
        ["Orders:ServiceFeeCapKobo"] = "0",
        ["Assistant:Provider"] = "extractive",
        ["Consultations:VideoEnabled"] = "true",
        ["Consultations:VideoProvider"] = "builtin",
        ["Notifications:SmsProvider"] = "webhook",
    };

    protected override void ConfigureExtraServices(IServiceCollection services)
    {
        services.AddHttpClient(IntegrationAdmin.ProbeClient).ConfigurePrimaryHttpMessageHandler(() => Probe);
        services.AddHttpClient(WebhookSmsSender.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => SmsWebhook);
        services.AddHttpClient(OpenAiCompatibleAssistantEngine.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => OpenAi);
    }
}

public sealed class CommonsModeTests(CommonsFactory api) : IClassFixture<CommonsFactory>
{
    private const string Admin = "+2348000000001";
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

    private async Task<Guid> ApprovedDoctorAsync(string phone, string folio, long feeKobo)
    {
        var applicant = await api.SignInAsync(phone);
        var doctorId = (await Json(await applicant.PostAsJsonAsync("/api/v1/partner/doctors", new
        {
            fullName = "Dr Commons " + folio,
            specialty = "Community Medicine",
            mdcnFolio = folio,
            facility = "Primary Health Clinic",
            languages = new[] { "en", "ha" },
            feeKobo,
            bio = (string?)null
        }), HttpStatusCode.Created)).GetProperty("id").GetGuid();

        var admin = await api.SignInAsync(Admin);
        await Json(await admin.PostAsJsonAsync($"/api/v1/admin/doctors/{doctorId}/approve",
            new { mdcnVerified = true, gatewaySubaccount = (string?)null }), HttpStatusCode.NoContent);
        var doctor = await api.RefreshAsync(phone);
        var week = Enumerable.Range(0, 7).Select(d => new { weekday = (short)d, startTime = "00:00:00", endTime = "23:30:00", slotMinutes = (short)30 });
        await Json(await doctor.PutAsJsonAsync($"/api/v1/partner/doctors/{doctorId}/availability", week), HttpStatusCode.NoContent);
        return doctorId;
    }

    private static string Tomorrow() => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, Wat).DateTime).AddDays(1).ToString("yyyy-MM-dd");

    [Fact]
    public async Task Public_config_exposes_commons_deployment_metadata_anonymously()
    {
        RequireDatabase();
        var res = await api.CreateClient().GetAsync("/api/v1/config/public");
        var cfg = await Json(res, HttpStatusCode.OK);
        Assert.Equal("Shifa Commons", cfg.GetProperty("name").GetString());
        Assert.Equal("commons", cfg.GetProperty("mode").GetString());
        Assert.True(cfg.GetProperty("commonsMode").GetBoolean());
        Assert.True(cfg.GetProperty("vouchersEnabled").GetBoolean());
        Assert.True(cfg.GetProperty("demoMode").GetBoolean());
        Assert.Equal("NGN", cfg.GetProperty("currencyCode").GetString());
        Assert.Contains("112", cfg.GetProperty("emergencyNumbers").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public async Task Program_gateway_charges_zero_commission_supports_free_care_vouchers_and_reverses_on_cancel()
    {
        RequireDatabase();
        var doctorId = await ApprovedDoctorAsync("+2348035550001", "MDCN-C-0001", 500_000);
        var freeDocId = await ApprovedDoctorAsync("+2348035550002", "MDCN-C-0002", 0);
        var admin = await api.SignInAsync(Admin);
        var p1 = await api.SignInAsync("+2348035550011");
        var p2 = await api.SignInAsync("+2348035550012");

        // Create a single-use 100% public-health subsidy voucher.
        await Json(await admin.PostAsJsonAsync("/api/v1/admin/vouchers", new
        {
            code = "MATERNAL100",
            programName = "Abuja Maternal Health Fund",
            discountKind = "full",
            value = 0,
            maxUses = 1
        }), HttpStatusCode.Created);

        var quote = await Json(await p1.GetAsync("/api/v1/vouchers/validate?code=maternal100&amountKobo=500000"), HttpStatusCode.OK);
        Assert.Equal(500_000L, quote.GetProperty("subsidyKobo").GetInt64());
        Assert.Equal(0L, quote.GetProperty("dueKobo").GetInt64());

        // 1. Paid consult without voucher settles via program gateway with 0 commission (vendor gets full 500,000 kobo).
        var slots1 = await Json(await api.CreateClient().GetAsync($"/api/v1/doctors/{doctorId}/slots?date={Tomorrow()}"), HttpStatusCode.OK);
        var b1 = (await Json(await p1.PostAsJsonAsync("/api/v1/consults",
            new { doctorId, startsAt = slots1[0].GetProperty("startsAt").GetDateTimeOffset(), mode = "video", reason = "Antenatal follow-up" }),
            HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var pay1 = await Json(await p1.SendAsync(Post($"/api/v1/consults/{b1}/pay", new { saveCard = false }, "prog-pay-1")), HttpStatusCode.OK);
        Assert.Equal("succeeded", pay1.GetProperty("status").GetString());
        Assert.Equal("program://confirmed", pay1.GetProperty("authorizationUrl").GetString());
        Assert.Equal(500_000L, pay1.GetProperty("amountKobo").GetInt64());
        await api.DrainOutboxAsync();

        var commissionRows = await api.ScalarAsync<int>("SELECT count(*)::int FROM payments.ledger_entry WHERE account = 'platform:commission'");
        Assert.Equal(0, commissionRows);

        // 2. 100%-subsidized voucher booking: 0 kobo due, program:subsidy debited, vendor credited, 2nd use blocked, cancel reverses cleanly.
        var b2 = (await Json(await p1.PostAsJsonAsync("/api/v1/consults",
            new { doctorId, startsAt = slots1[1].GetProperty("startsAt").GetDateTimeOffset(), mode = "chat", reason = "Malaria check" }),
            HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var pay2 = await Json(await p1.SendAsync(Post($"/api/v1/consults/{b2}/pay", new { saveCard = false, voucherCode = "maternal100" }, "prog-pay-2")), HttpStatusCode.OK);
        Assert.Equal("succeeded", pay2.GetProperty("status").GetString());
        Assert.Equal(0L, pay2.GetProperty("amountKobo").GetInt64());
        Assert.Equal(500_000L, pay2.GetProperty("subsidyKobo").GetInt64());
        await api.DrainOutboxAsync();

        Assert.Equal(500_000L, await api.ScalarAsync<long>(
            "SELECT coalesce(sum(CASE WHEN direction='D' THEN amount_kobo ELSE -amount_kobo END), 0)::bigint FROM payments.ledger_entry WHERE account = 'program:subsidy'"));

        var b3 = (await Json(await p2.PostAsJsonAsync("/api/v1/consults",
            new { doctorId, startsAt = slots1[2].GetProperty("startsAt").GetDateTimeOffset(), mode = "chat", reason = "Headache" }),
            HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var exhausted = await Json(await p2.SendAsync(Post($"/api/v1/consults/{b3}/pay", new { saveCard = false, voucherCode = "MATERNAL100" }, "prog-pay-3")),
            HttpStatusCode.UnprocessableEntity);
        Assert.Equal("voucher_exhausted", exhausted.GetProperty("code").GetString());

        await Json(await p1.PostAsJsonAsync($"/api/v1/consults/{b2}/cancel", new { reason = "Rescheduling" }), HttpStatusCode.OK);
        await api.DrainOutboxAsync();
        Assert.Equal(0L, await api.ScalarAsync<long>(
            "SELECT coalesce(sum(CASE WHEN direction='D' THEN amount_kobo ELSE -amount_kobo END), 0)::bigint FROM payments.ledger_entry WHERE account = 'program:subsidy'"));
        Assert.Equal("refunded", await api.ScalarAsync<string>(
            "SELECT status FROM payments.payment WHERE payable_kind = 'consult' AND payable_id = @b2", new { b2 }));

        // 3. Free 0-kobo community care consultation succeeds and confirms without voucher.
        var freeSlots = await Json(await api.CreateClient().GetAsync($"/api/v1/doctors/{freeDocId}/slots?date={Tomorrow()}"), HttpStatusCode.OK);
        var bFree = (await Json(await p2.PostAsJsonAsync("/api/v1/consults",
            new { doctorId = freeDocId, startsAt = freeSlots[0].GetProperty("startsAt").GetDateTimeOffset(), mode = "chat", reason = "Free screening" }),
            HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var payFree = await Json(await p2.SendAsync(Post($"/api/v1/consults/{bFree}/pay", new { saveCard = false }, "prog-pay-free")), HttpStatusCode.OK);
        Assert.Equal("succeeded", payFree.GetProperty("status").GetString());
        Assert.Equal(0L, payFree.GetProperty("amountKobo").GetInt64());
        await api.DrainOutboxAsync();
        var freeConsult = await Json(await p2.GetAsync($"/api/v1/consults/{bFree}"), HttpStatusCode.OK);
        Assert.Equal("confirmed", freeConsult.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Webhook_sms_sender_posts_signed_hmac_payload_to_sovereign_bridge()
    {
        RequireDatabase();
        api.Probe.Routes["HEAD /relay"] = (HttpStatusCode.OK, "");
        api.SmsWebhook.Calls.Clear();
        api.SmsWebhook.Routes["POST /relay"] = (HttpStatusCode.Accepted, """{"ok":true}""");

        var admin = await api.SignInAsync(Admin);
        const string secret = "commons-hmac-secret-1234";
        await Json(await admin.PutAsJsonAsync("/api/v1/admin/integrations/sms_webhook", new
        {
            values = new { webhookUrl = "https://sms.commons.invalid/relay", signingSecret = secret }
        }), HttpStatusCode.OK);

        var sender = api.Services.GetRequiredService<WebhookSmsSender>();
        await sender.SendAsync("+2348039990001", "Your Shifa Commons code is 123456.", CancellationToken.None);

        var call = Assert.Single(api.SmsWebhook.Calls);
        Assert.Equal(HttpMethod.Post, call.Method);
        using var payload = JsonDocument.Parse(call.Body);
        Assert.Equal("+2348039990001", payload.RootElement.GetProperty("to").GetString());
        Assert.Contains("123456", payload.RootElement.GetProperty("message").GetString());

        var expectedMac = "sha256=" + Convert.ToHexString(HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(call.Body))).ToLowerInvariant();
        Assert.Equal(expectedMac, call.Signature);
    }

    [Fact]
    public async Task Sovereign_assistant_supports_clinical_reviewer_multilingual_red_flags_extractive_rag_and_llm_guardrail()
    {
        RequireDatabase();
        await api.ExecAsync("DELETE FROM platform.integration_setting WHERE integration IN ('assistant','openai_compatible')");
        await api.Services.GetRequiredService<IntegrationSettings>().RefreshAsync(CancellationToken.None);

        // Grant clinical_reviewer role to a separate user via Admin API.
        var reviewerPhone = "+2348036660001";
        _ = await api.SignInAsync(reviewerPhone);
        var reviewerUserId = await api.ScalarAsync<Guid>("SELECT id FROM identity.app_user WHERE phone_e164 = @reviewerPhone", new { reviewerPhone });
        var admin = await api.SignInAsync(Admin);
        await Json(await admin.PostAsJsonAsync($"/api/v1/admin/users/{reviewerUserId}/roles", new { role = "clinical_reviewer" }), HttpStatusCode.NoContent);
        var reviewer = await api.RefreshAsync(reviewerPhone);

        var redFlagsCatalog = await Json(await reviewer.GetAsync("/api/v1/admin/assistant/red-flags"), HttpStatusCode.OK);
        Assert.True(redFlagsCatalog.GetProperty("ruleCount").GetInt32() >= 45);
        Assert.Contains("ha", redFlagsCatalog.GetProperty("languages").EnumerateArray().Select(l => l.GetString()));

        // Clinical reviewer adds & approves a cholera/ORS guide.
        var docId = (await Json(await reviewer.PostAsJsonAsync("/api/v1/admin/assistant/documents", new
        {
            title = "Oral Rehydration Therapy (ORS)",
            source = "FMOH Primary Health Care Standing Orders",
            locale = "en-NG",
            content = "# Preparing ORS\nDissolve one standard WHO low-osmolarity ORS sachet cleanly in 1 litre of safe drinking water. Give small frequent sips after each loose stool."
        }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await Json(await reviewer.SendAsync(Post($"/api/v1/admin/assistant/documents/{docId}/approve", null)), HttpStatusCode.NoContent);

        var patient = await api.SignInAsync("+2348036660002");
        var convoId = (await Json(await patient.SendAsync(Post("/api/v1/assistant/conversations", null)), HttpStatusCode.Created)).GetProperty("id").GetGuid();

        // 1. Extractive (zero-LLM) reply cites approved KB guide.
        var extReply = await Json(await patient.PostAsJsonAsync($"/api/v1/assistant/conversations/{convoId}/messages",
            new { text = "How do I prepare ORS sachet in water for diarrhoea?" }), HttpStatusCode.OK);
        Assert.Equal("answer", extReply.GetProperty("kind").GetString());
        Assert.Contains("no generative AI used", extReply.GetProperty("text").GetString(), StringComparison.OrdinalIgnoreCase);
        Assert.NotEmpty(extReply.GetProperty("citations").EnumerateArray());
        var extMsgId = extReply.GetProperty("messageId").GetInt64();
        await Json(await patient.PostAsJsonAsync($"/api/v1/assistant/messages/{extMsgId}/feedback",
            new { helpful = false, comment = "Need Hausa version" }), HttpStatusCode.NoContent);

        // 2. Multilingual red-flag bypasses AI completely (Yoruba paediatric danger sign: child with convulsion/giri).
        var yoEmergency = await Json(await patient.PostAsJsonAsync($"/api/v1/assistant/conversations/{convoId}/messages",
            new { text = "Ọmọ mi ń gbọn pẹ̀lú giri", language = "yo" }), HttpStatusCode.OK);
        Assert.Equal("emergency", yoEmergency.GetProperty("kind").GetString());
        Assert.Equal("child_fever", yoEmergency.GetProperty("emergency").GetProperty("category").GetString());

        // 3. Switch live to openai_compatible and verify both cited completion and SafetyOutputGuard block.
        api.Probe.Routes["GET /v1/models"] = (HttpStatusCode.OK, """{"data":[{"id":"llama3.2:3b"}]}""");
        await Json(await admin.PutAsJsonAsync("/api/v1/admin/integrations/openai_compatible", new
        {
            values = new { baseUrl = "http://ollama:11434/v1", model = "llama3.2:3b", allowInsecureLocal = "true" }
        }), HttpStatusCode.OK);
        await Json(await admin.PutAsJsonAsync("/api/v1/admin/integrations/assistant", new
        {
            values = new { provider = "openai_compatible" }
        }), HttpStatusCode.OK);

        api.OpenAi.EnqueueJson(HttpStatusCode.OK, new
        {
            model = "llama3.2:3b",
            choices = new[] { new { message = new { content = JsonSerializer.Serialize(new { answer = "Mix one ORS sachet into one litre of clean drinking water and offer frequent small sips [1].", citations = new[] { 1 }, escalate = false }) } } },
            usage = new { prompt_tokens = 120, completion_tokens = 25 }
        });
        var llmOk = await Json(await patient.PostAsJsonAsync($"/api/v1/assistant/conversations/{convoId}/messages",
            new { text = "Can you explain ORS mixing instructions?" }), HttpStatusCode.OK);
        Assert.Equal("answer", llmOk.GetProperty("kind").GetString());
        Assert.Contains("one litre of clean drinking water", llmOk.GetProperty("text").GetString());
        Assert.Single(llmOk.GetProperty("citations").EnumerateArray());

        // Unsafe prescribing LLM output is intercepted by SafetyOutputGuard and flagged in review queue.
        api.OpenAi.EnqueueJson(HttpStatusCode.OK, new
        {
            model = "llama3.2:3b",
            choices = new[] { new { message = new { content = JsonSerializer.Serialize(new { answer = "I hereby prescribe amoxicillin 500mg twice daily for you.", citations = new[] { 1 }, escalate = false }) } } },
            usage = new { prompt_tokens = 120, completion_tokens = 20 }
        });
        var llmBlocked = await Json(await patient.PostAsJsonAsync($"/api/v1/assistant/conversations/{convoId}/messages",
            new { text = "Should I start antibiotics for watery stool?" }), HttpStatusCode.OK);
        Assert.Equal(SafetyOutputGuard.DefaultSafeFallback, llmBlocked.GetProperty("text").GetString());
        Assert.Empty(llmBlocked.GetProperty("citations").EnumerateArray());

        var review = await Json(await reviewer.GetAsync("/api/v1/admin/assistant/review"), HttpStatusCode.OK);
        var items = review.EnumerateArray().ToList();
        Assert.Contains(items, i => i.GetProperty("redFlag").GetString() == "child_fever");
        Assert.Contains(items, i => i.GetProperty("helpful").ValueKind == JsonValueKind.False);
        Assert.Contains(items, i => i.GetProperty("guardrailTriggered").GetBoolean() && i.GetProperty("engineProvider").GetString() == "openai_compatible");
    }
}
