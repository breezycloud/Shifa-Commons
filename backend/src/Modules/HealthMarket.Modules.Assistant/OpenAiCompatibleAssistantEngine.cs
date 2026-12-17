using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using HealthMarket.BuildingBlocks;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.BuildingBlocks.Integrations;
using HealthMarket.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HealthMarket.Modules.Assistant;

/// <summary>Optional dense embedding provider used for hybrid pgvector RAG when configured.</summary>
public interface IEmbeddingProvider
{
    bool IsConfigured { get; }
    string? ModelName { get; }
    Task<float[]?> EmbedAsync(string text, CancellationToken ct);
}

internal sealed class OpenAiCompatibleEmbeddingProvider(
    IHttpClientFactory httpClients,
    IIntegrationSettings settings,
    IOptions<AssistantOptions> options,
    ILogger<OpenAiCompatibleEmbeddingProvider> log) : IEmbeddingProvider
{
    public const string HttpClientName = "openai_compatible";

    private string BaseUrl => (settings.Get(IntegrationCatalog.OpenAiCompatible, "baseUrl") ?? options.Value.OpenAiBaseUrl ?? "").Trim().TrimEnd('/');
    private string? ApiKey => settings.Get(IntegrationCatalog.OpenAiCompatible, "apiKey") ?? (string.IsNullOrWhiteSpace(options.Value.OpenAiApiKey) ? null : options.Value.OpenAiApiKey);
    private string? EmbeddingModel => settings.Get(IntegrationCatalog.OpenAiCompatible, "embeddingModel") ?? (string.IsNullOrWhiteSpace(options.Value.EmbeddingModel) ? null : options.Value.EmbeddingModel);
    private bool AllowLocal => string.Equals(settings.Get(IntegrationCatalog.OpenAiCompatible, "allowInsecureLocal"), "true", StringComparison.OrdinalIgnoreCase)
                               || options.Value.AllowInsecureLocalBaseUrl;

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(BaseUrl)
        && !string.IsNullOrWhiteSpace(EmbeddingModel)
        && IntegrationAdmin.IsSafeEndpointUrl(BaseUrl, AllowLocal);

    public string? ModelName => EmbeddingModel;

    public async Task<float[]?> EmbedAsync(string text, CancellationToken ct)
    {
        if (!IsConfigured || string.IsNullOrWhiteSpace(text)) return null;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/embeddings")
            {
                Content = JsonContent.Create(new { model = EmbeddingModel, input = text })
            };
            if (!string.IsNullOrWhiteSpace(ApiKey))
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ApiKey);
            using var res = await httpClients.CreateClient(HttpClientName).SendAsync(req, ct);
            if (!res.IsSuccessStatusCode)
            {
                log.LogWarning("Embedding request failed with HTTP {Status}", (int)res.StatusCode);
                return null;
            }
            var payload = await res.Content.ReadFromJsonAsync<EmbeddingResponse>(ct);
            return payload?.Data?.FirstOrDefault()?.Embedding;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            log.LogWarning(ex, "Embedding request failed; falling back to full-text search");
            return null;
        }
    }

    private sealed record EmbeddingResponse([property: JsonPropertyName("data")] List<EmbeddingItem>? Data);
    private sealed record EmbeddingItem([property: JsonPropertyName("embedding")] float[] Embedding);
}

