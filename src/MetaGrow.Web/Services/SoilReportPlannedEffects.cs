using System.Globalization;
using MetaGrow.Shared.Models;
using MetaGrow.Web.Models;

namespace MetaGrow.Web.Services;

/// <summary>
/// Compares the frozen theoretical requirement with contributions from the final reviewed rates.
/// It deliberately does not turn applied kg/ha into a forecast pH, soil-test ppm or exchange percentage.
/// </summary>
public static class SoilReportPlannedEffects
{
    private const double _tolerance = 1e-8;
    private static readonly Element[] _elements =
    [
        new("calcium", "Calcium", ["ExchangeCalciumPc", "CalciumPpm"], ["Lime", "Dolomite", "Gypsum", "Calcium Elemental"]),
        new("magnesium", "Magnesium", ["ExchangeMagnesiumPc", "MagnesiumPpm"], ["Dolomite", "Magnesium Oxide", "Keserite", "Kieserite", "Magnesium Sulphate", "Magnesium Elemental"]),
        new("potassium", "Potassium", ["ExchangePotassiumPc", "PotassiumPpm", "NitricPotassiumMeq"], ["Potassium Elemental", "Potassium Chloride", "Potassium Sulphate"]),
        new("boron", "Boron", ["BoronPpm"], ["Boron Elemental", "Solubor"]),
        new("sulphur", "Sulphur", ["SulphurPpm"], ["Sulphur", "Gypsum", "Keserite", "Kieserite", "Magnesium Sulphate", "Potassium Sulphate", "Copper Sulphate", "Zinc Sulphate"]),
        new("copper", "Copper", ["CopperPpm"], ["Copper Elemental", "Copper Sulphate"]),
        new("zinc", "Zinc", ["ZincPpm"], ["Zinc Elemental", "Zinc Sulphate"])
    ];

    /// <summary>Missing definitions and unsupported compositions remain visible as checks, rather than fabricated zero effects.</summary>
    public static IReadOnlyList<SoilReportPlannedEffectRow> Build(SoilReportDocument document, IEnumerable<SoilReportBlock>? blocks = null)
    {
        var reportBlocks = document.ReportedBlocks.ToArray();
        var includedBlocks = (blocks ?? reportBlocks).Where(block => !block.Excluded && reportBlocks.Contains(block)).ToArray();
        var rows = new List<SoilReportPlannedEffectRow>();
        if (!document.Options.IncludeSoil || includedBlocks.Length == 0) return rows;
        foreach (var element in _elements)
            AddRow(element.Key, element.Label, block => ElementCell(document, block, element));
        AddRow("ph", "pH", block => DirectionCell(document, block, true));
        AddRow("sodium", "Sodium", block => DirectionCell(document, block, false));
        return rows;

        void AddRow(string key, string label, Func<SoilReportBlock, SoilReportPlannedEffectCell?> calculate)
        {
            // Hide rows with no changes to review against the complete report before projecting print columns.
            // Untreated/not-applicable cells are quiet; uncertain applications and excess supply stay visible.
            var cells = reportBlocks.Select(calculate).ToArray();
            if (cells.All(cell => cell is null || cell.Status is SoilReportPlannedEffectStatus.Met
                or SoilReportPlannedEffectStatus.WithinRange or SoilReportPlannedEffectStatus.NoApplication)) return;
            rows.Add(new(key, label, includedBlocks.Select(block => cells[Array.IndexOf(reportBlocks, block)] ?? Empty(block, label)).ToArray()));
        }
    }

