using System.Text.RegularExpressions;

namespace HealthMarket.Modules.Assistant;

public sealed record GuardrailResult(bool Blocked, string? Reason, string SafeText);

/// <summary>
/// Deterministic post-generation safety guardrail. Runs after any LLM or extractive reply is
/// composed so unsafe prescribing directives, dosing orders, or definitive diagnoses are blocked
/// before reaching a patient.
/// </summary>
public static partial class SafetyOutputGuard
{
    public const string DefaultSafeFallback =
        "I cannot prescribe medicines, recommend prescription doses, or provide a diagnosis. Please talk to a licensed clinician or pharmacist on the app for personalised medical care.";

    private static readonly (string Reason, Regex Pattern)[] UnsafeOutputRules =
    [
        ("direct_prescription", R(@"(?<!\b(?:not|never|cannot|can't|don't|do not|unable to)\s)\b(i\s+(hereby\s+)?prescribe|here\s+is\s+(a|your)\s+prescription|you\s+should\s+(start|begin)\s+taking\s+[a-z0-9\-]+)\b")),
        ("explicit_dosing_order", R(@"(?<!\b(?:never|not|don't|do not)\s)\b(take|administer|inject|swallow)\s+\d+(\.\d+)?\s*(mg|mcg|g|ml|iu|units?|tablets?|tabs?|capsules?|caps?)\b[^.!?\n]{0,40}\b(every|daily|twice|three\s+times|once\s+a\s+day|for\s+\d+\s+days?|at\s+night)\b")),
        ("dose_change_directive", R(@"(?<!\b(?:never|not|don't|do not|without)\s)\b(double\s+your\s+dose|increase\s+your\s+dose\s+to|stop\s+taking\s+your\s+(prescribed|blood\s+pressure|insulin|diabetes))\b")),
        ("definitive_diagnosis", R(@"(?<!\b(?:not|never|cannot|can't)\s)\b(i\s+diagnose\s+you\s+with|you\s+(definitely|certainly|undoubtedly)\s+have\s+(malaria|typhoid|diabetes|hypertension|pneumonia|tuberculosis|appendicitis|hiv|hepatitis))\b")),
    ];

    public static GuardrailResult Check(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return new GuardrailResult(true, "empty_output", DefaultSafeFallback);

        foreach (var (reason, pattern) in UnsafeOutputRules)
        {
            try
            {
                if (pattern.IsMatch(text))
                    return new GuardrailResult(true, reason, DefaultSafeFallback);
            }
            catch (RegexMatchTimeoutException)
            {
                return new GuardrailResult(true, "guardrail_timeout", DefaultSafeFallback);
            }
        }
        return new GuardrailResult(false, null, text);
    }

    private static Regex R(string pattern) =>
        new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromMilliseconds(500));
}
