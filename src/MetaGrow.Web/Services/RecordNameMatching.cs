using System.Text.RegularExpressions;
using ApiModels;
using F23.StringSimilarity;
using Metagen.Shared.Models;

namespace MetaGrow.Web.Services;

public static class RecordNameMatching
{
    public static bool SameName(string? first, string? second) =>
        !string.IsNullOrWhiteSpace(first) &&
        string.Equals(CollapseSpaces(first), CollapseSpaces(second), StringComparison.OrdinalIgnoreCase);

    private static string CollapseSpaces(string? name) => Regex.Replace(name?.Trim() ?? "", @"\s+", " ");
    private static string Normalize(string? name) => new((name ?? "").Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

    public static bool LikelyDuplicate(string? first, string? second)
    {
        var a = Normalize(first);
        var b = Normalize(second);
        if (a.Length == 0 || b.Length == 0) return false;
        if (a == b) return true;
        // Numbered farms and blocks commonly represent distinct records.
        var aDigits = new string(a.Where(char.IsDigit).ToArray());
        var bDigits = new string(b.Where(char.IsDigit).ToArray());
        if (aDigits != bDigits && aDigits.Length > 0 && bDigits.Length > 0) return false;
        var length = Math.Min(a.Length, b.Length);
        var limit = length >= 8 ? 2 : length >= 4 ? 1 : 0;
        return Math.Abs(a.Length - b.Length) <= limit && new Damerau().Distance(a, b) <= limit;
    }

    public static bool Suggest(string? input, string? existing) =>
        LikelyDuplicate(input, existing) ||
        (Normalize(input).Length >= 3 && Normalize(existing).Contains(Normalize(input), StringComparison.Ordinal));

    // Give reviewers context around an exact pair without suggesting a merge on surname alone.
    // Skip initials and common words that would fill a row with unrelated farms.
    internal static (string Word, string[] Names)? RelatedFarmNames(
        PropertyDuplicateCandidate pair, IEnumerable<Property> farms, bool includeInactive)
    {
        if (pair.Confidence != PropertyDuplicateConfidence.VeryHigh) return null;

        const int maxOtherNames = 4;
        var words = Regex.Matches(pair.First.PropertyName ?? "", @"\b\p{L}{4,}\b")
            .Select(match => match.Value)
            .OrderByDescending(word => word.Length);
        foreach (var word in words)
        {
            var pattern = $@"\b{Regex.Escape(word)}\b";
            bool Matches(string? name) => name is not null &&
                name.Contains(word, StringComparison.OrdinalIgnoreCase) &&
                Regex.IsMatch(name, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (!Matches(pair.Second.PropertyName)) continue;

            var others = farms.Where(farm => (includeInactive || farm.IsActive) &&
                    farm.PropertyId != pair.First.PropertyId && farm.PropertyId != pair.Second.PropertyId &&
                    Matches(farm.PropertyName))
                .Select(farm => farm.PropertyName!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(maxOtherNames + 1)
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (others.Length is > 0 and <= maxOtherNames) return (word, others);
        }

        return null;
    }
}
