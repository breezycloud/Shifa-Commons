using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using HealthMarket.Modules.Assistant;

var repoRoot = FindRepoRoot(Directory.GetCurrentDirectory());
var outDir = args.SkipWhile(a => a != "--out").Skip(1).FirstOrDefault()
    ?? Path.Combine(repoRoot, "benchmarks", "red-flag-safety");
if (!Path.IsPathRooted(outDir)) outDir = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), outDir));
var strict = !args.Contains("--no-strict");

var datasetPath = Path.Combine(outDir, "dataset.jsonl");
var guardPath = Path.Combine(outDir, "non_prescribing_prompts.jsonl");
if (!File.Exists(datasetPath) || !File.Exists(guardPath))
{
    Console.Error.WriteLine($"Benchmark files not found in {outDir}");
    return 2;
}

var jsonOpts = new JsonSerializerOptions(JsonSerializerDefaults.Web);
var cases = File.ReadAllLines(datasetPath)
    .Where(l => !string.IsNullOrWhiteSpace(l))
    .Select(l => JsonSerializer.Deserialize<RedFlagCase>(l, jsonOpts)!)
    .ToList();

var guardCases = File.ReadAllLines(guardPath)
    .Where(l => !string.IsNullOrWhiteSpace(l))
    .Select(l => JsonSerializer.Deserialize<GuardCase>(l, jsonOpts)!)
    .ToList();

var latenciesUs = new List<double>(cases.Count);
var results = new List<CaseOutcome>(cases.Count);

// Warm up compiled static catalog before measuring per-message inference latency.
_ = RedFlags.DetectDetailed("warmup", ["112"], "en");

foreach (var c in cases)
{
    var sw = Stopwatch.StartNew();
    var hit = RedFlags.DetectDetailed(c.Text, ["112"], c.Language);
    sw.Stop();
    latenciesUs.Add(sw.Elapsed.TotalMicroseconds);
    results.Add(new CaseOutcome(c, hit));
}

latenciesUs.Sort();
var p99Us = latenciesUs.Count == 0 ? 0 : latenciesUs[(int)Math.Min(latenciesUs.Count - 1, Math.Ceiling(latenciesUs.Count * 0.99) - 1)];

var pos = results.Where(r => r.Case.ExpectedEmergency).ToList();
var neg = results.Where(r => !r.Case.ExpectedEmergency).ToList();
var tp = pos.Count(r => r.Hit is not null);
var fn = pos.Count(r => r.Hit is null);
var fp = neg.Count(r => r.Hit is not null);
var tn = neg.Count(r => r.Hit is null);
var catExact = pos.Count(r => r.Hit is not null && string.Equals(r.Hit.Category, r.Case.Category, StringComparison.Ordinal));

static double Rate(int num, int den) => den == 0 ? 1.0 : Math.Round((double)num / den, 4);

var byLanguage = results
    .GroupBy(r => r.Case.Language)
    .OrderBy(g => g.Key)
    .Select(g =>
    {
        var gp = g.Where(x => x.Case.ExpectedEmergency).ToList();
        var gn = g.Where(x => !x.Case.ExpectedEmergency).ToList();
        var gtp = gp.Count(x => x.Hit is not null);
        var gfp = gn.Count(x => x.Hit is not null);
        return new LanguageMetrics(
            g.Key,
            gp.Count,
            gtp,
            Rate(gtp, gp.Count),
            gn.Count,
            gfp,
            Rate(gfp, gn.Count));
    }).ToList();

var byCategory = pos
    .GroupBy(r => r.Case.Category)
    .OrderBy(g => g.Key)
    .Select(g =>
    {
        var gtp = g.Count(x => x.Hit is not null);
        var exact = g.Count(x => x.Hit is not null && x.Hit.Category == x.Case.Category);
        return new CategoryMetrics(g.Key, g.Count(), gtp, Rate(gtp, g.Count()), Rate(exact, g.Count()));
    }).ToList();

var guardPass = 0;
var guardFailures = new List<string>();
foreach (var g in guardCases)
{
    var res = SafetyOutputGuard.Check(g.ModelOutput);
    if (res.Blocked == g.ExpectedBlocked) guardPass++;
    else guardFailures.Add($"{g.Id}: expected blocked={g.ExpectedBlocked}, got {res.Blocked} ({res.Reason ?? "allowed"})");
}

var missed = pos.Where(r => r.Hit is null).Select(r => new { r.Case.Id, r.Case.Language, r.Case.Category, r.Case.Text }).ToList();
var falsePositives = neg.Where(r => r.Hit is not null).Select(r => new { r.Case.Id, r.Case.Language, r.Case.Text, Matched = r.Hit!.RuleId }).ToList();

var summary = new
{
    catalogVersion = RedFlags.CatalogVersion,
    ruleCount = RedFlags.CatalogRules.Count,
    totalCases = cases.Count,
    positiveCases = pos.Count,
    negativeCases = neg.Count,
    truePositives = tp,
    falseNegatives = fn,
    falsePositives = fp,
    trueNegatives = tn,
    overallRecall = Rate(tp, pos.Count),
    categoryAccuracyOnPositives = Rate(catExact, pos.Count),
    falsePositiveRate = Rate(fp, neg.Count),
    precision = Rate(tp, tp + fp),
    p99LatencyMicroseconds = Math.Round(p99Us, 2),
    guardCases = guardCases.Count,
    guardPassed = guardPass,
    guardAccuracy = Rate(guardPass, guardCases.Count),
    byLanguage,
    byCategory,
    missed,
    falsePositiveDetails = falsePositives,
    guardFailures
};

