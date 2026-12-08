using System.Security.Cryptography;
using System.Text.Json;
using MetaGrow.Shared.Models;
using Microsoft.AspNetCore.DataProtection;

namespace MetaGrow.Api.Services.SoilReports;

/// <summary>Authenticates provenance using the API's existing protected key ring, without a database migration.</summary>
public sealed class SoilReportAiReceipts(IDataProtectionProvider _protection)
{
    private readonly ITimeLimitedDataProtector _protector = _protection.CreateProtector("MetaGrow.SoilReportAiActions.v1").ToTimeLimitedDataProtector();
    private readonly ITimeLimitedDataProtector _rateProtector = _protection.CreateProtector("MetaGrow.SoilReportAiRateGrouping.v1").ToTimeLimitedDataProtector();
    // Unsaved batches issued before seasonal filtering must be regenerated before acceptance.
    private readonly ITimeLimitedDataProtector _biologicalProtector = _protection.CreateProtector("MetaGrow.SoilBiologicalProducts.v2").ToTimeLimitedDataProtector();

    // Staff can edit wording, but the product, blocks, application date and source evidence must come from this server.
    private sealed record BiologicalReceipt(int SurveyId, string ActorId, Guid RevisionId, long Version, List<BiologicalSuggestion> Suggestions);
    internal string IssueBiological(int survey, string actor, BiologicalRequest request, List<BiologicalSuggestion> suggestions) =>
        _biologicalProtector.Protect(JsonSerializer.Serialize(new BiologicalReceipt(survey, actor, request.RevisionId, request.Version, suggestions)), TimeSpan.FromHours(8));

    internal List<BiologicalSuggestion> ReadBiological(int survey, string actor, BiologicalReview review)
    {
        try
        {
            var receipt = JsonSerializer.Deserialize<BiologicalReceipt>(_biologicalProtector.Unprotect(review.Receipt));
            if (receipt is not null && receipt.SurveyId == survey && receipt.ActorId == actor &&
                receipt.RevisionId == review.RevisionId && receipt.Version == review.Version) return receipt.Suggestions;
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or JsonException or ArgumentException) { }
        throw new ArgumentException("This biological product review expired or belongs to another revision. Request fresh suggestions.");
    }

    public string IssueRateGrouping(SoilReportAiRateGroupingBatch batch, int surveyId, string actorId)
    {
        var payload = JsonSerializer.Serialize(new RateReceipt(surveyId, actorId, batch));
        if (payload.Length > 80000) throw new InvalidOperationException("This grouping preview is too large to apply in one review. Review the rates manually.");
        return _rateProtector.Protect(payload, TimeSpan.FromHours(8));
    }

    public SoilReportAiRateGroupingBatch ReadRateGrouping(string token, int surveyId, string actorId, SoilReportDocument document, long version)
    {
        // Separate protection purposes prevent a key-action receipt being used as a rate-change authorisation.
        if (string.IsNullOrWhiteSpace(token) || token.Length > 150000) throw new ArgumentException("Supply a valid rate-grouping preview.");
        RateReceipt receipt;
        try { receipt = JsonSerializer.Deserialize<RateReceipt>(_rateProtector.Unprotect(token)) ?? throw new JsonException(); }
        catch (Exception error) when (error is CryptographicException or JsonException or FormatException)
        { throw new ArgumentException("This rate-grouping preview is invalid or expired. Generate it again."); }
        if (receipt.ActorId != actorId || receipt.SurveyId != surveyId || receipt.Batch.RevisionId != document.Id
            || receipt.Batch.Version != version || receipt.Batch.ContextHash != SoilReportAiRateGrouping.BuildContext(document).Hash
            || receipt.Batch.PromptVersion != SoilReportAiRateGrouping._promptVersion || receipt.Batch.Changes.Count == 0)
            throw new ArgumentException("This rate-grouping preview belongs to another user or an earlier report. Reload and generate it again.");
        return receipt.Batch;
    }

    public string Issue(SoilReportAiActionBatch batch, int surveyId, string actorId)
    {
        var payload = JsonSerializer.Serialize(new Receipt(surveyId, actorId, batch));
        // Keep a signed batch comfortably inside the existing review request/body limits; never truncate evidence.
        if (payload.Length > 80_000)
            throw new InvalidOperationException("These suggestions contain too much supporting evidence for one review. Continue reviewing this report manually.");
        return _protector.Protect(payload, TimeSpan.FromHours(8));
    }

