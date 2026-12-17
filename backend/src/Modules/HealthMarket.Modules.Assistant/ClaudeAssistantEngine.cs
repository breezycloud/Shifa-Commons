using System.Text.Json;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta.Messages;
using HealthMarket.BuildingBlocks;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.BuildingBlocks.Integrations;
using HealthMarket.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HealthMarket.Modules.Assistant;

/// <summary>
/// Grounded health information with Claude: retrieve approved knowledge, answer only from it,
/// cite it, escalate when a clinician is needed. Structured output keeps the reply machine-checkable;
/// server-side fallbacks re-serve a safety-classifier refusal on another model instead of failing.
/// </summary>
internal sealed class ClaudeAssistantEngine(
    KnowledgeBase knowledge,
    IHealthContext health,
    IDbConnectionFactory db,
    IOptions<AssistantOptions> options,
    IOptions<DeploymentOptions> deployment,
    IHttpClientFactory httpClients,
    IIntegrationSettings settings,
    ILogger<ClaudeAssistantEngine> log) : IAssistantEngine
{
    private static readonly IReadOnlyDictionary<string, JsonElement> Schema = new Dictionary<string, JsonElement>
    {
        ["type"] = JsonSerializer.SerializeToElement("object"),
        ["properties"] = JsonSerializer.SerializeToElement(new
        {
            answer = new { type = "string" },
            citations = new { type = "array", items = new { type = "integer" } },
            escalate = new { type = "boolean" }
        }),
        ["required"] = JsonSerializer.SerializeToElement(new[] { "answer", "citations", "escalate" }),
        ["additionalProperties"] = JsonSerializer.SerializeToElement(false),
    };

    public const string HttpClientName = "anthropic";

    internal static MessageCreateParams BuildRequest(AssistantOptions o, List<BetaMessageParam> messages, string? model = null, DeploymentOptions? deploymentOptions = null) => new()
    {
        Model = model ?? o.Model,
        MaxTokens = o.MaxOutputTokens,
        Betas = ["server-side-fallback-2026-07-01"],
        Fallbacks = new Default(),   // "default": server-side fallback routed by refusal category
        System = new List<BetaTextBlockParam>
        {
            new()
            {
                Text = AssistantGrounding.BuildSystemPrompt(deploymentOptions ?? new DeploymentOptions()),
                CacheControl = new BetaCacheControlEphemeral()
            }
        },
        OutputConfig = new BetaOutputConfig
        {
            Effort = o.Effort switch { "low" => Effort.Low, "high" => Effort.High, _ => Effort.Medium },
            Format = new BetaJsonOutputFormat { Schema = Schema },
        },
        Messages = messages,
    };

    public async Task<EngineAnswer?> AnswerAsync(Guid userId, Guid conversationId, string question, CancellationToken ct)
    {
        var o = options.Value;
        var grounding = await AssistantGrounding.PrepareAsync(knowledge, health, db, userId, conversationId, question, o.RetrievedSections, o.HistoryMessages, ct);

        var messages = new List<BetaMessageParam>();
        foreach (var (role, content) in grounding.History)
            messages.Add(new BetaMessageParam { Role = role == "user" ? Role.User : Role.Assistant, Content = content });
        messages.Add(new BetaMessageParam { Role = Role.User, Content = grounding.UserTurn });

        var apiKey = settings.Get(IntegrationCatalog.Anthropic, "apiKey") ?? throw new InvalidOperationException("The assistant is not set up: add the Claude API key in the operations console.");
        var model = settings.Get(IntegrationCatalog.Anthropic, "model");
        AnthropicClient client = new() { ApiKey = apiKey, HttpClient = httpClients.CreateClient(HttpClientName), MaxRetries = 2 };
        BetaMessage response;
        try
        {
            response = await client.Beta.Messages.Create(BuildRequest(o, messages, model, deployment.Value), ct);
        }
        catch (AnthropicApiException ex)
        {
            log.LogError(ex, "Claude request failed for conversation {ConversationId}", conversationId);
            return null;
        }

        if (response.StopReason == "refusal")
        {
            log.LogWarning("Claude refused (after fallback) for conversation {ConversationId}: {Category}", conversationId, response.StopDetails?.Category);
            return null;
        }
        if (response.StopReason == "max_tokens")
        {
            log.LogWarning("Claude answer truncated for conversation {ConversationId}", conversationId);
            return null;
        }

        var json = string.Concat(response.Content.Select(b => b.TryPickText(out var t) ? t.Text : ""));
        var answer = AssistantGrounding.FinalizeStructured(
            json,
            grounding.Sources,
            response.Model,
            (int)response.Usage.InputTokens,
            (int)response.Usage.OutputTokens,
            deployment.Value.DefaultEmergencyNumbers,
            out var guardrailTriggered);

        if (guardrailTriggered)
            log.LogWarning("SafetyOutputGuard blocked unsafe Claude output for conversation {ConversationId}", conversationId);

        return answer;
    }
}
