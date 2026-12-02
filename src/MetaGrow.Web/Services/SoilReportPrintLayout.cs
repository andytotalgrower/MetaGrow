using System.Globalization;
using MetaGrow.Shared.Models;
using MetaGrow.Web.Models;

namespace MetaGrow.Web.Services;

/// <summary>Packs numeric block columns without reducing type size; portrait remains the default width.</summary>
public static class SoilReportPrintLayout
{
    public const double _labelWidth = 38;
    public const double _rangeWidth = 34;
    // Match Status Overview's 7 pt print and 0.7 rem screen data text. Convert the standard
    // 16 px root size to points so column budgeting uses the same sizes as the shared CSS tokens.
    public const double _amountPrintFontSize = 7;
    public const double _amountScreenFontSize = .7 * 16 * 72 / 96;
    private const double _pageWidth = 186;
    // The portrait page has 267 mm inside its margins; keep 7 mm clear for rounding and font differences.
    public const double _resultsPageHeight = 260;
    // Block Results now share Status Overview's 7 pt data text (1.15 print line height).
    private const double _resultLineHeight = 7 * 25.4 / 72 * 1.15;

    public static double ResultsRowPadding(SoilReportDocument document, SoilReportTablePage page)
    {
        var rows = page.Groups.Sum(group => group.Measures.Count);
        if (rows == 0) return .4;
        var used = ResultsHeadingHeight(document, page.Blocks) + page.Groups.Sum(group =>
            ResultsGroupHeadingHeight(document, page.Blocks, group)
            + group.Measures.Sum(measure => ResultsRowHeight(document, page.Blocks, group, measure)));
        // Share spare portrait height between measurement rows after pagination. Cap padding
        // so a short continuation remains a readable table rather than a few oversized cells.
        var padding = Math.Clamp(.4 + Math.Max(0, _resultsPageHeight - used) / (rows * 2), .4, 2);
        return Math.Floor(padding * 20) / 20;
    }

    // Reserve the compact information band and the rotated names' maximum 30 mm height.
    public static double ResultsHeadingHeight(SoilReportDocument document, SoilReportBlock[] blocks)
    {
        var mixedCrops = blocks.Select(block => block.Crop).Distinct().Skip(1).Any();
        var labelHeight = blocks.Max(block => Math.Max(TextWidth(block.Name), mixedCrops ? TextWidth(block.Crop) : 0));
        return 26 + SoilReportPresentation.CropHeadingHeight(document, _pageWidth)
            + Math.Clamp(labelHeight, 8, 30) + (document.ShowsTissue ? 4 : 0);
    }

    internal static double TextWidth(string text, double fontSize = 7) => text.Sum(character => character switch
    {
        // Scale conservative Arial 8 pt widths to the shared 7 pt data font, reserving
        // wrapped heading/label height before unused space is expanded into row padding.
        'W' or 'M' or 'w' or 'm' or '@' => 2.7,
        'i' or 'l' or 'I' or ' ' or '.' or ',' or '-' or '/' => .9,
        _ when char.IsUpper(character) => 2.3,
        _ => 1.7
    }) * fontSize / 8;

    private static double TextLines(string text, double width)
    {
        var lines = Math.Ceiling(TextWidth(text) / width);
        // Word wrapping may leave spare width at line ends, unlike an unbroken numeric value.
        return lines > 1 && text.Contains(' ') ? lines + 1 : lines;
    }

    public static double ResultsGroupHeadingHeight(SoilReportDocument document, SoilReportBlock[] blocks, SoilReportTableGroup group)
    {
        if (!group.IsTissue) return 4.2;
        // Repeated tissue headers include source references; long identifiers may wrap.
        var widths = blocks.Select(block => ColumnWidth(document, block, SoilReportSection.BlockResults)).ToArray();
        var scale = _pageWidth / (_labelWidth + _rangeWidth + widths.Sum());
        return 4.2 + blocks.Select((block, index) => Math.Max(4.2,
            TextLines(group.Samples![index]?.SampleReference ?? "Awaiting result", widths[index] * scale - 1.2) * 3.25 + .9)).Max();
    }

    public static double ResultsRowHeight(SoilReportDocument document, SoilReportBlock[] blocks, SoilReportTableGroup group, SoilReportMeasure measure)
    {
        // Fixed-layout tables share spare width proportionally. Estimate wrapping at the actual
        // printed widths, including longer labels, target circles and per-block varying ranges.
        var widths = blocks.Select(block => ColumnWidth(document, block, SoilReportSection.BlockResults)).ToArray();
        var scale = _pageWidth / (_labelWidth + _rangeWidth + widths.Sum());
        var height = Math.Max(_resultLineHeight + .9, TextLines(measure.Label, _labelWidth * scale - 2) * _resultLineHeight + .9);
        var values = blocks.Select((block, index) => group.Value(block, index, measure.Key)).ToArray();
        var reference = values.FirstOrDefault(value => value?.Target is not null);
        var comparable = group.IsTissue ? values.Where(value => value is not null) : values;
        var sharedReference = reference is not null && comparable.All(value => value?.Target == reference.Target
            && value?.Minimum == reference.Minimum && value?.Maximum == reference.Maximum);
        if (sharedReference)
        {
            // Decimal points and grouping separators are narrower than digits. Treating
            // every character as a digit needlessly split otherwise readable 37-row tables.
            var targetWidth = CompactNumber(reference!.Target, measure.NumberFormat).Sum(character => char.IsDigit(character) ? 1.4 : .8);
            height = Math.Max(height, Math.Max(3.8, targetWidth + .4) + .9);
        }
        for (var index = 0; index < values.Length; index++)
        {
            if (values[index] is not { Value: not null } value) continue;
            var width = widths[index] * scale - 1.2;
            var readingWidth = Format(value.Value, measure.NumberFormat).Length * 1.4 + 3;
            var readingHeight = Math.Ceiling(readingWidth / width) * _resultLineHeight;
            if (!sharedReference && value.Target is not null)
            {
                var range = $"T {CompactNumber(value.Target, measure.NumberFormat)} ({CompactNumber(value.Minimum, measure.NumberFormat)}–{CompactNumber(value.Maximum, measure.NumberFormat)})";
                if (readingWidth + .5 + range.Length * 1.3 > width)
                    readingHeight += .5 + Math.Ceiling(range.Length * 1.3 / width) * 2.65;
            }
            height = Math.Max(height, readingHeight + .9);
        }
        return height;
    }