    private static SoilReportPlannedEffectCell? ElementCell(SoilReportDocument document, SoilReportBlock block, Element element)
    {
        var requirements = block.Requirements.Where(item => element.Measures.Contains(item.Key, StringComparer.OrdinalIgnoreCase)).ToArray();
        var additions = block.Recommendations.Where(item => element.Products.Contains(item.Product, StringComparer.OrdinalIgnoreCase)
            && (item.Rate != 0 || !double.IsFinite(item.Rate))).ToArray();
        var readings = element.Measures.Where(block.Values.ContainsKey).Select(key => (Key: key, Value: block.Values[key]))
            .Where(item => item.Value.Target.HasValue).ToArray();
        if (requirements.Length == 0 && additions.Length == 0 && readings.Length == 0)
            return null;

        // The calculator already removes duplicate application requirements. Comparing the larger elemental
        // requirement preserves that intent without adding exchange-% and ppm descriptions of the same pool.
        var governing = requirements.OrderByDescending(item => item.Amount).FirstOrDefault();
        var selected = readings.FirstOrDefault(item => string.Equals(item.Key, governing?.Key, StringComparison.OrdinalIgnoreCase));
        if (selected.Value is null) selected = readings.FirstOrDefault();
        var value = selected.Value;
        var measure = governing?.Name is { Length: > 0 } name ? name : element.Label;
        var cell = Base(block, value, measure);
        var context = Context(block, measure, value);
        var unknownProducts = block.Recommendations.Where(item => item.Rate != 0 && !_elements.Any(candidate => candidate.Products.Contains(item.Product, StringComparer.OrdinalIgnoreCase)))
            .Select(item => item.Product).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        // This matrix describes the effect of reviewed applications. A zero/absent application
        // must not paint an existing soil deficit as a failed treatment or display a misleading 0%.
        // Unknown active products still require a check because they may supply this nutrient.
        if (additions.Length == 0 && unknownProducts.Length == 0)
            return NoApplication(cell with { Required = governing?.Amount, Supplied = 0 }, context,
                $"No reviewed application supplies {element.Label.ToLowerInvariant()} to this block; no planned change is shown.");

        if (requirements.Any(item => !double.IsFinite(item.Amount) || item.Amount < 0)
            || requirements.GroupBy(item => item.Key, StringComparer.OrdinalIgnoreCase).Any(group => group.Count() > 1)
            || InvalidInputs(document, block, element.Measures)
            || value is null || !Finite(value.Value) || !Finite(value.Target) || !Finite(value.Minimum) || !Finite(value.Maximum)
            || value.Minimum > value.Maximum
            || requirements.Any(item => !block.Values.TryGetValue(item.Key, out var reading) || !Finite(reading.Value)))
            return Check(cell, context + " The source reading, target or calculation is incomplete or flagged; planned coverage cannot be verified.");

        if (element.Key == "potassium")
        {
            if (document.Trace.Any(step => step.LabSoilId == block.LabSoilId && step.Rule == "sugar-nitric-potassium-unavailable"))
                return Check(cell, context + " The sugar potassium band could not be calculated from a complete nitric-potassium result and target. Review the report inputs before estimating coverage.");
            var legacyRates = document.Trace.Where(step => step.LabSoilId == block.LabSoilId && step.Rule == "sugar-nitric-potassium").ToArray();
            if (legacyRates.Any(step => !VerifiedLegacySugarRate(step, block)))
                return Check(cell, context + " This saved sugar potassium calculation includes block area and its kg/ha basis cannot be verified. Recalculate the report to create a corrected revision before estimating coverage.");
        }

        if (unknownProducts.Length > 0)
            return Check(cell, context + $" Nutrient contributions are not defined for {string.Join(", ", unknownProducts)}; the complete planned supply cannot be verified.");

        if (additions.Any(item => !double.IsFinite(item.Rate) || item.Rate < 0)
            || additions.GroupBy(item => item.Product, StringComparer.OrdinalIgnoreCase).Any(group => group.Count() > 1))
            return Check(cell, context + " A reviewed product rate is invalid or duplicated; planned supply cannot be verified.");

        var supplied = 0d;
        foreach (var addition in additions)
        {
            var factor = Factor(document, block, element, addition.Product);
            if (!factor.HasValue)
                return Check(cell, context + $" The {element.Label.ToLowerInvariant()} contribution of {addition.Product} is not defined in this report; verify its composition before estimating coverage.");
            supplied += addition.Rate * factor.Value;
        }
        if (!double.IsFinite(supplied))
            return Check(cell, context + " The reviewed rates do not produce a finite nutrient contribution.");

        cell = cell with { Supplied = supplied, Required = governing?.Amount };
        if (governing is null)
        {
            if (supplied > _tolerance)
                return Check(cell, context + $" Planned supply is {Amount(supplied)} kg/ha, but no theoretical requirement is recorded for comparison.");
            return CurrentOnly(cell, context, value);
        }

        var required = governing.Amount;
        if (required <= _tolerance)
        {
            // A zero requirement also occurs when Cu/Zn are already inside the acceptable range.
            // Never divide by zero or call extra applications "100%" in these cases.
            var adverseReading = value.BelowTargetIsGood ? value.Value > value.Maximum : value.Value < value.Minimum;
            if (adverseReading)
                return Check(cell, context + " The current reading is outside its acceptable range but the recorded requirement is zero. Review the calculation before assessing the additional supply.");
            if (supplied > _tolerance)
                return cell with { Status = SoilReportPlannedEffectStatus.Over, Text = "Extra supplied", Remaining = 0, Excess = supplied,
                    Detail = context + $" No calculated requirement remains. The final reviewed rates add {Amount(supplied)} kg/ha; this is additional supply above the recorded requirement. Future soil-test levels are not predicted." };
            return CurrentOnly(cell, context, value);
        }

        var percent = supplied / required * 100;
        if (!double.IsFinite(percent))
            return Check(cell, context + " The planned coverage cannot be represented reliably.");
        var difference = supplied - required;
        var tolerance = Math.Max(1, required) * _tolerance;
        var status = difference < -tolerance ? SoilReportPlannedEffectStatus.Under
            : difference > tolerance ? SoilReportPlannedEffectStatus.Over : SoilReportPlannedEffectStatus.Met;
        var remaining = Math.Max(0, -difference);
        var excess = Math.Max(0, difference);
        var products = additions.Length == 0 ? "No nutrient application is included." : "Contributions: " + string.Join("; ", additions.Select(item => $"{item.Product} {Amount(item.Rate)} kg/ha")) + ".";
        var comparison = status switch
        {
            SoilReportPlannedEffectStatus.Under => $" {Amount(remaining)} kg/ha of the calculated shortfall remains unsupplied.",
            SoilReportPlannedEffectStatus.Over => $" {Amount(excess)} kg/ha is supplied above the calculated requirement; review the additional amount.",
            _ => " The calculated nutrient requirement is supplied."
        };
        return cell with
        {
            Status = status, Text = Percent(percent, status), CoveragePercent = percent, Remaining = remaining, Excess = excess,
            Detail = context + $" Calculated requirement {Amount(required)} kg/ha; final reviewed supply {Amount(supplied)} kg/ha ({Percent(percent, status)} of the calculated shortfall)."
                + comparison + " " + products + " These are theoretical nutrient contributions, not predicted future soil-test results."
        };
    }

