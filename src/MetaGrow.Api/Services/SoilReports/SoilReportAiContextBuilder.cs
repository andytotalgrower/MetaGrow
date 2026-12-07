using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using MetaGrow.Api.Models;
using MetaGrow.Shared.Models;

namespace MetaGrow.Api.Services.SoilReports;

/// <summary>Projects validated review data into evidence; theoretical amounts are deliberately not application rates.</summary>
public static class SoilReportAiContextBuilder
{
    public static SoilReportAiContext Build(SoilReportDocument document, SoilReportHistoricalContext? historical = null)
    {
        var facts = new List<SoilReportAiFact>();
        var names = new Dictionary<string, string>();
        var blocks = document.ReportedBlocks;
        foreach (var block in blocks)
        {
            var alias = $"[B{names.Count + 1}]";
            names.Add(alias, block.Name);
            void Add(string text) => facts.Add(new($"F{facts.Count + 1}", alias, $"Crop: {block.Crop}. {text}"));
            if (document.Options.IncludeSoil)
            {
                foreach (var measure in document.Measures)
                    if (block.Values.TryGetValue(measure.Key, out var value)) Add(Reading(measure.Label, value));
                foreach (var recommendation in block.Recommendations.Where(item => item.Rate > 0).OrderBy(item => item.Order))
                    Add($"Reviewed soil recommendation: {recommendation.Product}, {Number(recommendation.Rate)} kg/ha. Preserve application qualifications in the supplied notes.");
                foreach (var note in document.Notes.Where(note => note.LabSoilIds.Contains(block.LabSoilId)
                    && note.RuleId != "disclaimer" && !note.RuleId.StartsWith("lab-import-", StringComparison.Ordinal)))
                    Add($"Report note ({note.Title}): {note.Text}");
            }
            if (document.Options.IncludeTissue)
                foreach (var sample in document.Tissue.Samples.Where(sample => sample.SoilLabIds.Contains(block.LabSoilId)))
                    foreach (var measure in document.Tissue.Measures)
                        if (sample.Values.TryGetValue(measure.Key, out var value)) Add($"Tissue {sample.SamplePart}: {Reading(measure.Label, value)}");
        }
        // Warnings may mention omitted blocks or identifiers. Only retain warnings about the selected material,
        // strip known identifying fields, and omit any warning that refers to an excluded block.
        foreach (var warning in document.Warnings.Where(warning => document.Options.IncludeSoil
            && !document.Blocks.Where(block => block.Excluded).Any(block => block.Name.Length > 0 && warning.Contains(block.Name, StringComparison.Ordinal))
            && !document.Blocks.Any(block => block.SampleReference.Length > 0 && warning.Contains(block.SampleReference, StringComparison.Ordinal))))
            facts.Add(new($"F{facts.Count + 1}", "Report", $"Calculation warning: {warning}"));
        // Supply an actual whole-report view so the opening summary need not generalise from an isolated sample.
        if (facts.Count == 0) throw new ArgumentException("There are no included report facts to summarise.");
        var readings = new List<SoilReportValue>();
        if (document.Options.IncludeSoil)
            foreach (var block in blocks)
                foreach (var measure in document.Measures)
                    if (block.Values.TryGetValue(measure.Key, out var value)) readings.Add(value);
        if (document.Options.IncludeTissue)
            foreach (var sample in document.Tissue.Samples.Where(sample => sample.SoilLabIds.Any(id => blocks.Any(block => block.LabSoilId == id))))
                foreach (var measure in document.Tissue.Measures)
                    if (sample.Values.TryGetValue(measure.Key, out var value)) readings.Add(value);
        facts.Add(new($"F{facts.Count + 1}", "Report", $"{document.MaterialLabel} report overview: {blocks.Count} included sample/block rows; "
            + $"{readings.Count(value => value.Position == "range")} readings within configured ranges, "
            + $"{readings.Count(value => value.Position == "low")} below range, {readings.Count(value => value.Position == "high")} above range, "
            + $"{readings.Count(value => value.Position == "unrated")} unrated. Low/high positions are not diagnoses: respect the individual target direction and severity."));
        if (document.Options.IncludeSoil)
            foreach (var group in blocks.SelectMany(block => block.Recommendations).Where(item => item.Rate > 0)
                .GroupBy(item => item.Product, StringComparer.OrdinalIgnoreCase))
            {
                var minimum = group.Min(item => item.Rate); var maximum = group.Max(item => item.Rate);
                // Unit conversion summarises reviewed rates; it never calculates or changes an application recommendation.
                facts.Add(new($"F{facts.Count + 1}", "Report", $"Reviewed-rate overview for {group.Key}: {group.Count()} included sample/block rows; "
                    + $"{Number(minimum)} to {Number(maximum)} kg/ha, equivalent to {Number(minimum / 1000)} to {Number(maximum / 1000)} t/ha. "
                    + "These are the minimum/maximum of the existing block-specific rates, not a blanket rate."));
            }
        string RedactIdentities(string text)
        {
            foreach (var identity in new[] { document.PropertyName, document.Agronomist, document.AgronomistEmail, document.AgronomistPhone }
                .Where(value => value.Length > 2).OrderByDescending(value => value.Length))
                text = Regex.Replace(text, $@"(?<!\w){Regex.Escape(identity)}(?!\w)", "[withheld]");
            return text;
        }
        string Redact(string text)
        {
            foreach (var pair in names.OrderByDescending(pair => pair.Value.Length))
                // Numerical block names must never replace an actual laboratory number in an evidence sentence.
                if (pair.Value.Any(char.IsLetter)) text = Regex.Replace(text, $@"(?<!\w){Regex.Escape(pair.Value)}(?!\w)", _ => pair.Key);
            return RedactIdentities(text);
        }
        facts = facts.Select(fact => fact with { Text = Redact(fact.Text) }).ToList();
        // Approved general explanations are independently labelled and included in the signed context fingerprint.
        facts.AddRange(SoilReportAiAgronomistGuidance.SupportingFacts(document));
        // Never silently truncate a report: missing blocks could materially change its advice.
        if (facts.Count == 0) throw new ArgumentException("There are no included report facts to summarise.");
        if (JsonSerializer.Serialize(facts).Length > 180_000)
            throw new ArgumentException("This report is too large for one AI suggestion request. Continue reviewing the report manually.");
        var reportHash = SoilReportCalculator.Hash(JsonSerializer.Serialize(new
        {
            document.InputHash, document.Options.IncludeSoil, document.Options.IncludeTissue,
            Blocks = blocks.Select(block => block.LabSoilId), Facts = facts
        }));
        // Preserve the current-report fingerprint for Save validation. Optional retrieval is pinned by its own
        // digest and signed receipt so Save never needs to re-query a changing corpus or the legacy database.
        // Historical block names have already been removed by their own report's sanitizer. Mapping words
        // in that report to this report's [B...] aliases would invent a current block attribution.
        var historicalFacts = historical?.Facts.Select(fact => fact with { Text = RedactIdentities(fact.Text) }).ToList() ?? [];
        var fits = JsonSerializer.Serialize(facts.Concat(historicalFacts)).Length <= 180_000;
        return new() { Facts = fits ? facts.Concat(historicalFacts).ToList() : facts, BlockNames = names, Hash = reportHash,
            HistoricalHash = fits ? historical?.Hash ?? "" : "",
            HistoricalReferences = fits ? historical?.References ?? [] : [],
            HistoricalNote = fits ? historical?.Note ?? "" : "Historical examples were omitted to keep this report within the request size limit." };
    }

    private static string Reading(string label, SoilReportValue value) =>
        $"{label}: measured {Number(value.Value)}; acceptable range {Number(value.Minimum)} to {Number(value.Maximum)}; target {Number(value.Target)}; position {value.Position}; severity {value.Severity}; below target is good: {value.BelowTargetIsGood}.";

    private static string Number(double? value) => value.HasValue ? value.Value.ToString("G", CultureInfo.InvariantCulture) : "not reported";
}
