namespace MetaGrow.Shared.Models;

/// <summary>Internal provenance travels with accepted advice in the existing immutable revision JSON.</summary>
public sealed class SoilReportAiActionSource
{
    public Guid GenerationId { get; set; }
    public Guid SuggestionId { get; set; }
    public string InputHash { get; set; } = "";
    public string ContextHash { get; set; } = "";
    public string Model { get; set; } = "";
    public string PromptVersion { get; set; } = "";
    public DateTime GeneratedUtc { get; set; }
    // Retain the proposal independently from the agronomist's final wording for an inspectable edit history.
    public string OriginalTitle { get; set; } = "";
    public string OriginalText { get; set; } = "";
    public List<string> Evidence { get; set; } = [];
    // Historical context is pinned separately: saving still validates the current report fingerprint.
    public string HistoricalContextHash { get; set; } = "";
    public List<SoilReportAiHistoricalReference> HistoricalReferences { get; set; } = [];
}

/// <summary>Internal, signed provenance; public report sharing removes the entire AI source.</summary>
public sealed class SoilReportAiHistoricalReference
{
    // These are internal receipt metadata only; the provider receives sanitized facts and sharing strips AiSource.
    public string SourceKind { get; set; } = "sqlite";
    public int? ReportSurveyId { get; set; }
    public Guid? ReportRevisionId { get; set; }
    public string ActionOrigin { get; set; } = "";
    public string CaseId { get; set; } = "";
    public string CorpusHash { get; set; } = "";
    public string ChemistryHash { get; set; } = "";
    public string Crop { get; set; } = "";
    public string Product { get; set; } = "";
    public List<string> MatchedMeasures { get; set; } = [];
    public DateTime RetrievedUtc { get; set; }
}

/// <summary>A signed receipt binds suggestions to their author and the exact reviewed inputs.</summary>
public sealed class SoilReportAiActionBatch
{
    public Guid RevisionId { get; set; }
    public long Version { get; set; }
    public string ContextHash { get; set; } = "";
    public string Model { get; set; } = "";
    public string PromptVersion { get; set; } = "";
    public string HistoricalContextNote { get; set; } = "";
    public List<SoilReportAction> Actions { get; set; } = [];
    public string Receipt { get; set; } = "";
}

public sealed record SoilReportAiConnectionResult(bool Connected, string Model, int InputTokens, int OutputTokens);