    private static double? Factor(SoilReportDocument document, SoilReportBlock block, Element element, string product)
    {
        // Reuse the report's established lime/dolomite fractions, including both products' calcium.
        if (element.Key == "calcium" && Same(product, "Lime")) return SoilReportPrintLayout.Contribution(1, 0, "Calcium");
        if (element.Key == "calcium" && Same(product, "Dolomite")) return SoilReportPrintLayout.Contribution(0, 1, "Calcium");
        if (element.Key == "magnesium" && Same(product, "Dolomite")) return SoilReportPrintLayout.Contribution(0, 1, "Magnesium");
        if (element.Key == "magnesium" && Same(product, "Magnesium Oxide")) return .55;
        if (element.Key == "sulphur" && Same(product, "Gypsum")) return .125;
        if (Same(product, element.Label + " Elemental") || element.Key == "sulphur" && Same(product, "Sulphur")) return 1;

        // Historical salts have no universally safe composition default. An exact frozen conversion is
        // sufficient only for its recorded element; an unrelated salt's secondary nutrients stay unknown.
        var multipliers = document.Trace.Where(step => step.LabSoilId == block.LabSoilId && step.Rule == "balance-product"
            && element.Measures.Contains(step.Measure, StringComparer.OrdinalIgnoreCase)
            && Same(step.Explanation, $"Convert elemental requirement to {product}."))
            .Select(step => step.Inputs.TryGetValue("multiplier", out var multiplier) ? multiplier : double.NaN)
            .Distinct().ToArray();
        return multipliers.Length == 1 && double.IsFinite(multipliers[0]) && multipliers[0] > 0 ? 1 / multipliers[0] : null;
    }

