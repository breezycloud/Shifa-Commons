using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using FluentValidation;
using HealthMarket.BuildingBlocks.Auth;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.BuildingBlocks.Http;
using HealthMarket.BuildingBlocks.Integrations;
using HealthMarket.BuildingBlocks.Messaging;
using HealthMarket.BuildingBlocks.Modules;
using HealthMarket.BuildingBlocks.Validation;
using HealthMarket.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HealthMarket.Modules.Notifications;

public sealed class NotificationsOptions
{
    public const string Section = "Notifications";
    /// <summary>"termii", "webhook" (self-hosted RapidPro/Kannel/Africa's Talking bridge), or "log" (local development only, refused in Production).</summary>
    public string SmsProvider { get; set; } = "termii";
    public string TermiiApiKey { get; set; } = "";
    /// <summary>Registered sender ID (3-11 characters), approved on the Termii dashboard.</summary>
    public string TermiiSenderId { get; set; } = "";
    /// <summary>Per-account base URL shown on the Termii dashboard (Termii assigns one per account and region). Required for termii.</summary>
    public string TermiiBaseUrl { get; set; } = "";
    /// <summary>Termii route: "dnd" reaches DND numbers (transactional; must be activated on the account) or "generic".</summary>
    public string TermiiChannel { get; set; } = "dnd";
    /// <summary>Generic webhook SMS relay URL (e.g. RapidPro, Kannel, or clinic bridge) when SmsProvider is "webhook".</summary>
    public string WebhookUrl { get; set; } = "";
    /// <summary>Optional HMAC-SHA256 secret used to sign webhook payloads in X-Shifa-Signature.</summary>
    public string WebhookSecret { get; set; } = "";
    /// <summary>Allows http:// webhook URLs only for loopback / local Docker hostnames.</summary>
    public bool AllowInsecureLocalWebhook { get; set; }
    /// <summary>"fcm" (Firebase Cloud Messaging HTTP v1) or "none" (SMS only).</summary>
    public string PushProvider { get; set; } = "fcm";
    /// <summary>The Firebase service account JSON key (from a secret store / environment variable).</summary>
    public string FcmServiceAccountJson { get; set; } = "";
    public string BrandName { get; set; } = "";
}

public sealed record RegisterDevice(string Token, string Platform);

internal sealed class RegisterDeviceValidator : AbstractValidator<RegisterDevice>
{
    public RegisterDeviceValidator()
    {
        RuleFor(x => x.Token).NotEmpty().Length(20, 4096);
        RuleFor(x => x.Platform).Must(p => p is "android" or "ios" or "web");
    }
}

/// <param name="Push">Notifications on this phone.</param>
/// <param name="Sms">"all" (important ones, and the rest when push did not reach), "important" (only the ones that matter) or "off". Sign-in codes are always sent.</param>
public sealed record NotificationSettings(bool Push, string Sms);

internal sealed class NotificationSettingsValidator : AbstractValidator<NotificationSettings>
{
    public NotificationSettingsValidator() => RuleFor(x => x.Sms).Must(v => v is "all" or "important" or "off").WithMessage("Choose all, important or off.");
}

public sealed class NotificationsModule : IModule
{
    public string Name => "notifications";

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection(NotificationsOptions.Section);
        var options = services.AddOptions<NotificationsOptions>().Bind(section)
            .Validate(o => o.SmsProvider is "termii" or "webhook" or "log", "Notifications:SmsProvider must be termii, webhook or log.")
            .Validate(o => o.PushProvider is "fcm" or "none", "Notifications:PushProvider must be fcm or none.")
            .Validate(o => o.BrandName.Length > 0, "Notifications:BrandName is required (the name shown in messages).");

        // Which sender is used is decided on each send: configured provider (Termii or generic SMS webhook), otherwise the log sender in dev.
        services.AddHttpClient(TermiiSmsSender.HttpClientName, http => http.Timeout = TimeSpan.FromSeconds(15));
        services.AddHttpClient(WebhookSmsSender.HttpClientName, http => http.Timeout = TimeSpan.FromSeconds(15));
        services.AddSingleton<TermiiSmsSender>();
        services.AddSingleton<WebhookSmsSender>();
        services.AddSingleton<LoggingSmsSender>();
        services.AddSingleton<ISmsSender, ConfiguredSmsSender>();

