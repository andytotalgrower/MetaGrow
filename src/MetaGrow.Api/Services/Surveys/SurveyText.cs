using System.Text.RegularExpressions;
using ApiModels;

namespace MetaGrow.Api.Services.Surveys;

/// <summary>Share the same local alias map across both survey editors. Suppress ambiguous or excluded blocks.</summary>
internal static class SurveyText
{
    internal static Func<string,string> Cleaner(GenericSurvey survey, Dictionary<int,string> aliases,
        IEnumerable<(int Id, string Name)> blocks, params string?[] additional)
    {
        var identities = new[] { survey.PropertyName, survey.AgronomistName, survey.QaAgronomistName,
            survey.CreatedBy, survey.ModifiedBy }.Concat(additional)
            .Where(s => !string.IsNullOrWhiteSpace(s) && s.Length > 2).Distinct().OrderByDescending(s => s!.Length).ToArray();
        var blockNames = blocks.Where(b => !string.IsNullOrWhiteSpace(b.Name))
            .GroupBy(b => b.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(b => b.Id).Distinct().Count() == 1
                ? aliases.GetValueOrDefault(g.First().Id, "[withheld]") : "[withheld]", StringComparer.OrdinalIgnoreCase);
        var literals = string.Join("|", blockNames.Keys.Where(n => n.Any(char.IsLetter)).OrderByDescending(n => n.Length).Select(Regex.Escape));
        string Clean(string text)
        {
            text = Regex.Replace(text, @"(?i)\[B\d+\]|\b(?:https?://|www\.)\S+|[\w.+-]+@[\w.-]+\.\w+|(?<!\w)(?:\+\d|0)[\d .()-]{7,}\d", "[withheld]");
            foreach (var name in identities)
                text = Regex.Replace(text, $@"(?<!\w){Regex.Escape(name!)}(?!\w)", "[withheld]", RegexOptions.IgnoreCase);
            if (literals.Length > 0)
                text = Regex.Replace(text, $@"(?<!\w)(?:{literals})(?!\w)", m => blockNames[m.Value], RegexOptions.IgnoreCase);
            // A bare number can be a measurement. Only map a numeric name following an explicit block reference.
            return Regex.Replace(text, @"(?i)\bblock\s+(\d+)\b", m => blockNames.GetValueOrDefault(m.Groups[1].Value, "[withheld]")).Trim();
        }
        return Clean;
    }

    // A caption or note can contain a copied prescription. Omit it rather than splitting a dose from a product.
    internal static bool Usable(string? text) => !string.IsNullOrWhiteSpace(text) && text.Length <= 1500 &&
        text.Replace("[withheld]", "").Count(char.IsLetter) >= 3 &&
        !Regex.IsMatch(text, @"\b(?:spray\w*|apply|applied|treat\w*|dose|ppm|fertilis\w*|herbicide|fungicide|insecticide)\b|\d\s*(?:ml|kg|g/|l/)|/\s*ha\b|@|https?://", RegexOptions.IgnoreCase);
}
