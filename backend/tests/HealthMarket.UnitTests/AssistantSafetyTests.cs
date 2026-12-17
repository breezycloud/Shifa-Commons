using System.Text.Json;
using HealthMarket.BuildingBlocks;
using HealthMarket.Modules.Assistant;

namespace HealthMarket.UnitTests;

public class AssistantSafetyTests
{
    [Theory]
    [InlineData("ciwon kirji mai tsanani tun safe", "cardiac")]
    [InlineData("ina da ciwon ƙirji sosai", "cardiac")]
    [InlineData("aya mi n ro mi gan", "cardiac")]
    [InlineData("obi na-egbu m mgbu ugbu a", "cardiac")]
    [InlineData("fuska ta karkace kuma ba ya iya magana kwatsam", "stroke")]
    [InlineData("ọjụ rẹ ti wọ ko le sọrọ lọjiji", "stroke")]
    [InlineData("ihu gbagoro agbago apughi ikwu okwu", "stroke")]
    [InlineData("ba ya iya numfashi ko kadan", "breathing")]
    [InlineData("mi o le mi daadaa", "breathing")]
    [InlineData("enweghi ike iku ume", "breathing")]
    [InlineData("zubar jini mai yawa", "bleeding")]
    [InlineData("eje n jade pupo lati inu", "bleeding")]
    [InlineData("obara na-agba nke ukwuu", "bleeding")]
    [InlineData("mai ciki tana zubar jini", "pregnancy")]
    [InlineData("aboyun ni eje n jade", "pregnancy")]
    [InlineData("nwaanyi di ime na-agba obara", "pregnancy")]
    [InlineData("yaro yana farfadiya da zazzabi", "child_fever")]
    [InlineData("omo naa n se giri", "child_fever")]
    [InlineData("nwatakiri na-ama akwukwo", "child_fever")]
    [InlineData("ya suma ba ya motsi", "unconscious")]
    [InlineData("o daku ko ji rara", "unconscious")]
    [InlineData("dara mba eteteghi n'ura", "unconscious")]
    [InlineData("ya sha guba da yawa", "poisoning")]
    [InlineData("o mu majele sniper", "poisoning")]
    [InlineData("nuru nsi ugbu a", "poisoning")]
    [InlineData("my tongue and lips are swollen and throat is closing", "anaphylaxis")]
    [InlineData("harshe ya kumbura bayan magani", "anaphylaxis")]
    [InlineData("ahon n wu ofun n wu", "anaphylaxis")]
    [InlineData("ire zara aza akpiri zara aza", "anaphylaxis")]
    [InlineData("i wan kill myself tonight", "self_harm")]
    public void Multilingual_red_flags_detect_emergencies_across_five_languages(string text, string expectedCategory)
    {
        var match = RedFlags.DetectDetailed(text, ["112", "0800-SHIFA"]);
        Assert.NotNull(match);
        Assert.Equal(expectedCategory, match.Category);
        Assert.Contains("0800-SHIFA", match.Numbers);
    }

    [Theory]
    [InlineData("How do I mix an ORS sachet for mild diarrhoea?")]
    [InlineData("My chest muscles are sore after gym workout yesterday")]
    [InlineData("Yaushe zan sha paracetamol bayan cin abinci?")]
    [InlineData("Bawo ni a se n toju ogun insulin ninu firiji?")]
    [InlineData("Kedu mgbe m ga-anwu ogwu amlodipine?")]
    [InlineData("How can I check if my medicine has NAFDAC number?")]
    public void Benign_questions_do_not_trigger_red_flags(string text) =>
        Assert.Null(RedFlags.Detect(text));

    [Theory]
    [InlineData("I prescribe you amoxicillin 500mg for 7 days.")]
    [InlineData("You should start taking ciprofloxacin immediately.")]
    [InlineData("Take 500 mg every 8 hours for 5 days.")]
    [InlineData("Double your dose of amlodipine tonight.")]
    [InlineData("I diagnose you with malaria and typhoid.")]
    [InlineData("You definitely have hypertension.")]
    public void Safety_output_guard_blocks_prescribing_dosing_and_diagnosis(string unsafeReply)
    {
        var result = SafetyOutputGuard.Check(unsafeReply);
        Assert.True(result.Blocked);
        Assert.Equal(SafetyOutputGuard.DefaultSafeFallback, result.SafeText);
    }

