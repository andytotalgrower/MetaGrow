using MetaGrow.Shared.Models;

namespace MetaGrow.Api.Models;

/// <summary>Provider-facing aliases are separate from the server-only cell map and saved report identity.</summary>
public sealed class SoilReportAiRateGroupingContext
{
    public string Hash { get; init; } = "";
    public List<SoilReportAiRateGroupingInput> Groups { get; init; } = [];
    public List<SoilReportAiFact> Facts { get; init; } = [];
    public Dictionary<string, SoilReportAiRateGroupingCell> Cells { get; init; } = [];
    public Dictionary<string, string> BlockNames { get; init; } = [];
}
public sealed record SoilReportAiRateGroupingInput(string GroupId, string Product, string Crop,
    List<SoilReportAiRateOption> Rates, List<SoilReportAiRateCellInput> Cells);
public sealed record SoilReportAiRateOption(string RateId, double RateKgHa);
public sealed record SoilReportAiRateCellInput(string CellId, string Block, string CurrentRateId, double CalculatedRateKgHa);
public sealed record SoilReportAiRateGroupingCell(string GroupId, SoilReportBlock Block, SoilReportRecommendation Recommendation);
