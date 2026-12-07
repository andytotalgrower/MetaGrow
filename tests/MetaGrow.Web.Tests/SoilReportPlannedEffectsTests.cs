using System.Text.Json;
using MetaGrow.Shared.Models;
using MetaGrow.Web.Models;
using MetaGrow.Web.Services;

namespace MetaGrow.Web.Tests;

public sealed class SoilReportPlannedEffectsTests
{
    [Theory]
    [InlineData(50, 50, SoilReportPlannedEffectStatus.Under)]
    [InlineData(100, 100, SoilReportPlannedEffectStatus.Met)]
    [InlineData(150, 150, SoilReportPlannedEffectStatus.Over)]
    public void Coverage_uses_final_reviewed_rates_and_keeps_above_requirement_percentages(double rate, double percent, SoilReportPlannedEffectStatus status)
    {
        var report = Report("CalciumPpm", "Calcium", 38, "Lime", rate);
        report.Blocks[0].Recommendations[0].CalculatedRate = 999;
        report.Blocks[0].Recommendations[0].Overridden = true;
        if (status == SoilReportPlannedEffectStatus.Met) AddShortfallBlock(report, "CalciumPpm");
        var before = JsonSerializer.Serialize(report);

        var cell = Cell(report, "calcium");

        Assert.Equal(percent, cell.CoveragePercent!.Value, 6);
        Assert.Equal(status, cell.Status);
        Assert.Equal(rate * .38, cell.Supplied!.Value, 6);
        Assert.Equal(Math.Max(0, 38 - rate * .38), cell.Remaining!.Value, 6);
        Assert.Equal(Math.Max(0, rate * .38 - 38), cell.Excess!.Value, 6);
        Assert.Equal(before, JsonSerializer.Serialize(report));
    }

    [Fact]
    public void Lime_and_dolomite_contributions_are_combined_without_adding_duplicate_deficit_representations()
    {
        var report = Report("CalciumPpm", "Calcium", 100, "Lime", 100);
        var block = report.Blocks[0];
        block.Requirements.Add(new() { Key = "ExchangeCalciumPc", Name = "Exchange calcium", Amount = 50 });
        block.Values["ExchangeCalciumPc"] = Reading();
        block.Recommendations.Add(new() { Product = "Dolomite", Rate = 200 });

        var cell = Cell(report, "calcium");

        Assert.Equal(100, cell.Required);
        Assert.Equal(78, cell.Supplied);
        Assert.Equal(78, cell.CoveragePercent);
        Assert.Equal(22, cell.Remaining);
        Assert.Contains("Lime 100 kg/ha", cell.Detail);
        Assert.Contains("Dolomite 200 kg/ha", cell.Detail);
    }

    [Fact]
    public void Zero_requirement_with_additions_shows_extra_supply_without_dividing_by_zero()
    {
        var report = Report("CalciumPpm", "Calcium", 0, "Lime", 100);
        report.Blocks[0].Values["CalciumPpm"] = new() { Value = 30, Target = 20, Minimum = 15, Maximum = 25 };

        var cell = Cell(report, "calcium");

        Assert.Equal(SoilReportPlannedEffectStatus.Over, cell.Status);
        Assert.Equal("Extra supplied", cell.Text);
        Assert.Null(cell.CoveragePercent);
        Assert.Equal(38, cell.Excess);
        Assert.Contains("No calculated requirement remains", cell.Detail);
    }

    [Fact]
    public void No_application_has_no_planned_change_independently_of_the_current_reading()
    {
        var report = Report("CalciumPpm", "Calcium", 0, "Lime", 0);
        report.Blocks[0].Values["CalciumPpm"] = Reading(19);
        AddShortfallBlock(report, "CalciumPpm");

        var cell = Cell(report, "calcium");

        Assert.Equal(SoilReportPlannedEffectStatus.NoApplication, cell.Status);
        Assert.Equal("", cell.Text);
        Assert.Null(cell.CoveragePercent);
    }

    [Theory]
    [InlineData("CopperPpm", "Copper", "Copper Elemental", "copper")]
    [InlineData("ZincPpm", "Zinc", "Zinc Elemental", "zinc")]
    public void Minimum_trigger_rules_without_an_application_leave_the_cell_quiet(string measure, string label, string product, string key)
    {
        var report = Report(measure, label, 0, product, 0);
        report.Blocks[0].Values[measure] = Reading(19);
        AddShortfallBlock(report, measure);

        var cell = Cell(report, key);

        Assert.Equal(SoilReportPlannedEffectStatus.NoApplication, cell.Status);
        Assert.Null(cell.CoveragePercent);
    }