        if (section.GetValue<string>(nameof(NotificationsOptions.PushProvider)) is null or "fcm")
        {
            options.Validate(o => FcmCredentials.TryParse(o.FcmServiceAccountJson, out _),
                "Notifications:FcmServiceAccountJson must be the Firebase service account JSON (project_id, client_email, private_key).");
            services.AddSingleton<FcmAccessTokens>();
            services.AddHttpClient<IPushSender, FcmPushSender>(http => http.Timeout = TimeSpan.FromSeconds(15));
            services.AddHttpClient(FcmAccessTokens.HttpClientName, http => http.Timeout = TimeSpan.FromSeconds(15));
        }
        else
            services.AddSingleton<IPushSender, NoPushSender>();
        options.ValidateOnStart();

        services.AddScoped<Notifier>();
        services.AddScoped<IPersonalData, NotificationsPersonalData>();
        services.AddScoped<IIntegrationEventHandler<OrderStatusChanged>, Handlers>();
        services.AddScoped<IIntegrationEventHandler<OrderPaid>, Handlers>();
        services.AddScoped<IIntegrationEventHandler<PrescriptionReviewed>, Handlers>();
        services.AddScoped<IIntegrationEventHandler<RefillDue>, Handlers>();
        services.AddScoped<IIntegrationEventHandler<RefillCharged>, Handlers>();
        services.AddScoped<IIntegrationEventHandler<RefillHeld>, Handlers>();
        services.AddScoped<IIntegrationEventHandler<ConsultConfirmed>, Handlers>();
        services.AddScoped<IIntegrationEventHandler<ConsultReminderDue>, Handlers>();
        services.AddScoped<IIntegrationEventHandler<ConsultCancelled>, Handlers>();
        services.AddScoped<IIntegrationEventHandler<ConsultMessagePosted>, Handlers>();
        services.AddScoped<IIntegrationEventHandler<LabBookingConfirmed>, Handlers>();
        services.AddScoped<IIntegrationEventHandler<LabResultsReady>, Handlers>();
        services.AddScoped<IIntegrationEventHandler<DeliveryJobOffered>, Handlers>();
        services.AddScoped<IIntegrationEventHandler<RiderPaidOut>, Handlers>();
        services.AddScoped<IIntegrationEventHandler<FailedDeliveryCancelReminder>, Handlers>();
        services.AddScoped<IIntegrationEventHandler<ApplicationReviewed>, Handlers>();
        services.AddValidatorsFromAssemblyContaining<NotificationsModule>(includeInternalTypes: true);
    }

    public void MapEndpoints(IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/me/devices").WithTags(Tags.Me).RequireAuthorization(Policies.Customer).RequireRateLimiting(RateLimitPolicies.User);
        g.MapPost("/", async (RegisterDevice req, ICurrentUser me, IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            // A token belongs to one app install; if another account signs in on the device, it moves to them.
            await conn.ExecuteAsync(new CommandDefinition("""
                INSERT INTO notify.device (token, user_id, platform) VALUES (@Token, @me, @Platform)
                ON CONFLICT (token) DO UPDATE SET user_id = EXCLUDED.user_id, platform = EXCLUDED.platform, last_seen_at = now()
                """, new { req.Token, me = me.Id, req.Platform }, cancellationToken: ct));
            return Results.NoContent();
        }).Validate<RegisterDevice>().WithSummary("Register this app install's Firebase token after sign-in (and whenever it rotates)");

        var prefs = api.MapGroup("/me/notification-settings").WithTags(Tags.Me).RequireAuthorization(Policies.Customer).RequireRateLimiting(RateLimitPolicies.User);
        prefs.MapGet("/", async (ICurrentUser me, IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            return Results.Ok(await Notifier.LoadSettingsAsync(conn, me.Id, ct));
        }).WithSummary("How this person wants to be reached");
        prefs.MapPut("/", async (NotificationSettings req, ICurrentUser me, IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            await conn.ExecuteAsync(new CommandDefinition("""
                INSERT INTO notify.preference (user_id, push, sms) VALUES (@me, @Push, @Sms)
                ON CONFLICT (user_id) DO UPDATE SET push = EXCLUDED.push, sms = EXCLUDED.sms, updated_at = now()
                """, new { me = me.Id, req.Push, req.Sms }, cancellationToken: ct));
            return Results.Ok(req);
        }).Validate<NotificationSettings>().WithSummary("Choose push and text-message settings. Sign-in codes are always texted");

        g.MapDelete("/{token}", async (string token, ICurrentUser me, IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            await conn.ExecuteAsync(new CommandDefinition("DELETE FROM notify.device WHERE token = @token AND user_id = @me",
                new { token, me = me.Id }, cancellationToken: ct));
            return Results.NoContent();
        }).WithSummary("Call on sign-out so the device stops receiving this account's notifications");
    }
}

