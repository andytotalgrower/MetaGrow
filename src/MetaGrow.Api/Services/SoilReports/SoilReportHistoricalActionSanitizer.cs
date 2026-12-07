using System.Text.RegularExpressions;
using MetaGrow.Api.Models;
using MetaGrow.Shared.Models;

namespace MetaGrow.Api.Services.SoilReports;

/// <summary>Projects final report wording into bounded, anonymous style examples, without old prescriptions.</summary>
public static class SoilReportHistoricalActionSanitizer
{
    private const string _block = "[historical block]";
    private const string _identity = "[historical identity]";
    private const string _value = "[historical value]";
    private const RegexOptions _options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly TimeSpan _timeout = TimeSpan.FromMilliseconds(150);

    public static IReadOnlyList<SoilReportHistoricalKeyAction> Sanitize(SoilReportDocument document)
    {
        if (document?.Actions is null) return Array.Empty<SoilReportHistoricalKeyAction>();
        var blocks = (document.Blocks ?? []).Where(block => block is not null).Take(5000).ToList();
        var tissue = (document.Tissue?.Samples ?? []).Where(sample => sample is not null).Take(5000).ToList();
        var blockNames = blocks.Select(block => block.Name)
            .Concat(tissue.Select(sample => sample.BlockName))
            .Concat((document.NotSampled ?? []).Where(sample => sample is not null).Select(sample => sample.BlockName))
            .Concat((document.SampleMatches ?? []).Where(sample => sample is not null).Select(sample => sample.BlockName))
            .Concat(document.Tissue?.MissingSamples ?? []);
        var identities = new[] { document.PropertyName, document.Agronomist, document.AgronomistEmail, document.AgronomistPhone,
                document.Id == Guid.Empty ? "" : document.Id.ToString() }
            .Concat(blocks.Select(block => block.SampleReference))
            .Concat(tissue.Select(sample => sample.SampleReference));
        // Names with letters can be identified in prose. A bare numerical block name cannot: replacing every
        // occurrence of "5" would falsely turn a 5 kg/ha rate into a block reference, so numbers are handled below.
        var blockPattern = LiteralPattern(blockNames.Where(name => name?.Any(char.IsLetter) == true));
        var identityPattern = LiteralPattern(identities.Where(name => name?.Any(char.IsLetter) == true));
        var result = new List<SoilReportHistoricalKeyAction>();
        foreach (var action in document.Actions.Take(50))
        {
            if (action is null || !Valid(action.Title, 120) || !Valid(action.Text, 5000)) continue;
            // Compare the final saved advice before redaction. Never retrieve old OriginalText, evidence or
            // other provenance prose as examples; only the final title/text can contribute to this projection.
            var origin = action.AiSource is null ? "manual"
                : action.Title == action.AiSource.OriginalTitle && action.Text == action.AiSource.OriginalText ? "ai-reviewed" : "ai-edited";
            try
            {
                var title = Clean(action.Title, blockPattern, identityPattern);
                var text = Clean(action.Text, blockPattern, identityPattern);
                // Redaction can expand a short sequence of identifiers substantially. Omit that example
                // rather than truncate a qualification or let pathological content exhaust the prompt budget.
                if (Valid(title, 120) && Valid(text, 5000)) result.Add(new(title, text, origin));
            }
            catch (RegexMatchTimeoutException)
            {
                // A malformed legacy action must not prevent other approved reports contributing references.
            }
        }
        return result.AsReadOnly();
    }

