using ApiModels;

namespace MetaGrow.Shared.Models;

// Each proposal owns a complete, previously empty editor field. Key Findings has two legacy storage slots.
// Preserve the existing wire values. Only bananas use the single Observations section.
public enum MultiCropSection { KeyFindings, PlantHealth, Pests, Disease, SoilMoisture, Observations }

public sealed record MultiCropAiRequest(DateTime Version, MultiCropSection[] Sections, string Guidance);
public sealed record MultiCropAiProposal(MultiCropSection Section, string Text, string[] Evidence, bool Confirm);
public sealed record MultiCropAiBatch(string Receipt, string Model, List<MultiCropAiProposal> Proposals, List<string> Checks)
{
    // Optional context for the private review only. Never included in printed comments.
    public string? HistoryNote { get; init; }
}

// Receipt validation is separate from paid generation. An edited proposal still needs the original evidence.
public sealed record MultiCropAiSelection(string Receipt, MultiCropSection[] Sections);
// An editor save is a full update. Identify deliberate edits to existing fields separately so an
// omitted field or a stale proposal cannot erase an agronomist's wording in the same request.
public sealed record MultiCropAiReview(MultiCropAiSelection[] Selections, string[]? ManualFields = null);
public sealed record MultiCropAiSave(MultiCropAiReview Review, MultiCropSurveyEditorUpdateRequest Edit);
public sealed record BananaAiSave(MultiCropAiReview Review, BananaSurveyEditorUpdateRequest Edit);

// Inline report review sends only selected wording. Never round-trip billing, survey details or block selections.
public sealed record SurveyReportAcceptance(string Receipt, Dictionary<MultiCropSection, string> Wording)
{
    public MultiCropAiReview Review()
    {
        if (Wording is not { Count: > 0 and <= 5 } || Wording.Values.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("Choose a suggestion and enter the wording to save.");
        return new([new(Receipt, Wording.Keys.ToArray())]);
    }
}

// A partial acceptance can issue a replacement receipt only for still-empty sections backed by unchanged evidence.
public sealed record SurveyReportAcceptanceResult(DateTime Version, string? RemainingReceipt = null);