    private static string CompactNumber(double? number, string format)
    {
        // Match the renderer's compact reference labels without changing their rounding precision.
        var text = Format(number, format);
        return text.Contains('.') && !text.Contains('E') && !text.Contains('e') ? text.TrimEnd('0').TrimEnd('.') : text;
    }

    public static List<SoilReportBlock[]> Groups(SoilReportDocument document, SoilReportSection section, double pageWidth = _pageWidth)
    {
        var groups = new List<SoilReportBlock[]>();
        var blocks = new List<SoilReportBlock>();
        var available = pageWidth - _labelWidth - (section == SoilReportSection.BlockResults ? _rangeWidth : 0);
        var used = 0d;
        foreach (var block in document.ReportedBlocks)
        {
            var width = ColumnWidth(document, block, section);
            if (blocks.Count > 0 && used + width > available)
            {
                groups.Add(blocks.ToArray()); blocks.Clear(); used = 0;
            }
            blocks.Add(block); used += width;
        }
        if (blocks.Count > 0) groups.Add(blocks.ToArray());
        return groups;
    }

    public static double ColumnWidth(SoilReportDocument document, SoilReportBlock block, SoilReportSection section, double amountFontSize = _amountPrintFontSize)
    {
        if (section is SoilReportSection.RequiredAmounts or SoilReportSection.BalanceRecommendations)
        {
            var values = section == SoilReportSection.RequiredAmounts
                ? block.Requirements.Select(item => FormatAmount(item.Amount))
                : block.Recommendations.Select(item => FormatAmount(item.Rate) + (item.Overridden ? " *" : ""))
                    .Concat(new[] { "Calcium", "Magnesium" }.Select(element => FormatAmount(Contribution(block, element))));
            // Retain the existing 11 mm minimum. Actual digits, separators, signs and adjustment marks
            // replace the previous per-character allowance, with the existing cell insets plus 0.6 mm clearance.
            var insetAndClearance = section == SoilReportSection.RequiredAmounts ? 2 : 2.6;
            return Math.Min(_pageWidth - _labelWidth, Math.Max(11,
                values.Select(value => SoilReportAmountTextMetrics.Width(value, amountFontSize)).DefaultIfEmpty(0).Max() + insetAndClearance));
        }
        // Budget against all displayed measures, including tissue and signs/separators. Varying
        // references wrap beneath the reading, so reserve their longest numeric token too.
        var results = section == SoilReportSection.BlockResults;
        var lengths = section switch
        {
            SoilReportSection.BlockResults => (document.Options.IncludeSoil ? document.Measures.Select(measure => Length(block.Values.GetValueOrDefault(measure.Key), measure.NumberFormat)) : [])
                .Concat(TissueReportLayout.IncludedSamples(document).Where(sample => sample.SoilLabIds.Contains(block.LabSoilId))
                    .SelectMany(sample => document.Tissue.Measures.Select(measure => Length(sample.Values.GetValueOrDefault(measure.Key), measure.NumberFormat)))),
            _ => throw new ArgumentOutOfRangeException(nameof(section), section, "This section has no block-column print layout.")
        };
        var length = lengths.DefaultIfEmpty(0).Max();
        // A conservative digit width and padding also leave room for the result's status symbol.
        return Math.Min(_pageWidth - _labelWidth - (results ? _rangeWidth : 0),
            Math.Max(11, length * 1.8 + (results ? 6 : 3)));
    }

    // Use the same contribution figures for rendering and width measurement so a print
    // continuation cannot underestimate the displayed calcium or magnesium amount.
    public static double Contribution(SoilReportBlock block, string element)
    {
        var lime = block.Recommendations.FirstOrDefault(item => item.Product.Equals("Lime", StringComparison.OrdinalIgnoreCase))?.Rate ?? 0;
        var dolomite = block.Recommendations.FirstOrDefault(item => item.Product.Equals("Dolomite", StringComparison.OrdinalIgnoreCase))?.Rate ?? 0;
        return Contribution(lime, dolomite, element);
    }

    // The editable draft and saved report must use identical elemental contribution factors.
    public static double Contribution(double lime, double dolomite, string element) =>
        element == "Calcium" ? lime * .38 + dolomite * .2 : dolomite * .1;

    private static int Length(SoilReportValue? value, string format) =>
        new[] { value?.Value, value?.Minimum, value?.Target, value?.Maximum }.Max(number => Format(number, format).Length);
    // Rendering, empty-row filtering and column widths share the same displayed-zero rule.
    // Laboratory readings and explicit before/after figures in adjustment notes use normal formatting.
    public static string FormatAmount(double? value)
    {
        var text = Format(value, "#,##0.##");
        return text is "0" or "-0" ? "" : text;
    }
    private static string Format(double? value, string format) => value?.ToString(format, CultureInfo.InvariantCulture) ?? "";
}
