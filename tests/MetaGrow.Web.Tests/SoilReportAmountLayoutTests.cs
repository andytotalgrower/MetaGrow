using System.Text.Json;
using MetaGrow.Shared.Models;
using MetaGrow.Web.Services;

namespace MetaGrow.Web.Tests;

public sealed class SoilReportAmountLayoutTests
{
    [Theory]
    [InlineData(SoilReportSection.RequiredAmounts)]
    [InlineData(SoilReportSection.BalanceRecommendations)]
    public void Landscape_is_selected_only_when_it_removes_a_page(SoilReportSection section)
    {
        var report = Example(16, 8);
        var before = JsonSerializer.Serialize(report);
        var layout = SoilReportAmountLayoutService.Layout(report, section);
        Assert.True(layout.Landscape);
        Assert.Single(layout.Pages);
        Assert.Equal(report.ReportedBlocks, layout.Pages.SelectMany(page => page.Blocks));
        Assert.Equal(before, JsonSerializer.Serialize(report));
        // A narrow survey already fits on one portrait page, so screen and print keep portrait.
        report.Blocks = report.Blocks.Take(5).ToList();
        Assert.False(SoilReportAmountLayoutService.Layout(report, section).Landscape);
    }

    [Fact]
    public void Extra_measurement_rows_can_cancel_the_width_advantage_of_landscape()
    {
        var report = Example(16, 25);
        var layout = SoilReportAmountLayoutService.Layout(report, SoilReportSection.RequiredAmounts);
        Assert.False(layout.Landscape);
        // Every measure remains present for every block, even with column and row continuations.
        foreach (var block in report.ReportedBlocks)
            Assert.Equal(block.Requirements.Select(item => item.Key), layout.Pages.Where(page => page.Blocks.Contains(block))
                .SelectMany(page => page.Requirements).Select(item => item.Key));
        Assert.Equal(25, SoilReportAmountLayoutService.ScreenPage(report, SoilReportSection.RequiredAmounts).Requirements.Count);
    }

    [Fact]
    public void Product_continuations_retain_all_rates_contributions_and_adjustment_reasons()
    {
        var report = Example(16, 8);
        foreach (var block in report.Blocks)
            block.Recommendations = Enumerable.Range(1, 30).Select(index => new SoilReportRecommendation
            { Product = "Product " + index, Rate = 42, Order = index, Overridden = index == 1, Reason = new string('W', 220) }).ToList();
        var layout = SoilReportAmountLayoutService.Layout(report, SoilReportSection.BalanceRecommendations);
        Assert.True(layout.PageCount > 1);
        foreach (var block in report.ReportedBlocks)
        {
            var pages = layout.Pages.Where(page => page.Blocks.Contains(block)).ToList();
            Assert.Equal(block.Recommendations.Select(item => item.Product), pages.SelectMany(page => page.Products));
            // These products contain no lime or dolomite, so their zero contribution rows are omitted.
            Assert.All(pages, page => Assert.False(page.ShowContributions));
            Assert.Single(pages.SelectMany(page => page.Adjustments), item => item.BlockName == block.Name);
        }
    }

    [Fact]
    public void A_single_oversized_adjustment_counts_its_native_continuation_pages()
    {
        var report = Example(1, 1);
        report.Blocks[0].Recommendations[0].Overridden = true;
        report.Blocks[0].Recommendations[0].Reason = new string('W', 10000);
        var layout = SoilReportAmountLayoutService.Layout(report, SoilReportSection.BalanceRecommendations);
        Assert.True(layout.PageCount > layout.Pages.Count);
        Assert.Single(layout.Pages.SelectMany(page => page.Adjustments));
    }

    [Theory]
    [InlineData(SoilReportSection.RequiredAmounts)]
    [InlineData(SoilReportSection.BalanceRecommendations)]
    public void Nineteen_blocks_with_standard_measurements_keep_readable_amounts_and_matching_effect_spacing(SoilReportSection section)
    {
        var report = Example(19, 20);
        // Exercise the real range of label lengths and fractional widths without storing farm data.
        string[] labels = ["Phosphorus Colwell (ppm)", "Sulphur MCP (ppm)", "Manganese DTPA (ppm)",
            "Boron CaCl2 (ppm)", "Copper DTPA (ppm)", "Iron DTPA (ppm)", "Zinc DTPA (ppm)",
            "pH [1:5 H2O]", "Exchange Sodium %", "Exchange Potassium %", "Exchange Calcium %",
            "Exchange Magnesium %", "Exchange Aluminium %", "Exchange H+ %", "Calcium Magnesium Ratio",
            "pH [Ca Cl]", "Chloride (ppm)", "Potassium Magnesium Ratio", "Potassium (ppm)", "Magnesium (ppm)"];
        foreach (var block in report.Blocks)
        {
            for (var index = 0; index < labels.Length; index++)
            {
                block.Requirements[index].Name = labels[index];
                block.Requirements[index].Amount = block.LabSoilId % 6 == 0 ? 1466.57 : 42;
            }
            block.Recommendations = [new() { Product = "Lime", Rate = 2500 },
                new() { Product = "Dolomite", Rate = 1000 }, new() { Product = "Gypsum", Rate = 500 }];
        }
        report.Blocks[0].Recommendations[0].Rate = 12345.67;
        report.Blocks[0].Recommendations[0].Overridden = true;
        report.Blocks[0].Recommendations[0].Reason = "Adjusted for application conditions.";
        var before = JsonSerializer.Serialize(report);
        var layout = SoilReportAmountLayoutService.Layout(report, section);
        if (section == SoilReportSection.RequiredAmounts)
        {
            Assert.True(layout.Landscape);
            Assert.Equal(1, layout.PageCount);
            var page = Assert.Single(layout.Pages);
            Assert.Equal(19, page.Blocks.Length);
            Assert.Equal(20, page.Requirements.Count);
        }
        else
        {
            // The effect matrix now uses the same print padding as recommendations. Its
            // additional rows need two pages; portrait wins the page-count tie without shrinking text.
            Assert.False(layout.Landscape);
            Assert.Equal(2, layout.PageCount);
            Assert.Equal(report.ReportedBlocks, layout.Pages.SelectMany(page => page.Blocks));
            Assert.All(layout.Pages, page =>
            {
                Assert.Equal(3, page.Products.Count);
                Assert.True(page.ShowContributions);
                Assert.True(page.ShowPlannedEffects);
            });
            Assert.Single(layout.Pages.SelectMany(page => page.Adjustments));
        }
        Assert.Equal(before, JsonSerializer.Serialize(report));
    }

