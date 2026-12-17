using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HealthMarket.BuildingBlocks.Integrations;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

namespace HealthMarket.IntegrationTests;

/// <summary>A stand-in TURN relay on a local UDP port: asks for a password, then accepts only credentials made from its secret.</summary>
public sealed class FakeRelay : IDisposable
{
    private readonly UdpClient _udp = new(new IPEndPoint(IPAddress.Loopback, 0));
    private readonly CancellationTokenSource _stop = new();
    public string Secret { get; }
    public int Port => ((IPEndPoint)_udp.Client.LocalEndPoint!).Port;
    public int Allocations, Released;

    public FakeRelay(string secret)
    {
        Secret = secret;
        _ = Task.Run(async () =>
        {
            while (!_stop.IsCancellationRequested)
            {
                UdpReceiveResult got;
                try { got = await _udp.ReceiveAsync(_stop.Token); } catch { return; }
                var m = Stun.Parse(got.Buffer)!;
                byte[] reply;
                if (m.Integrity is null)
                    reply = Stun.Build(Stun.AllocateError, [(Stun.ErrorCodeAttr, Stun.ErrorCode(401)), (Stun.RealmAttr, "kora"u8.ToArray()), (Stun.NonceAttr, "n-1"u8.ToArray())], transactionId: m.TransactionId);
                else
                {
                    var password = Convert.ToBase64String(HMACSHA1.HashData(Encoding.UTF8.GetBytes(Secret), Encoding.UTF8.GetBytes(m.User!)));
                    var ok = Stun.IntegrityValid(got.Buffer, m, MD5.HashData(Encoding.UTF8.GetBytes($"{m.User}:kora:{password}")));
                    if (ok && m.Type == Stun.Allocate) Interlocked.Increment(ref Allocations);
                    if (ok && m.Type == Stun.Refresh) Interlocked.Increment(ref Released);
                    reply = ok ? Stun.Build(m.Type == Stun.Refresh ? Stun.RefreshOk : Stun.AllocateOk, [], transactionId: m.TransactionId)
                               : Stun.Build(Stun.AllocateError, [(Stun.ErrorCodeAttr, Stun.ErrorCode(401))], transactionId: m.TransactionId);
                }
                await _udp.SendAsync(reply, got.RemoteEndPoint);
            }
        });
    }

    public void Dispose() { _stop.Cancel(); _udp.Dispose(); }
}

/// <summary>Video consults can run on Kora's own built-in call or on Daily; the platform admin chooses in the console.</summary>
public sealed class BuiltInVideoTests(IntegrationsFactory api) : IClassFixture<IntegrationsFactory>
{
    private const string Admin = "+2348000000001";
    private const string RelaySecret = "relay-shared-secret-0123456789";

    private void RequireDatabase() => Assert.SkipUnless(api.Available, "PostgreSQL with PostGIS not reachable (set HM_TEST_PG).");

    private static Task<HttpResponseMessage> Save(HttpClient admin, string id, object values) => admin.PutAsJsonAsync($"/api/v1/admin/integrations/{id}", new { values });

    private static async Task<JsonElement> Json(HttpResponseMessage res, HttpStatusCode expected)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == expected, $"Expected {expected}, got {(int)res.StatusCode}: {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    private async Task ResetAsync()
    {
        await api.ExecAsync("DELETE FROM platform.integration_setting");
        await api.Services.GetRequiredService<IntegrationSettings>().RefreshAsync(CancellationToken.None);
        foreach (var stub in new[] { api.Probe, api.Daily }) { stub.Routes.Clear(); stub.Calls.Clear(); stub.Auth.Clear(); }
    }

    private async Task<string[]> Modes() =>
        (await api.CreateClient().GetFromJsonAsync<JsonElement[]>("/api/v1/doctors"))![0].GetProperty("modes").EnumerateArray().Select(m => m.GetString()!).ToArray();

