using MetaGrow.Shared.Models;

namespace MetaGrow.Web.Services;

/// <summary>Shared presentation rules for staff previews, public shares and printed reports.</summary>
public static class SoilReportPresentation
{
    // Every included block contributes its crop; repeated samples/case differences do not repeat the label.
    public static string[] Crops(SoilReportDocument document) => document.ReportedBlocks
        .Select(block => (block.Crop ?? "").Trim()).Where(crop => crop.Length > 0)
        .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(crop => crop, StringComparer.OrdinalIgnoreCase).ToArray();

    // Allowable N/P inputs are mandatory whenever the included report contains sugarcane.
    // Saved input rows also identify older revisions whose crop text is incomplete.
    public static IEnumerable<SoilReportBlock> SugarInputBlocks(SoilReportDocument document) => document.Options.IncludeSoil
        ? document.ReportedBlocks.Where(block => block.SugarInputs.Count > 0 || IsSugarcane(block)) : [];
    public static bool RequiresSugarInputs(SoilReportDocument document) => SugarInputBlocks(document).Any();
    public static bool IsSugarcane(SoilReportBlock block) => (block.Crop ?? "").Contains("sugar", StringComparison.OrdinalIgnoreCase);

    // Reserve the larger crop line(s) before print rows are fitted; the right-hand brand keeps 45 mm.
    public static double CropHeadingHeight(SoilReportDocument document, double pageWidth)
    {
        var crops = Crops(document);
        return crops.Length == 0 ? 0 : Math.Ceiling(SoilReportAmountTextMetrics.Width(string.Join(", ", crops), 10) / (pageWidth - 45)) * 4.5;
    }
}