public interface IPushSender
{
    /// <returns>false when the token is permanently invalid and should be forgotten.</returns>
    Task<bool> SendAsync(string token, string title, string body, IReadOnlyDictionary<string, string> data, CancellationToken ct);
}

internal sealed class NoPushSender : IPushSender
{
    public Task<bool> SendAsync(string token, string title, string body, IReadOnlyDictionary<string, string> data, CancellationToken ct) => Task.FromResult(true);
}

/// <summary>
/// Push to every device of the user; SMS when the user has no device, or always for critical messages
/// (payments, prescriptions, cancellations) where reach matters more than cost.
/// </summary>
internal sealed class Notifier(IDbConnectionFactory db, IPushSender push, ISmsSender sms, IUserDirectory users,
    IOptions<NotificationsOptions> options, ILogger<Notifier> log)
{
    public static async Task<NotificationSettings> LoadSettingsAsync(System.Data.IDbConnection conn, Guid userId, CancellationToken ct) =>
        await conn.QuerySingleOrDefaultAsync<NotificationSettings>(new CommandDefinition(
            "SELECT push, sms FROM notify.preference WHERE user_id = @userId", new { userId }, cancellationToken: ct)) ?? new NotificationSettings(true, "all");

    private async Task<NotificationSettings> SettingsAsync(Guid userId, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        return await LoadSettingsAsync(conn, userId, ct);
    }

    public async Task SendAsync(Guid userId, string title, string body, IReadOnlyDictionary<string, string> data, bool critical, CancellationToken ct)
    {
        var settings = await SettingsAsync(userId, ct);
        var pushed = settings.Push && await PushAsync(userId, title, body, data, ct);
        // A text goes out when the person allows it: "all" = important ones, and any that push did not reach; "important" = only important ones.
        var text = settings.Sms switch { "all" => critical || !pushed, "important" => critical, _ => false };
        if (text)
        {
            var contact = await users.GetContactAsync(userId, ct);
            if (contact?.PhoneE164 is { } phone) await sms.SendAsync(phone, $"{options.Value.BrandName}: {body}", ct);
        }
    }

    /// <summary>Push or nothing: for alerts that are stale by the time a text is read, or too frequent to pay for.</summary>
    public async Task PushOnlyAsync(Guid userId, string title, string body, IReadOnlyDictionary<string, string> data, CancellationToken ct)
    {
        if ((await SettingsAsync(userId, ct)).Push) await PushAsync(userId, title, body, data, ct);
    }

    private async Task<bool> PushAsync(Guid userId, string title, string body, IReadOnlyDictionary<string, string> data, CancellationToken ct)
    {
        List<string> tokens;
        await using (var conn = await db.OpenAsync(ct))
            tokens = (await conn.QueryAsync<string>(new CommandDefinition(
                "SELECT token FROM notify.device WHERE user_id = @userId ORDER BY last_seen_at DESC LIMIT 10", new { userId }, cancellationToken: ct))).AsList();

        var pushed = false;
        if (options.Value.PushProvider == "fcm")
            foreach (var token in tokens)
            {
                if (await push.SendAsync(token, title, body, data, ct)) { pushed = true; continue; }
                await using var conn = await db.OpenAsync(ct);
                await conn.ExecuteAsync(new CommandDefinition("DELETE FROM notify.device WHERE token = @token", new { token }, cancellationToken: ct));
                log.LogInformation("Removed unregistered push token for user {UserId}", userId);
            }
        return pushed;
    }

    public async Task SendToPhoneAsync(string phoneE164, string body, CancellationToken ct) =>
        await sms.SendAsync(phoneE164, $"{options.Value.BrandName}: {body}", ct);
}

/// <summary>Chooses the sender for each text: configured provider (Termii or generic SMS webhook), the log in dev, otherwise an honest failure.</summary>
internal sealed class ConfiguredSmsSender(
    IIntegrationSettings settings, TermiiSmsSender termii, WebhookSmsSender webhook, LoggingSmsSender log, IOptions<NotificationsOptions> options) : ISmsSender
{
    public Task SendAsync(string phoneE164, string message, CancellationToken ct)
    {
        if (options.Value.SmsProvider == "webhook")
        {
            if (settings.IsConfigured(IntegrationCatalog.SmsWebhook)) return webhook.SendAsync(phoneE164, message, ct);
            if (settings.IsConfigured(IntegrationCatalog.Termii)) return termii.SendAsync(phoneE164, message, ct);
            throw new InvalidOperationException("Text messages are not set up: add the SMS webhook or Termii settings in the operations console.");
        }
        if (settings.IsConfigured(IntegrationCatalog.Termii)) return termii.SendAsync(phoneE164, message, ct);
        if (settings.IsConfigured(IntegrationCatalog.SmsWebhook)) return webhook.SendAsync(phoneE164, message, ct);
        if (options.Value.SmsProvider == "log") return log.SendAsync(phoneE164, message, ct);
        throw new InvalidOperationException("Text messages are not set up: add the Termii settings in the operations console.");
    }
}

