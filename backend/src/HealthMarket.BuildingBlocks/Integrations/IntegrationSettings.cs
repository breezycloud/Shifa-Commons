using System.Net.Http.Headers;
using System.Text.Json;
using Dapper;
using HealthMarket.BuildingBlocks.Auditing;
using HealthMarket.BuildingBlocks.Auth;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.BuildingBlocks.Http;
using HealthMarket.BuildingBlocks.Results;
using HealthMarket.BuildingBlocks.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using HttpResults = Microsoft.AspNetCore.Http.Results;

namespace HealthMarket.BuildingBlocks.Integrations;

/// <summary>What a module asks to learn about an outside service's settings. Values come from the console (stored encrypted) or the server's own settings.</summary>
public interface IIntegrationSettings
{
    /// <summary>The value of one field, or null when it is not set anywhere. A value saved in the console wins over the server's setting.</summary>
    string? Get(string integration, string field);

    /// <summary>Whether every required field of this service has a value, so it can be used.</summary>
    bool IsConfigured(string integration);
}

public sealed record IntegrationField(string Name, string Label, bool Secret, bool Required, string? ConfigPath, string? Default = null, string? Help = null, string[]? Choices = null);

public sealed record IntegrationDefinition(string Id, string Label, string Description, IReadOnlyList<IntegrationField> Fields);

/// <summary>The outside services the platform admin can set up in the console, and the fields each one needs. Field names are what the modules read.</summary>
public static class IntegrationCatalog
{
    public const string Termii = "termii", SmsWebhook = "sms_webhook", Video = "video", Daily = "daily",
        Assistant = "assistant", OpenAiCompatible = "openai_compatible", Anthropic = "anthropic";

