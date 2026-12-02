using MetaGrow.Shared.Models;
using MetaGrow.Web.Services;

namespace MetaGrow.Web.Tests;

public sealed class SoilReportPrintLayoutTests
{
    [Theory]
    [InlineData(29, 5)]
    [InlineData(31, 1)]
    [InlineData(37, 1)]
    public void Print_pages_and_continuous_screen_tables_retain_different_measurement_counts(int measureCount, int blockCount)
    {
        // Match the three requested survey sizes using synthetic values, without storing farm data in tests.
        var report = ResultsExample(measureCount, blockCount);
        var before = System.Text.Json.JsonSerializer.Serialize(report);
        var page = Assert.Single(SoilReportTableLayout.Pages(report, true));
        Assert.Equal(report.Measures.Select(measure => measure.Key), page.Groups.SelectMany(group => group.Measures).Select(measure => measure.Key));
        Assert.Equal(blockCount, page.Blocks.Length);
        var screen = Assert.Single(SoilReportTableLayout.Pages(report));
        Assert.Equal(blockCount, screen.Blocks.Length);
        Assert.Equal(measureCount, screen.Groups.Sum(group => group.Measures.Count));
        Assert.Equal(before, System.Text.Json.JsonSerializer.Serialize(report));
    }

    [Fact]
    public void Long_result_tables_continue_without_losing_measurements_or_orphaning_section_headings()
    {
        var report = ResultsExample(100, 1);
        var pages = SoilReportTableLayout.Pages(report, true);
        Assert.True(pages.Count > 1);
        Assert.True(pages[0].Groups.Sum(group => group.Measures.Count) > 24);
        Assert.Equal(report.Measures.Select(measure => measure.Key), pages.SelectMany(page => page.Groups).SelectMany(group => group.Measures).Select(measure => measure.Key));
        Assert.All(pages, page => Assert.All(page.Groups, group => Assert.NotEmpty(group.Measures)));
        // A small screen may scroll, but it must never turn one long table into duplicate report cards.
        Assert.Equal(100, Assert.Single(SoilReportTableLayout.Pages(report)).Groups.Sum(group => group.Measures.Count));
    }

    [Fact]
    public void Height_budget_allows_for_wrapped_labels_and_varying_ranges()
    {
        var report = ResultsExample(1, 5);
        var blocks = report.ReportedBlocks.ToArray();
        var group = Assert.Single(Assert.Single(SoilReportTableLayout.Pages(report, true)).Groups);
        var measure = Assert.Single(report.Measures);
        var sharedHeight = SoilReportPrintLayout.ResultsRowHeight(report, blocks, group, measure);
        report.Blocks[1].Values[measure.Key].Target = 12;
        Assert.True(SoilReportPrintLayout.ResultsRowHeight(report, blocks, group, measure) > sharedHeight);
        measure.Label = new string('M', 160);
        Assert.True(SoilReportPrintLayout.ResultsRowHeight(report, blocks, group, measure) > sharedHeight * 2);
    }

    [Fact]
    public void Shorter_print_tables_share_spare_height_between_rows_without_exceeding_the_page_budget()
    {
        var paddings = new List<double>();
        foreach (var count in new[] { 29, 31, 37 })
        {
            var report = ResultsExample(count, 1);
            var page = Assert.Single(SoilReportTableLayout.Pages(report, true));
            var padding = SoilReportPrintLayout.ResultsRowPadding(report, page);
            paddings.Add(padding);
            var originalHeight = SoilReportPrintLayout.ResultsHeadingHeight(report, page.Blocks) + page.Groups.Sum(group =>
                SoilReportPrintLayout.ResultsGroupHeadingHeight(report, page.Blocks, group)
                + group.Measures.Sum(measure => SoilReportPrintLayout.ResultsRowHeight(report, page.Blocks, group, measure)));
            Assert.InRange(padding, .4, 2);
            Assert.True(originalHeight + count * 2 * (padding - .4) <= SoilReportPrintLayout._resultsPageHeight);
        }
        Assert.True(paddings[0] > paddings[1]);
        Assert.True(paddings[1] > paddings[2]);
        // A tiny continuation gets comfortable spacing without stretching a single row down the page.
        var shortReport = ResultsExample(1, 1);
        Assert.Equal(2, SoilReportPrintLayout.ResultsRowPadding(shortReport, Assert.Single(SoilReportTableLayout.Pages(shortReport, true))));
    }

