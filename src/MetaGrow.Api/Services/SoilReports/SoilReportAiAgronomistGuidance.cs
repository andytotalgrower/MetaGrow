using System.Text.RegularExpressions;
using MetaGrow.Api.Models;
using MetaGrow.Shared.Models;

namespace MetaGrow.Api.Services.SoilReports;

/// <summary>Approved writing guidance and general benefits remain distinct from measured report evidence.</summary>
public static class SoilReportAiAgronomistGuidance
{
    public const string _factGroup = "Agronomist guidance";
    public const string _instructions = """
        Apply this agronomist's action-writing guidance:
        The Summary must be exactly ONE positive, honest sentence. If there are more than two detailed
        action items, do not mention individual metrics, nutrients, lab values, rates or block names in it;
        give only the overall condition and practical opportunity. With two or fewer details, supported
        metrics may be mentioned, but the Summary must still be one sentence.
        Name at most FIVE different blocks in any action, including its heading. If an action covers more
        than five blocks, describe the affected blocks generically without naming them individually.
        The report adds one shared note about the product recommendations table wherever it applies.
        Omit directions to consult that table from individual actions. Keep any necessary application qualifications.
        Each detailed action must contain at most THREE sentences, in this order:
        first, identify the element(s) that are low and the affected blocks or general pattern;
        second, explain the benefit of correcting the deficiency, when supported by report advice or
        an approved Agronomist guidance fact; third, identify the EXISTING recommended product and,
        only where supplied evidence supports it, why that product is appropriate instead of another.
        If a problem is an excess, unsuitable pH or another non-deficiency issue, describe its actual
        direction accurately rather than calling it low. Omit an unsupported benefit or comparison;
        do not pad the action to three sentences or invent agronomy. Avoid abbreviations with periods.
        Agronomist guidance facts are general explanatory principles, not measured conditions, product
        recommendations, rates, or yield guarantees. Cite them together with the actual report facts;
        every action, including Summary, must cite report evidence and cannot rely on guidance alone.
        Product-rate consolidation is outside this key-action request: quote only the reviewed rates already supplied in the
        report, and never round, standardise, group into new rates, or change the product recommendations.
        """;

    public static IEnumerable<SoilReportAiFact> SupportingFacts(SoilReportDocument document)
    {
        // Supply only relevant approved benefits, so a general example cannot introduce a new deficiency or product.
        var blocks = document.ReportedBlocks;
        var readings = new List<(string Measure, SoilReportValue Value)>();
        if (document.Options.IncludeSoil)
            foreach (var block in blocks)
                foreach (var measure in document.Measures)
                    if (block.Values.TryGetValue(measure.Key, out var value)) readings.Add(($"{measure.Key} {measure.Label}", value));
        if (document.Options.IncludeTissue)
            foreach (var sample in document.Tissue.Samples.Where(sample => sample.SoilLabIds.Any(id => blocks.Any(block => block.LabSoilId == id))))
                foreach (var measure in document.Tissue.Measures)
                    if (sample.Values.TryGetValue(measure.Key, out var value)) readings.Add(($"{measure.Key} {measure.Label}", value));
        bool IsLow(string nutrient) => readings.Any(reading => reading.Value.Position == "low" && !reading.Value.BelowTargetIsGood
            && Regex.IsMatch(reading.Measure, nutrient, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
        if (IsLow(@"potassium|\bK\b"))
            yield return new("G-K", _factGroup, "Agronomist-approved general benefit: correcting a confirmed potassium deficiency toward the target range supports crop yield potential; this is not a guaranteed yield increase.");
        if (IsLow(@"boron|\bB\b"))
            yield return new("G-B", _factGroup, "Agronomist-approved general benefit: sufficient boron helps with calcium uptake; this does not establish a calcium deficiency or prescribe another product.");
    }
}