    public static readonly IReadOnlyList<IntegrationDefinition> All =
    [
        new(Termii, "Text messages (Termii)", "Sends sign-in codes and order, consult and application messages. Without it, webhook SMS (if configured) or the development log is used.",
        [
            new("apiKey", "API key", true, true, "Notifications:TermiiApiKey", Help: "From the Termii dashboard."),
            new("senderId", "Sender ID", false, true, "Notifications:TermiiSenderId", Help: "3 to 11 characters, registered and approved on Termii."),
            new("baseUrl", "Base URL", false, true, "Notifications:TermiiBaseUrl", Help: "Shown on your Termii dashboard. It starts with https://."),
            new("channel", "Route", false, false, "Notifications:TermiiChannel", Default: "dnd", Help: "dnd reaches numbers on Do Not Disturb (it must be activated on your Termii account); generic does not.", Choices: ["dnd", "generic"]),
        ]),
        new(SmsWebhook, "Text messages (Webhook)", "Sovereign SMS gateway bridge (RapidPro, Kannel, Africa's Talking, or your clinic's SMS relay). Receives signed JSON POST {to, message, timestamp}.",
        [
            new("webhookUrl", "Webhook URL", false, true, "Notifications:WebhookUrl", Help: "Endpoint that accepts POST JSON messages. Use https:// in production."),
            new("signingSecret", "Signing secret", true, false, "Notifications:WebhookSecret", Help: "Optional HMAC-SHA256 secret sent in X-Shifa-Signature (recommended, >= 16 chars)."),
            new("allowInsecureLocal", "Allow HTTP for local/Docker URLs", false, false, "Notifications:AllowInsecureLocalWebhook", Default: "false", Help: "Enable only for internal Docker/loopback SMS gateways.", Choices: ["false", "true"]),
        ]),
        new(Video, "Video consults", "Where video calls run. Built-in is Shifa Commons' own call inside the app: direct between patient and doctor, encrypted, and made for weak networks (it lowers the picture, then keeps the sound, as the connection drops). Daily opens Daily's call page instead and needs the Daily key below.",
        [
            new("provider", "Video calls run on", false, false, "Consultations:VideoProvider", Default: "daily", Help: "builtin = Shifa Commons' own call in the app. daily = Daily's call page. A consult that has already started stays on the service it started on.", Choices: ["builtin", "daily"]),
            new("turnUrls", "Relay addresses (TURN)", false, false, "Consultations:TurnUrls", Help: "Built-in only. Your relay server, for example turn:turn.example.com:3478 (several separated by commas). Without a relay, calls fail on many mobile networks."),
            new("turnSecret", "Relay shared secret", true, false, "Consultations:TurnSecret", Help: "Built-in only. The static-auth-secret from the relay's settings. Each caller gets a short-lived password made from it."),
            new("stunUrls", "Address discovery (STUN)", false, false, "Consultations:StunUrls", Default: "stun:stun.l.google.com:19302", Help: "Built-in only. Lets two phones find a direct path."),
            new("maxVideoKbps", "Most data for the picture (kbps)", false, false, "Consultations:MaxVideoKbps", Default: "500", Help: "Built-in only. 150 to 1500. The call starts lower and never goes above this."),
        ]),
        new(Daily, "Video consults (Daily)", "Daily's keys, used when video calls run on Daily: a private room is created for each video consult.",
        [
            new("apiKey", "API key", true, true, "Consultations:DailyApiKey", Help: "From the Daily dashboard, Developers."),
            new("baseUrl", "API address", false, false, "Consultations:DailyBaseUrl", Default: "https://api.daily.co/v1"),
        ]),
        new(Assistant, "Health assistant mode", "Chooses how the health assistant answers questions. Deterministic emergency detection always runs first regardless of mode.",
        [
            new("provider", "Assistant engine", false, false, "Assistant:Provider", Default: "disabled", Help: "extractive = zero-LLM cited excerpts from approved KB; openai_compatible = Ollama/vLLM/regional LLM; claude = Anthropic Claude; disabled = emergency checks only.", Choices: ["extractive", "openai_compatible", "claude", "disabled"]),
        ]),
        new(OpenAiCompatible, "Open-weight / local AI (OpenAI-compatible)", "Connect any sovereign OpenAI-compatible inference server (Ollama, vLLM, LocalAI, or regional host) with optional embeddings for hybrid pgvector RAG.",
        [
            new("baseUrl", "Base URL", false, true, "Assistant:OpenAiBaseUrl", Help: "OpenAI-compatible base URL, e.g. http://ollama:11434/v1 or https://llm.example.org/v1."),
            new("model", "Chat model", false, true, "Assistant:OpenAiModel", Default: "llama3.2:3b", Help: "Model identifier served by the endpoint (e.g. llama3.2:3b, qwen2.5:7b, gemma2:9b)."),
            new("apiKey", "API key", true, false, "Assistant:OpenAiApiKey", Help: "Optional for local Ollama/vLLM; required for authenticated endpoints."),
            new("embeddingModel", "Embedding model", false, false, "Assistant:EmbeddingModel", Help: "Optional embedding model served at /embeddings for pgvector retrieval (e.g. nomic-embed-text, bge-m3)."),
            new("allowInsecureLocal", "Allow HTTP for local/Docker URLs", false, false, "Assistant:AllowInsecureLocalBaseUrl", Default: "false", Help: "Enable only for internal Docker/loopback AI hosts such as http://ollama:11434/v1.", Choices: ["false", "true"]),
        ]),
        new(Anthropic, "Health assistant (Claude)", "Optional Anthropic Claude backend for grounded KB answers. Leave unconfigured when using extractive or local open-weight AI.",
        [
            new("apiKey", "API key", true, true, "Assistant:AnthropicApiKey", Help: "From the Anthropic console, API keys."),
            new("model", "Model", false, false, "Assistant:Model", Default: "claude-opus-5-5"),
        ]),
    ];

    public static IntegrationDefinition? Find(string id) => All.FirstOrDefault(d => d.Id == id);
}

/// <param name="Source">"database" (saved in the console), "server" (the server's settings), "default" or null (not set).</param>
public sealed record FieldState(string Name, string Label, bool Secret, bool Required, string? Source, string? Value, string? Hint, string? Help, string[]? Choices);

public sealed record IntegrationState(string Id, string Label, string Description, bool Configured, DateTimeOffset? ChangedAt, IReadOnlyList<FieldState> Fields);

