using System.Text;
using System.Text.RegularExpressions;
using Dapper;
using FluentValidation;
using HealthMarket.BuildingBlocks.Auditing;
using HealthMarket.BuildingBlocks.Auth;
using HealthMarket.BuildingBlocks.Data;
using HealthMarket.BuildingBlocks.Http;
using HealthMarket.BuildingBlocks.Results;
using HealthMarket.BuildingBlocks.Validation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;

namespace HealthMarket.Modules.Assistant;

public sealed record NewDocument(string Title, string Source, string? Locale, string Content);
public sealed record DocumentRow(Guid Id, string Title, string Source, string Locale, int Version, string Status, int Sections,
                                 DateTimeOffset CreatedAt, DateTimeOffset? ApprovedAt);
public sealed record ReviewItem(long MessageId, Guid ConversationId, string Answer, string? RedFlag, bool? Helpful, string? Comment,
                                DateTimeOffset CreatedAt, bool GuardrailTriggered = false, string? EngineProvider = null);

internal sealed record RetrievedSection(long Id, string Title, string Source, string? Heading, string Content);

internal sealed class NewDocumentValidator : AbstractValidator<NewDocument>
{
    public NewDocumentValidator()
    {
        RuleFor(x => x.Title).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Source).NotEmpty().MaximumLength(300).WithMessage("Name the clinical source, e.g. 'FMoH National Malaria Guidelines (2020)'.");
        RuleFor(x => x.Content).NotEmpty().MaximumLength(500_000);
    }
}