    [Fact]
    public void Mixed_crop_and_wide_block_headings_reserve_height_before_rows_are_expanded()
    {
        var report = ResultsExample(29, 2);
        report.Blocks.ForEach(block => block.Name = "A");
        var shortHeading = SoilReportPrintLayout.ResultsHeadingHeight(report, report.ReportedBlocks.ToArray());
        report.Blocks[1].Crop = "Long mixed crop description";
        Assert.True(SoilReportPrintLayout.ResultsHeadingHeight(report, report.ReportedBlocks.ToArray()) > shortHeading);
        report.Blocks[0].Name = "WWWWWWWWWW";
        report.Blocks[1].Crop = report.Blocks[0].Crop;
        var wideHeading = SoilReportPrintLayout.ResultsHeadingHeight(report, report.ReportedBlocks.ToArray());
        report.Blocks[0].Name = "IIIIIIIIII";
        Assert.True(wideHeading > SoilReportPrintLayout.ResultsHeadingHeight(report, report.ReportedBlocks.ToArray()));
    }

    private static SoilReportDocument ResultsExample(int measureCount, int blockCount)
    {
        var report = new SoilReportDocument();
        for (var index = 0; index < measureCount; index++)
            report.Measures.Add(new() { Key = "M" + index, Label = "Measurement " + index, Section = "Group " + index / 10, NumberFormat = "#,##0.0" });
        for (var index = 0; index < blockCount; index++)
            report.Blocks.Add(new() { LabSoilId = index + 1, Name = "North field " + index, Crop = "Example crop",
                Values = report.Measures.ToDictionary(measure => measure.Key, measure => new SoilReportValue { Value = 5.3, Minimum = 5.7, Target = 6.2, Maximum = 7.5 }) });
        return report;
    }

    [Theory]
    [InlineData(SoilReportSection.RequiredAmounts)]
    [InlineData(SoilReportSection.BlockResults)]
    [InlineData(SoilReportSection.BalanceRecommendations)]
    public void Print_groups_fit_portrait_width_and_retain_each_included_block_in_order(SoilReportSection section)
    {
        var report = new SoilReportDocument();
        report.Measures.Add(new() { Key = "Ca", NumberFormat = "#,##0.00" });
        for (var index = 0; index < 29; index++)
        {
            // Realistic long names no longer control the width of numeric columns.
            var block = new SoilReportBlock { LabSoilId = index, Name = "F0127A B 22 2 22 4 - north section", Excluded = index == 7 };
            block.Values["Ca"] = new() { Value = index == 8 ? -12345.67 : 42.3, Minimum = 20, Target = 50, Maximum = 100 };
            block.Requirements.Add(new() { Key = "Ca", Amount = index == 8 ? 12345.67 : 2450.35 });
            block.Recommendations.Add(new() { Product = "Lime", Rate = index == 8 ? 12345.67 : 2450.35, Overridden = index == 8 });
            report.Blocks.Add(block);
        }
        var groups = SoilReportPrintLayout.Groups(report, section);
        var results = section == SoilReportSection.BlockResults;
        Assert.Equal(report.ReportedBlocks.Select(block => block.LabSoilId), groups.SelectMany(group => group).Select(block => block.LabSoilId));
        Assert.All(groups, group => Assert.True(38 + (results ? 34 : 0)
            + group.Sum(block => SoilReportPrintLayout.ColumnWidth(report, block, section)) <= 186));
        Assert.True(groups[0].Length > (results ? 4 : 6));
        Assert.True(SoilReportPrintLayout.ColumnWidth(report, report.Blocks[8], section) > SoilReportPrintLayout.ColumnWidth(report, report.Blocks[0], section));
        // A continuation starts only when its first block would exceed the preceding page's width.
        for (var index = 0; index < groups.Count - 1; index++)
            Assert.True(38 + (results ? 34 : 0) + groups[index].Append(groups[index + 1][0])
                .Sum(block => SoilReportPrintLayout.ColumnWidth(report, block, section)) > 186);
    }