public sealed record SaveIntegration(Dictionary<string, string?> Values);

public sealed record ProbeResult(bool Ok, string Message);

/// <summary>
/// Holds the settings for the outside services. Read from memory on every use; refreshed from the database every few seconds so every
/// API instance follows a change made in the console.
/// </summary>
public sealed class IntegrationSettings(IConfiguration config, IDbConnectionFactory db, IFieldEncryption crypto) : IIntegrationSettings
{
    private sealed record Stored(string Value, DateTimeOffset UpdatedAt);

    private volatile Dictionary<(string, string), Stored> _stored = [];

    public string? Get(string integration, string field)
    {
        if (_stored.TryGetValue((integration, field), out var s)) return s.Value;
        var def = IntegrationCatalog.Find(integration)?.Fields.FirstOrDefault(f => f.Name == field);
        var fromServer = def?.ConfigPath is { } path ? config[path] : null;
        return string.IsNullOrWhiteSpace(fromServer) ? def?.Default : fromServer.Trim();
    }

    public bool IsConfigured(string integration) =>
        IntegrationCatalog.Find(integration) is { } def && def.Fields.Where(f => f.Required).All(f => !string.IsNullOrWhiteSpace(Get(integration, f.Name)));

    public IntegrationState Describe(string integration)
    {
        var def = IntegrationCatalog.Find(integration) ?? throw new ArgumentException("Unknown integration", nameof(integration));
        var fields = new List<FieldState>();
        foreach (var f in def.Fields)
        {
            var fromDb = _stored.TryGetValue((integration, f.Name), out var s);
            var serverValue = f.ConfigPath is { } p ? config[p] : null;
            var value = Get(integration, f.Name);
            var source = fromDb ? "database" : !string.IsNullOrWhiteSpace(serverValue) ? "server" : value is not null ? "default" : null;
            fields.Add(new FieldState(f.Name, f.Label, f.Secret, f.Required, source, f.Secret ? null : value, f.Secret && value is { Length: > 0 } ? "…" + value[^Math.Min(4, value.Length)..] : null, f.Help, f.Choices));
        }
        var changed = def.Fields.Select(f => _stored.TryGetValue((integration, f.Name), out var st) ? st.UpdatedAt : (DateTimeOffset?)null).Where(d => d is not null).Max();
        return new IntegrationState(def.Id, def.Label, def.Description, IsConfigured(integration), changed, fields);
    }

    public async Task RefreshAsync(CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var rows = await conn.QueryAsync<(string Integration, string Field, byte[] Value, DateTimeOffset UpdatedAt)>(new CommandDefinition(
            "SELECT integration, field, value_enc, updated_at FROM platform.integration_setting", cancellationToken: ct));
        _stored = rows.ToDictionary(r => (r.Integration, r.Field), r => new Stored(crypto.Decrypt(r.Value), r.UpdatedAt));
    }

    public async Task SaveAsync(string integration, IReadOnlyDictionary<string, string> values, Guid adminId, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        foreach (var (field, value) in values)
            await conn.ExecuteAsync(new CommandDefinition("""
                INSERT INTO platform.integration_setting (integration, field, value_enc, updated_by) VALUES (@integration, @field, @enc, @adminId)
                ON CONFLICT (integration, field) DO UPDATE SET value_enc = EXCLUDED.value_enc, updated_at = now(), updated_by = EXCLUDED.updated_by
                """, new { integration, field, enc = crypto.Encrypt(value), adminId }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        await RefreshAsync(ct);
    }

    public async Task RemoveAsync(string integration, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("DELETE FROM platform.integration_setting WHERE integration = @integration", new { integration }, cancellationToken: ct));
        await RefreshAsync(ct);
    }

    internal bool HasStored(string integration) => _stored.Keys.Any(k => k.Item1 == integration);
}

internal sealed class IntegrationSettingsRefresher(IntegrationSettings settings, ILogger<IntegrationSettingsRefresher> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await settings.RefreshAsync(stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogWarning(ex, "Could not read the integration settings; keeping what is loaded"); }
            try { await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }
}

/// <summary>The platform admin sets up, checks and removes the outside services' keys in the console.</summary>
public static class IntegrationAdmin
{
    public const string ProbeClient = "integration-probe";

