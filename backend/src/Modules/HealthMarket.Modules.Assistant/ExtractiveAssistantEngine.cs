using System.Text;
using HealthMarket.BuildingBlocks;
using Microsoft.Extensions.Options;

namespace HealthMarket.Modules.Assistant;

/// <summary>
/// Zero-LLM sovereign fallback engine: retrieves clinician-approved sections from PostgreSQL/pgvector
/// and returns grounded, cited excerpts verbatim without calling any external generative model.
/// </summary>
internal sealed class ExtractiveAssistantEngine(
    KnowledgeBase knowledge,
    IOptions<AssistantOptions> options,
    IOptions<DeploymentOptions> deployment) : IAssistantEngine
{
    public async Task<EngineAnswer?> AnswerAsync(Guid userId, Guid conversationId, string question, CancellationToken ct)
    {
        var sources = await knowledge.RetrieveAsync(question, Math.Min(options.Value.RetrievedSections, 3), ct);
        if (sources.Count == 0)
        {
            return new EngineAnswer(
                "I do not have an approved health guide matching that question yet. Speak with a licensed doctor or pharmacist on the app for personalised advice.",
                [],
                Escalate: true,
                Model: "extractive-kb",
                InputTokens: 0,
                OutputTokens: 0);
        }

        var top = sources.Take(2).ToList();
        var sb = new StringBuilder();
        sb.AppendLine("From clinician-approved health guidance (no generative AI used):");
        var citations = new List<Citation>();
        for (var i = 0; i < top.Count; i++)
        {
            var s = top[i];
            var excerpt = TrimExcerpt(s.Content, 420);
            var label = s.Heading is { Length: > 0 } h ? $"{s.Title} ({h})" : s.Title;
            sb.AppendLine($"[{i + 1}] {label}: {excerpt}");
            citations.Add(new Citation(i + 1, s.Title, s.Source, s.Heading));
        }

        var numbers = deployment.Value.DefaultEmergencyNumbers is { Length: > 0 }
            ? string.Join(" or ", deployment.Value.DefaultEmergencyNumbers)
            : "112";
        sb.Append($"This is general information, not a diagnosis or prescription. For emergencies call {numbers}.");

        var guard = SafetyOutputGuard.Check(sb.ToString().Trim());
        var finalCitations = guard.Blocked ? [] : citations;
        return new EngineAnswer(
            guard.SafeText,
            finalCitations,
            Escalate: guard.Blocked,
            Model: "extractive-kb",
            InputTokens: 0,
            OutputTokens: 0,
            guard.Blocked,
            guard.Reason);
    }

    private static string TrimExcerpt(string content, int maxChars)
    {
        var single = content.Replace("\r\n", " ").Replace('\n', ' ').Trim();
        if (single.Length <= maxChars) return single;
        var cut = single.LastIndexOf(' ', maxChars);
        if (cut < maxChars / 2) cut = maxChars;
        return single[..cut].TrimEnd(',', ';', ' ') + "…";
    }
}