/// <summary>
/// Clinician-approved knowledge base. Only approved documents are ever retrieved.
/// Hybrid retrieval combines PostgreSQL 'english' FTS, stopword-filtered 'simple' FTS
/// (supporting Hausa/Yoruba/Igbo/Pidgin and drug names), and optional pgvector cosine
/// similarity fused via Reciprocal Rank Fusion (RRF).
/// </summary>
internal sealed class KnowledgeBase(
    IDbConnectionFactory db,
    IEmbeddingProvider? embeddings = null,
    ILogger<KnowledgeBase>? log = null)
{
    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "and", "for", "that", "this", "with", "from", "have", "has", "had", "what", "when",
        "where", "which", "who", "whom", "why", "how", "can", "could", "should", "would", "will",
        "are", "was", "were", "been", "being", "you", "your", "they", "their", "them", "our",
        "not", "but", "into", "about", "after", "before", "does", "did", "doing", "take", "taking",
        "use", "using", "many", "much", "some", "any", "all", "very", "more", "most", "causes",
        "cause", "tell", "say", "mean", "means", "help", "please", "need", "want"
    };

    private static readonly Regex TokenRx = new(@"[\p{L}\p{N}]{3,}", RegexOptions.Compiled);

    internal static string? BuildSimpleTsQuery(string question)
    {
        var tokens = TokenRx.Matches(RedFlags.NormalizeForMatch(question))
            .Select(m => m.Value)
            .Where(t => !StopWords.Contains(t))
            .Distinct(StringComparer.Ordinal)
            .Take(12)
            .ToArray();
        return tokens.Length == 0 ? null : string.Join(" | ", tokens);
    }

    public async Task<IReadOnlyList<RetrievedSection>> RetrieveAsync(string question, int limit, CancellationToken ct)
    {
        var candidateLimit = Math.Max(limit * 3, 12);
        var simpleQuery = BuildSimpleTsQuery(question);

        await using var conn = await db.OpenAsync(ct);

        var enHits = (await conn.QueryAsync<RetrievedSection>(new CommandDefinition("""
            WITH q AS (
                SELECT to_tsquery('english', nullif(replace(plainto_tsquery('english', @question)::text, ' & ', ' | '), '')) AS query
            )
            SELECT s.id, d.title, d.source, s.heading, s.content
            FROM assistant.kb_section s
            JOIN assistant.kb_document d ON d.id = s.doc_id AND d.status = 'approved'
            CROSS JOIN q
            WHERE q.query IS NOT NULL AND s.tsv @@ q.query
            ORDER BY ts_rank_cd(s.tsv, q.query) DESC, s.id
            LIMIT @candidateLimit
            """, new { question, candidateLimit }, cancellationToken: ct))).AsList();

        var simpleHits = simpleQuery is null
            ? []
            : (await conn.QueryAsync<RetrievedSection>(new CommandDefinition("""
                WITH q AS (SELECT to_tsquery('simple', @simpleQuery) AS query)
                SELECT s.id, d.title, d.source, s.heading, s.content
                FROM assistant.kb_section s
                JOIN assistant.kb_document d ON d.id = s.doc_id AND d.status = 'approved'
                CROSS JOIN q
                WHERE s.tsv_simple @@ q.query
                ORDER BY ts_rank_cd(s.tsv_simple, q.query) DESC, s.id
                LIMIT @candidateLimit
                """, new { simpleQuery, candidateLimit }, cancellationToken: ct))).AsList();

        IReadOnlyList<RetrievedSection> vectorHits = [];
        if (embeddings is { IsConfigured: true, ModelName: { Length: > 0 } modelName })
        {
            try
            {
                var hasTable = await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
                    "SELECT to_regclass('assistant.kb_section_embedding') IS NOT NULL", cancellationToken: ct));
                if (hasTable && await embeddings.EmbedAsync(question, ct) is { Length: > 0 } qVec)
                {
                    var vecLiteral = FormatVector(qVec);
                    vectorHits = (await conn.QueryAsync<RetrievedSection>(new CommandDefinition("""
                        SELECT s.id, d.title, d.source, s.heading, s.content
                        FROM assistant.kb_section_embedding e
                        JOIN assistant.kb_section s ON s.id = e.section_id
                        JOIN assistant.kb_document d ON d.id = s.doc_id AND d.status = 'approved'
                        WHERE e.model = @modelName AND e.dims = @dims
                        ORDER BY e.embedding <=> @vecLiteral::vector, s.id
                        LIMIT @candidateLimit
                        """, new { modelName, dims = qVec.Length, vecLiteral, candidateLimit }, cancellationToken: ct))).AsList();
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log?.LogWarning(ex, "pgvector similarity retrieval failed; continuing with full-text search results");
            }
        }

        return FuseRrf(limit, enHits, simpleHits, vectorHits);
    }

    internal static IReadOnlyList<RetrievedSection> FuseRrf(int limit, params IReadOnlyList<RetrievedSection>[] lists)
    {
        const double k = 60.0;
        var scores = new Dictionary<long, (RetrievedSection Section, double Score)>();
        foreach (var list in lists)
        {
            for (var i = 0; i < list.Count; i++)
            {
                var sec = list[i];
                var rrf = 1.0 / (k + i + 1);
                scores[sec.Id] = scores.TryGetValue(sec.Id, out var cur)
                    ? (cur.Section, cur.Score + rrf)
                    : (sec, rrf);
            }
        }
        return scores.Values
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Section.Id)
            .Take(limit)
            .Select(x => x.Section)
            .ToList();
    }

    public async Task<int> IndexDocumentAsync(Guid docId, CancellationToken ct)
    {
        if (embeddings is not { IsConfigured: true, ModelName: { Length: > 0 } modelName }) return 0;
        await using var conn = await db.OpenAsync(ct);
        var hasTable = await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT to_regclass('assistant.kb_section_embedding') IS NOT NULL", cancellationToken: ct));
        if (!hasTable) return 0;

        var rows = (await conn.QueryAsync<(long Id, string? Heading, string Content)>(new CommandDefinition(
            "SELECT id, heading, content FROM assistant.kb_section WHERE doc_id = @docId ORDER BY ord",
            new { docId }, cancellationToken: ct))).AsList();

        var indexed = 0;
        foreach (var row in rows)
        {
            var input = string.IsNullOrWhiteSpace(row.Heading) ? row.Content : $"{row.Heading}\n{row.Content}";
            var vec = await embeddings.EmbedAsync(input, ct);
            if (vec is not { Length: > 0 }) continue;
            await conn.ExecuteAsync(new CommandDefinition("""
                INSERT INTO assistant.kb_section_embedding (section_id, model, dims, embedding, updated_at)
                VALUES (@id, @modelName, @dims, @vecLiteral::vector, now())
                ON CONFLICT (section_id) DO UPDATE
                SET model = EXCLUDED.model, dims = EXCLUDED.dims, embedding = EXCLUDED.embedding, updated_at = now()
                """, new { id = row.Id, modelName, dims = vec.Length, vecLiteral = FormatVector(vec) }, cancellationToken: ct));
            indexed++;
        }
        return indexed;
    }

    public async Task<int> ReindexApprovedAsync(CancellationToken ct)
    {
        if (embeddings is not { IsConfigured: true }) return 0;
        await using var conn = await db.OpenAsync(ct);
        var docIds = (await conn.QueryAsync<Guid>(new CommandDefinition(
            "SELECT id FROM assistant.kb_document WHERE status = 'approved'", cancellationToken: ct))).AsList();
        var total = 0;
        foreach (var id in docIds) total += await IndexDocumentAsync(id, ct);
        return total;
    }

    private static string FormatVector(float[] vec) =>
        "[" + string.Join(",", vec.Select(v => v.ToString("G9", System.Globalization.CultureInfo.InvariantCulture))) + "]";

    /// <summary>Splits on markdown headings, then on paragraphs so no section exceeds ~1500 characters.</summary>
    internal static List<(string? Heading, string Content)> Chunk(string content)
    {
        var sections = new List<(string? Heading, string Content)>();
        string? heading = null;
        var buffer = new StringBuilder();

        void Flush()
        {
            var text = buffer.ToString().Trim();
            buffer.Clear();
            if (text.Length == 0) return;
            foreach (var part in SplitLong(text)) sections.Add((heading, part));
        }

        foreach (var raw in content.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.StartsWith('#'))
            {
                Flush();
                heading = line.TrimStart('#').Trim();
                if (heading.Length > 200) heading = heading[..200];
                continue;
            }
            buffer.AppendLine(line);
        }
        Flush();
        return sections;
    }

    private static IEnumerable<string> SplitLong(string text)
    {
        const int max = 1500;
        if (text.Length <= max) { yield return text; yield break; }
        var current = new StringBuilder();
        foreach (var para in text.Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
        {
            if (current.Length > 0 && current.Length + para.Length + 2 > max)
            {
                yield return current.ToString().Trim();
                current.Clear();
            }
            if (para.Length > max)
            {
                foreach (var piece in para.Chunk(max)) yield return new string(piece).Trim();
                continue;
            }
            current.Append(para).Append("\n\n");
        }
        if (current.Length > 0) yield return current.ToString().Trim();
    }
}

