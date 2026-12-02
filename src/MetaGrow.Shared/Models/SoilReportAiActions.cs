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
}

/// <summary>A signed receipt binds suggestions to their author and the exact reviewed inputs.</summary>
public sealed class SoilReportAiActionBatch
{
    public Guid RevisionId { get; set; }
    public long Version { get; set; }
    public string ContextHash { get; set; } = "";
    public string Model { get; set; } = "";
    public string PromptVersion { get; set; } = "";
    public List<SoilReportAction> Actions { get; set; } = [];
    public string Receipt { get; set; } = "";
}

public sealed record SoilReportAiConnectionResult(bool Connected, string Model, int InputTokens, int OutputTokens);