    [Theory]
    [InlineData("missing-lab-value")]
    [InlineData("invalid-legacy-formula-parameters")]
    public void Flagged_source_calculations_never_become_zero_or_fully_supplied_estimates(string rule)
    {
        var report = Report("CalciumPpm", "Calcium", 0, "Lime", 100);
        report.Trace.Add(new() { LabSoilId = 1, Measure = "CalciumPpm", Rule = rule });

        var cell = Cell(report, "calcium");

        Assert.Equal(SoilReportPlannedEffectStatus.Unavailable, cell.Status);
        Assert.Null(cell.CoveragePercent);
        Assert.Null(cell.Supplied);
    }

    [Fact]
    public void Missing_readings_and_missing_target_ranges_are_explicit_checks()
    {
        var report = Report("CalciumPpm", "Calcium", 100, "Lime", 100);
        report.Blocks[0].Values["CalciumPpm"].Value = null;
        Assert.Equal(SoilReportPlannedEffectStatus.Unavailable, Cell(report, "calcium").Status);
        report.Blocks[0].Values["CalciumPpm"] = Reading();
        report.Blocks[0].Values["CalciumPpm"].Maximum = null;
        Assert.Equal(SoilReportPlannedEffectStatus.Unavailable, Cell(report, "calcium").Status);
    }

    [Fact]
    public void Exact_frozen_salt_conversion_can_be_reused_for_its_recorded_element_only()
    {
        var report = Report("CopperPpm", "Copper", 2, "Copper Sulphate", 5);
        report.Trace.Add(new() { LabSoilId = 1, Rule = "balance-product", Measure = "CopperPpm",
            Explanation = "Convert elemental requirement to Copper Sulphate.", Inputs = new() { ["required"] = 2, ["multiplier"] = 4 } });

        var copper = Cell(report, "copper");

        Assert.Equal(62.5, copper.CoveragePercent);
        Assert.Equal(1.25, copper.Supplied);
        Assert.Equal(SoilReportPlannedEffectStatus.Under, copper.Status);
        Assert.Equal(SoilReportPlannedEffectStatus.Unavailable, Cell(report, "sulphur").Status);
    }

    [Fact]
    public void Unknown_salt_composition_is_not_replaced_by_an_assumed_elemental_rate()
    {
        var report = Report("BoronPpm", "Boron", 2, "Solubor", 2);

        var cell = Cell(report, "boron");

        Assert.Equal(SoilReportPlannedEffectStatus.Unavailable, cell.Status);
        Assert.Null(cell.CoveragePercent);
        Assert.Contains("composition", cell.Detail);
    }

    [Fact]
    public void Legacy_sugar_potassium_area_warning_suppresses_even_reviewed_rate_coverage()
    {
        var report = Report("PotassiumPpm", "Potassium", 100, "Potassium Elemental", 100);
        report.Trace.Add(new() { LabSoilId = 1, Rule = "sugar-nitric-potassium", Measure = "Potassium Elemental" });

        var cell = Cell(report, "potassium");

        Assert.Equal(SoilReportPlannedEffectStatus.Unavailable, cell.Status);
        Assert.Null(cell.CoveragePercent);
        Assert.Contains("block area", cell.Detail);
    }