    [Fact]
    public void Requirements_are_filtered_across_the_whole_included_report_before_print_groups_are_split()
    {
        var report = Example(35, 3);
        foreach (var block in report.Blocks)
        {
            block.Requirements.ForEach(item => item.Amount = 0);
            block.Requirements[1].Amount = .004; // This also displays as blank at the report's precision.
        }
        report.Blocks[^1].Requirements[0].Amount = -.1;
        report.Blocks.Add(new() { LabSoilId = 99, Excluded = true,
            Requirements = [new() { Key = "R3", Amount = 100 }] });
        var before = JsonSerializer.Serialize(report);
        var screen = SoilReportAmountLayoutService.ScreenPage(report, SoilReportSection.RequiredAmounts);
        Assert.Equal("R1", Assert.Single(screen.Requirements).Key);
        var layout = SoilReportAmountLayoutService.Layout(report, SoilReportSection.RequiredAmounts);
        Assert.True(layout.Pages.Count > 1);
        // The first group is all zero for this measure, but the later block still needs the row.
        Assert.All(layout.Pages, page => Assert.Equal("R1", Assert.Single(page.Requirements).Key));
        Assert.Equal(before, JsonSerializer.Serialize(report));
    }

    [Fact]
    public void Recommendations_omit_zero_products_and_individual_zero_contributions_but_keep_adjustments()
    {
        var report = Example(3, 1);
        foreach (var block in report.Blocks)
            block.Recommendations = [new() { Product = "Lime", Rate = 100 },
                new() { Product = "Boron", Rate = 0, CalculatedRate = 10, Overridden = true, Reason = "Removed after review." }];
        report.Blocks.Add(new() { LabSoilId = 99, Excluded = true,
            Recommendations = [new() { Product = "Dolomite", Rate = 100 }] });
        var before = JsonSerializer.Serialize(report);
        foreach (var page in SoilReportAmountLayoutService.Layout(report, SoilReportSection.BalanceRecommendations).Pages
            .Append(SoilReportAmountLayoutService.ScreenPage(report, SoilReportSection.BalanceRecommendations)))
        {
            Assert.Equal("Lime", Assert.Single(page.Products));
            Assert.Equal("Calcium", Assert.Single(page.Contributions));
            Assert.Equal(3, page.Adjustments.Count);
        }
        Assert.Equal(before, JsonSerializer.Serialize(report));
    }

    [Theory]
    [InlineData(SoilReportSection.RequiredAmounts)]
    [InlineData(SoilReportSection.BalanceRecommendations)]
    public void All_zero_sections_use_one_empty_state_page_instead_of_empty_block_continuations(SoilReportSection section)
    {
        var report = Example(35, 3);
        foreach (var block in report.Blocks)
        {
            block.Requirements.ForEach(item => item.Amount = 0);
            block.Recommendations.ForEach(item => item.Rate = 0);
        }
        var layout = SoilReportAmountLayoutService.Layout(report, section);
        Assert.False(layout.Landscape);
        var page = Assert.Single(layout.Pages);
        Assert.Empty(page.Requirements); Assert.Empty(page.Products); Assert.Empty(page.Contributions);
        Assert.Equal(35, page.Blocks.Length);
    }

    private static SoilReportDocument Example(int blocks, int rows)
    {
        // Synthetic data exercises the switch without persisting real farm details in the test suite.
        var report = new SoilReportDocument();
        for (var index = 1; index <= blocks; index++)
            report.Blocks.Add(new() { LabSoilId = index, Name = "Block " + index,
                Requirements = Enumerable.Range(1, rows).Select(row => new SoilReportRequirement { Key = "R" + row, Name = "Element " + row, Amount = 42 }).ToList(),
                Recommendations = [new() { Product = "Lime", Rate = 42 }] });
        return report;
    }
}