    public static void MapIntegrationAdmin(this IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/admin/integrations").WithTags(Tags.Admin).RequireAuthorization(Policies.Admin);

        g.MapGet("/", (IntegrationSettings settings) => HttpResults.Ok(IntegrationCatalog.All.Select(d => settings.Describe(d.Id)).ToList()))
            .WithSummary("Each outside service (texts, video, assistant): whether it is set up, and where each value comes from. Secrets are never returned");

        g.MapPut("/{id}", async (string id, SaveIntegration req, ICurrentUser me, IntegrationSettings settings, IHttpClientFactory clients, IDbConnectionFactory db, IAuditLog audit, CancellationToken ct) =>
        {
            if (IntegrationCatalog.Find(id) is not { } def) return HttpResults.NotFound();
            var changes = new Dictionary<string, string>();
            foreach (var (name, raw) in req.Values ?? [])
            {
                var f = def.Fields.FirstOrDefault(x => x.Name == name);
                if (f is null) return Error.Validation("unknown_field", $"'{name}' is not a setting of {def.Label}.").ToProblem();
                var value = (raw ?? "").Trim();
                if (value.Length == 0) continue;   // empty = leave as it is
                if (Validate(id, f, value) is { } problem) return Error.Validation("invalid_value", problem).ToProblem();
                changes[name] = value;
            }
            if (changes.Count == 0) return Error.Validation("nothing_to_save", "Enter at least one value to save.").ToProblem();
            // What would be in force after this save: the new values over what is set now.
            string? After(string field) => changes.TryGetValue(field, out var v) ? v : settings.Get(id, field);
            if (def.Fields.FirstOrDefault(f => f.Required && string.IsNullOrWhiteSpace(After(f.Name))) is { } missing)
                return Error.Validation("missing_value", $"{missing.Label} is required for {def.Label}.").ToProblem();
            if (ValidateEndpointUrl(id, After) is { } urlProblem)
                return Error.Validation("invalid_value", urlProblem).ToProblem();

            // Ask the service whether it accepts these settings before saving, so a wrong key never replaces a working one.
            var probe = await ProbeAsync(clients, id, After, ct, settings);
            if (!probe.Ok) return Error.Validation("rejected", probe.Message).ToProblem();

            await settings.SaveAsync(id, changes, me.Id, ct);
            await using (var conn = await db.OpenAsync(ct))
            await using (var tx = await conn.BeginTransactionAsync(ct))
            {
                // The audit trail names what changed, never a secret value.
                await audit.WriteAsync(conn, tx, new AuditEntry(me.Id, "integration.saved", "integration", id,
                    After: new { fields = changes.Keys, hints = changes.Where(c => def.Fields.First(f => f.Name == c.Key).Secret).ToDictionary(c => c.Key, c => "…" + c.Value[^Math.Min(4, c.Value.Length)..]) }), ct);
                await tx.CommitAsync(ct);
            }
            return HttpResults.Ok(new { state = settings.Describe(id), check = probe.Message });
        }).WithSummary("Save settings for an outside service (encrypted). The service is asked to accept them first");

        g.MapPost("/{id}/check", async (string id, IntegrationSettings settings, IHttpClientFactory clients, CancellationToken ct) =>
        {
            if (IntegrationCatalog.Find(id) is null) return HttpResults.NotFound();
            if (!settings.IsConfigured(id)) return HttpResults.Ok(new ProbeResult(false, "Not set up yet."));
            return HttpResults.Ok(await ProbeAsync(clients, id, f => settings.Get(id, f), ct, settings));
        }).WithSummary("Check the settings in force right now with the service (for example Termii answers with the credit left)");

        g.MapDelete("/{id}", async (string id, ICurrentUser me, IntegrationSettings settings, IDbConnectionFactory db, IAuditLog audit, CancellationToken ct) =>
        {
            if (IntegrationCatalog.Find(id) is null) return HttpResults.NotFound();
            if (!settings.HasStored(id)) return Error.Conflict("nothing_saved", "Nothing was saved in the console for this service.").ToProblem();
            await settings.RemoveAsync(id, ct);
            await using (var conn = await db.OpenAsync(ct))
            await using (var tx = await conn.BeginTransactionAsync(ct))
            {
                await audit.WriteAsync(conn, tx, new AuditEntry(me.Id, "integration.removed", "integration", id), ct);
                await tx.CommitAsync(ct);
            }
            return HttpResults.Ok(settings.Describe(id));
        }).WithSummary("Remove what was saved in the console (the server's own settings, if any, are used again)");
    }

