using System.Globalization;
using System.Text.Json;
using ApiModels.MetaGrow;

namespace MetaGrow.Api.Services.SoilReports;

/// <summary>Compares identical raw laboratory fields and pins those used by an approved recommendation.</summary>
public static class SoilReportHistoricalChemistry
{
    // Compare raw source fields only, never the report calculator's inferred pH, CEC or exchange percentages.
    public static readonly IReadOnlyList<string> _measureKeys = Array.AsReadOnly(new[]
    {
        "PhCaCl2", "PhH2o", "OrganicCarbonPc", "CecMeq", "CalciumMeq", "MagnesiumMeq", "PotassiumMeq",
        "SodiumMeq", "CalciumPpm", "MagnesiumPpm", "PotassiumPpm", "SulphurPpm", "BoronPpm", "ZincPpm",
        "CopperPpm", "PhosphorousColwellPpm", "PhosphorousBsesPpm", "PhosphorousOlsenPpm"
    });

    public static string Fingerprint(SoilReportLabSample sample) => SoilReportCalculator.Hash(JsonSerializer.Serialize(new
    {
        sample.LabSoilId, sample.LabId, sample.LabTestTypeId,
        SampleType = string.Join(" ", (sample.SampleType ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant(),
        SampleDate = sample.SurveyDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        Values = _measureKeys.Select(key => new { Key = key, Value = Value(sample, key) })
    }));

    public static double? Value(SoilReportLabSample sample, string key)
    {
        // JSON round trips may change the dictionary comparer; column casing does not change the assay.
        if (sample.Values is null) return null;
        if (sample.Values.TryGetValue(key, out var value)) return value;
        return sample.Values.FirstOrDefault(pair => pair.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).Value;
    }
}