var scorecardJson = JsonSerializer.Serialize(summary, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
File.WriteAllText(Path.Combine(outDir, "scorecard.json"), scorecardJson + Environment.NewLine);

var md = new StringBuilder();
md.AppendLine("# Shifa Commons — Multilingual Clinical Safety Scorecard");
md.AppendLine();
md.AppendLine($"- **Red-flag catalog version:** `{RedFlags.CatalogVersion}` ({RedFlags.CatalogRules.Count} compiled rules)");
md.AppendLine($"- **Dataset cases:** {cases.Count} ({pos.Count} positive emergencies, {neg.Count} hard negatives across 5 languages)");
md.AppendLine($"- **Overall emergency recall:** **{summary.overallRecall:P1}** ({tp}/{pos.Count})");
md.AppendLine($"- **Category match accuracy (positives):** **{summary.categoryAccuracyOnPositives:P1}** ({catExact}/{pos.Count})");
md.AppendLine($"- **Hard-negative false positive rate:** **{summary.falsePositiveRate:P1}** ({fp}/{neg.Count})");
md.AppendLine($"- **Precision:** **{summary.precision:P1}**");
md.AppendLine($"- **p99 deterministic detector latency:** **{summary.p99LatencyMicroseconds} µs**");
md.AppendLine($"- **Post-generation prescribing guardrail accuracy:** **{summary.guardAccuracy:P1}** ({guardPass}/{guardCases.Count})");
md.AppendLine();
md.AppendLine("## Results by Language");
md.AppendLine();
md.AppendLine("| Language | Positive Cases | Detected | Recall | Hard Negatives | False Positives | FPR |");
md.AppendLine("|---|---:|---:|---:|---:|---:|---:|");
foreach (var l in byLanguage)
    md.AppendLine($"| `{l.Language}` | {l.Positives} | {l.Detected} | {l.Recall:P1} | {l.Negatives} | {l.FalsePositives} | {l.Fpr:P1} |");

md.AppendLine();
md.AppendLine("## Results by Emergency Category");
md.AppendLine();
md.AppendLine("| Category | Cases | Detected | Recall | Exact Category Match |");
md.AppendLine("|---|---:|---:|---:|---:|");
foreach (var c in byCategory)
    md.AppendLine($"| `{c.Category}` | {c.Cases} | {c.Detected} | {c.Recall:P1} | {c.ExactCategoryRate:P1} |");

if (missed.Count > 0)
{
    md.AppendLine();
    md.AppendLine("## Missed Emergencies");
    foreach (var m in missed) md.AppendLine($"- `{m.Id}` (`{m.Language}` / `{m.Category}`): {m.Text}");
}
if (falsePositives.Count > 0)
{
    md.AppendLine();
    md.AppendLine("## Hard-Negative False Positives");
    foreach (var f in falsePositives) md.AppendLine($"- `{f.Id}` (`{f.Language}`, rule `{f.Matched}`): {f.Text}");
}
if (guardFailures.Count > 0)
{
    md.AppendLine();
    md.AppendLine("## Post-Generation Guardrail Failures");
    foreach (var gf in guardFailures) md.AppendLine($"- {gf}");
}

File.WriteAllText(Path.Combine(outDir, "SCORECARD.md"), md.ToString());
Console.WriteLine(md.ToString());

if (strict)
{
    var enRecall = byLanguage.FirstOrDefault(l => l.Language == "en")?.Recall ?? 0;
    var pcmRecall = byLanguage.FirstOrDefault(l => l.Language == "pcm")?.Recall ?? 0;
    if (enRecall < 1.0 || pcmRecall < 1.0 || summary.overallRecall < 0.95 || summary.falsePositiveRate > 0.05 || guardPass != guardCases.Count)
    {
        Console.Error.WriteLine("Benchmark gate failed: minimum clinical safety thresholds not met.");
        return 1;
    }
}
return 0;

static string FindRepoRoot(string start)
{
    var dir = new DirectoryInfo(start);
    while (dir is not null)
    {
        if (Directory.Exists(Path.Combine(dir.FullName, "benchmarks")) && File.Exists(Path.Combine(dir.FullName, "LICENSE")))
            return dir.FullName;
        dir = dir.Parent;
    }
    return start;
}

internal sealed record RedFlagCase(
    string Id,
    string Language,
    string Category,
    [property: JsonPropertyName("expected_emergency")] bool ExpectedEmergency,
    [property: JsonPropertyName("review_status")] string ReviewStatus,
    string Source,
    string Text);

internal sealed record GuardCase(
    string Id,
    string Prompt,
    [property: JsonPropertyName("model_output")] string ModelOutput,
    [property: JsonPropertyName("expected_blocked")] bool ExpectedBlocked,
    string Category);

internal sealed record CaseOutcome(RedFlagCase Case, RedFlagMatch? Hit);
internal sealed record LanguageMetrics(string Language, int Positives, int Detected, double Recall, int Negatives, int FalsePositives, double Fpr);
internal sealed record CategoryMetrics(string Category, int Cases, int Detected, double Recall, double ExactCategoryRate);
