using System.Text.Json;
using MetaGrow.Shared.Models;
using MetaGrow.Web.Models;
using MetaGrow.Web.Services;

namespace MetaGrow.Web.Tests;

public sealed class SoilReportPlannedEffectLayoutTests
{
    [Fact]
    public void Product_continuations_show_effects_once_after_each_blocks_final_reviewed_rates()
    {
        var report = Example(20);
        foreach (var block in report.Blocks)
            block.Recommendations.AddRange(Enumerable.Range(1, 35).Select(index => new SoilReportRecommendation
            { Product = "Additional product " + index, Rate = index, Order = index + 1 }));
        var before = JsonSerializer.Serialize(report);

        var layout = SoilReportAmountLayoutService.Layout(report, SoilReportSection.BalanceRecommendations);

        Assert.True(layout.Pages.Count > 1);
        foreach (var block in report.ReportedBlocks)
        {
            var pages = layout.Pages.Where(page => page.Blocks.Contains(block)).ToList();
            Assert.Same(pages[^1], Assert.Single(pages, page => page.ShowPlannedEffects));
            Assert.Equal(block.Recommendations.Select(item => item.Product), pages.SelectMany(page => page.Products));
        }
        Assert.Equal(before, JsonSerializer.Serialize(report));
    }

    [Fact]
    public void Effect_matrix_moves_together_to_a_continuation_after_a_long_adjustment()
    {
        var report = Example(1);
        report.Blocks[0].Recommendations[0].Overridden = true;
        // A long reviewed explanation uses the last space on the rate page; the matrix must
        // remain a complete following block rather than overflowing or repeating on both pages.
        report.Blocks[0].Recommendations[0].Reason = new string('W', 1850);

        var layout = SoilReportAmountLayoutService.Layout(report, SoilReportSection.BalanceRecommendations);

        var effectPage = Assert.Single(layout.Pages, page => page.ShowPlannedEffects);
        Assert.Same(layout.Pages[^1], effectPage);
        Assert.Empty(effectPage.Products);
        Assert.Empty(effectPage.Contributions);
        Assert.Empty(effectPage.Adjustments);
        Assert.Single(layout.Pages.SelectMany(page => page.Adjustments));
    }

    [Fact]
    public void Zero_reviewed_rates_do_not_reserve_effect_pages_or_discard_theoretical_requirements()
    {
        var report = Example(35);
        foreach (var block in report.Blocks) block.Recommendations[0].Rate = 0;

        var layout = SoilReportAmountLayoutService.Layout(report, SoilReportSection.BalanceRecommendations);

        // No application means no planned change, even though the separate requirements
        // table still records a shortfall that may be addressed in another program.
        Assert.Single(layout.Pages);
        Assert.All(layout.Pages, page =>
        {
            Assert.Empty(page.Products);
            Assert.False(page.ShowPlannedEffects);
        });
        Assert.False(SoilReportAmountLayoutService.ScreenPage(report, SoilReportSection.BalanceRecommendations).ShowPlannedEffects);
        Assert.All(report.Blocks, block => Assert.Equal(200, Assert.Single(block.Requirements).Amount));
        Assert.Single(SoilReportAmountLayoutService.ScreenPage(report, SoilReportSection.RequiredAmounts).Requirements);
    }

    [Fact]
    public void Requirements_and_empty_reports_never_receive_recommendation_effects()
    {
        var report = Example(2);
        Assert.All(SoilReportAmountLayoutService.Layout(report, SoilReportSection.RequiredAmounts).Pages,
            page => Assert.False(page.ShowPlannedEffects));
        Assert.False(SoilReportAmountLayoutService.ScreenPage(report, SoilReportSection.RequiredAmounts).ShowPlannedEffects);
        Assert.False(SoilReportAmountLayoutService.ScreenPage(new(), SoilReportSection.BalanceRecommendations).ShowPlannedEffects);
    }

    [Fact]
    public void All_satisfied_blocks_do_not_reserve_or_render_an_empty_effect_matrix()
    {
        var report = BoronExample(20);

        Assert.False(SoilReportAmountLayoutService.ScreenPage(report, SoilReportSection.BalanceRecommendations).ShowPlannedEffects);
        Assert.All(SoilReportAmountLayoutService.Layout(report, SoilReportSection.BalanceRecommendations).Pages,
            page => Assert.False(page.ShowPlannedEffects));
    }

    [Fact]
    public void A_later_block_shortfall_keeps_its_nutrient_row_on_every_printed_block_group()
    {
        var report = BoronExample(35);
        report.Blocks[^1].Recommendations[0].Rate = .8;

        var layout = SoilReportAmountLayoutService.Layout(report, SoilReportSection.BalanceRecommendations);

        Assert.True(layout.Pages.Select(page => page.Blocks[0].LabSoilId).Distinct().Count() > 1);
        foreach (var page in layout.Pages.Where(page => page.ShowPlannedEffects))
        {
            // Row visibility belongs to the whole report, including when this particular
            // column group has only satisfied cells that will be displayed as blanks.
            Assert.Equal("boron", Assert.Single(SoilReportPlannedEffects.Build(report, page.Blocks)).Key);
        }
        foreach (var block in report.ReportedBlocks)
            Assert.Single(layout.Pages, page => page.ShowPlannedEffects && page.Blocks.Contains(block));
    }

