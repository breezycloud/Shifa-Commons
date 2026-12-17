using Dapper;
using FluentValidation;
using HealthMarket.BuildingBlocks;
using HealthMarket.BuildingBlocks.Auth;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.BuildingBlocks.Http;
using HealthMarket.BuildingBlocks.Integrations;
using HealthMarket.BuildingBlocks.Modules;
using HealthMarket.BuildingBlocks.Results;
using HealthMarket.BuildingBlocks.Validation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace HealthMarket.Modules.Assistant;

public sealed record AskMessage(string Text, string? Language = null);
public sealed record Citation(int Index, string Title, string Source, string? Heading);
/// <param name="Kind">answer | emergency</param>
public sealed record AssistantReply(long? MessageId, string Kind, string Text, IReadOnlyList<Citation> Citations, Emergency? Emergency, bool OfferDoctor);
public sealed record Emergency(string Category, string Advice, IReadOnlyList<string> Numbers);
public sealed record Feedback(bool Helpful, string? Comment);
public sealed record HistoryItem(long Id, string Role, string Content, string? RedFlag, DateTimeOffset CreatedAt);

internal sealed class AskValidator : AbstractValidator<AskMessage>
{
    public AskValidator()
    {
        RuleFor(x => x.Text).NotEmpty().MaximumLength(2000);
        RuleFor(x => x.Language).MaximumLength(16);
    }
}

internal sealed class FeedbackValidator : AbstractValidator<Feedback>
{
    public FeedbackValidator() => RuleFor(x => x.Comment).MaximumLength(1000);
}

public sealed class AssistantOptions
{
    public const string Section = "Assistant";
    /// <summary>"extractive" | "openai_compatible" | "claude" | "disabled". Emergency detection always runs first.</summary>
    public string Provider { get; set; } = "extractive";
    public string AnthropicApiKey { get; set; } = "";
    public string Model { get; set; } = "claude-opus-5-5";
    public string OpenAiBaseUrl { get; set; } = "";
    public string OpenAiModel { get; set; } = "llama3.2:3b";
    public string OpenAiApiKey { get; set; } = "";
    public string EmbeddingModel { get; set; } = "";
    public bool AllowInsecureLocalBaseUrl { get; set; }
    /// <summary>low | medium | high. Chat-style health Q&amp;A; measure before raising.</summary>
    public string Effort { get; set; } = "medium";
    public int MaxOutputTokens { get; set; } = 4096;
    /// <summary>Per patient per deployment local day. Protects AI budget on hosted deployments.</summary>
    public int MaxMessagesPerDay { get; set; } = 30;
    public int HistoryMessages { get; set; } = 10;
    public int RetrievedSections { get; set; } = 6;
}

/// <summary>Produces a grounded answer, or null when no answer can be given (unavailable, refused, or no approved knowledge).</summary>
public interface IAssistantEngine
{
    Task<EngineAnswer?> AnswerAsync(Guid userId, Guid conversationId, string question, CancellationToken ct);
}

public sealed record EngineAnswer(
    string Text,
    IReadOnlyList<Citation> Citations,
    bool Escalate,
    string Model,
    int InputTokens,
    int OutputTokens,
    bool GuardrailTriggered = false,
    string? GuardrailReason = null);

public sealed class AssistantModule : IModule
{
    public string Name => "assistant";

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection(AssistantOptions.Section);
        var options = services.AddOptions<AssistantOptions>().Bind(section)
            .Validate(o => o.Provider is "claude" or "openai_compatible" or "extractive" or "disabled",
                "Assistant:Provider must be extractive, openai_compatible, claude, or disabled.")
            .Validate(o => o.Effort is "low" or "medium" or "high", "Assistant:Effort must be low, medium or high.")
            .Validate(o => o.MaxMessagesPerDay > 0 && o.MaxOutputTokens >= 1024, "Assistant limits are out of range.");

        services.AddScoped<ClaudeAssistantEngine>();
        services.AddScoped<OpenAiCompatibleAssistantEngine>();
        services.AddScoped<ExtractiveAssistantEngine>();
        services.AddScoped<DisabledAssistantEngine>();
        services.AddScoped<ConfiguredAssistantEngine>();
        services.AddScoped<IAssistantEngine>(sp => sp.GetRequiredService<ConfiguredAssistantEngine>());
        services.AddScoped<IEmbeddingProvider, OpenAiCompatibleEmbeddingProvider>();

        // The Anthropic SDK retries 408/409/429/5xx itself; this client only sets an overall timeout.
        services.AddHttpClient(ClaudeAssistantEngine.HttpClientName, http => http.Timeout = TimeSpan.FromSeconds(90));
        services.AddHttpClient(OpenAiCompatibleAssistantEngine.HttpClientName, http => http.Timeout = TimeSpan.FromSeconds(90));
        options.ValidateOnStart();