    [Theory]
    [InlineData(1, 40, 40, true)]
    [InlineData(9, 40, 360, false)]
    [InlineData(.25, 40, 10, false)]
    [InlineData(0, 0, 0, true)]
    [InlineData(9, 0, 0, true)]
    [InlineData(1, 40, 999, false)]
    public void Frozen_sugar_rates_are_usable_only_when_the_recorded_area_multiplication_is_numerically_harmless(
        double hectares, double band, double legacyAmount, bool verified)
    {
        var report = Report("PotassiumPpm", "Potassium", 100, "Potassium Elemental", legacyAmount);
        var nitric = band == 0 ? 1.6 : .85;
        report.Blocks[0].Values["NitricPotassiumMeq"] = Reading(nitric);
        report.Trace.Add(new() { LabSoilId = 1, Rule = "sugar-nitric-potassium", Measure = "Potassium Elemental", Result = legacyAmount,
            Inputs = new() { ["bandRate"] = band, ["hectares"] = hectares, ["nitricPotassiumMeq"] = nitric } });
        var before = JsonSerializer.Serialize(report);

        if (legacyAmount == 0)
        {
            Assert.DoesNotContain(SoilReportPlannedEffects.Build(report), row => row.Key == "potassium");
        }
        else if (verified)
        {
            var cell = Cell(report, "potassium");
            Assert.Equal(SoilReportPlannedEffectStatus.Under, cell.Status);
            Assert.Equal(band, cell.CoveragePercent);
        }
        else
        {
            var cell = Cell(report, "potassium");
            Assert.Equal(SoilReportPlannedEffectStatus.Unavailable, cell.Status);
            Assert.Contains("Recalculate", cell.Detail);
        }
        Assert.Equal(before, JsonSerializer.Serialize(report));
    }

    [Fact]
    public void Verified_one_hectare_sugar_snapshot_still_uses_the_final_reviewed_rate()
    {
        var report = Report("PotassiumPpm", "Potassium", 100, "Potassium Elemental", 70);
        report.Blocks[0].Recommendations[0].CalculatedRate = 40;
        report.Blocks[0].Recommendations[0].Overridden = true;
        report.Blocks[0].Values["NitricPotassiumMeq"] = Reading(.85);
        report.Trace.Add(new() { LabSoilId = 1, Rule = "sugar-nitric-potassium", Measure = "Potassium Elemental", Result = 40,
            Inputs = new() { ["bandRate"] = 40, ["hectares"] = 1, ["nitricPotassiumMeq"] = .85 } });

        Assert.Equal(70, Cell(report, "potassium").CoveragePercent);
    }

    [Fact]
    public void Corrected_sugar_rate_trace_allows_percentage_but_unavailable_inputs_still_need_checking()
    {
        var report = Report("PotassiumPpm", "Potassium", 100, "Potassium Elemental", 40);
        report.Trace.Add(new() { LabSoilId = 1, Rule = "sugar-nitric-potassium-per-hectare", Measure = "Potassium Elemental", Result = 40,
            Inputs = new() { ["bandRate"] = 40, ["nitricPotassiumMeq"] = .85 } });
        Assert.Equal(40, Cell(report, "potassium").CoveragePercent);

        report.Trace.Add(new() { LabSoilId = 1, Rule = "sugar-nitric-potassium-unavailable", Measure = "Potassium Elemental" });
        Assert.Equal(SoilReportPlannedEffectStatus.Unavailable, Cell(report, "potassium").Status);
    }

    [Fact]
    public void Whole_report_visibility_hides_only_satisfactory_rows_and_retains_unknown_or_excess_supply()
    {
        var report = Report("CopperPpm", "Copper", 100, "Copper Elemental", 100);
        Assert.Empty(SoilReportPlannedEffects.Build(report));
        report.Blocks[0].Recommendations[0].Rate = 110;
        Assert.Equal(SoilReportPlannedEffectStatus.Over, Cell(report, "copper").Status);
        report.Blocks[0].Recommendations[0].Rate = 100;
        report.Blocks[0].Values["CopperPpm"].Value = null;
        Assert.Equal(SoilReportPlannedEffectStatus.Unavailable, Cell(report, "copper").Status);
    }

    [Theory]
    [InlineData("PotassiumPpm", "Potassium", "Potassium Elemental", "potassium")]
    [InlineData("BoronPpm", "Boron", "Boron Elemental", "boron")]
    public void Absent_and_zero_reviewed_applications_are_quiet_even_when_a_soil_shortfall_exists(
        string measure, string element, string product, string key)
    {
        var report = Report(measure, element, 100, product, 25);
        foreach (var id in new[] { 2, 3 })
            report.Blocks.Add(new() { LabSoilId = id, Name = "Untreated " + id, Values = { [measure] = Reading() },
                Requirements = [new() { Key = measure, Name = element, Amount = 100 }] });
        // A final reviewed zero must take precedence over a positive original calculation.
        report.Blocks[1].Recommendations.Add(new() { Product = product, CalculatedRate = 25, Rate = 0, Overridden = true });
        var before = JsonSerializer.Serialize(report);

        var row = SoilReportPlannedEffects.Build(report).Single(row => row.Key == key);

        Assert.Equal(25, row.Cells[0].CoveragePercent);
        Assert.All(row.Cells.Skip(1), cell =>
        {
            Assert.Equal(SoilReportPlannedEffectStatus.NoApplication, cell.Status);
            Assert.Equal("", cell.Text);
            Assert.Null(cell.CoveragePercent);
            Assert.Equal(0, cell.Supplied);
            Assert.Contains("no planned change", cell.Detail);
        });
        Assert.Equal(before, JsonSerializer.Serialize(report));
    }

