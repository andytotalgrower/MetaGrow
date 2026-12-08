using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using DevExpress.Blazor;
using MetaGrow.Shared.Models;
using MetaGrow.Web.Components.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace MetaGrow.Web.Tests;

public sealed class SoilReportPlannedEffectRenderingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Shortfalls_and_excess_remain_visible_while_satisfactory_cells_are_quiet(bool print)
    {
        var document = Example();
        var before = JsonSerializer.Serialize(document);
        var html = WebUtility.HtmlDecode(await Render<SoilReportPlannedEffect>(document, new()
        {
            ["Blocks"] = document.Blocks.ToArray(), ["PrintLayout"] = print
        }));

        Assert.Contains("Planned effect", html);
        Assert.Contains("effect-cell effect-under", html);
        Assert.Contains("effect-cell effect-met", html);
        Assert.Contains("effect-cell effect-over", html);
        Assert.Contains(">50%</strong>", html);
        Assert.DoesNotContain(">100%</strong>", html);
        Assert.Contains(">150%</strong>", html);
        Assert.Contains("Extra supplied", html);
        Assert.Contains("190 kg/ha is supplied above the calculated requirement", html);
        Assert.DoesNotContain("effect-track", html);
        Assert.DoesNotContain("✓", html);
        Assert.Contains(">↑</strong>", html);
        Assert.DoesNotContain(">pH rise</strong>", html);
        Assert.Contains("not a prediction of the next soil test", html);
        Assert.DoesNotContain("Excluded block", html);
        Assert.Equal(before, JsonSerializer.Serialize(document));
        if (print)
        {
            Assert.DoesNotContain("<button", html);
            Assert.DoesNotContain("Select a cell", html);
        }
        else
        {
            Assert.Contains("Select a cell for details", html);
            Assert.Contains("aria-expanded=\"false\"", html);
            Assert.Contains("aria-label=\"Block 1", html);
        }
    }

    [Fact]
    public async Task Staff_shared_and_print_content_show_reviewed_effects_below_rates_and_ignore_unaccepted_ai_rates()
    {
        var document = Example();
        var batch = new SoilReportAiRateGroupingBatch
        {
            Changes = [new(1, "Block 1", "Banana", "Lime", 500, 1000, 2000)]
        };
        // Omitting staff callbacks mirrors a shared report; grouping data changes only its AI rate rows.
        var html = await Render<SoilReportView>(document, new() { ["RateGroupingBatch"] = batch });
        var matrices = Regex.Matches(html, "<section class=\"planned-effects\".*?</section>", RegexOptions.Singleline);
        Assert.Equal(2, matrices.Count);
        // The matrix has its own horizontal scroller, so online block identities must remain visible.
        Assert.DoesNotContain("effect-headings-hidden", matrices[0].Value);
        Assert.Contains(">Block 1</span>", matrices[0].Value);
        Assert.All(matrices.Cast<Match>(), matrix =>
        {
            Assert.Contains(">50%</strong>", matrix.Value);
            Assert.DoesNotContain("200%", matrix.Value);
            Assert.DoesNotContain("Lime proposed AI rates", matrix.Value);
        });
        Assert.True(html.IndexOf("balancing-table", StringComparison.Ordinal) < html.IndexOf("class=\"planned-effects\"", StringComparison.Ordinal));
        Assert.Equal(500, document.Blocks[0].Recommendations[0].Rate);
    }

    [Fact]
    public async Task Effects_follow_balancing_section_visibility_and_never_appear_on_a_tissue_only_report()
    {
        var document = Example();
        var hidden = await Render<SoilReportView>(document, new()
        {
            ["Sections"] = new SoilReportSectionPreference { HiddenSections = [SoilReportSection.BalanceRecommendations] }
        });
        Assert.DoesNotContain("class=\"planned-effects\"", hidden);

        document.Options.IncludeSoil = false;
        Assert.DoesNotContain("class=\"planned-effects\"", await Render<SoilReportView>(document));
    }

    [Fact]
    public async Task Missing_chemistry_stays_an_explicit_check_instead_of_a_false_target_success()
    {
        var document = Example();
        document.Blocks[0].Values.Clear();
        var html = await Render<SoilReportPlannedEffect>(document, new() { ["Blocks"] = new[] { document.Blocks[0] } });
        Assert.Contains("Check data", html);
        Assert.Contains("effect-cell effect-unavailable", html);
        Assert.DoesNotContain(">100%</strong>", html);
        Assert.DoesNotContain("NaN", html);
        Assert.DoesNotContain("Infinity", html);
    }

    [Fact]
    public async Task An_untreated_cell_is_blank_and_neutral_but_still_exposes_its_review_details()
    {
        var document = Example();
        document.Blocks[3].Recommendations[0].Rate = 0;
        var html = WebUtility.HtmlDecode(await Render<SoilReportPlannedEffect>(document, new() { ["Blocks"] = document.ReportedBlocks.ToArray() }));
        var cell = Regex.Matches(html, "<td class=\"effect-cell effect-noapplication\".*?</td>", RegexOptions.Singleline).Cast<Match>()
            .Single(match => match.Value.Contains("aria-label=\"Block 4", StringComparison.Ordinal)
                && match.Value.Contains("Calcium", StringComparison.Ordinal)).Value;

        // Other blocks receive calcium, so this untreated block retains its aligned, inspectable blank cell.
        Assert.Contains("aria-label=\"Block 4", cell);
        Assert.Contains("application", cell, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<button", cell);
        Assert.DoesNotContain(">In range</strong>", cell);
        Assert.DoesNotContain(">0%</strong>", cell);
        Assert.DoesNotContain("effect-under", cell);
        Assert.DoesNotContain("effect-withinrange", cell);
        Assert.DoesNotContain("✓", cell);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Only_treated_blocks_show_potassium_changes_even_when_untreated_readings_are_below_target(bool print)
    {
        var document = new SoilReportDocument
        {
            Blocks = Enumerable.Range(1, 2).Select(index => new SoilReportBlock
            {
                LabSoilId = index, Name = index == 1 ? "Treated block" : "Untreated block",
                Values = { ["PotassiumPpm"] = new() { Value = 10, Minimum = 15, Target = 20, Maximum = 25 } },
                Requirements = [new() { Key = "PotassiumPpm", Name = "Potassium", Amount = 100 }],
                // The final zero overrides an earlier calculated rate; the saved plan supplies no potassium here.
                Recommendations = [new() { Product = "Potassium Elemental", Rate = index == 1 ? 40 : 0, CalculatedRate = 40 }]
            }).ToList()
        };
        var html = WebUtility.HtmlDecode(await Render<SoilReportPlannedEffect>(document, new()
        {
            ["Blocks"] = document.ReportedBlocks.ToArray(), ["PrintLayout"] = print
        }));
        var untreated = Assert.Single(Regex.Matches(html, "<td class=\"effect-cell effect-noapplication\".*?</td>", RegexOptions.Singleline).Cast<Match>()).Value;

        Assert.Contains(">40%</strong>", html);
        Assert.Contains("effect-cell effect-under", html);
        Assert.Contains("Untreated block", untreated);
        Assert.DoesNotContain(">0%</strong>", html);
        Assert.DoesNotContain("effect-symbol", untreated);
        Assert.DoesNotContain("effect-met", untreated);
        Assert.DoesNotContain("effect-under", untreated);
        Assert.Contains("Blank cells: no application", html);
    }

    [Fact]
    public async Task A_report_with_only_satisfied_rows_has_no_planned_effect_matrix()
    {
        var document = new SoilReportDocument
        {
            Blocks = [new()
            {
                LabSoilId = 1, Name = "Satisfied block",
                Values = { ["CopperPpm"] = new() { Value = 10, Minimum = 15, Target = 20, Maximum = 25 } },
                Requirements = [new() { Key = "CopperPpm", Name = "Copper", Amount = 10 }],
                Recommendations = [new() { Product = "Copper Elemental", Rate = 10, CalculatedRate = 10 }]
            }]
        };

        Assert.DoesNotContain("class=\"planned-effects\"", await Render<SoilReportPlannedEffect>(document, new() { ["Blocks"] = document.ReportedBlocks.ToArray() }));
    }

    private static SoilReportDocument Example()
    {
        // These are frozen theoretical requirements, not predictions of future measured calcium.
        var document = new SoilReportDocument();
        foreach (var (id, rate, required) in new[] { (1, 500d, 380d), (2, 1000d, 380d), (3, 1500d, 380d), (4, 500d, 0d) })
        {
            document.Blocks.Add(new()
            {
                LabSoilId = id, Name = "Block " + id, Crop = "Banana",
                Values = new(StringComparer.OrdinalIgnoreCase)
                {
                    ["CalciumPpm"] = new() { Value = required == 0 ? 200 : 10, Minimum = 150, Target = 200, Maximum = 250 },
                    ["PhH2o"] = new() { Value = 5, Minimum = 5.5, Target = 6.1, Maximum = 6.5 }
                },
                Requirements = [new() { Key = "CalciumPpm", Name = "Calcium (ppm)", Amount = required }],
                Recommendations = [new() { Product = "Lime", Rate = rate, CalculatedRate = 1000, Overridden = rate != 1000, Reason = "Reviewed rate" }]
            });
        }
        document.Blocks.Add(new() { LabSoilId = 9, Name = "Excluded block", Excluded = true });
        return document;
    }

    private static async Task<string> Render<T>(SoilReportDocument document, Dictionary<string, object?>? extra = null) where T : IComponent
    {
        var collection = new ServiceCollection().AddLogging();
        collection.AddDevExpressBlazor();
        collection.AddSingleton<NavigationManager, TestNavigation>();
        collection.AddSingleton<IJSRuntime, NoJavaScript>();
        await using var services = collection.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var parameters = extra ?? new(); parameters["Document"] = document;
        return await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<T>(ParameterView.FromDictionary(parameters))).ToHtmlString());
    }

    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("https://localhost/", "https://localhost/soil-report/10");
    }
    private sealed class NoJavaScript : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => ValueTask.FromResult(default(TValue)!);
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) => InvokeAsync<TValue>(identifier, args);
    }
}