/// <summary>
/// Vendor-neutral OpenAI-compatible chat completions engine (Ollama, vLLM, LocalAI, regional sovereign endpoints).
/// Shares identical RAG grounding, citation validation, and post-generation safety checks with Claude.
/// </summary>
internal sealed class OpenAiCompatibleAssistantEngine(
    KnowledgeBase knowledge,
    IHealthContext health,
    IDbConnectionFactory db,
    IOptions<AssistantOptions> options,
    IOptions<DeploymentOptions> deployment,
    IHttpClientFactory httpClients,
    IIntegrationSettings settings,
    ILogger<OpenAiCompatibleAssistantEngine> log) : IAssistantEngine
{
    public const string HttpClientName = "openai_compatible";

    internal static object BuildPayload(string model, int maxTokens, string systemPrompt, IReadOnlyList<(string Role, string Content)> history, string userTurn)
    {
        var messages = new List<object> { new { role = "system", content = systemPrompt } };
        foreach (var (role, content) in history)
            messages.Add(new { role = role == "user" ? "user" : "assistant", content });
        messages.Add(new { role = "user", content = userTurn });

        return new
        {
            model,
            messages,
            temperature = 0.1,
            max_tokens = maxTokens,
            response_format = new { type = "json_object" }
        };
    }

    public async Task<EngineAnswer?> AnswerAsync(Guid userId, Guid conversationId, string question, CancellationToken ct)
    {
        var o = options.Value;
        var baseUrl = (settings.Get(IntegrationCatalog.OpenAiCompatible, "baseUrl") ?? o.OpenAiBaseUrl ?? "").Trim().TrimEnd('/');
        var model = settings.Get(IntegrationCatalog.OpenAiCompatible, "model") ?? o.OpenAiModel;
        var apiKey = settings.Get(IntegrationCatalog.OpenAiCompatible, "apiKey") ?? o.OpenAiApiKey;
        var allowLocal = string.Equals(settings.Get(IntegrationCatalog.OpenAiCompatible, "allowInsecureLocal"), "true", StringComparison.OrdinalIgnoreCase)
                         || o.AllowInsecureLocalBaseUrl;

        if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(model) || !IntegrationAdmin.IsSafeEndpointUrl(baseUrl, allowLocal))
        {
            log.LogWarning("OpenAI-compatible assistant is selected but baseUrl/model is missing or unsafe.");
            return null;
        }

        var grounding = await AssistantGrounding.PrepareAsync(knowledge, health, db, userId, conversationId, question, o.RetrievedSections, o.HistoryMessages, ct);
        var systemPrompt = AssistantGrounding.BuildSystemPrompt(deployment.Value);
        var payload = BuildPayload(model, o.MaxOutputTokens, systemPrompt, grounding.History, grounding.UserTurn);

        using var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/chat/completions")
        {
            Content = JsonContent.Create(payload)
        };
        if (!string.IsNullOrWhiteSpace(apiKey))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

        ChatCompletionResponse? parsed;
        try
        {
            using var res = await httpClients.CreateClient(HttpClientName).SendAsync(req, ct);
            if (!res.IsSuccessStatusCode)
            {
                log.LogError("OpenAI-compatible endpoint returned HTTP {Status} for conversation {ConversationId}", (int)res.StatusCode, conversationId);
                return null;
            }
            parsed = await res.Content.ReadFromJsonAsync<ChatCompletionResponse>(ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            log.LogError(ex, "OpenAI-compatible request failed for conversation {ConversationId}", conversationId);
            return null;
        }

        var rawText = parsed?.Choices?.FirstOrDefault()?.Message?.Content;
        if (string.IsNullOrWhiteSpace(rawText)) return null;

        var answer = AssistantGrounding.FinalizeStructured(
            rawText,
            grounding.Sources,
            parsed?.Model ?? model,
            parsed?.Usage?.PromptTokens ?? 0,
            parsed?.Usage?.CompletionTokens ?? 0,
            deployment.Value.DefaultEmergencyNumbers,
            out var guardrailTriggered);

        if (guardrailTriggered)
            log.LogWarning("SafetyOutputGuard blocked unsafe OpenAI-compatible output for conversation {ConversationId}", conversationId);

        return answer;
    }

    private sealed record ChatCompletionResponse(
        [property: JsonPropertyName("model")] string? Model,
        [property: JsonPropertyName("choices")] List<Choice>? Choices,
        [property: JsonPropertyName("usage")] UsageInfo? Usage);
    private sealed record Choice([property: JsonPropertyName("message")] ChoiceMessage? Message);
    private sealed record ChoiceMessage([property: JsonPropertyName("content")] string? Content);
    private sealed record UsageInfo(
        [property: JsonPropertyName("prompt_tokens")] int PromptTokens,
        [property: JsonPropertyName("completion_tokens")] int CompletionTokens);
}
