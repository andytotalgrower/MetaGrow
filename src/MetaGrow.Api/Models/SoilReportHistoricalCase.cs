namespace MetaGrow.Api.Models;

/// <summary>
/// The small, private projection used to match historical recommendations with TgsApi chemistry.
/// The SQLite seed excludes historical rates/prose; approved cases add sanitized, report-wide final actions.
/// </summary>
public sealed record SoilReportHistoricalCase(
    string CaseId,
    int LabSoilId,
    string Crop,
    IReadOnlyList<string> Products)
{
    // SQLite remains the immutable seed. Approved MetaGrow cases additionally identify their exact saved
    // revision and pin its original chemistry so changed lab results cannot support old recommendations.
    public SoilReportHistoricalApprovedReport? Report { get; init; }
    public string ExpectedChemistryHash { get; init; } = "";
}

/// <summary>The source digest versions the cache without exposing the local corpus filename.</summary>
public sealed record SoilReportHistoricalCaseSnapshot(
    string SourceHash,
    IReadOnlyList<SoilReportHistoricalCase> Cases);
