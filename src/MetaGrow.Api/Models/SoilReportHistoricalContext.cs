using MetaGrow.Shared.Models;

namespace MetaGrow.Api.Models;

/// <summary>Only curated case metadata leaves the lookup; raw CRM rows and historical rates stay local.</summary>
public sealed class SoilReportHistoricalContext
{
    public List<SoilReportAiFact> Facts { get; init; } = [];
    public Dictionary<string, SoilReportAiHistoricalReference> References { get; init; } = [];
    public string Hash { get; init; } = "";
    public string Note { get; init; } = "No comparable historical recommendations were found; suggestions use the current report.";
}