        services.AddScoped<KnowledgeBase>();
        services.AddScoped<HealthMarket.Contracts.IPersonalData, AssistantPersonalData>();
        services.AddValidatorsFromAssemblyContaining<AssistantModule>(includeInternalTypes: true);
    }

    public void MapEndpoints(IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/assistant").WithTags(Tags.Assistant).RequireAuthorization(Policies.Customer).RequireRateLimiting(RateLimitPolicies.User);

        g.MapPost("/conversations", async (ICurrentUser me, IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var id = await conn.ExecuteScalarAsync<Guid>(new CommandDefinition(
                "INSERT INTO assistant.conversation (user_id) VALUES (@me) RETURNING id", new { me = me.Id }, cancellationToken: ct));
            return Results.Created($"/api/v1/assistant/conversations/{id}", new { id });
        });

        g.MapGet("/conversations/{id:guid}/messages", async (Guid id, ICurrentUser me, IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var rows = await conn.QueryAsync<HistoryItem>(new CommandDefinition("""
                SELECT m.id, m.role, m.content, m.red_flag, m.created_at FROM assistant.message m
                JOIN assistant.conversation c ON c.id = m.conversation_id
                WHERE m.conversation_id = @id AND c.user_id = @me ORDER BY m.id
                """, new { id, me = me.Id }, cancellationToken: ct));
            return Results.Ok(rows.AsList());
        });

        g.MapPost("/conversations/{id:guid}/messages", Ask).Validate<AskMessage>()
            .WithSummary("Ask a health question. Multilingual emergency detection runs before any AI; the assistant never prescribes or diagnoses");

        g.MapPost("/messages/{messageId:long}/feedback", async (long messageId, Feedback req, ICurrentUser me, IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var n = await conn.ExecuteAsync(new CommandDefinition("""
                INSERT INTO assistant.feedback (message_id, user_id, helpful, comment)
                SELECT m.id, @me, @Helpful, @Comment FROM assistant.message m JOIN assistant.conversation c ON c.id = m.conversation_id
                WHERE m.id = @messageId AND m.role = 'assistant' AND c.user_id = @me
                ON CONFLICT (message_id) DO UPDATE SET helpful = EXCLUDED.helpful, comment = EXCLUDED.comment, created_at = now()
                """, new { messageId, me = me.Id, req.Helpful, req.Comment }, cancellationToken: ct));
            return n == 0 ? Results.NotFound() : Results.NoContent();
        }).Validate<Feedback>();

        api.MapKnowledgeBaseEndpoints();
    }

    private static async Task<IResult> Ask(Guid id, AskMessage req, ICurrentUser me, IAssistantEngine engine, IDbConnectionFactory db,
        IOptions<AssistantOptions> options, IOptions<DeploymentOptions> deployment,
        TimeProvider clock, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var owns = await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT EXISTS (SELECT 1 FROM assistant.conversation WHERE id = @id AND user_id = @me)", new { id, me = me.Id }, cancellationToken: ct));
        if (!owns) return Error.NotFound("conversation_not_found", "Conversation not found.").ToProblem();

        var emergencyNumbers = await LoadEmergencyNumbersAsync(conn, deployment.Value, ct);

        // 1. Safety first: deterministic multilingual emergency detection, no model involved, never rate limited.
        if (RedFlags.Detect(req.Text, emergencyNumbers, req.Language) is { } flag)
        {
            var msgId = await StoreAsync(conn, id, req.Text, flag.Advice, flag.Category, null, "red_flag", ct);
            return Results.Ok(new AssistantReply(msgId, "emergency", flag.Advice, [], flag, OfferDoctor: false));
        }

        // 2. Daily cap (deployment local day).
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), deployment.Value.ResolveTimeZone()).DateTime);
        var used = await conn.ExecuteScalarAsync<int?>(new CommandDefinition(
            "SELECT messages FROM assistant.daily_usage WHERE user_id = @me AND day = @today", new { me = me.Id, today }, cancellationToken: ct)) ?? 0;
        if (used >= options.Value.MaxMessagesPerDay)
            return Error.Conflict("daily_limit", "You have reached today's assistant limit. You can book a doctor for more help.").ToProblem();

        // 3. Grounded answer (LLM or zero-LLM extractive).
        var answer = await engine.AnswerAsync(me.Id, id, req.Text, ct);
        if (answer is null)
            return Error.Unavailable("assistant_unavailable", "The assistant cannot answer that right now. You can book a doctor instead.").ToProblem();

        var providerName = (engine as ConfiguredAssistantEngine)?.ActiveProviderName ?? options.Value.Provider;
        var stored = await StoreAsync(conn, id, req.Text, answer.Text, null, answer, providerName, ct);
        await conn.ExecuteAsync(new CommandDefinition("""
            INSERT INTO assistant.daily_usage (user_id, day, messages, input_tokens, output_tokens) VALUES (@me, @today, 1, @InputTokens, @OutputTokens)
            ON CONFLICT (user_id, day) DO UPDATE SET messages = assistant.daily_usage.messages + 1,
                input_tokens = assistant.daily_usage.input_tokens + EXCLUDED.input_tokens,
                output_tokens = assistant.daily_usage.output_tokens + EXCLUDED.output_tokens
            """, new { me = me.Id, today, answer.InputTokens, answer.OutputTokens }, cancellationToken: ct));

        return Results.Ok(new AssistantReply(stored, "answer", answer.Text, answer.Citations, null, OfferDoctor: true));
    }

    private static async Task<string[]> LoadEmergencyNumbersAsync(Npgsql.NpgsqlConnection conn, DeploymentOptions deployment, CancellationToken ct)
    {
        var fromDb = await conn.ExecuteScalarAsync<string[]?>(new CommandDefinition("""
            SELECT emergency_numbers
            FROM geo.region
            WHERE is_live AND emergency_numbers IS NOT NULL AND cardinality(emergency_numbers) > 0
            ORDER BY CASE kind WHEN 'city' THEN 1 WHEN 'state' THEN 2 WHEN 'country' THEN 3 ELSE 4 END, id
            LIMIT 1
            """, cancellationToken: ct));
        return fromDb is { Length: > 0 } ? fromDb : deployment.DefaultEmergencyNumbers;
    }

    private static async Task<long> StoreAsync(Npgsql.NpgsqlConnection conn, Guid conversationId, string question, string reply, string? redFlag,
        EngineAnswer? answer, string? engineProvider, CancellationToken ct) =>
        await conn.ExecuteScalarAsync<long>(new CommandDefinition("""
            INSERT INTO assistant.message (conversation_id, role, content) VALUES (@conversationId, 'user', @question);
            INSERT INTO assistant.message (conversation_id, role, content, red_flag, model, input_tokens, output_tokens, citations, escalated, guardrail_triggered, engine_provider)
            VALUES (@conversationId, 'assistant', @reply, @redFlag, @model, @inputTokens, @outputTokens, @citations::jsonb, @escalated, @guardrailTriggered, @engineProvider)
            RETURNING id;
            """, new
        {
            conversationId, question, reply, redFlag,
            model = answer?.Model, inputTokens = answer?.InputTokens, outputTokens = answer?.OutputTokens,
            citations = answer is null ? null : System.Text.Json.JsonSerializer.Serialize(answer.Citations),
            escalated = answer?.Escalate ?? redFlag is not null,
            guardrailTriggered = answer?.GuardrailTriggered ?? false,
            engineProvider
        }, cancellationToken: ct));
}

