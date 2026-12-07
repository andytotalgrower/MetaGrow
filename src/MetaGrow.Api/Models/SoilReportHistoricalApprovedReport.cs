namespace MetaGrow.Api.Models;

/// <summary>
/// Final saved advice belongs to its entire approved report. A chemistry match to one block must not
/// imply that every historical action or product applies to that block or to the current report.
/// </summary>
public sealed record SoilReportHistoricalApprovedReport(
    int SurveyId,
    Guid RevisionId,
    DateTime SurveyDate,
    string RevisionHash,
    IReadOnlyList<SoilReportHistoricalKeyAction> Actions);

/// <summary>Sanitised report-level wording, retaining whether it was manual, AI-edited or AI-reviewed.</summary>
public sealed record SoilReportHistoricalKeyAction(string Title, string Text, string Origin);
