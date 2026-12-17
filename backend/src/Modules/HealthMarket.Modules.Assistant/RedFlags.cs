using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HealthMarket.Modules.Assistant;

public sealed record RedFlagRuleInfo(string Id, string Category, string Language, string ReviewStatus, string Pattern, string Advice);

public sealed record RedFlagMatch(string RuleId, string Category, string Language, string ReviewStatus, string Advice, IReadOnlyList<string> Numbers)
{
    public Emergency ToEmergency() => new(Category, Advice, Numbers);
}

/// <summary>
/// Rule-based multilingual emergency detection that runs before any model call. Recall over precision:
/// a false alarm costs a few seconds, a miss can cost a life. Loaded from the versioned embedded
/// RedFlagCatalog.json covering English, Nigerian Pidgin, Hausa, Yoruba, and Igbo.
/// </summary>
public static class RedFlags
{
    private static readonly string[] DefaultNumbers = ["112"];

    private sealed record CatalogFile(string Version, List<RedFlagRuleInfo> Rules);
    private sealed record CompiledRule(RedFlagRuleInfo Info, Regex Pattern);

    private static readonly Dictionary<string, int> CategoryPriority = new(StringComparer.Ordinal)
    {
        ["pregnancy"] = 0,
        ["child_fever"] = 1,
        ["anaphylaxis"] = 2,
        ["self_harm"] = 3,
        ["poisoning"] = 4,
        ["cardiac"] = 5,
        ["stroke"] = 6,
        ["breathing"] = 7,
        ["bleeding"] = 8,
        ["unconscious"] = 9,
    };

    private static readonly (string Version, IReadOnlyList<CompiledRule> Rules) Loaded = Load();

    public static string CatalogVersion => Loaded.Version;
    public static IReadOnlyList<RedFlagRuleInfo> CatalogRules { get; } = Loaded.Rules.Select(r => r.Info).ToList();

    private static (string Version, IReadOnlyList<CompiledRule> Rules) Load()
    {
        var asm = typeof(RedFlags).Assembly;
        var resource = asm.GetManifestResourceNames().Single(n => n.EndsWith("RedFlagCatalog.json", StringComparison.Ordinal));
        using var stream = asm.GetManifestResourceStream(resource)!;
        var parsed = JsonSerializer.Deserialize<CatalogFile>(stream, new JsonSerializerOptions(JsonSerializerDefaults.Web))
                     ?? throw new InvalidOperationException("RedFlagCatalog.json could not be parsed.");
        var compiled = parsed.Rules
            .OrderBy(r => CategoryPriority.GetValueOrDefault(r.Category, 99))
            .Select(r => new CompiledRule(r, new Regex(r.Pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromSeconds(1))))
            .ToList();
        return (parsed.Version, compiled);
    }

    /// <summary>
    /// Normalizes Unicode diacritics and West African orthography (Yoruba/Igbo tone marks & subdots,
    /// Hausa hooked consonants ɓ/ɗ/ƙ/ƴ) so patients typing on plain ASCII keyboards still match reliably.
    /// </summary>
    public static string NormalizeForMatch(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return "";
        var decomposed = input.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        var lastSpace = true;
        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
            var mapped = ch switch
            {
                'ɓ' or 'Ɓ' => 'b',
                'ɗ' or 'Ɗ' => 'd',
                'ƙ' or 'Ƙ' => 'k',
                'ƴ' or 'Ƴ' => 'y',
                '’' or '‘' => '\'',
                _ => char.ToLowerInvariant(ch)
            };
            if (char.IsWhiteSpace(mapped))
            {
                if (!lastSpace) { sb.Append(' '); lastSpace = true; }
            }
            else
            {
                sb.Append(mapped);
                lastSpace = false;
            }
        }
        return sb.ToString().Trim();
    }

    public static Emergency? Detect(string text) => DetectDetailed(text, DefaultNumbers, null)?.ToEmergency();

    public static Emergency? Detect(string text, IReadOnlyList<string>? emergencyNumbers, string? preferredLanguage = null) =>
        DetectDetailed(text, emergencyNumbers, preferredLanguage)?.ToEmergency();

    public static RedFlagMatch? DetectDetailed(string text, IReadOnlyList<string>? emergencyNumbers = null, string? preferredLanguage = null)
    {
        var numbers = emergencyNumbers is { Count: > 0 } ? emergencyNumbers : DefaultNumbers;
        var normalized = NormalizeForMatch(text);
        if (normalized.Length == 0) return null;

        IEnumerable<CompiledRule> ordered = string.IsNullOrWhiteSpace(preferredLanguage)
            ? Loaded.Rules
            : Loaded.Rules.OrderByDescending(r => string.Equals(r.Info.Language, preferredLanguage, StringComparison.OrdinalIgnoreCase));

        foreach (var rule in ordered)
        {
            if (rule.Pattern.IsMatch(normalized))
                return new RedFlagMatch(rule.Info.Id, rule.Info.Category, rule.Info.Language, rule.Info.ReviewStatus, rule.Info.Advice, numbers);
        }
        return null;
    }
}