internal sealed class ConfiguredAssistantEngine(
    IIntegrationSettings settings,
    IOptions<AssistantOptions> options,
    ClaudeAssistantEngine claude,
    OpenAiCompatibleAssistantEngine openAi,
    ExtractiveAssistantEngine extractive,
    DisabledAssistantEngine disabled) : IAssistantEngine
{
    public string ActiveProviderName
    {
        get
        {
            var mode = (settings.Get(IntegrationCatalog.Assistant, "provider") ?? options.Value.Provider ?? "disabled").Trim().ToLowerInvariant();
            return mode switch
            {
                "claude" => settings.IsConfigured(IntegrationCatalog.Anthropic) ? "claude" : "disabled",
                "openai_compatible" => IsOpenAiConfigured() ? "openai_compatible" : "disabled",
                "extractive" => "extractive",
                _ => "disabled"
            };
        }
    }

    private bool IsOpenAiConfigured() =>
        settings.IsConfigured(IntegrationCatalog.OpenAiCompatible)
        || (!string.IsNullOrWhiteSpace(options.Value.OpenAiBaseUrl) && !string.IsNullOrWhiteSpace(options.Value.OpenAiModel));

    public Task<EngineAnswer?> AnswerAsync(Guid userId, Guid conversationId, string question, CancellationToken ct) =>
        (ActiveProviderName switch
        {
            "claude" => (IAssistantEngine)claude,
            "openai_compatible" => openAi,
            "extractive" => extractive,
            _ => disabled
        }).AnswerAsync(userId, conversationId, question, ct);
}

internal sealed class DisabledAssistantEngine : IAssistantEngine
{
    public Task<EngineAnswer?> AnswerAsync(Guid userId, Guid conversationId, string question, CancellationToken ct) => Task.FromResult<EngineAnswer?>(null);
}
