using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using HealthMarket.BuildingBlocks.Messaging;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace HealthMarket.IntegrationTests;

/// <summary>
/// Boots the real API against a fresh PostgreSQL database (migrated + sample data), dropped afterwards.
/// Server: HM_TEST_PG (default: local socket as the current user). Needs PostGIS; pgvector is optional.
/// Background workers are off so tests drive the outbox explicitly and deterministically.
/// </summary>
public class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly string _server = Environment.GetEnvironmentVariable("HM_TEST_PG")
        ?? $"Host=/tmp;Username={Environment.UserName}";
    private readonly string _database = $"hm_test_{Guid.NewGuid():N}"[..20];

    public string ConnectionString => $"{_server};Database={_database}";

    /// <summary>Every SMS the API sent during the run.</summary>
    public RecordingSms Sms { get; } = new();

    /// <summary>Every push the API sent to a registered device during the run.</summary>
    public RecordingPush Push { get; } = new();
    public bool Available { get; private set; }

    public async ValueTask InitializeAsync()
    {
        try
        {
            await using var conn = new NpgsqlConnection($"{_server};Database=postgres;Timeout=3");
            await conn.OpenAsync();
            Available = true;
        }
        catch (Exception ex) when (ex is NpgsqlException or System.Net.Sockets.SocketException or TimeoutException)
        {
            Available = false;
            return;
        }
        _ = Server;   // boot the host now: runs migrations + sample data before any test touches SQL
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        static string Key(int n) => Convert.ToBase64String(RandomNumberGenerator.GetBytes(n));
        foreach (var (k, v) in new Dictionary<string, string>
        {
            ["ConnectionStrings:Main"] = ConnectionString,
            ["Database:MigrateOnStartup"] = "true",
            ["Database:SampleData"] = "true",
            ["Jwt:SigningKey"] = Key(48),
            ["Identity:OtpPepper"] = Key(32),
            ["Identity:DevFixedCode"] = "123456",
            ["FileStore:EncryptionKey"] = Key(32),
            ["Encryption:FieldKey"] = Key(32),
            ["FileStore:Provider"] = "local",
            ["FileStore:RootPath"] = Path.Combine(Path.GetTempPath(), _database),
            ["Deployment:Mode"] = "marketplace",
            ["Payments:Gateway"] = "fake",
            ["Orders:ServiceFeeBps"] = "150",
            ["Orders:ServiceFeeCapKobo"] = "50000",
            ["Notifications:SmsProvider"] = "log",
            ["Notifications:PushProvider"] = "fcm",   // the sender is replaced by RecordingPush below
            ["Notifications:FcmServiceAccountJson"] = """{"project_id":"test","client_email":"push@test.invalid","private_key":"unused"}""",
            ["Notifications:BrandName"] = "Test",
            ["Assistant:Provider"] = "disabled",
            ["Consultations:VideoEnabled"] = "false",
            ["Consultations:VideoProvider"] = "daily",
            ["Payments:CallbackUrl"] = "http://localhost/return",
            ["Payments:MandateCallbackUrl"] = "http://localhost/mandate",
            ["Payments:PlaceholderEmailDomain"] = "customers.test.invalid",
            ["Workers:Enabled"] = "false",
            ["Workers:Outbox:Enabled"] = "false",
            ["RateLimits:OtpPerMinute"] = "1000",
        }.Concat(ExtraSettings).GroupBy(kv => kv.Key).ToDictionary(g => g.Key, g => g.Last().Value))
            builder.UseSetting(k, v);

        // A handler that fails on its first delivery, to prove retries skip handlers that already succeeded.
        builder.ConfigureTestServices(services =>
        {
            services.AddScoped<HealthMarket.BuildingBlocks.Messaging.IIntegrationEventHandler<HealthMarket.Contracts.OrderRated>, FlakyRatingHandler>();
            services.AddSingleton<HealthMarket.Contracts.ISmsSender>(Sms);   // record texts instead of logging them
            services.AddSingleton<HealthMarket.Modules.Notifications.IPushSender>(Push);
            ConfigureExtraServices(services);
        });
    }

    /// <summary>Settings a derived factory adds or overrides (for example a different payment provider set-up).</summary>
    protected virtual IReadOnlyDictionary<string, string> ExtraSettings => new Dictionary<string, string>();

    protected virtual void ConfigureExtraServices(IServiceCollection services) { }

    /// <summary>Delivers every pending outbox message, including ones produced by handlers.</summary>
    public async Task DrainOutboxAsync()
    {
        var dispatcher = Services.GetRequiredService<OutboxDispatcher>();
        for (var i = 0; i < 10 && await dispatcher.DispatchBatchAsync(CancellationToken.None) > 0; i++) { }
    }

    private readonly Dictionary<string, string> _tokens = new();
    private readonly Dictionary<string, string> _refresh = new();

    /// <summary>New access token for an already signed-in phone (e.g. after a role was granted).</summary>
    public async Task<HttpClient> RefreshAsync(string phone)
    {
        var client = CreateClient();
        var tokens = await (await client.PostAsJsonAsync("/api/v1/auth/token/refresh", new { refreshToken = _refresh[phone] })).Content.ReadFromJsonAsync<Tokens>();
        _tokens[phone] = tokens!.AccessToken;
        _refresh[phone] = tokens.RefreshToken;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
        return client;
    }

    /// <summary>Signs a phone in once per test run (the OTP resend cooldown is per phone) and reuses the token.</summary>
    public async Task<HttpClient> SignInAsync(string phone)
    {
        var client = CreateClient();
        if (_tokens.TryGetValue(phone, out var cached))
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", cached);
            return client;
        }
        var challenge = await (await client.PostAsJsonAsync("/api/v1/auth/otp/request", new { phone })).Content.ReadFromJsonAsync<Challenge>();
        var tokens = await (await client.PostAsJsonAsync("/api/v1/auth/otp/verify", new { challenge!.ChallengeId, phone, code = "123456" }))
            .Content.ReadFromJsonAsync<Tokens>();
        _tokens[phone] = tokens!.AccessToken;
        _refresh[phone] = tokens.RefreshToken;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
        return client;
    }

    public async Task<T> ScalarAsync<T>(string sql, object? args = null)
    {
        await using var conn = new NpgsqlConnection(ConnectionString);
        return await Dapper.SqlMapper.ExecuteScalarAsync<T>(conn, sql, args) ?? throw new InvalidOperationException("No value.");
    }

    public async Task ExecAsync(string sql, object? args = null)
    {
        await using var conn = new NpgsqlConnection(ConnectionString);
        await Dapper.SqlMapper.ExecuteAsync(conn, sql, args);
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        if (!Available) return;
        NpgsqlConnection.ClearAllPools();
        await using var conn = new NpgsqlConnection($"{_server};Database=postgres");
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand($"DROP DATABASE IF EXISTS {_database} WITH (FORCE)", conn);
        await cmd.ExecuteNonQueryAsync();
    }

    public sealed record Challenge(Guid ChallengeId);
    public sealed record Tokens(string AccessToken, string RefreshToken, bool IsNewUser);
}