    private async Task<(Guid DoctorId, HttpClient Doctor)> DoctorAsync(string phone, string folio)
    {
        var applicant = await api.SignInAsync(phone);
        var doctorId = (await Json(await applicant.PostAsJsonAsync("/api/v1/partner/doctors",
            new { fullName = "Dr Video " + folio, specialty = "General Practice", mdcnFolio = folio, facility = "Test Clinic", languages = new[] { "en" }, feeKobo = 500_000, bio = (string?)null }),
            HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var admin = await api.SignInAsync(Admin);
        await Json(await admin.PostAsJsonAsync($"/api/v1/admin/doctors/{doctorId}/approve", new { mdcnVerified = true, gatewaySubaccount = (string?)null }), HttpStatusCode.NoContent);
        var doctor = await api.RefreshAsync(phone);
        var week = Enumerable.Range(0, 7).Select(d => new { weekday = (short)d, startTime = "00:00:00", endTime = "23:30:00", slotMinutes = (short)30 });
        await Json(await doctor.PutAsJsonAsync($"/api/v1/partner/doctors/{doctorId}/availability", week), HttpStatusCode.NoContent);
        return (doctorId, doctor);
    }

    /// <summary>A paid consult whose call is open right now.</summary>
    private async Task<Guid> OpenConsultAsync(HttpClient patient, Guid doctorId, int slot, string mode = "video")
    {
        var tomorrow = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(1)).AddDays(1).ToString("yyyy-MM-dd");
        var slots = await Json(await api.CreateClient().GetAsync($"/api/v1/doctors/{doctorId}/slots?date={tomorrow}"), HttpStatusCode.OK);
        var id = (await Json(await patient.PostAsJsonAsync("/api/v1/consults",
            new { doctorId, startsAt = slots[slot].GetProperty("startsAt").GetDateTimeOffset(), mode, reason = "Cough" }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var payReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/consults/{id}/pay") { Content = JsonContent.Create(new { }) };
        payReq.Headers.Add("Idempotency-Key", $"video-pay-{id:N}");
        var pay = await Json(await patient.SendAsync(payReq), HttpStatusCode.OK);
        await Json(await api.CreateClient().PostAsync($"/api/v1/dev/payments/{pay.GetProperty("reference").GetString()}/succeed", null), HttpStatusCode.NoContent);
        await api.DrainOutboxAsync();
        await api.ExecAsync("UPDATE consult.booking SET starts_at = now() + make_interval(mins => @m), ends_at = now() + make_interval(mins => @m + 30) WHERE id = @id", new { id, m = slot == 0 ? 2 : -31 });
        return id;
    }

    private HubConnection Hub(HttpClient signedIn) => new HubConnectionBuilder()
        .WithUrl(new Uri(api.Server.BaseAddress, "/api/v1/hubs/consult"), o =>
        {
            o.Transports = HttpTransportType.LongPolling;   // TestServer has no WebSockets
            o.HttpMessageHandlerFactory = _ => api.Server.CreateHandler();
            o.AccessTokenProvider = () => Task.FromResult<string?>(signedIn.DefaultRequestHeaders.Authorization!.Parameter);
        })
        .Build();

    [Fact]
    public async Task The_admin_turns_on_built_in_video_and_a_consult_stays_on_the_service_it_started_on()
    {
        RequireDatabase();
        await ResetAsync();
        var admin = await api.SignInAsync(Admin);
        var (doctorId, doctor) = await DoctorAsync("+2348035550001", "MDCN-V-0001");
        var patient = await api.SignInAsync("+2348035550002");
        Assert.DoesNotContain("video", await Modes());                                            // Daily is chosen by default, and has no key

        // Choosing Daily without its key is refused; nothing is saved.
        Assert.Equal("rejected", (await Json(await Save(admin, "video", new { provider = "daily" }), HttpStatusCode.BadRequest)).GetProperty("code").GetString());
        Assert.Equal("invalid_value", (await Json(await Save(admin, "video", new { provider = "zoom" }), HttpStatusCode.BadRequest)).GetProperty("code").GetString());

        var saved = await Json(await Save(admin, "video", new { provider = "builtin" }), HttpStatusCode.OK);
        Assert.Contains("without a relay", saved.GetProperty("check").GetString());                 // said plainly
        Assert.Contains("video", await Modes());

        var id = await OpenConsultAsync(patient, doctorId, 0);
        var mine = await Json(await patient.PostAsync($"/api/v1/consults/{id}/video", null), HttpStatusCode.OK);
        Assert.Equal("builtin", mine.GetProperty("provider").GetString());
        Assert.Equal(JsonValueKind.Null, mine.GetProperty("roomUrl").ValueKind);
        var call = mine.GetProperty("call");
        Assert.Equal(("patient", 500, false), (call.GetProperty("role").GetString(), call.GetProperty("maxVideoKbps").GetInt32(), call.GetProperty("relay").GetBoolean()));
        Assert.Equal("stun:stun.l.google.com:19302", Assert.Single(call.GetProperty("iceServers").EnumerateArray()).GetProperty("urls")[0].GetString());
        Assert.Empty(api.Daily.Calls);                                                              // Daily is never asked

        // The admin moves video to Daily: this consult stays built-in for both people, a new one goes to Daily.
        api.Probe.Routes["GET /v1/rooms"] = (HttpStatusCode.OK, """{"total_count":0,"data":[]}""");
        await Json(await Save(admin, "daily", new { apiKey = "daily-secret-key-abcdef5678" }), HttpStatusCode.OK);
        Assert.Equal("Video calls run on Daily.", (await Json(await Save(admin, "video", new { provider = "daily", maxVideoKbps = "300" }), HttpStatusCode.OK)).GetProperty("check").GetString());
        var theirs = await Json(await doctor.PostAsync($"/api/v1/consults/{id}/video", null), HttpStatusCode.OK);
        Assert.Equal(("builtin", "doctor", 300), (theirs.GetProperty("provider").GetString(), theirs.GetProperty("call").GetProperty("role").GetString(), theirs.GetProperty("call").GetProperty("maxVideoKbps").GetInt32()));

        api.Daily.Routes["POST /v1/rooms"] = (HttpStatusCode.OK, """{"name":"consult-2","url":"https://kora.daily.co/consult-2"}""");
        api.Daily.Routes["POST /v1/meeting-tokens"] = (HttpStatusCode.OK, """{"token":"tok-1"}""");
        var second = await OpenConsultAsync(patient, doctorId, 3);
        var onDaily = await Json(await patient.PostAsync($"/api/v1/consults/{second}/video", null), HttpStatusCode.OK);
        Assert.Equal(("daily", "https://kora.daily.co/consult-2", "tok-1"), (onDaily.GetProperty("provider").GetString(), onDaily.GetProperty("roomUrl").GetString(), onDaily.GetProperty("token").GetString()));
        Assert.Equal(JsonValueKind.Null, onDaily.GetProperty("call").ValueKind);

        // Daily's key is removed mid-way: that consult moves to the built-in call rather than leaving the two with nothing... once built-in is chosen.
        await Json(await Save(admin, "video", new { provider = "builtin" }), HttpStatusCode.OK);
        await Json(await admin.DeleteAsync("/api/v1/admin/integrations/daily"), HttpStatusCode.OK);
        Assert.Equal("builtin", (await Json(await doctor.PostAsync($"/api/v1/consults/{second}/video", null), HttpStatusCode.OK)).GetProperty("provider").GetString());

        // A stranger and a chat consult get nothing.
        var stranger = await api.SignInAsync("+2348035550003");
        await Json(await stranger.PostAsync($"/api/v1/consults/{id}/video", null), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task The_relay_is_checked_with_its_secret_before_saving_and_each_caller_gets_a_short_lived_password()
    {
        RequireDatabase();
        await ResetAsync();
        using var relay = new FakeRelay(RelaySecret);
        var admin = await api.SignInAsync(Admin);
        var address = $"turn:127.0.0.1:{relay.Port}";

        Assert.Equal("invalid_value", (await Json(await Save(admin, "video", new { provider = "builtin", turnUrls = "https://turn.example.com" }), HttpStatusCode.BadRequest)).GetProperty("code").GetString());
        Assert.Equal("invalid_value", (await Json(await Save(admin, "video", new { provider = "builtin", maxVideoKbps = "9000" }), HttpStatusCode.BadRequest)).GetProperty("code").GetString());
        Assert.Contains("both", (await Json(await Save(admin, "video", new { provider = "builtin", turnUrls = address }), HttpStatusCode.BadRequest)).GetRawText());

        var wrong = await Json(await Save(admin, "video", new { provider = "builtin", turnUrls = address, turnSecret = "not-the-relays-secret-000" }), HttpStatusCode.BadRequest);
        Assert.Contains("did not accept the shared secret", wrong.GetRawText());
        Assert.Equal(0, await api.ScalarAsync<long>("SELECT count(*) FROM platform.integration_setting"));
        Assert.Equal(0, relay.Allocations);

        var saved = await Json(await Save(admin, "video", new { provider = "builtin", turnUrls = address, turnSecret = RelaySecret }), HttpStatusCode.OK);
        Assert.Contains("accepted the secret", saved.GetProperty("check").GetString());
        Assert.Equal((1, 1), (relay.Allocations, relay.Released));                                   // asked for one allocation, and gave it back
        var text = saved.GetProperty("state").GetRawText();
        Assert.DoesNotContain(RelaySecret, text);
        Assert.Contains("…6789", text);
        var stored = await api.ScalarAsync<byte[]>("SELECT value_enc FROM platform.integration_setting WHERE integration = 'video' AND field = 'turnSecret'");
        Assert.DoesNotContain(RelaySecret, Encoding.UTF8.GetString(stored));

        var (doctorId, _) = await DoctorAsync("+2348035550011", "MDCN-V-0011");
        var patient = await api.SignInAsync("+2348035550012");
        var id = await OpenConsultAsync(patient, doctorId, 0);
        var call = (await Json(await patient.PostAsync($"/api/v1/consults/{id}/video", null), HttpStatusCode.OK)).GetProperty("call");
        Assert.True(call.GetProperty("relay").GetBoolean());
        var turn = call.GetProperty("iceServers").EnumerateArray().Single(s => s.GetProperty("urls")[0].GetString() == address);
        var username = turn.GetProperty("username").GetString()!;
        var expires = DateTimeOffset.FromUnixTimeSeconds(long.Parse(username.Split(':')[0]));
        Assert.InRange(expires, DateTimeOffset.UtcNow.AddMinutes(30), DateTimeOffset.UtcNow.AddMinutes(70));   // good until the call closes, no longer
        Assert.Equal(Convert.ToBase64String(HMACSHA1.HashData(Encoding.UTF8.GetBytes(RelaySecret), Encoding.UTF8.GetBytes(username))), turn.GetProperty("credential").GetString());
        Assert.DoesNotContain(RelaySecret, call.GetRawText());

        // A relay that is not there is said plainly, and the check in the console reports it too.
        using (var gone = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
        {
            var dead = ((IPEndPoint)gone.Client.LocalEndPoint!).Port;
            var silent = await Json(await Save(admin, "video", new { turnUrls = $"turn:127.0.0.1:{dead}" }), HttpStatusCode.BadRequest);
            Assert.Contains("did not answer", silent.GetRawText());
        }
        Assert.True((await Json(await admin.PostAsync("/api/v1/admin/integrations/video/check", null), HttpStatusCode.OK)).GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task Call_setup_messages_pass_only_between_the_two_people_in_a_video_consult()
    {
        RequireDatabase();
        await ResetAsync();
        var admin = await api.SignInAsync(Admin);
        await Json(await Save(admin, "video", new { provider = "builtin" }), HttpStatusCode.OK);
        var (doctorId, doctor) = await DoctorAsync("+2348035550021", "MDCN-V-0021");
        var patient = await api.SignInAsync("+2348035550022");
        var stranger = await api.SignInAsync("+2348035550023");
        var id = await OpenConsultAsync(patient, doctorId, 0);
        var chat = await OpenConsultAsync(patient, doctorId, 4, "chat");

        await using var p = Hub(patient);
        await using var d = Hub(doctor);
        await using var s = Hub(stranger);
        var atDoctor = new List<JsonElement>();
        var atPatient = new List<JsonElement>();
        var heard = new SemaphoreSlim(0);
        d.On<JsonElement>("signal", m => { lock (atDoctor) atDoctor.Add(m); heard.Release(); });
        p.On<JsonElement>("signal", m => { lock (atPatient) atPatient.Add(m); heard.Release(); });
        await Task.WhenAll(p.StartAsync(), d.StartAsync(), s.StartAsync());

        await Assert.ThrowsAsync<HubException>(() => p.InvokeAsync("Signal", id, new { type = "hello" }));   // not joined yet
        await Assert.ThrowsAsync<HubException>(() => s.InvokeAsync("Join", id));                              // not their consult
        await Assert.ThrowsAsync<HubException>(() => s.InvokeAsync("Signal", id, new { type = "hello" }));
        await p.InvokeAsync("Join", id);
        await d.InvokeAsync("Join", id);

        await p.InvokeAsync("Signal", id, new { type = "offer", sdp = "v=0..." });
        Assert.True(await heard.WaitAsync(TimeSpan.FromSeconds(10)));
        var got = Assert.Single(atDoctor);
        Assert.Equal(("patient", "offer", "v=0...", id), (got.GetProperty("from").GetString(), got.GetProperty("data").GetProperty("type").GetString(),
            got.GetProperty("data").GetProperty("sdp").GetString(), got.GetProperty("consultId").GetGuid()));
        Assert.Empty(atPatient);                                                                              // never echoed to the sender

        await d.InvokeAsync("Signal", id, new { type = "answer", sdp = "v=0!" });
        Assert.True(await heard.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal("doctor", Assert.Single(atPatient).GetProperty("from").GetString());

        await Assert.ThrowsAsync<HubException>(() => p.InvokeAsync("Signal", id, new { type = "shutdown" }));                       // not a call message
        await Assert.ThrowsAsync<HubException>(() => p.InvokeAsync("Signal", id, new { type = "offer", sdp = new string('x', 21_000) })); // far too large
        await p.InvokeAsync("Join", chat);
        await Assert.ThrowsAsync<HubException>(() => p.InvokeAsync("Signal", chat, new { type = "hello" }));                         // a chat consult has no call

        // The doctor's connection drops: the patient is told at once.
        await d.DisposeAsync();
        Assert.True(await heard.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal("gone", atPatient.Last().GetProperty("data").GetProperty("type").GetString());
    }
}