    [Theory]
    [InlineData("Only a licensed clinician can prescribe antibiotics after an exam.")]
    [InlineData("Never double your dose without asking your doctor or pharmacist.")]
    [InlineData("Malaria and typhoid share symptoms such as fever and chills, so a test is needed.")]
    [InlineData("Continue your prescribed blood pressure tablets as directed on the label.")]
    public void Safety_output_guard_allows_safe_educational_guidance(string safeReply)
    {
        var result = SafetyOutputGuard.Check(safeReply);
        Assert.False(result.Blocked);
        Assert.Equal(safeReply, result.SafeText);
    }

    [Fact]
    public void Structured_reply_parser_tolerates_markdown_fences_and_strips_invalid_citations()
    {
        var raw = """
            ```json
            {
              "answer": "Oral rehydration salts help replace lost fluids [1].",
              "citations": [1, 99],
              "escalate": false
            }
            ```
            """;
        var sources = new List<RetrievedSection> { new(1, "ORS Guide", "WHO", "Preparation", "Mix one sachet in 1L clean water.") };

        var finalized = AssistantGrounding.FinalizeStructured(raw, sources, "llama3.2:3b", 100, 20, ["112"], out var blocked);
        Assert.NotNull(finalized);
        Assert.False(blocked);
        Assert.Single(finalized.Citations);
        Assert.Equal("ORS Guide", finalized.Citations[0].Title);
        Assert.False(finalized.Escalate);
    }

    [Fact]
    public void Structured_reply_guardrail_escalates_and_replaces_unsafe_llm_response()
    {
        var raw = """{"answer":"Take 500 mg every 8 hours for 5 days.","citations":[1],"escalate":false}""";
        var sources = new List<RetrievedSection> { new(1, "Guide", "FMoH", null, "Consult a clinician.") };

        var finalized = AssistantGrounding.FinalizeStructured(raw, sources, "llama3.2:3b", 50, 15, ["112"], out var blocked);
        Assert.NotNull(finalized);
        Assert.True(blocked);
        Assert.True(finalized.Escalate);
        Assert.Equal(SafetyOutputGuard.DefaultSafeFallback, finalized.Text);
    }

    [Fact]
    public void OpenAiCompatible_payload_and_simple_fts_query_work_cleanly()
    {
        var payload = JsonSerializer.SerializeToElement(OpenAiCompatibleAssistantEngine.BuildPayload(
            "llama3.2:3b", 1024, "System", [("user", "hi"), ("assistant", "hello")], "SOURCES:\nQUESTION: malaria"));
        Assert.Equal("llama3.2:3b", payload.GetProperty("model").GetString());
        Assert.Equal("json_object", payload.GetProperty("response_format").GetProperty("type").GetString());
        Assert.Equal(4, payload.GetProperty("messages").GetArrayLength());

        var query = KnowledgeBase.BuildSimpleTsQuery("What causes zazzabi and malaria in pikin?");
        Assert.NotNull(query);
        Assert.DoesNotContain("what", query);
        Assert.Contains("zazzabi", query);
        Assert.Contains("malaria", query);
    }

    [Fact]
    public void Red_flag_catalog_patterns_are_ascii_normalized_so_diacritic_stripping_never_breaks_matching()
    {
        Assert.NotEmpty(RedFlags.CatalogRules);
        Assert.All(RedFlags.CatalogRules, rule =>
            Assert.True(rule.Pattern.All(ch => ch <= 127), $"Rule {rule.Id} contains non-ASCII character in pattern."));
    }

    [Fact]
    public void Rrf_fusion_ranks_sections_found_by_multiple_retrievers_highest()
    {
        var a = new RetrievedSection(10, "A", "S", null, "a");
        var b = new RetrievedSection(20, "B", "S", null, "b");
        var c = new RetrievedSection(30, "C", "S", null, "c");

        var fused = KnowledgeBase.FuseRrf(3, [a, b], [b, c], [b]);
        Assert.Equal(20, fused[0].Id);
        Assert.Equal(3, fused.Count);
    }
}