    internal static string? ValidateEndpointUrl(string integration, Func<string, string?> get)
    {
        if (integration is not (IntegrationCatalog.OpenAiCompatible or IntegrationCatalog.SmsWebhook)) return null;
        var field = integration == IntegrationCatalog.SmsWebhook ? "webhookUrl" : "baseUrl";
        var raw = get(field);
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var allowLocal = string.Equals(get("allowInsecureLocal"), "true", StringComparison.OrdinalIgnoreCase);
        return IsSafeEndpointUrl(raw, allowLocal)
            ? null
            : allowLocal
                ? "Address must be an https:// URL, or an http:// URL pointing to localhost or a local Docker service."
                : "Address must start with https:// (enable 'Allow HTTP for local/Docker URLs' only for internal Docker or loopback services).";
    }

    public static bool IsSafeEndpointUrl(string raw, bool allowInsecureLocal)
    {
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri)) return false;
        if (uri.Host is "169.254.169.254" or "100.100.100.200") return false;
        if (uri.Scheme == Uri.UriSchemeHttps) return true;
        if (!allowInsecureLocal || uri.Scheme != Uri.UriSchemeHttp) return false;
        if (uri.IsLoopback || uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return true;
        // Single-label Docker service hostnames (e.g. http://ollama:11434/v1) or RFC1918 private IPv4 ranges.
        if (!uri.Host.Contains('.')) return true;
        if (System.Net.IPAddress.TryParse(uri.Host, out var ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168);
        }
        return false;
    }

    /// <summary>A message when the value is not acceptable for the field, else null.</summary>
    internal static string? Validate(string integration, IntegrationField f, string value)
    {
        if (f.Choices is { } choices && !choices.Contains(value)) return $"{f.Label} must be one of: {string.Join(", ", choices)}.";
        return (integration, f.Name) switch
        {
            (IntegrationCatalog.Termii, "senderId") when value.Length is < 3 or > 11 => "The sender ID must be 3 to 11 characters, as registered on Termii.",
            (IntegrationCatalog.Termii, "baseUrl") or (IntegrationCatalog.Daily, "baseUrl") when !Uri.TryCreate(value, UriKind.Absolute, out var u) || u.Scheme != "https" => $"{f.Label} must be an https:// address.",
            (IntegrationCatalog.SmsWebhook, "webhookUrl") or (IntegrationCatalog.OpenAiCompatible, "baseUrl") when !Uri.TryCreate(value, UriKind.Absolute, out var u) || (u.Scheme != "https" && u.Scheme != "http") => $"{f.Label} must be an http:// or https:// address.",
            (IntegrationCatalog.SmsWebhook, "signingSecret") when value.Length < 16 => "The webhook signing secret must be at least 16 characters.",
            (IntegrationCatalog.Anthropic, "apiKey") when !value.StartsWith("sk-ant-", StringComparison.Ordinal) => "That does not look like an Anthropic API key. It starts with sk-ant-.",
            (IntegrationCatalog.Video, "turnUrls") when VideoRelay.Urls(value).Any(u => !u.StartsWith("turn:", StringComparison.OrdinalIgnoreCase) && !u.StartsWith("turns:", StringComparison.OrdinalIgnoreCase) || u.Length < 8) => "A relay address starts with turn: or turns:, for example turn:turn.example.com:3478.",
            (IntegrationCatalog.Video, "stunUrls") when VideoRelay.Urls(value).Any(u => !u.StartsWith("stun:", StringComparison.OrdinalIgnoreCase) || u.Length < 8) => "An address-discovery server starts with stun:, for example stun:stun.example.com:3478.",
            (IntegrationCatalog.Video, "turnSecret") when value.Length < 16 => "The relay's shared secret must be at least 16 characters.",
            (IntegrationCatalog.Video, "maxVideoKbps") when !int.TryParse(value, out var kbps) || kbps is < 150 or > 1500 => "Enter a whole number from 150 to 1500.",
            (IntegrationCatalog.OpenAiCompatible, "apiKey") when value.Length < 6 => "That key is too short to be real.",
            (_, "apiKey") when value.Length < 10 => "That key is too short to be real.",
            (IntegrationCatalog.Anthropic, "model") when !value.StartsWith("claude-", StringComparison.Ordinal) => "A Claude model name starts with claude-.",
            _ => null
        };
    }

