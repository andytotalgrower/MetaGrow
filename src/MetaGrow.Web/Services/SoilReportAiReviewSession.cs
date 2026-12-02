using System.Text.Json;
using System.Text.RegularExpressions;
using MetaGrow.Shared.Models;
using MetaGrow.Shared.Services;

namespace MetaGrow.Web.Services;

/// <summary>Keeps model proposals separate from the editable action list until explicitly accepted.</summary>
public sealed class SoilReportAiReviewSession(SoilReportAiActionBatch _batch, SoilReportEdit _draft)
{
    // Nutrient qualifiers vary between manual and generated headings, e.g. "Ca - Lime" and "Lime (Ca/pH)".
    private static readonly HashSet<string> _nutrientSymbols = new(StringComparer.OrdinalIgnoreCase)
        { "ca", "mg", "ph", "k", "cl", "b", "n", "p", "s", "zn", "cu", "fe", "mn", "mo", "na", "c", "si" };
    private readonly string _stamp = ContextStamp(_draft);
    public SoilReportAiActionBatch Batch => _batch;
    public bool IsCurrent => _stamp == ContextStamp(_draft) && _batch.RevisionId == _draft.ExpectedRevisionId && _batch.Version == _draft.ExpectedVersion;

    public static SoilReportEdit Prefill(SoilReportDocument document, long version, SoilReportAiActionBatch batch)
    {
        if (!SoilReportAiDraftRules.CanAutoFill(document))
            throw new InvalidOperationException("Automatic filling is only available for incomplete reports with no saved key actions.");
        if (batch.Actions.Count == 0 || batch.Actions[0].Title != "Summary")
            throw new InvalidOperationException("Generated key actions must start with a Summary. Generate them again.");
        var draft = SoilReportRecommendationSession.CreateEdit(document, version);
        var review = new SoilReportAiReviewSession(batch, draft);
        review.AcceptAll();
        return draft;
    }

    public bool IsAccepted(SoilReportAction proposal) => _draft.Actions.Any(action => action.AiSource?.SuggestionId == proposal.AiSource?.SuggestionId);