    private static bool VerifiedLegacySugarRate(SoilCalculationStep step, SoilReportBlock block)
    {
        // Preserve frozen rates. The old area multiplication is numerically harmless only for
        // one hectare or an explicit zero band. Other legacy reports need a new calculated revision.
        return step.Inputs.TryGetValue("bandRate", out var band) && double.IsFinite(band) && band >= 0
            && step.Inputs.TryGetValue("hectares", out var hectares) && double.IsFinite(hectares) && hectares >= 0
            && step.Inputs.TryGetValue("nitricPotassiumMeq", out var nitric) && double.IsFinite(nitric) && nitric >= 0
            && block.Values.TryGetValue("NitricPotassiumMeq", out var reading) && Finite(reading.Value)
            && Math.Abs(reading.Value!.Value - nitric) <= _tolerance
            && Finite(step.Result) && Math.Abs(step.Result!.Value - band) <= _tolerance
            && (hectares == 1 || band == 0);
    }

    private static SoilReportPlannedEffectCell? DirectionCell(SoilReportDocument document, SoilReportBlock block, bool acidity)
    {
        var keys = acidity ? new[] { "PhH2o", "PhCaCl2" } : ["ExchangeSodiumPc"];
        var readings = keys.Where(block.Values.ContainsKey).Select(key => block.Values[key]).ToArray();
        var value = readings.FirstOrDefault(item => item.Target.HasValue) ?? readings.FirstOrDefault();
        var products = block.Recommendations.Where(item => acidity ? Same(item.Product, "Lime") || Same(item.Product, "Dolomite") : Same(item.Product, "Gypsum"))
            .Where(item => item.Rate != 0 || !double.IsFinite(item.Rate)).ToArray();
        if (products.Length == 0 && value?.Target is null) return null;
        var label = acidity ? "pH" : "Sodium";
        var cell = Base(block, value, label);
        var context = Context(block, label, value);
        if (products.Length == 0)
            return NoApplication(cell, context, "No reviewed application with a defined effect is included; no planned change is shown.");
        if (value is null || !Finite(value.Value) || value.Target.HasValue && !Finite(value.Target)
            || value.Minimum.HasValue && !Finite(value.Minimum) || value.Maximum.HasValue && !Finite(value.Maximum)
            || value.Minimum > value.Maximum || InvalidInputs(document, block, keys)
            || products.Any(item => !double.IsFinite(item.Rate) || item.Rate < 0))
            return Check(cell, context + " Verify the source reading and reviewed rates before assessing an intended effect.");
        if (acidity && Finite(value.Maximum) && value.Value > value.Maximum)
            return cell with { Status = SoilReportPlannedEffectStatus.Over, Text = "Already high", Detail = context
                + " Liming products are included although the reading is already above its acceptable range. Review their use; no future pH is predicted." };
        return cell with { Status = SoilReportPlannedEffectStatus.Direction, Text = acidity ? "↑ intended" : "↓ conditional", Detail = context
            + (acidity ? " Lime/dolomite are intended to raise pH. Magnitude and timing need a separate soil-response model."
                : " Gypsum may support sodium correction where suitable exchange, drainage and leaching conditions exist. A sodium reduction is not calculated or guaranteed.") };
    }

