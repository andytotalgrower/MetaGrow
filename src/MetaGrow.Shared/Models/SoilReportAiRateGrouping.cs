namespace MetaGrow.Shared.Models;

/// <summary>AI grouping is a reviewable proposal; only its protected receipt can be applied to a fresh report revision.</summary>
public sealed class SoilReportAiRateGroupingBatch
{
    public Guid RevisionId { get; set; }
    public long Version { get; set; }
    public string ContextHash { get; set; } = "";
    public string Model { get; set; } = "";
    public string PromptVersion { get; set; } = "";
    public DateTime GeneratedUtc { get; set; }
    public string Receipt { get; set; } = "";
    public string Note { get; set; } = "";
    public List<SoilReportRateGroupingChange> Changes { get; set; } = [];
    public List<SoilReportRateGroupingProduct> Products { get; set; } = [];
}

public sealed record SoilReportRateGroupingChange(int LabSoilId, string BlockName, string Crop, string Product,
    double CurrentRate, double CalculatedRate, double GroupedRate);
public sealed record SoilReportRateGroupingProduct(string Product, string Crop, int OriginalBands, int GroupedBands, string Explanation);
public sealed record SoilReportAiRateGroupingRequest(Guid ExpectedRevisionId, long ExpectedVersion);
// Empty selection applies all remaining changes; a product selects its row, a lab sample selects its block column.
// Only identities travel back to the server. Proposed amounts always come from the protected receipt.
public sealed record SoilReportRateGroupingSelection(string? Product = null, int? LabSoilId = null);
public sealed record SoilReportAiRateGroupingApply(Guid ExpectedRevisionId, long ExpectedVersion, string Receipt,
    SoilReportRateGroupingSelection? Selection = null);
public sealed record SoilReportAiRateGroupingResult(SoilReportWorkspace Workspace, SoilReportAiRateGroupingBatch? Remaining);
