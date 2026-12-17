using System.Globalization;
using System.Text;

namespace HealthMarket.BuildingBlocks.Text;

/// <summary>
/// Whether the name on a bank account looks like a person's or business's own. Used to flag, never to refuse: a relative's account is legitimate,
/// but money should only be sent to a different name once operations have said so.
/// Case, accents and punctuation are ignored; a shared name matches, so does a shared initial ("O. Ade" and "Olu Ade"), and so does a one-letter
/// spelling difference in a longer name ("Mohammed" and "Mohamed").
/// </summary>
public static class NameMatch
{
    private static readonly HashSet<string> Titles = ["MR", "MRS", "MS", "MISS", "DR", "PHARM", "PHARMACIST", "ENGR", "CHIEF", "ALHAJI", "ALHAJA", "MALLAM", "HON", "PROF", "LTD", "LIMITED", "NIG", "NIGERIA", "ENTERPRISES", "ENTERPRISE", "VENTURES", "PHARMACY", "PHARMACEUTICALS", "CHEMIST", "CHEMISTS", "DIAGNOSTICS", "LABORATORY", "LABS", "LAB", "CLINIC", "AND", "SONS", "CO", "THE"];

    public static bool Matches(string? known, string accountName) => known is not null && Matches([known], accountName);

    /// <summary>True when the account name shares a name (or initial) with any of the names we know for this person or business.</summary>
    public static bool Matches(IEnumerable<string?> known, string accountName)
    {
        var account = Words(accountName);
        foreach (var k in known)
        {
            if (string.IsNullOrWhiteSpace(k)) continue;
            var ours = Words(k);
            foreach (var a in account)
                foreach (var o in ours)
                    if (Same(a, o)) return true;
        }
        return false;
    }

    /// <summary>Upper case, no accents, punctuation as spaces, titles and company words dropped.</summary>
    public static string[] Words(string s)
    {
        var d = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        foreach (var ch in d)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (cat == UnicodeCategory.NonSpacingMark) continue;
            sb.Append(char.IsLetterOrDigit(ch) ? char.ToUpperInvariant(ch) : ' ');
        }
        return sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => !Titles.Contains(w)).ToArray();
    }

    private static bool Same(string a, string b)
    {
        if (a == b) return a.Length >= 2;
        if (a.Length == 1 || b.Length == 1) return a[0] == b[0];                 // an initial
        return a.Length >= 5 && b.Length >= 5 && Math.Abs(a.Length - b.Length) <= 1 && Distance(a, b) <= 1;
    }

    private static int Distance(string a, string b)
    {
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) prev[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (var j = 1; j <= b.Length; j++)
                cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }
}