    /// <summary>A harmless read with the settings, to see whether the service accepts them. Never sends a message or creates anything.</summary>
    internal static async Task<ProbeResult> ProbeAsync(IHttpClientFactory clients, string id, Func<string, string?> get, CancellationToken ct, IIntegrationSettings? all = null)
    {
        try
        {
            var http = clients.CreateClient(ProbeClient);
            switch (id)
            {
                case IntegrationCatalog.Termii:
                {
                    // Termii's balance endpoint: GET {base}/api/get-balance?api_key=…
                    var url = $"{get("baseUrl")!.TrimEnd('/')}/api/get-balance?api_key={Uri.EscapeDataString(get("apiKey")!)}";
                    using var res = await http.GetAsync(url, ct);
                    var body = await res.Content.ReadAsStringAsync(ct);
                    if (!res.IsSuccessStatusCode) return new ProbeResult(false, (int)res.StatusCode is 401 or 403 or 400 ? "Termii did not accept this API key." : $"Termii answered {(int)res.StatusCode}. Check the base URL and try again.");
                    string? balance = null, currency = null;
                    try { using var doc = JsonDocument.Parse(body); balance = doc.RootElement.TryGetProperty("balance", out var b) ? b.ToString() : null; currency = doc.RootElement.TryGetProperty("currency", out var c) ? c.GetString() : null; }
                    catch (JsonException) { }
                    return new ProbeResult(true, balance is null ? "Termii accepted the key." : $"Termii accepted the key. Credit left: {currency} {balance}.");
                }
                case IntegrationCatalog.SmsWebhook:
                {
                    var url = get("webhookUrl")!;
                    using var req = new HttpRequestMessage(HttpMethod.Head, url);
                    using var res = await http.SendAsync(req, ct);
                    if (res.IsSuccessStatusCode || (int)res.StatusCode == 405)
                        return new ProbeResult(true, "SMS webhook endpoint is reachable.");
                    return new ProbeResult(false, (int)res.StatusCode is 401 or 403 ? "SMS webhook rejected the request." : $"SMS webhook answered {(int)res.StatusCode}. Check the URL and try again.");
                }
                case IntegrationCatalog.Video:
                {
                    if (get("provider") != VideoProviders.BuiltIn)
                        return all?.IsConfigured(IntegrationCatalog.Daily) == true
                            ? new ProbeResult(true, "Video calls run on Daily.")
                            : new ProbeResult(false, "Daily is not set up yet. Add its API key under Video consults (Daily) first, or choose builtin.");
                    var urls = VideoRelay.Urls(get("turnUrls"));
                    var secret = get("turnSecret");
                    if (urls.Length == 0 && string.IsNullOrEmpty(secret))
                        return new ProbeResult(true, "Built-in video is on, without a relay. Calls will connect on Wi-Fi and some mobile networks, and fail on others: add a relay before real patients use it.");
                    if (urls.Length == 0 || string.IsNullOrEmpty(secret))
                        return new ProbeResult(false, "A relay needs both its address and its shared secret.");
                    if (VideoRelay.UdpEndpoint(urls) is not var (host, port))
                        return new ProbeResult(true, "Built-in video is on. The relay was not checked: only turn: addresses over UDP can be checked from here.");
                    var relay = await VideoRelay.CheckAsync(host, port, secret, ct);
                    return relay.Ok ? new ProbeResult(true, "Built-in video is on. " + relay.Message) : relay;
                }
                case IntegrationCatalog.Daily:
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, $"{(get("baseUrl") ?? "https://api.daily.co/v1").TrimEnd('/')}/rooms?limit=1");
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", get("apiKey"));
                    using var res = await http.SendAsync(req, ct);
                    return res.IsSuccessStatusCode ? new ProbeResult(true, "Daily accepted the key.")
                        : new ProbeResult(false, (int)res.StatusCode is 401 or 403 ? "Daily did not accept this API key." : $"Daily answered {(int)res.StatusCode}. Try again.");
                }
                case IntegrationCatalog.Assistant:
                {
                    var p = get("provider") ?? "disabled";
                    return p switch
                    {
                        "extractive" => new ProbeResult(true, "Health assistant is in zero-LLM extractive mode (cited KB excerpts only)."),
                        "disabled" => new ProbeResult(true, "Health assistant AI generation is disabled (emergency detection still runs)."),
                        "openai_compatible" => all?.IsConfigured(IntegrationCatalog.OpenAiCompatible) == true
                            ? new ProbeResult(true, "Health assistant will use the OpenAI-compatible AI endpoint.")
                            : new ProbeResult(false, "Configure the Open-weight / local AI settings first, or choose extractive."),
                        "claude" => all?.IsConfigured(IntegrationCatalog.Anthropic) == true
                            ? new ProbeResult(true, "Health assistant will use Claude.")
                            : new ProbeResult(false, "Add the Claude API key under Health assistant (Claude) first, or choose extractive."),
                        _ => new ProbeResult(false, "Unknown assistant mode.")
                    };
                }
                case IntegrationCatalog.OpenAiCompatible:
                {
                    var baseUrl = get("baseUrl")!.TrimEnd('/');
                    using var req = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/models");
                    if (get("apiKey") is { Length: > 0 } key)
                        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                    using var res = await http.SendAsync(req, ct);
                    if (!res.IsSuccessStatusCode)
                        return new ProbeResult(false, (int)res.StatusCode is 401 or 403 ? "The AI endpoint did not accept this API key." : $"The AI endpoint answered {(int)res.StatusCode}. Check the base URL.");
                    var body = await res.Content.ReadAsStringAsync(ct);
                    var model = get("model");
                    if (!string.IsNullOrWhiteSpace(model))
                    {
                        try
                        {
                            using var doc = JsonDocument.Parse(body);
                            if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
                            {
                                var found = data.EnumerateArray().Any(e => e.TryGetProperty("id", out var mid) && string.Equals(mid.GetString(), model, StringComparison.OrdinalIgnoreCase));
                                return new ProbeResult(true, found
                                    ? $"AI endpoint reachable and model '{model}' is ready."
                                    : $"AI endpoint reachable ({data.GetArrayLength()} model(s) listed). Ensure '{model}' is pulled/loaded.");
                            }
                        }
                        catch (JsonException) { }
                    }
                    return new ProbeResult(true, "OpenAI-compatible AI endpoint is reachable.");
                }
                case IntegrationCatalog.Anthropic:
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.anthropic.com/v1/models?limit=1");
                    req.Headers.Add("x-api-key", get("apiKey"));
                    req.Headers.Add("anthropic-version", "2023-06-01");
                    using var res = await http.SendAsync(req, ct);
                    return res.IsSuccessStatusCode ? new ProbeResult(true, "Anthropic accepted the key.")
                        : new ProbeResult(false, (int)res.StatusCode is 401 or 403 ? "Anthropic did not accept this API key." : $"Anthropic answered {(int)res.StatusCode}. Try again.");
                }
                default: return new ProbeResult(false, "Unknown service.");
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return new ProbeResult(false, "We could not reach the service to check these settings just now, so nothing was saved. Try again in a moment.");
        }
    }
}
