using MetaGrow.Shared.Models;
using MetaGrow.Web.Models;

namespace MetaGrow.Web.Services;

/// <summary>Keeps screen tables continuous and paginates portrait output without losing separate tissue samples.</summary>
public static class SoilReportTableLayout
{
    public static List<SoilReportTablePage> Pages(SoilReportDocument document, bool compactPrint = false)
    {
        if (compactPrint) return PrintPages(document);
        var blocks = document.ReportedBlocks.ToArray();
        if (blocks.Length == 0) return [];
        var samples = TissueReportLayout.IncludedSamples(document);
        // Browsers can scroll wide/long tables. Never turn the same screen table into
        // artificial pages just because it has more than 24 measurements or four blocks.
        var groups = (document.Options.IncludeSoil ? document.Measures : []).GroupBy(measure => measure.Section)
            .Select(group => new SoilReportTableGroup(group.Key, group.First().SectionColour, group.ToList()))
            .Concat(TissueGroups(document, blocks, samples)).ToList();
        return groups.Count == 0 ? [] : [new(blocks, groups)];
    }

    private static List<SoilReportTablePage> PrintPages(SoilReportDocument document)
    {
        var pages = new List<SoilReportTablePage>();
        var samples = TissueReportLayout.IncludedSamples(document);
        foreach (var blocks in SoilReportPrintLayout.Groups(document, SoilReportSection.BlockResults))
        {
            var groups = (document.Options.IncludeSoil ? document.Measures : []).GroupBy(measure => measure.Section)
                .Select(group => new SoilReportTableGroup(group.Key, group.First().SectionColour, group.ToList()))
                .Concat(TissueGroups(document, blocks, samples));
            SoilReportTablePage? page = null;
            var headingHeight = SoilReportPrintLayout.ResultsHeadingHeight(document, blocks);
            var used = headingHeight;
            foreach (var group in groups)
            {
                SoilReportTableGroup? continuation = null;
                foreach (var measure in group.Measures)
                {
                    var rowHeight = SoilReportPrintLayout.ResultsRowHeight(document, blocks, group, measure);
                    // Repeated group headings and tissue source rows need real space too.
                    var groupHeight = SoilReportPrintLayout.ResultsGroupHeadingHeight(document, blocks, group);
                    if (page is not null && used + rowHeight + (continuation is null ? groupHeight : 0) > SoilReportPrintLayout._resultsPageHeight)
                    {
                        page = null; continuation = null; used = headingHeight;
                    }
                    if (page is null) { page = new(blocks, []); pages.Add(page); }
                    if (continuation is null)
                    {
                        continuation = group with { Measures = [] };
                        page.Groups.Add(continuation);
                        used += groupHeight;
                    }
                    continuation.Measures.Add(measure);
                    used += rowHeight;
                }
            }
        }
        return pages;
    }

    private static IEnumerable<SoilReportTableGroup> TissueGroups(SoilReportDocument document, SoilReportBlock[] blocks, List<TissueReportSample> samples)
    {
        var relevant = samples.Where(sample => blocks.Any(block => sample.SoilLabIds.Contains(block.LabSoilId))).ToList();
        foreach (var part in relevant.GroupBy(sample => sample.SamplePart.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            // Screen and print share matching: repeats get separate rows and are never averaged.
            var byBlock = blocks.Select(block => part.Where(sample => sample.SoilLabIds.Contains(block.LabSoilId))
                .OrderBy(sample => sample.LabTissueId).ToList()).ToList();
            for (var sampleIndex = 0; sampleIndex < byBlock.Max(list => list.Count); sampleIndex++)
            {
                var columns = byBlock.Select(list => list.ElementAtOrDefault(sampleIndex)).ToArray();
                yield return new("Tissue Nutrients", "#639f43", TissueReportLayout.VisibleMeasures(document, columns.OfType<TissueReportSample>()), columns);
            }
        }
    }
}