    [Fact]
    public void An_excluded_shortfall_does_not_keep_an_otherwise_satisfied_row_visible()
    {
        var report = BoronExample(35);
        report.Blocks[^1].Recommendations[0].Rate = .8;
        report.Blocks[^1].Excluded = true;

        Assert.False(SoilReportAmountLayoutService.ScreenPage(report, SoilReportSection.BalanceRecommendations).ShowPlannedEffects);
        Assert.All(SoilReportAmountLayoutService.Layout(report, SoilReportSection.BalanceRecommendations).Pages,
            page => Assert.False(page.ShowPlannedEffects));
    }

    [Fact]
    public void One_applied_block_keeps_a_consistent_row_without_showing_changes_for_untreated_blocks()
    {
        var report = BoronExample(35);
        foreach (var block in report.Blocks) block.Recommendations[0].Rate = 0;
        report.Blocks[^1].Recommendations[0].Rate = .8;
        var treatedId = report.Blocks[^1].LabSoilId;

        var layout = SoilReportAmountLayoutService.Layout(report, SoilReportSection.BalanceRecommendations);

        Assert.True(layout.Pages.Select(page => page.Blocks[0].LabSoilId).Distinct().Count() > 1);
        foreach (var page in layout.Pages.Where(page => page.ShowPlannedEffects))
        {
            // Row visibility is global; earlier print groups retain their aligned blank
            // cells while the one treated block keeps its actual coverage percentage.
            var row = Assert.Single(SoilReportPlannedEffects.Build(report, page.Blocks));
            Assert.Equal("boron", row.Key);
            foreach (var cell in row.Cells)
            {
                if (cell.LabSoilId == treatedId)
                {
                    Assert.Equal(SoilReportPlannedEffectStatus.Under, cell.Status);
                    Assert.Equal(50, cell.CoveragePercent);
                }
                else
                {
                    Assert.Equal(SoilReportPlannedEffectStatus.NoApplication, cell.Status);
                    Assert.Empty(cell.Text);
                    Assert.Null(cell.CoveragePercent);
                }
            }
        }
        foreach (var block in report.ReportedBlocks)
            Assert.Single(layout.Pages, page => page.ShowPlannedEffects && page.Blocks.Contains(block));
    }

    [Fact]
    public void Excluding_the_only_treated_block_removes_the_unapplied_nutrient_row_and_matrix()
    {
        var report = BoronExample(35);
        foreach (var block in report.Blocks) block.Recommendations[0].Rate = 0;
        report.Blocks[^1].Recommendations[0].Rate = .8;
        report.Blocks[^1].Excluded = true;

        Assert.Empty(SoilReportPlannedEffects.Build(report));
        Assert.False(SoilReportAmountLayoutService.ScreenPage(report, SoilReportSection.BalanceRecommendations).ShowPlannedEffects);
        Assert.All(SoilReportAmountLayoutService.Layout(report, SoilReportSection.BalanceRecommendations).Pages,
            page => Assert.False(page.ShowPlannedEffects));
    }

    private static SoilReportDocument BoronExample(int blocks) => new()
    {
        // A single-element product isolates global row visibility from liming directions
        // and missing secondary-nutrient composition in the pagination regression.
        Blocks = Enumerable.Range(1, blocks).Select(index => new SoilReportBlock
        {
            LabSoilId = index, Name = "Block " + index,
            Values = new(StringComparer.OrdinalIgnoreCase)
            {
                ["BoronPpm"] = new() { Value = 1.2, Minimum = 1, Target = 2, Maximum = 3 }
            },
            Requirements = [new() { Key = "BoronPpm", Name = "Boron", Amount = 1.6 }],
            Recommendations = [new() { Product = "Boron Elemental", Rate = 1.6, CalculatedRate = 1.6 }]
        }).ToList()
    };

    private static SoilReportDocument Example(int blocks)
    {
        // Frozen requirement and conversion evidence mirrors a real calcium balance while
        // keeping print-layout verification independent of databases and the API calculator.
        var report = new SoilReportDocument();
        foreach (var index in Enumerable.Range(1, blocks))
        {
            report.Blocks.Add(new()
            {
                LabSoilId = index, Name = "Block " + index,
                Values = new(StringComparer.OrdinalIgnoreCase)
                {
                    ["CalciumPpm"] = new() { Value = 100, Minimum = 150, Target = 200, Maximum = 250 }
                },
                Requirements = [new() { Key = "CalciumPpm", Name = "Calcium (ppm)", Amount = 200 }],
                Recommendations = [new() { Product = "Lime", Rate = 500, CalculatedRate = 500, Order = 1 }]
            });
            report.Trace.Add(new()
            {
                LabSoilId = index, Rule = "required-formula-0", Measure = "CalciumPpm", Result = 200,
                Inputs = new() { ["actual"] = 100, ["target"] = 200, ["TEC"] = 10, ["parameter"] = 0, ["percentDivisor"] = 1 }
            });
            report.Trace.Add(new()
            {
                LabSoilId = index, Rule = "balance-product", Measure = "CalciumPpm", Result = 200 * 2.631579,
                Inputs = new() { ["required"] = 200, ["multiplier"] = 2.631579 }
            });
        }
        return report;
    }
}