    [Fact]
    public void Print_widths_include_tissue_readings_and_preserve_repeated_samples()
    {
        var report = new SoilReportDocument { Options = new() { IncludeSoil = false } };
        report.Tissue.Measures.Add(new() { Key = "N", NumberFormat = "#,##0.00" });
        report.Blocks.Add(new() { LabSoilId = 1 });
        report.Tissue.Samples.Add(new() { LabTissueId = 1, SoilLabIds = [1], Values = new() { ["N"] = new() { Value = 1 } } });
        var originalWidth = SoilReportPrintLayout.ColumnWidth(report, report.Blocks[0], SoilReportSection.BlockResults);
        report.Tissue.Samples.Add(new() { LabTissueId = 2, SoilLabIds = [1], Values = new() { ["N"] = new() { Value = -12345.67 } } });
        Assert.True(SoilReportPrintLayout.ColumnWidth(report, report.Blocks[0], SoilReportSection.BlockResults) > originalWidth);
        var groups = SoilReportTableLayout.Pages(report, true).SelectMany(page => page.Groups).ToList();
        Assert.Equal(2, groups.Count);
        Assert.Equal(new double?[] { 1, -12345.67 }, groups.Select(group => group.Value(report.Blocks[0], 0, "N")?.Value));
    }

    [Fact]
    public void Recommendation_widths_allow_for_adjustment_marks_and_fractional_contributions()
    {
        var report = new SoilReportDocument();
        var block = new SoilReportBlock { Recommendations = [new() { Product = "Lime", Rate = 1000.25 }] };
        var rateWidth = SoilReportPrintLayout.ColumnWidth(report, block, SoilReportSection.BalanceRecommendations);
        block.Recommendations[0].Overridden = true;
        Assert.True(SoilReportPrintLayout.ColumnWidth(report, block, SoilReportSection.BalanceRecommendations) > rateWidth);

        // Integer product rates still produce fractional elemental additions in the printed rows.
        block.Recommendations = [new() { Product = "Lime", Rate = 99 }, new() { Product = "Dolomite", Rate = 99 }];
        Assert.Equal(57.42, SoilReportPrintLayout.Contribution(block, "Calcium"), 2);
        Assert.Equal(9.9, SoilReportPrintLayout.Contribution(block, "Magnesium"), 2);
        Assert.Equal(11, SoilReportPrintLayout.ColumnWidth(report, block, SoilReportSection.BalanceRecommendations));
        // Small fractional amounts fit the minimum column. Larger contributions must still widen
        // it, even when the individual integer product rates would need less space.
        block.Recommendations.ForEach(item => item.Rate = 999999);
        var contributionWidth = SoilReportPrintLayout.ColumnWidth(report, block, SoilReportSection.BalanceRecommendations);
        block.Recommendations.ForEach(item => item.Product = "Other " + item.Product);
        Assert.True(contributionWidth > SoilReportPrintLayout.ColumnWidth(report, block, SoilReportSection.BalanceRecommendations));
    }

    [Theory]
    [InlineData(SoilReportSection.RequiredAmounts)]
    [InlineData(SoilReportSection.BalanceRecommendations)]
    public void Amount_columns_use_the_display_font_without_shrinking_type(SoilReportSection section)
    {
        var report = new SoilReportDocument();
        var block = new SoilReportBlock
        {
            Requirements = [new() { Amount = -12345.67 }],
            Recommendations = [new() { Product = "Lime", Rate = 12345.67, Overridden = true }]
        };
        var printWidth = SoilReportPrintLayout.ColumnWidth(report, block, section);
        var screenWidth = SoilReportPrintLayout.ColumnWidth(report, block, section, SoilReportPrintLayout._amountScreenFontSize);
        Assert.True(screenWidth > printWidth);
        // These figures previously consumed more than 20 mm. The shared 7 pt print font and narrower punctuation
        // leaves space for more blocks while retaining padding and the adjustment marker.
        Assert.InRange(printWidth, 12, 16);
    }
}