    [Fact]
    public void An_unknown_active_blend_is_not_silently_classified_as_no_nutrient_application()
    {
        var report = Report("PotassiumPpm", "Potassium", 100, "Custom blend", 20);

        Assert.Equal(SoilReportPlannedEffectStatus.Unavailable, Cell(report, "potassium").Status);
    }

    [Fact]
    public void Acidity_and_sodium_without_a_relevant_application_do_not_show_a_planned_correction()
    {
        var report = Report("BoronPpm", "Boron", 2, "Boron Elemental", 1);
        report.Blocks[0].Values["PhH2o"] = new() { Value = 5, Minimum = 5.5, Target = 6, Maximum = 7 };
        report.Blocks[0].Values["ExchangeSodiumPc"] = new() { Value = 8, Minimum = 0, Target = 2, Maximum = 6, BelowTargetIsGood = true };

        Assert.DoesNotContain(SoilReportPlannedEffects.Build(report), row => row.Key is "ph" or "sodium");
    }

    [Fact]
    public void Undefined_additional_product_prevents_claiming_a_complete_nutrient_total()
    {
        var report = Report("CalciumPpm", "Calcium", 100, "Lime", 100);
        report.Blocks[0].Recommendations.Add(new() { Product = "Custom blend", Rate = 500 });

        var cell = Cell(report, "calcium");

        Assert.Equal(SoilReportPlannedEffectStatus.Unavailable, cell.Status);
        Assert.Contains("Custom blend", cell.Detail);
        Assert.Null(cell.CoveragePercent);
    }

    [Fact]
    public void Acidity_and_sodium_have_directional_explanations_without_fabricated_future_values()
    {
        var report = Report("CalciumPpm", "Calcium", 100, "Lime", 100);
        var block = report.Blocks[0];
        block.Values["PhH2o"] = new() { Value = 5, Target = 6, Minimum = 5.5, Maximum = 6.5 };
        block.Values["ExchangeSodiumPc"] = new() { Value = 8, Target = 2, Minimum = 0, Maximum = 6, BelowTargetIsGood = true };
        block.Recommendations.Add(new() { Product = "Gypsum", Rate = 500 });

        var ph = Cell(report, "ph");
        var sodium = Cell(report, "sodium");

        Assert.Equal(SoilReportPlannedEffectStatus.Direction, ph.Status);
        Assert.Equal("↑ intended", ph.Text);
        Assert.Equal(SoilReportPlannedEffectStatus.Direction, sodium.Status);
        Assert.Null(ph.CoveragePercent);
        Assert.Null(sodium.CoveragePercent);
        Assert.Contains("not calculated or guaranteed", sodium.Detail);
    }