/// <summary>
/// Generic sovereign SMS gateway bridge (RapidPro, Kannel, Africa's Talking, or clinic SMS relay).
/// Posts UTF-8 JSON {to, message, timestamp} with optional HMAC-SHA256 X-Shifa-Signature header.
/// </summary>
internal sealed class WebhookSmsSender(IHttpClientFactory clients, IIntegrationSettings settings, TimeProvider clock) : ISmsSender
{
    public const string HttpClientName = "sms-webhook";

    public async Task SendAsync(string phoneE164, string message, CancellationToken ct)
    {
        var url = (settings.Get(IntegrationCatalog.SmsWebhook, "webhookUrl") ?? "").Trim();
        var allowLocal = string.Equals(settings.Get(IntegrationCatalog.SmsWebhook, "allowInsecureLocal"), "true", StringComparison.OrdinalIgnoreCase);
        if (!IntegrationAdmin.IsSafeEndpointUrl(url, allowLocal))
            throw new InvalidOperationException("SMS webhook URL rejected by endpoint safety policy.");

        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            to = phoneE164,
            message,
            timestamp = clock.GetUtcNow().ToString("O")
        });

        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new ByteArrayContent(payload)
        };
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

        var secret = settings.Get(IntegrationCatalog.SmsWebhook, "signingSecret");
        if (!string.IsNullOrWhiteSpace(secret))
        {
            var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), payload);
            req.Headers.Add("X-Shifa-Signature", $"sha256={Convert.ToHexString(mac).ToLowerInvariant()}");
        }

        using var res = await clients.CreateClient(HttpClientName).SendAsync(req, ct);
        if (!res.IsSuccessStatusCode)
        {
            var body = await res.Content.ReadAsStringAsync(ct);
            throw new HttpRequestException($"SMS webhook failed ({(int)res.StatusCode}): {body[..Math.Min(body.Length, 300)]}");
        }
    }
}

internal sealed class LoggingSmsSender(ILogger<LoggingSmsSender> log) : ISmsSender
{
    public Task SendAsync(string phoneE164, string message, CancellationToken ct)
    {
        // Development only (refused in Production): messages contain one-time codes.
        log.LogInformation("SMS to {Phone}: {Message}", phoneE164, message);
        return Task.CompletedTask;
    }
}

/// <summary>Termii Send Message API (POST {base}/api/sms/send): to = international format without '+'. Settings are read on every send, so a change in the console applies at once.</summary>
internal sealed class TermiiSmsSender(IHttpClientFactory clients, IIntegrationSettings settings) : ISmsSender
{
    public const string HttpClientName = "termii";

    public async Task SendAsync(string phoneE164, string message, CancellationToken ct)
    {
        var baseUrl = settings.Get(IntegrationCatalog.Termii, "baseUrl")!.TrimEnd('/');
        using var res = await clients.CreateClient(HttpClientName).PostAsJsonAsync($"{baseUrl}/api/sms/send", new
        {
            to = phoneE164.TrimStart('+'), from = settings.Get(IntegrationCatalog.Termii, "senderId"), sms = message, type = "plain",
            channel = settings.Get(IntegrationCatalog.Termii, "channel") ?? "dnd", api_key = settings.Get(IntegrationCatalog.Termii, "apiKey")
        }, ct);
        var body = await res.Content.ReadAsStringAsync(ct);
        // Termii answers {"code": "ok", ...} on success; anything else is a failed send (retried by the outbox).
        var ok = false;
        try
        {
            using var doc = JsonDocument.Parse(body);
            ok = doc.RootElement.TryGetProperty("code", out var code) && code.GetString() == "ok";
        }
        catch (JsonException) { }
        if (!res.IsSuccessStatusCode || !ok)
            throw new HttpRequestException($"Termii send failed ({(int)res.StatusCode}): {body[..Math.Min(body.Length, 300)]}");
    }
}