    private static string Clean(string text, string? blockPattern, string? identityPattern)
    {
        // Mask complete paths/links before replacing their individual customer-name components. Inserting
        // placeholders first could introduce spaces that leave part of the old filename or location visible.
        text = Replace(text, @"\b(?:https?://|ftp://|file://|www\.)[^\s<>""']+", _identity);
        text = Replace(text,
            @"(?<![\p{L}\p{N}])(?:[a-z]:[\\/]|\\\\)(?:[^\r\n\\/<>""'|?*]+[\\/])*[^\r\n\\/<>""'|?*]+?\.[a-z0-9]{1,12}(?=$|[\s""'<>;,.)])",
            _identity);
        // A directory path without a clear filename cannot safely be split from following prose. Omit
        // that remainder of the line rather than guessing where a private folder/customer name ends.
        text = Replace(text, @"(?<![\p{L}\p{N}])(?:[a-z]:[\\/]|\\\\)[^\r\n<>""'|]*", _identity);
        text = Replace(text, @"[""'][^""'\r\n]*\.(?:pdf|docx?|xlsx?|csv|tsv|txt|sqlite3?|db|jpe?g|png|zip)[^""'\r\n]*[""']", _identity);
        text = Replace(text, @"(?<![\p{L}\p{N}])[\p{L}\p{N}_.-]+\.(?:pdf|docx?|xlsx?|csv|tsv|txt|sqlite3?|db|jpe?g|png|zip)(?![\p{L}\p{N}])", _identity);
        // Report/revision IDs other than this document's ID may occur in copied advice. Keep neither
        // those GUIDs nor opaque hash-like identifiers as historical prose for the model to repeat.
        text = Replace(text, @"(?<![\p{L}\p{N}])(?:\{?[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}\}?|[0-9a-f]{64}|[0-9a-f]{32})(?![\p{L}\p{N}])", _identity);
        if (blockPattern is not null) text = Replace(text, blockPattern, _block);
        if (identityPattern is not null) text = Replace(text, identityPattern, _identity);
        text = Replace(text, @"(?<![\w.+-])[\p{L}\p{N}._%+-]+@[\p{L}\p{N}.-]+\.[\p{L}]{2,}(?![\w.-])", _identity);
        text = Replace(text, @"(?<![\p{L}\p{N}])(?:\+\d[\d\s().-]{6,}\d|0\d[\d\s().-]{6,}\d)(?![\p{L}\p{N}])", _identity);
        // These aliases belong to the old report and must never resolve against the new report's block map.
        text = Replace(text, @"\[(?:B|HB|T)\d+\]", _block);
        text = Regex.Replace(text, @"\bblocks?\s*(?:no\.?\s*|#\s*)?\d+(?:\s*(?:,|&|and|to|[-–—])\s*\d+)*",
            match => Regex.Replace(match.Value, @"\d+", _ => _block, _options, _timeout), _options, _timeout);
        // Mask numerical claims and IDs even when adjacent to text, including sample123 or LabSoilId123.
        // A small set of unambiguous chemical formulae is retained as labels, rather than treating the 2 in
        // CaCl2 as an old prescription. Other numbered product/sample codes have their digits removed.
        text = Regex.Replace(text,
            @"(?<chemical>\b(?:CaCl2|H2O|NH4NO3|NH4|NO3|P2O5|K2O|CaCO3|MgCO3|MgSO4|CaSO4|NaHCO3)\b)|[-+]?(?:\d+(?:[.,]\d+)*|\.\d+)(?:[eE][+-]?\d+)?",
            match => match.Groups["chemical"].Success ? match.Value : _value, _options, _timeout);
        return Regex.Replace(text, @"\s+", " ", RegexOptions.CultureInvariant, _timeout).Trim();
    }

    private static string Replace(string text, string pattern, string replacement) =>
        Regex.Replace(text, pattern, _ => replacement, _options, _timeout);

    private static string? LiteralPattern(IEnumerable<string?> values)
    {
        var names = values.Where(value => !string.IsNullOrWhiteSpace(value) && value.Length <= 512 && !value.Any(char.IsControl))
            .Select(value => value!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(value => value.Length).Take(5000).Select(Regex.Escape).ToArray();
        return names.Length == 0 ? null : @"(?<!\w)(?:" + string.Join('|', names) + @")(?!\w)";
    }

    private static bool Valid(string? value, int maximum) => !string.IsNullOrWhiteSpace(value) && value.Length <= maximum
        && !value.Any(character => char.IsControl(character) && character is not ('\r' or '\n' or '\t'));
}
