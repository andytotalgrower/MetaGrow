using MetaGrow.Shared.Models;
using MetaGrow.Web.Models;

namespace MetaGrow.Web.Services;

/// <summary>Chooses the fewest readable A4 pages for the two block-column amount sections.</summary>
public static class SoilReportAmountLayoutService
{
    private const double _portraitWidth = 186;
    private const double _landscapeWidth = 273;
    // Leave the same 7 mm rounding reserve used by Block Results, inside the existing footer margins.
    private const double _portraitHeight = 260;
    private const double _landscapeHeight = 173;
    // Amount tables inherit the report's 1.4 print line height at Status Overview's data size.
    private const double _amountLineHeight = SoilReportPrintLayout._amountPrintFontSize * 25.4 / 72 * 1.4;

    public static SoilReportAmountLayout Layout(SoilReportDocument document, SoilReportSection section, bool showPlannedEffect = true)
    {
        if (section is not (SoilReportSection.RequiredAmounts or SoilReportSection.BalanceRecommendations))
            throw new ArgumentOutOfRangeException(nameof(section));
        var portrait = Pages(document, section, false, showPlannedEffect);
        var landscape = Pages(document, section, true, showPlannedEffect);
        // A wider page is worthwhile only when the entire section needs fewer pages, including notes.
        return landscape.Sum(page => page.EstimatedPageCount) < portrait.Sum(page => page.EstimatedPageCount)
            ? new(true, landscape) : new(false, portrait);
    }

    public static SoilReportAmountPage ScreenPage(SoilReportDocument document, SoilReportSection section, bool showPlannedEffect = true)
    {
        // Keep screen tables continuous; the selected print orientation determines their card width.
        var page = new SoilReportAmountPage(document.ReportedBlocks.ToArray());
        if (section == SoilReportSection.RequiredAmounts) page.Requirements.AddRange(Requirements(page.Blocks));
        else
        {
            page.Products.AddRange(Products(page.Blocks)); page.Contributions.AddRange(Contributions(page.Blocks));
            page.Adjustments.AddRange(Adjustments(page.Blocks));
            page.ShowPlannedEffects = showPlannedEffect && SoilReportPlannedEffects.Build(document, page.Blocks).Count > 0;
        }
        return page;
    }