public sealed class RecordingSms : HealthMarket.Contracts.ISmsSender
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<(string Phone, string Text)> _sent = new();
    public IReadOnlyList<(string Phone, string Text)> Sent => _sent.ToList();

    /// <summary>A phone number whose texts fail, to behave like a provider outage.</summary>
    public string? FailFor { get; set; }

    public Task SendAsync(string phoneE164, string message, CancellationToken ct)
    {
        if (phoneE164 == FailFor) throw new HttpRequestException("Termii send failed (503)");
        _sent.Enqueue((phoneE164, message));
        return Task.CompletedTask;
    }
}

public sealed class RecordingPush : HealthMarket.Modules.Notifications.IPushSender
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<(string Token, string Title, string Body, IReadOnlyDictionary<string, string> Data)> _sent = new();
    public IReadOnlyList<(string Token, string Title, string Body, IReadOnlyDictionary<string, string> Data)> Sent => _sent.ToList();

    public Task<bool> SendAsync(string token, string title, string body, IReadOnlyDictionary<string, string> data, CancellationToken ct)
    {
        _sent.Enqueue((token, title, body, data));
        return Task.FromResult(true);
    }
}

[CollectionDefinition(nameof(ApiCollection))]
public sealed class ApiCollection : ICollectionFixture<ApiFactory>;

public sealed class FlakyRatingHandler : HealthMarket.BuildingBlocks.Messaging.IIntegrationEventHandler<HealthMarket.Contracts.OrderRated>
{
    public static int Calls;

    public Task HandleAsync(HealthMarket.Contracts.OrderRated evt, CancellationToken ct) =>
        Interlocked.Increment(ref Calls) == 1 ? throw new InvalidOperationException("Simulated failure") : Task.CompletedTask;
}