    public SoilReportAction? FindSimilarAction(SoilReportAction proposal) => _draft.Actions.FirstOrDefault(action =>
        SimilarHeading(action.Title, proposal.Title) || (!action.Title.Trim().Equals("Summary", StringComparison.OrdinalIgnoreCase)
            && !proposal.Title.Trim().Equals("Summary", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(proposal.Text)
            && NormaliseText(action.Text).Equals(NormaliseText(proposal.Text), StringComparison.OrdinalIgnoreCase)));

    public int AcceptAll()
    {
        if (!IsCurrent) throw new InvalidOperationException("Report contents, rates or included blocks changed. Generate suggestions again.");
        // Validate on a detached draft so limits or invalid inputs cannot leave a partial bulk acceptance.
        var stagedDraft = JsonSerializer.Deserialize<SoilReportEdit>(JsonSerializer.Serialize(_draft))!;
        var stagedReview = new SoilReportAiReviewSession(_batch, stagedDraft);
        foreach (var proposal in _batch.Actions)
            if (!stagedReview.IsAccepted(proposal) && stagedReview.FindSimilarAction(proposal) is null) stagedReview.Accept(proposal);
        var originalCount = _draft.Actions.Count;
        foreach (var proposal in _batch.Actions)
            if (stagedReview.IsAccepted(proposal) && !IsAccepted(proposal)) Accept(proposal);
        return _draft.Actions.Count - originalCount;
    }

    public void Accept(SoilReportAction proposal)
    {
        if (!IsCurrent) throw new InvalidOperationException("Report contents, rates or included blocks changed. Generate suggestions again.");
        if (!_batch.Actions.Contains(proposal)) throw new ArgumentException("Choose a suggestion from this review.");
        if (IsAccepted(proposal)) return;
        // Acceptance only appends new advice. Matching topics keep the agronomist's existing wording untouched.
        if (FindSimilarAction(proposal) is { } existing)
            throw new InvalidOperationException($"A similar action already exists: {existing.Title}. Its wording has been kept; edit the existing action if needed.");
        var existingSummary = _draft.Actions.FindIndex(action => action.Title.Trim().Equals("Summary", StringComparison.OrdinalIgnoreCase));
        var requiredSummary = !proposal.Title.Equals("Summary", StringComparison.OrdinalIgnoreCase) && existingSummary < 0
            ? _batch.Actions.FirstOrDefault(action => action.Title.Equals("Summary", StringComparison.OrdinalIgnoreCase)) : null;
        if (_draft.Actions.Count + (requiredSummary is null ? 1 : 2) > 50)
            throw new InvalidOperationException("A report can contain at most 50 action groups, including its Summary.");
        // Choosing a detailed proposal also includes its required opening summary when the report has none.
        if (requiredSummary is not null) Accept(requiredSummary);
        var accepted = JsonSerializer.Deserialize<SoilReportAction>(JsonSerializer.Serialize(proposal))!;
        if (accepted.Title.Equals("Summary", StringComparison.OrdinalIgnoreCase))
        {
            // An agronomist's existing summary is never silently replaced by regeneration.
            if (_draft.Actions.Any(action => action.Title.Trim().Equals("Summary", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("This report already has a Summary. Edit it or remove it before accepting another summary.");
            _draft.Actions.Insert(0, accepted);
        }
        else
        {
            if (existingSummary > 0)
            {
                var summary = _draft.Actions[existingSummary]; _draft.Actions.RemoveAt(existingSummary); _draft.Actions.Insert(0, summary);
            }
            _draft.Actions.Add(accepted);
        }
        if (!_draft.AiSuggestionReceipts.Contains(_batch.Receipt)) _draft.AiSuggestionReceipts.Add(_batch.Receipt);
    }

    public void DiscardAccepted()
    {
        // Removes this batch only; human-authored actions and advice from earlier reviewed revisions stay intact.
        var ids = _batch.Actions.Select(action => action.AiSource?.SuggestionId).ToHashSet();
        _draft.Actions.RemoveAll(action => action.AiSource is not null && ids.Contains(action.AiSource.SuggestionId));
        _draft.AiSuggestionReceipts.Remove(_batch.Receipt);
    }

    private static bool SimilarHeading(string first, string second)
    {
        if (NormaliseText(first).Equals(NormaliseText(second), StringComparison.OrdinalIgnoreCase)) return true;
        // Summary has an exact workflow meaning; other headings match by topic words, not shared nutrient symbols.
        if (first.Trim().Equals("Summary", StringComparison.OrdinalIgnoreCase) || second.Trim().Equals("Summary", StringComparison.OrdinalIgnoreCase))
            return first.Trim().Equals(second.Trim(), StringComparison.OrdinalIgnoreCase);
        var firstWords = TopicWords(first); var secondWords = TopicWords(second);
        return firstWords.Count > 0 && secondWords.Count > 0
            && (firstWords.IsSubsetOf(secondWords) || secondWords.IsSubsetOf(firstWords));
    }

    private static HashSet<string> TopicWords(string heading)
    {
        // Ignore parenthesised labels and punctuation without equating distinct products such as lime and dolomite.
        var words = Regex.Matches(Regex.Replace(heading, @"\([^)]*\)", " "), @"[\p{L}\p{N}]+")
            .Select(match => match.Value).Where(word => !_nutrientSymbols.Contains(word));
        return words.ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static string NormaliseText(string text) => Regex.Replace(text, @"\s+", " ").Trim();

    public static string ContextStamp(SoilReportEdit draft) => JsonSerializer.Serialize(new
    {
        draft.ExpectedRevisionId, draft.ExpectedVersion, draft.Options.IncludeSoil, draft.Options.IncludeTissue,
        Excluded = draft.ExcludedLabSoilIds.Order(),
        Overrides = draft.Overrides.OrderBy(item => item.LabSoilId).ThenBy(item => item.Product, StringComparer.OrdinalIgnoreCase)
            .Select(item => new { item.LabSoilId, item.Product, item.Rate, item.Reason })
    });
}