    private static List<SoilReportAmountPage> Pages(SoilReportDocument document, SoilReportSection section, bool landscape, bool showPlannedEffect)
    {
        var pages = new List<SoilReportAmountPage>();
        var reportedBlocks = document.ReportedBlocks.ToArray();
        if (reportedBlocks.Length == 0) return pages;
        // Filter against the entire included report before splitting columns. A requirement
        // needed by a later block must remain on earlier print groups too, in the same order.
        var requirements = Requirements(reportedBlocks).ToArray();
        var contributions = Contributions(reportedBlocks).ToArray();
        var hasAmounts = section == SoilReportSection.RequiredAmounts ? requirements.Length > 0
            : Products(reportedBlocks).Any() || contributions.Length > 0;
        // A reviewed zero application can leave a real shortfall. Keep its block columns readable
        // even when there are no product rows to trigger the normal recommendation grouping.
        var hasPlannedEffects = showPlannedEffect && section == SoilReportSection.BalanceRecommendations
            && SoilReportPlannedEffects.Build(document, reportedBlocks).Count > 0;
        var width = landscape ? _landscapeWidth : _portraitWidth;
        var height = landscape ? _landscapeHeight : _portraitHeight;
        // An empty section needs one message rather than separate empty pages for block groups.
        // Keep its adjustment notes so removed/zero-rate products retain their audit explanation.
        var groups = hasAmounts || hasPlannedEffects ? SoilReportPrintLayout.Groups(document, section, width) : [reportedBlocks];
        foreach (var blocks in groups)
        {
            // Reserve the existing brand/title, introduction, table margins and rotated block names.
            // Names wrap at 42 mm; long names may need a second vertical line, rather than smaller type.
            var heading = (landscape ? 44 : 58) + SoilReportPresentation.CropHeadingHeight(document, width)
                + Math.Clamp(blocks.Max(block => SoilReportAmountTextMetrics.Width(block.Name, bold: true)), 8, 42);
            var labelWidth = SoilReportPrintLayout._labelWidth * width / (SoilReportPrintLayout._labelWidth
                + blocks.Sum(block => SoilReportPrintLayout.ColumnWidth(document, block, section))) - 2;
            var page = new SoilReportAmountPage(blocks);
            var used = heading;
            void CompletePage()
            {
                // Let native printing split a single oversized paragraph, but count those pages
                // before deciding that landscape would actually save paper.
                page.EstimatedPageCount = Math.Max(1, (int)Math.Ceiling((used - heading) / (height - heading)));
                pages.Add(page);
            }
            void Reserve(double rowHeight)
            {
                if (used > heading && used + rowHeight > height)
                {
                    CompletePage(); page = new(blocks); used = heading;
                }
                used += rowHeight;
            }
            if (section == SoilReportSection.RequiredAmounts)
            {
                foreach (var requirement in requirements)
                {
                    // Match the shared print font when allowing for wrapped measure labels and cell padding.
                    Reserve(SoilReportAmountTextMetrics.Lines(requirement.Name, labelWidth, bold: true) * _amountLineHeight + 1.7);
                    page.Requirements.Add(requirement);
                }
                CompletePage();
            }
            else
            {
                foreach (var product in Products(blocks))
                {
                    Reserve(SoilReportAmountTextMetrics.Lines(product, labelWidth, bold: true) * _amountLineHeight + 4);
                    page.Products.Add(product);
                }
                // Keep the heading with the non-zero contribution rows on their final table page.
                if (contributions.Length > 0)
                {
                    Reserve(8 + contributions.Length * (_amountLineHeight + 4));
                    page.Contributions.AddRange(contributions);
                }
                foreach (var adjustment in Adjustments(blocks))
                {
                    var item = adjustment.Recommendation;
                    var text = $"{adjustment.BlockName} - {item.Product}: {item.CalculatedRate:#,##0.##} to {item.Rate:#,##0.##} kg/ha. {item.Reason}";
                    Reserve(Math.Ceiling(TextWidth(text) / width * 1.2) * 4.45 + 7);
                    page.Adjustments.Add(adjustment);
                }
                // Hidden projections reserve no print space and cannot create an effect-only continuation page.
                var plannedEffectRows = hasPlannedEffects ? SoilReportPlannedEffects.Build(document, blocks).Count : 0;
                if (plannedEffectRows > 0)
                {
                    // Keep the compact matrix together after all final rates and adjustment reasons.
                    // The page heading already budgets rotated block names for an effect-only
                    // continuation; alongside the rates its duplicate names are visually hidden.
                    // Match the recommendation table's 2 mm print padding above and below.
                    // Twelve millimetres allow two wrapped 7 pt lines without squeezing either table.
                    Reserve(17 + plannedEffectRows * 12);
                    page.ShowPlannedEffects = true;
                }
                CompletePage();
            }
        }
        return pages;
    }

    private static IEnumerable<SoilReportRequirement> Requirements(SoilReportBlock[] blocks) =>
        blocks.SelectMany(block => block.Requirements).DistinctBy(item => item.Key)
            .Where(requirement => blocks.Any(block => HasAmount(block.Requirements.FirstOrDefault(item => item.Key == requirement.Key)?.Amount)));
    private static IEnumerable<string> Products(SoilReportBlock[] blocks) => blocks.SelectMany(block => block.Recommendations)
        .Where(item => item.Rate > 0 && HasAmount(item.Rate)).OrderBy(item => item.Order).Select(item => item.Product).Distinct();
    private static IEnumerable<string> Contributions(SoilReportBlock[] blocks) => new[] { "Calcium", "Magnesium" }
        .Where(element => blocks.Any(block => HasAmount(SoilReportPrintLayout.Contribution(block, element))));
    private static bool HasAmount(double? amount) => SoilReportPrintLayout.FormatAmount(amount).Length > 0;
    private static IEnumerable<SoilReportAdjustment> Adjustments(SoilReportBlock[] blocks) => blocks
        .SelectMany(block => block.Recommendations.Where(item => item.Overridden).Select(item => new SoilReportAdjustment(block.Name, item)));

    // Adjustment notes retain their existing font independently of the smaller table data text.
    private static double TextWidth(string text) => SoilReportAmountTextMetrics.Width(text, fontSize: 8);
}
