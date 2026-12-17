using System.Net;
using System.Text.Json;
using Anthropic;
using Anthropic.Models.Beta.Messages;
using HealthMarket.Modules.Assistant;

namespace HealthMarket.UnitTests;

/// <summary>Checks the exact wire body the official SDK sends, without calling Anthropic.</summary>
public class AssistantRequestTests
{
    private sealed class Capture : HttpMessageHandler
    {
        public string? Body;
        public HttpRequestMessage? Request;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Request = request;
            Body = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent("""{"type":"error","error":{"type":"invalid_request_error","message":"captured"}}""", System.Text.Encoding.UTF8, "application/json")
            };
        }
    }

    [Fact]
    public async Task Request_opts_into_default_fallbacks_structured_output_and_cached_system_prompt()
    {
        var capture = new Capture();
        var client = new AnthropicClient { ApiKey = "test", HttpClient = new HttpClient(capture), MaxRetries = 0 };
        var request = ClaudeAssistantEngine.BuildRequest(new AssistantOptions(), [new BetaMessageParam { Role = Role.User, Content = "hello" }]);

        await Assert.ThrowsAnyAsync<Exception>(() => client.Beta.Messages.Create(request, TestContext.Current.CancellationToken));

        using var body = JsonDocument.Parse(capture.Body!);
        var root = body.RootElement;
        Assert.Equal("claude-opus-5-5", root.GetProperty("model").GetString());
        Assert.Equal("default", root.GetProperty("fallbacks").GetString());
        Assert.Equal("medium", root.GetProperty("output_config").GetProperty("effort").GetString());
        Assert.Equal("json_schema", root.GetProperty("output_config").GetProperty("format").GetProperty("type").GetString());
        Assert.Equal("ephemeral", root.GetProperty("system")[0].GetProperty("cache_control").GetProperty("type").GetString());
        Assert.False(root.TryGetProperty("thinking", out _));         // Opus 5.5: thinking is always on; never send disabled/budget
        Assert.False(root.TryGetProperty("temperature", out _));      // sampling params are rejected on current models
        Assert.Contains("server-side-fallback-2026-07-01", capture.Request!.Headers.GetValues("anthropic-beta").Single());
    }

    [Fact]
    public void Knowledge_documents_split_on_headings_and_long_paragraphs()
    {
        var doc = "# Malaria\nFever and chills.\n\n# Typhoid\n" + string.Join("\n\n", Enumerable.Repeat(new string('x', 900), 3));
        var sections = KnowledgeBaseAccess.Chunk(doc);
        Assert.Equal("Malaria", sections[0].Heading);
        Assert.All(sections, s => Assert.InRange(s.Content.Length, 1, 1500));
        Assert.True(sections.Count(s => s.Heading == "Typhoid") >= 2);
    }
}
