namespace MetaGrow.Api.Models;

/// <summary>
/// The small, private projection used to match historical recommendations with TgsApi chemistry.
/// Imported examples exclude historical rates and prose. Approved cases add sanitized report-wide actions.
/// </summary>
public sealed record SoilReportHistoricalCase(
    string CaseId,
    int LabSoilId,
    string Crop,
    IReadOnlyList<string> Products)
{
    // Imported cases are immutable. Approved MetaGrow cases additionally identify their exact saved
    // revision and pin its original chemistry so changed lab results cannot support old recommendations.
    public SoilReportHistoricalApprovedReport? Report { get; init; }
    public string ExpectedChemistryHash { get; init; } = "";
}

/// <summary>The digest preserves the original source identity across storage changes.</summary>
public sealed record SoilReportHistoricalCaseSnapshot(
    string SourceHash,
    IReadOnlyList<SoilReportHistoricalCase> Cases);
