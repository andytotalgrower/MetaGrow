using System.Globalization;
using MetaGrow.Shared.Models;

namespace MetaGrow.Web.Services;

/// <summary>Packs numeric block columns into the existing 186 mm portrait area without reducing type size.</summary>
public static class SoilReportPrintLayout
{
    public const double _labelWidth = 38;
    public const double _rangeWidth = 34;
    private const double _pageWidth = 186;

    public static List<SoilReportBlock[]> Groups(SoilReportDocument document, bool results)
    {
        var groups = new List<SoilReportBlock[]>();
        var blocks = new List<SoilReportBlock>();
        var available = _pageWidth - _labelWidth - (results ? _rangeWidth : 0);
        var used = 0d;
        foreach (var block in document.ReportedBlocks)
        {
            var width = ColumnWidth(document, block, results);
            if (blocks.Count > 0 && used + width > available)
            {
                groups.Add(blocks.ToArray()); blocks.Clear(); used = 0;
            }
            blocks.Add(block); used += width;
        }
        if (blocks.Count > 0) groups.Add(blocks.ToArray());
        return groups;
    }

    public static double ColumnWidth(SoilReportDocument document, SoilReportBlock block, bool results)
    {
        // Budget against all displayed measures, including tissue and signs/separators. Varying
        // references wrap beneath the reading, so reserve their longest numeric token too.
        var lengths = results
            ? (document.Options.IncludeSoil ? document.Measures.Select(measure => Length(block.Values.GetValueOrDefault(measure.Key), measure.NumberFormat)) : [])
                .Concat(TissueReportLayout.IncludedSamples(document).Where(sample => sample.SoilLabIds.Contains(block.LabSoilId))
                    .SelectMany(sample => document.Tissue.Measures.Select(measure => Length(sample.Values.GetValueOrDefault(measure.Key), measure.NumberFormat))))
            : block.Requirements.Select(item => Format(item.Amount, "#,##0.##").Length);
        var length = lengths.DefaultIfEmpty(0).Max();
        // A conservative digit width and padding also leave room for the result's status symbol.
        return Math.Min(_pageWidth - _labelWidth - (results ? _rangeWidth : 0),
            Math.Max(11, length * 1.8 + (results ? 6 : 3)));
    }

    private static int Length(SoilReportValue? value, string format) =>
        new[] { value?.Value, value?.Minimum, value?.Target, value?.Maximum }.Max(number => Format(number, format).Length);
    private static string Format(double? value, string format) => value?.ToString(format, CultureInfo.InvariantCulture) ?? "";
}