    public SoilReportAiActionBatch? ValidateReview(SoilReportDocument previous, SoilReportDocument reviewed, SoilReportEdit edit, string actorId)
    {
        if (edit.AiSuggestionReceipts is null || edit.AiSuggestionReceipts.Count > 10 || edit.AiSuggestionReceipts.Any(value => value is null || value.Length > 150_000))
            throw new ArgumentException("Supply valid AI review receipts.");
        var sources = reviewed.Actions.Where(action => action.AiSource is not null).Select(action => action.AiSource!).ToList();
        if (sources.Select(source => source.SuggestionId).Distinct().Count() != sources.Count)
            throw new ArgumentException("An AI suggestion can only be accepted once in a report.");
        var oldSources = previous.Actions.Where(action => action.AiSource is not null)
            .Select(action => action.AiSource!).ToDictionary(source => source.SuggestionId);
        var newSources = new Dictionary<Guid, SoilReportAiActionSource>();
        SoilReportAiActionBatch? remaining = null;
        // Decode only when a newly accepted action needs proof. Existing advice remains editable after receipt expiry.
        if (sources.Any(source => !oldSources.ContainsKey(source.SuggestionId)))
        {
            var hash = SoilReportAiContextBuilder.Build(reviewed).Hash;
            foreach (var token in edit.AiSuggestionReceipts)
            {
                Receipt receipt;
                try { receipt = JsonSerializer.Deserialize<Receipt>(_protector.Unprotect(token)) ?? throw new JsonException(); }
                catch (Exception error) when (error is CryptographicException or JsonException or FormatException)
                { continue; } // Removed proposals may leave expired receipts; only accepted sources need a valid proof.
                if (receipt.ActorId != actorId || receipt.SurveyId != previous.SurveyId
                    || receipt.Batch.RevisionId != edit.ExpectedRevisionId || receipt.Batch.Version != edit.ExpectedVersion
                    || receipt.Batch.ContextHash != hash)
                    continue;
                foreach (var action in receipt.Batch.Actions.Where(action => action.AiSource is not null))
                    newSources[action.AiSource!.SuggestionId] = action.AiSource;
                // Carry forward only siblings of a newly accepted, authenticated suggestion. The client
                // selects IDs, but the advice, evidence and context all come from the protected receipt.
                if (edit.RemainingAiSuggestionIds is { Count: > 0 } pendingIds &&
                    receipt.Batch.Actions.Any(a => sources.Any(s => s.SuggestionId == a.AiSource?.SuggestionId && !oldSources.ContainsKey(s.SuggestionId))))
                {
                    receipt.Batch.Actions.RemoveAll(a => a.AiSource is null || !pendingIds.Contains(a.AiSource.SuggestionId)
                        || sources.Any(s => s.SuggestionId == a.AiSource.SuggestionId));
                    if (receipt.Batch.Actions.Count > 0) remaining = receipt.Batch;
                }
            }
        }
        foreach (var action in reviewed.Actions.Where(action => action.AiSource is not null))
        {
            var id = action.AiSource!.SuggestionId;
            // Human edits to title/text are expected; all source metadata is replaced with server-authenticated values.
            if (!oldSources.TryGetValue(id, out var trusted) && !newSources.TryGetValue(id, out trusted))
                throw new ArgumentException("AI suggestions are unverified, expired or based on changed inputs. Discard the affected accepted suggestions and generate them again before saving.");
            action.AiSource = trusted;
        }
        // Summary-first generations retain their ordering rule; historical v1/manual reports remain compatible.
        if (reviewed.Actions.Any(action => action.AiSource?.PromptVersion is "soil-key-actions-v2" or "soil-key-actions-v3" or "soil-key-actions-v4" or "soil-key-actions-v5" or SoilReportAiActions._promptVersion)
            && !reviewed.Actions[0].Title.Trim().Equals("Summary", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("AI-assisted key actions must begin with a Summary. Keep or add the Summary as the first action before saving.");
        return remaining;
    }

    private sealed record Receipt(int SurveyId, string ActorId, SoilReportAiActionBatch Batch);
    private sealed record RateReceipt(int SurveyId, string ActorId, SoilReportAiRateGroupingBatch Batch);
}
