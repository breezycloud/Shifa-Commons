using System.Text;
using System.Text.Json;
using Dapper;
using HealthMarket.BuildingBlocks;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.Contracts;

namespace HealthMarket.Modules.Assistant;

internal sealed record GroundingInput(
    IReadOnlyList<RetrievedSection> Sources,
    HealthContext? Profile,
    IReadOnlyList<(string Role, string Content)> History,
    string UserTurn);

internal sealed record StructuredReply(string Answer, int[] Citations, bool Escalate);

internal static class AssistantGrounding
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    public static string BuildSystemPrompt(DeploymentOptions deployment)
    {
        var numbers = deployment.DefaultEmergencyNumbers is { Length: > 0 }
            ? string.Join(" or ", deployment.DefaultEmergencyNumbers)
            : "112";
        return $"""
            You are the health information assistant of {deployment.Name} (region: {deployment.RegionName}).
            You give general, educational health information to patients. You are not a doctor or pharmacist.

            Rules you must always follow:
            1. Answer only from the numbered SOURCES provided in the user's message. If the sources do not cover the question,
               say you do not have approved information on that and suggest speaking to a doctor or pharmacist on the app.
            2. Never diagnose. Never say a person "has" a condition. Describe possibilities and what a clinician would check.
            3. Never prescribe or recommend a specific prescription-only medicine, dose, or change to someone's medicines.
               For over-the-counter medicines, only repeat dosing that a source states, and tell them to follow the pack label.
            4. If anything suggests an emergency or something that needs a clinician soon (severe or worsening symptoms,
               pregnancy concerns, children under 5 with fever, possible interactions with their medicines), set escalate to true
               and say clearly that they should see a doctor or go to a hospital; for emergencies tell them to call {numbers}.
            5. Use the patient's health profile (if given) only to flag possible allergies or interactions, never to diagnose.
            6. Write plainly for an adult reader, in short paragraphs, under 200 words. No markdown headings.
            7. Respond strictly as JSON with keys "answer" (string), "citations" (integer array of source numbers used), and "escalate" (boolean).
               In "citations", list only the numbers of the sources you actually used. Do not cite sources you did not use.
            """;
    }

    public static async Task<GroundingInput> PrepareAsync(
        KnowledgeBase knowledge,
        IHealthContext health,
        IDbConnectionFactory db,
        Guid userId,
        Guid conversationId,
        string question,
        int retrievedSections,
        int historyMessages,
        CancellationToken ct)
    {
        var sources = await knowledge.RetrieveAsync(question, retrievedSections, ct);
        var profile = await health.GetForAssistantAsync(userId, ct);
        var history = await HistoryAsync(db, conversationId, historyMessages, ct);

        var turn = new StringBuilder();
        turn.AppendLine("SOURCES:");
        if (sources.Count == 0) turn.AppendLine("(none found for this question)");
        for (var i = 0; i < sources.Count; i++)
            turn.AppendLine($"[{i + 1}] {sources[i].Title}{(sources[i].Heading is { } h ? $" — {h}" : "")} ({sources[i].Source})\n{sources[i].Content}\n");
        if (profile is not null)
            turn.AppendLine($"PATIENT HEALTH PROFILE (shared with consent): allergies: {profile.Allergies ?? "none recorded"}; conditions: {profile.Conditions ?? "none recorded"}; " +
                            $"current medicines: {profile.Medications ?? "none recorded"}; genotype: {profile.Genotype ?? "unknown"}.");
        turn.AppendLine().Append("QUESTION: ").Append(question);

        return new GroundingInput(sources, profile, history, turn.ToString());
    }

    public static EngineAnswer? FinalizeStructured(
        string rawText,
        IReadOnlyList<RetrievedSection> sources,
        string model,
        int inputTokens,
        int outputTokens,
        IReadOnlyList<string>? emergencyNumbers,
        out bool guardrailTriggered)
    {
        guardrailTriggered = false;
        var parsed = ParseStructured(rawText);
        if (parsed is null || string.IsNullOrWhiteSpace(parsed.Answer)) return null;

        var citations = (parsed.Citations ?? []).Distinct().Where(i => i >= 1 && i <= sources.Count)
            .Select(i => new Citation(i, sources[i - 1].Title, sources[i - 1].Source, sources[i - 1].Heading)).ToList();

        var guard = SafetyOutputGuard.Check(parsed.Answer.Trim());
        guardrailTriggered = guard.Blocked;
        var finalText = guard.SafeText;
        var finalCitations = guard.Blocked ? [] : citations;
        var escalate = parsed.Escalate || finalCitations.Count == 0 || guard.Blocked || RedFlags.Detect(finalText, emergencyNumbers) is not null;

        return new EngineAnswer(finalText, finalCitations, escalate, model, inputTokens, outputTokens, guard.Blocked, guard.Reason);
    }

    internal static StructuredReply? ParseStructured(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var trimmed = raw.Trim();
        if (trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            var firstBrace = trimmed.IndexOf('{');
            var lastBrace = trimmed.LastIndexOf('}');
            if (firstBrace >= 0 && lastBrace > firstBrace)
                trimmed = trimmed[firstBrace..(lastBrace + 1)];
        }
        try
        {
            return JsonSerializer.Deserialize<StructuredReply>(trimmed, WebJson);
        }
        catch (JsonException)
        {
            var firstBrace = trimmed.IndexOf('{');
            var lastBrace = trimmed.LastIndexOf('}');
            if (firstBrace >= 0 && lastBrace > firstBrace)
            {
                try { return JsonSerializer.Deserialize<StructuredReply>(trimmed[firstBrace..(lastBrace + 1)], WebJson); }
                catch (JsonException) { return null; }
            }
            return null;
        }
    }

    public static async Task<List<(string Role, string Content)>> HistoryAsync(IDbConnectionFactory db, Guid conversationId, int limit, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var rows = (await conn.QueryAsync<(string Role, string Content)>(new CommandDefinition("""
            SELECT role, content FROM (
                SELECT id, role, content FROM assistant.message WHERE conversation_id = @conversationId ORDER BY id DESC LIMIT @limit
            ) recent ORDER BY id
            """, new { conversationId, limit }, cancellationToken: ct))).ToList();
        // Chat APIs require history to start with a user turn.
        while (rows.Count > 0 && rows[0].Role != "user") rows.RemoveAt(0);
        return rows;
    }
}
