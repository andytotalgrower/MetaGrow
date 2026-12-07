using System.Text.Json;
using ApiModels.MetaGrow;
using MetaGrow.Api.Services.SoilReports;
using MetaGrow.Shared.Models;

namespace MetaGrow.Api.Tests;

public sealed class SoilReportSugarPotassiumTests
{
    [Theory]
    [InlineData(0, 80)]
    [InlineData(.599, 80)]
    [InlineData(.6, 60)]
    [InlineData(.799, 60)]
    [InlineData(.8, 40)]
    [InlineData(.999, 40)]
    [InlineData(1, 0)]
    [InlineData(2, 0)]
    public void Established_nitric_bands_are_application_rates_per_hectare(double nitric, double expected)
    {
        var source = Source(nitric);
        var report = Calculate(source);

        Assert.Equal(expected, report.Blocks.Single().Recommendations.SingleOrDefault()?.Rate ?? 0);
        var step = Assert.Single(report.Trace, step => step.Rule == "sugar-nitric-potassium-per-hectare");
        Assert.Equal(expected, step.Result);
        Assert.Equal(expected, step.Inputs["bandRate"]);
        Assert.DoesNotContain("hectares", step.Inputs.Keys);
        Assert.DoesNotContain(report.Trace, step => step.Rule == "sugar-nitric-potassium");
        Assert.DoesNotContain(report.Warnings, warning => warning.Contains("block hectares", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(expected > 0, report.Notes.Any(note => note.RuleId == "nitric-potassium"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(.25)]
    [InlineData(1)]
    [InlineData(9)]
    [InlineData(100)]
    public void Area_changes_neither_the_rate_nor_calculation_fingerprint(double hectares)
    {
        var source = Source(.85);
        var original = Calculate(source);
        source.Survey.Blocks[0].Size = hectares;
        var before = JsonSerializer.Serialize(source);

        var changed = Calculate(source);

        // The old 9 ha result was 360 displayed as kg/ha. Both 1 ha and 9 ha now receive 40 kg/ha.
        Assert.Equal(40, changed.Blocks.Single().Recommendations.Single().Rate);
        Assert.Equal(original.InputHash, changed.InputHash);
        Assert.Equal(before, JsonSerializer.Serialize(source));
        Assert.Equal("soil-tissue-5", changed.EngineVersion);
    }

    [Fact]
    public void No_block_area_record_is_needed_to_calculate_a_per_hectare_rate()
    {
        var source = Source(.7);
        source.Survey.Blocks.Clear();

        Assert.Equal(60, Calculate(source).Blocks.Single().Recommendations.Single().Rate);
    }

    [Fact]
    public void Regional_limits_remain_after_band_selection_without_reintroducing_product_rounding()
    {
        var source = Source(.85);
        source.Products[0].RoundTo = 25;
        source.Products[0].RoundType = "U";
        source.ProductLimits.Add(new() { TemplateId = 1, RegionId = 1, ProductName = "Potassium Elemental", MinAmount = 50, MaxAmount = 70 });
        // Ignore a different region's constraint, as the normal report calculation does.
        source.ProductLimits.Add(new() { TemplateId = 1, RegionId = 2, ProductName = "Potassium Elemental", MinAmount = 0, MaxAmount = 10 });

        var report = Calculate(source);

        Assert.Equal(50, report.Blocks.Single().Recommendations.Single().Rate);
        Assert.Equal(40, Assert.Single(report.Trace, step => step.Rule == "sugar-nitric-potassium-per-hectare").Result);
        Assert.Equal(50, Assert.Single(report.Trace, step => step.Rule == "regional-product-limit").Result);
        Assert.DoesNotContain(report.Trace, step => step.Rule == "product-rounding");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Missing_nitric_result_cannot_be_treated_as_zero_and_select_the_eighty_band(bool keepNullColumn)
    {
        var source = Source(.85);
        if (keepNullColumn) source.Samples[0].Values["NitricPotassiumMeq"] = null;
        else source.Samples[0].Values.Remove("NitricPotassiumMeq");

        var report = Calculate(source);

        Assert.Empty(report.Blocks.Single().Recommendations);
        Assert.Contains(report.Trace, step => step.Rule == "sugar-nitric-potassium-unavailable" && step.Result is null);
        Assert.DoesNotContain(report.Trace, step => step.Rule == "sugar-nitric-potassium-per-hectare");
        Assert.Contains(report.Warnings, warning => warning.Contains("No potassium rate has been calculated", StringComparison.Ordinal));
    }

    [Fact]
    public void A_valid_derived_nitric_result_can_select_the_band()
    {
        var source = Source(.85);
        source.Samples[0].Values["NitricPotassiumMeq"] = null;
        source.Samples[0].Values["NitricPotassiumPpm"] = .85 * 390.98;

        var report = Calculate(source);

        Assert.Equal(40, report.Blocks.Single().Recommendations.Single().Rate);
        Assert.Contains(report.Trace, step => step.Rule == "ppm-to-meq" && step.Measure == "NitricPotassiumMeq");
    }

    [Fact]
    public void A_potassium_mapping_without_a_configured_nitric_target_cannot_select_a_band()
    {
        var source = Source(.85);
        source.Targets[0].ObjectName = "PotassiumPpm";

        var report = Calculate(source);

        Assert.Empty(report.Blocks.Single().Recommendations);
        Assert.Contains(report.Trace, step => step.Rule == "sugar-nitric-potassium-unavailable");
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Non_finite_nitric_results_cannot_produce_a_valid_recommendation(double nitric)
    {
        var source = Source(nitric);

        // The existing canonical input fingerprint rejects non-finite JSON numbers before a report can be produced.
        Assert.Throws<ArgumentException>(() => Calculate(source));
    }

    [Fact]
    public void Negative_nitric_results_are_flagged_instead_of_selecting_the_highest_band()
    {
        var report = Calculate(Source(-.1));

        Assert.Empty(report.Blocks.Single().Recommendations);
        Assert.Contains(report.Trace, step => step.Rule == "sugar-nitric-potassium-unavailable");
    }

    private static SoilReportSource Source(double nitric)
    {
        var source = SoilReportTests.Source();
        source.Survey.Samples[0].CropTypeName = "Sugarcane";
        source.Samples[0].Values["NitricPotassiumMeq"] = nitric;
        source.Targets = [new()
        {
            TargetId = 1, ItemId = 1, ItemName = "Nitric Potassium (meq)", ObjectName = "NitricPotassiumMeq",
            AcceptableRangeMin = 1, AcceptableRangeMax = 3, Target = 2,
            BalanceProductId = 1011, BalanceProductName = "Potassium Elemental", BalanceParams = "1"
        }];
        source.Products = [new() { SoilTestProductId = 1011, ProductName = "Potassium Elemental", DisplayOrder = 1 }];
        return source;
    }

    private static SoilReportDocument Calculate(SoilReportSource source) =>
        new SoilReportCalculator(new(SoilReportDefinitionTests.SeedDefinitions())).Calculate(source, 1);
}