/// <summary>Test seam for chunking and RRF fusion.</summary>
internal static class KnowledgeBaseAccess
{
    public static List<(string? Heading, string Content)> Chunk(string content) => KnowledgeBase.Chunk(content);
}

internal static class KnowledgeBaseEndpoints
{
    public static void MapKnowledgeBaseEndpoints(this IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/admin/assistant").WithTags(Tags.Admin).RequireAuthorization(Policies.ClinicalReviewer);

        g.MapGet("/documents", async (IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var rows = await conn.QueryAsync<DocumentRow>(new CommandDefinition("""
                SELECT d.id, d.title, d.source, d.locale, d.version, d.status,
                       (SELECT count(*)::int FROM assistant.kb_section s WHERE s.doc_id = d.id) AS sections, d.created_at, d.approved_at
                FROM assistant.kb_document d ORDER BY d.created_at DESC LIMIT 500
                """, cancellationToken: ct));
            return Results.Ok(rows.AsList());
        });

        g.MapPost("/documents", async (NewDocument req, IDbConnectionFactory db, KnowledgeBase kb, CancellationToken ct) =>
        {
            var sections = KnowledgeBase.Chunk(req.Content);
            if (sections.Count == 0) return Error.Validation("empty_document", "The document has no text.").ToProblem();
            await using var conn = await db.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var id = await conn.ExecuteScalarAsync<Guid>(new CommandDefinition("""
                INSERT INTO assistant.kb_document (title, source, locale) VALUES (@Title, @Source, coalesce(@Locale, 'en-NG')) RETURNING id
                """, req, tx, cancellationToken: ct));
            await conn.ExecuteAsync(new CommandDefinition("""
                INSERT INTO assistant.kb_section (doc_id, ord, heading, content)
                SELECT @id, x.ord, x.heading, x.content FROM unnest(@headings::text[], @contents::text[]) WITH ORDINALITY AS x(heading, content, ord)
                """, new { id, headings = sections.Select(s => s.Heading).ToArray(), contents = sections.Select(s => s.Content).ToArray() }, tx, cancellationToken: ct));
            await tx.CommitAsync(ct);
            await kb.IndexDocumentAsync(id, ct);
            return Results.Created($"/api/v1/admin/assistant/documents/{id}", new { id, sections = sections.Count, status = "draft" });
        }).Validate<NewDocument>().WithSummary("Add a draft knowledge document (markdown or plain text). It is not used until approved");

        g.MapPost("/documents/{id:guid}/approve", async (Guid id, ICurrentUser me, IDbConnectionFactory db, IAuditLog audit, KnowledgeBase kb, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var n = await conn.ExecuteAsync(new CommandDefinition("""
                UPDATE assistant.kb_document SET status = 'approved', approved_by = @me, approved_at = now() WHERE id = @id AND status = 'draft'
                """, new { id, me = me.Id }, tx, cancellationToken: ct));
            if (n == 0) return Error.Conflict("not_draft", "Only draft documents can be approved.").ToProblem();
            await audit.WriteAsync(conn, tx, new AuditEntry(me.Id, "kb.approve", "kb_document", id.ToString()), ct);
            await tx.CommitAsync(ct);
            await kb.IndexDocumentAsync(id, ct);
            return Results.NoContent();
        }).WithSummary("Clinical reviewer confirms the content is accurate; it becomes retrievable immediately");

        g.MapPost("/documents/{id:guid}/retire", async (Guid id, ICurrentUser me, IDbConnectionFactory db, IAuditLog audit, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var n = await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE assistant.kb_document SET status = 'retired', retired_at = now() WHERE id = @id AND status <> 'retired'", new { id }, tx, cancellationToken: ct));
            if (n == 0) return Results.NotFound();
            await audit.WriteAsync(conn, tx, new AuditEntry(me.Id, "kb.retire", "kb_document", id.ToString()), ct);
            await tx.CommitAsync(ct);
            return Results.NoContent();
        });

        g.MapPost("/reindex", async (KnowledgeBase kb, IEmbeddingProvider embeddings, CancellationToken ct) =>
        {
            if (!embeddings.IsConfigured)
                return Results.Ok(new { indexedSections = 0, embeddingModel = (string?)null, message = "No embedding model is configured; full-text search remains active." });
            var indexed = await kb.ReindexApprovedAsync(ct);
            return Results.Ok(new { indexedSections = indexed, embeddingModel = embeddings.ModelName });
        }).WithSummary("Generate or refresh pgvector embeddings for all approved KB sections");

        g.MapGet("/red-flags", () => Results.Ok(new
        {
            version = RedFlags.CatalogVersion,
            ruleCount = RedFlags.CatalogRules.Count,
            languages = RedFlags.CatalogRules.Select(r => r.Language).Distinct().OrderBy(l => l).ToArray(),
            categories = RedFlags.CatalogRules.Select(r => r.Category).Distinct().OrderBy(c => c).ToArray(),
            rules = RedFlags.CatalogRules
        })).WithSummary("Inspect the deterministic multilingual emergency red-flag rule catalog and review statuses");

        g.MapGet("/review", async (IDbConnectionFactory db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenAsync(ct);
            var rows = await conn.QueryAsync<ReviewItem>(new CommandDefinition("""
                SELECT m.id AS message_id, m.conversation_id, m.content AS answer, m.red_flag, f.helpful, f.comment,
                       m.created_at, m.guardrail_triggered, m.engine_provider
                FROM assistant.message m LEFT JOIN assistant.feedback f ON f.message_id = m.id
                WHERE m.role = 'assistant' AND (m.red_flag IS NOT NULL OR f.helpful = false OR m.escalated OR m.guardrail_triggered)
                ORDER BY m.created_at DESC LIMIT 200
                """, cancellationToken: ct));
            return Results.Ok(rows.AsList());
        }).WithSummary("Answers to review: emergencies, escalations, guardrail blocks, and answers patients marked unhelpful");
    }
}
