using MetaGrow.Shared.Models;
using MetaGrow.Web.Services;

namespace MetaGrow.Web.Tests;

public sealed class SoilReportPrintLayoutTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Print_groups_fit_portrait_width_and_retain_each_included_block_in_order(bool results)
    {
        var report = new SoilReportDocument();
        report.Measures.Add(new() { Key = "Ca", NumberFormat = "#,##0.00" });
        for (var index = 0; index < 29; index++)
        {
            // Realistic long names no longer control the width of numeric columns.
            var block = new SoilReportBlock { LabSoilId = index, Name = "F0127A B 22 2 22 4 - north section", Excluded = index == 7 };
            block.Values["Ca"] = new() { Value = index == 8 ? -12345.67 : 42.3, Minimum = 20, Target = 50, Maximum = 100 };
            block.Requirements.Add(new() { Key = "Ca", Amount = index == 8 ? 12345.67 : 2450.35 });
            report.Blocks.Add(block);
        }
        var groups = SoilReportPrintLayout.Groups(report, results);
        Assert.Equal(report.ReportedBlocks.Select(block => block.LabSoilId), groups.SelectMany(group => group).Select(block => block.LabSoilId));
        Assert.All(groups, group => Assert.True(38 + (results ? 34 : 0)
            + group.Sum(block => SoilReportPrintLayout.ColumnWidth(report, block, results)) <= 186));
        Assert.True(groups[0].Length > (results ? 4 : 6));
        Assert.True(SoilReportPrintLayout.ColumnWidth(report, report.Blocks[8], results) > SoilReportPrintLayout.ColumnWidth(report, report.Blocks[0], results));
    }

    [Fact]
    public void Print_widths_include_tissue_readings_and_preserve_repeated_samples()
    {
        var report = new SoilReportDocument { Options = new() { IncludeSoil = false } };
        report.Tissue.Measures.Add(new() { Key = "N", NumberFormat = "#,##0.00" });
        report.Blocks.Add(new() { LabSoilId = 1 });
        report.Tissue.Samples.Add(new() { LabTissueId = 1, SoilLabIds = [1], Values = new() { ["N"] = new() { Value = 1 } } });
        var originalWidth = SoilReportPrintLayout.ColumnWidth(report, report.Blocks[0], true);
        report.Tissue.Samples.Add(new() { LabTissueId = 2, SoilLabIds = [1], Values = new() { ["N"] = new() { Value = -12345.67 } } });
        Assert.True(SoilReportPrintLayout.ColumnWidth(report, report.Blocks[0], true) > originalWidth);
        var groups = SoilReportTableLayout.Pages(report, true).SelectMany(page => page.Groups).ToList();
        Assert.Equal(2, groups.Count);
        Assert.Equal(new double?[] { 1, -12345.67 }, groups.Select(group => group.Value(report.Blocks[0], 0, "N")?.Value));
    }
}