    [Fact]
    public void Magnesium_oxide_and_gypsum_use_only_the_contributions_already_defined_by_the_report_engine()
    {
        var report = Report("MagnesiumPpm", "Magnesium", 100, "Magnesium Oxide", 100);
        var block = report.Blocks[0];
        block.Values["SulphurPpm"] = Reading();
        block.Requirements.Add(new() { Key = "SulphurPpm", Name = "Sulphur", Amount = 100 });
        block.Recommendations.Add(new() { Product = "Gypsum", Rate = 400 });

        Assert.Equal(55, Cell(report, "magnesium").CoveragePercent!.Value, 6);
        Assert.Equal(50, Cell(report, "sulphur").CoveragePercent!.Value, 6);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    public void Zero_requirement_below_the_acceptable_minimum_needs_checking_only_when_an_application_is_planned(double rate)
    {
        var report = Report("CalciumPpm", "Calcium", 0, "Lime", rate);

        if (rate == 0)
        {
            Assert.DoesNotContain(SoilReportPlannedEffects.Build(report), row => row.Key == "calcium");
            return;
        }
        var cell = Cell(report, "calcium");

        Assert.Equal(SoilReportPlannedEffectStatus.Unavailable, cell.Status);
        Assert.Equal("Check data", cell.Text);
    }

    [Fact]
    public void Directional_effects_do_not_hide_invalid_reference_ranges()
    {
        var report = Report("CalciumPpm", "Calcium", 100, "Lime", 100);
        report.Blocks[0].Values["PhH2o"] = new() { Value = 5, Target = 6, Minimum = double.NaN, Maximum = 7 };

        Assert.Equal(SoilReportPlannedEffectStatus.Unavailable, Cell(report, "ph").Status);
    }

    [Theory]
    [InlineData(99.999, "<100%", SoilReportPlannedEffectStatus.Under)]
    [InlineData(100.001, ">100%", SoilReportPlannedEffectStatus.Over)]
    public void Display_rounding_does_not_hide_a_small_shortfall_or_excess(double rate, string text, SoilReportPlannedEffectStatus status)
    {
        var report = Report("CalciumPpm", "Calcium", 38, "Lime", rate);

        var cell = Cell(report, "calcium");

        Assert.Equal(text, cell.Text);
        Assert.Equal(status, cell.Status);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(-1)]
    public void Malformed_reviewed_rates_do_not_create_valid_coverage(double rate)
    {
        var report = Report("CalciumPpm", "Calcium", 100, "Lime", rate);

        Assert.Equal(SoilReportPlannedEffectStatus.Unavailable, Cell(report, "calcium").Status);
    }

    [Fact]
    public void Import_warnings_and_duplicate_requirements_are_not_silently_ignored()
    {
        var report = Report("CalciumPpm", "Calcium", 100, "Lime", 100);
        report.Notes.Add(new() { RuleId = "lab-import-1", LabSoilIds = [1] });
        Assert.Equal(SoilReportPlannedEffectStatus.Unavailable, Cell(report, "calcium").Status);
        report.Notes.Clear();
        report.Blocks[0].Requirements.Add(new() { Key = "CalciumPpm", Amount = 1 });
        Assert.Equal(SoilReportPlannedEffectStatus.Unavailable, Cell(report, "calcium").Status);
    }

    [Fact]
    public void Only_requested_included_blocks_receive_cells_and_empty_documents_do_not_add_rows()
    {
        var report = Report("CalciumPpm", "Calcium", 100, "Lime", 100);
        var excluded = new SoilReportBlock { LabSoilId = 2, Name = "Excluded", Excluded = true };
        report.Blocks.Add(excluded);
        Assert.All(SoilReportPlannedEffects.Build(report), row => Assert.Equal(1, Assert.Single(row.Cells).LabSoilId));
        Assert.Empty(SoilReportPlannedEffects.Build(report, [excluded]));
        Assert.Empty(SoilReportPlannedEffects.Build(new()));
    }

    private static SoilReportPlannedEffectCell Cell(SoilReportDocument report, string key) =>
        Assert.Single(SoilReportPlannedEffects.Build(report).Single(row => row.Key == key).Cells, cell => cell.LabSoilId == 1);

    private static void AddShortfallBlock(SoilReportDocument report, string measure) => report.Blocks.Add(new()
    {
        // A satisfactory cell remains visible alongside an unresolved neighbour; entirely satisfactory rows are omitted.
        LabSoilId = 2, Name = "Other block", Values = { [measure] = Reading() },
        Requirements = [new() { Key = measure, Name = measure, Amount = 100 }],
        Recommendations = [new()
        {
            Product = measure switch { "CalciumPpm" => "Calcium Elemental", "CopperPpm" => "Copper Elemental", "ZincPpm" => "Zinc Elemental", _ => throw new ArgumentException("Unsupported test measure.") },
            Rate = 10, CalculatedRate = 10
        }]
    });

    private static SoilReportDocument Report(string measure, string label, double required, string product, double rate) => new()
    {
        Blocks = [new() { LabSoilId = 1, Name = "North", Values = { [measure] = Reading() },
            Requirements = [new() { Key = measure, Name = label, Amount = required }],
            Recommendations = [new() { Product = product, Rate = rate, CalculatedRate = rate }] }]
    };

    private static SoilReportValue Reading(double actual = 10) => new() { Value = actual, Target = 20, Minimum = 15, Maximum = 25 };
}