    private static bool InvalidInputs(SoilReportDocument document, SoilReportBlock block, IReadOnlyCollection<string> measures) =>
        document.Trace.Any(step => step.LabSoilId == block.LabSoilId && measures.Contains(step.Measure, StringComparer.OrdinalIgnoreCase)
            && step.Rule is "missing-lab-value" or "invalid-legacy-formula-parameters")
        || document.Notes.Any(note => note.RuleId.StartsWith("lab-import-", StringComparison.OrdinalIgnoreCase) && note.LabSoilIds.Contains(block.LabSoilId));

    private static SoilReportPlannedEffectCell CurrentOnly(SoilReportPlannedEffectCell cell, string context, SoilReportValue value)
    {
        if (!Finite(value.Minimum) || !Finite(value.Maximum) || value.Minimum > value.Maximum)
            return Check(cell, context + " A complete acceptable range is required to assess the current position.");
        if (value.Value >= value.Minimum && value.Value <= value.Maximum)
            return cell with { Status = SoilReportPlannedEffectStatus.WithinRange, Text = "In range", Detail = context + " The current reading is within its acceptable range; no quantified change is shown." };
        var high = value.Value > value.Maximum;
        // Sodium is an inverse measure: an untreated high reading is an unresolved issue, not oversupply.
        var adverse = value.BelowTargetIsGood ? high : !high;
        if (adverse && cell.Required == 0)
            return Check(cell, context + " The current reading is outside its acceptable range but the recorded requirement is zero. Review the calculation before assessing coverage.");
        return cell with { Status = adverse ? SoilReportPlannedEffectStatus.Under : SoilReportPlannedEffectStatus.Over,
            Text = high ? "Already high" : "Unaddressed", Detail = context + " No quantified correction is shown for this out-of-range reading." };
    }

    private static SoilReportPlannedEffectCell Base(SoilReportBlock block, SoilReportValue? value, string measure) => new()
    {
        LabSoilId = block.LabSoilId, Current = value?.Value, Target = value?.Target, Minimum = value?.Minimum, Maximum = value?.Maximum, MeasureLabel = measure
    };
    private static SoilReportPlannedEffectCell Check(SoilReportPlannedEffectCell cell, string detail) =>
        cell with { Status = SoilReportPlannedEffectStatus.Unavailable, Text = "Check data", Detail = detail };
    private static SoilReportPlannedEffectCell NoApplication(SoilReportPlannedEffectCell cell, string context, string explanation) =>
        cell with { Status = SoilReportPlannedEffectStatus.NoApplication, Text = "", Detail = context + " " + explanation };
    private static SoilReportPlannedEffectCell Empty(SoilReportBlock block, string label) =>
        new() { LabSoilId = block.LabSoilId, Status = SoilReportPlannedEffectStatus.NoApplication, Text = "", Detail = $"{block.Name}: no reviewed application has a defined {label.ToLowerInvariant()} contribution; no planned change is shown." };
    private static string Context(SoilReportBlock block, string label, SoilReportValue? value) =>
        $"{block.Name} — {label}. Current {Number(value?.Value)}; target {Number(value?.Target)}; acceptable range {Number(value?.Minimum)}–{Number(value?.Maximum)}.";
    private static string Number(double? value) => Finite(value) ? value!.Value.ToString("#,##0.###", CultureInfo.InvariantCulture) : "not recorded";
    private static string Amount(double value) => value.ToString("#,##0.##", CultureInfo.InvariantCulture);
    private static bool Finite(double? value) => value.HasValue && double.IsFinite(value.Value);
    private static bool Same(string first, string second) => string.Equals(first, second, StringComparison.OrdinalIgnoreCase);
    private static string Percent(double percent, SoilReportPlannedEffectStatus status)
    {
        var rounded = percent.ToString("#,##0.#", CultureInfo.InvariantCulture);
        return rounded == "100" && status != SoilReportPlannedEffectStatus.Met ? (status == SoilReportPlannedEffectStatus.Under ? "<100%" : ">100%") : rounded + "%";
    }
    private sealed record Element(string Key, string Label, string[] Measures, string[] Products);
}
