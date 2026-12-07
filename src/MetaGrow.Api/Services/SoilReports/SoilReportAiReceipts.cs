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

    public void ValidateReview(SoilReportDocument previous, SoilReportDocument reviewed, SoilReportEdit edit, string actorId)
    {
        if (edit.AiSuggestionReceipts is null || edit.AiSuggestionReceipts.Count > 10 || edit.AiSuggestionReceipts.Any(value => value is null || value.Length > 150_000))
            throw new ArgumentException("Supply valid AI review receipts.");
        var sources = reviewed.Actions.Where(action => action.AiSource is not null).Select(action => action.AiSource!).ToList();
        if (sources.Select(source => source.SuggestionId).Distinct().Count() != sources.Count)
            throw new ArgumentException("An AI suggestion can only be accepted once in a report.");
        var oldSources = previous.Actions.Where(action => action.AiSource is not null)
            .Select(action => action.AiSource!).ToDictionary(source => source.SuggestionId);
        var newSources = new Dictionary<Guid, SoilReportAiActionSource>();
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
        if (reviewed.Actions.Any(action => action.AiSource?.PromptVersion is "soil-key-actions-v2" or "soil-key-actions-v3" or "soil-key-actions-v4" or "soil-key-actions-v5")
            && !reviewed.Actions[0].Title.Trim().Equals("Summary", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("AI-assisted key actions must begin with a Summary. Keep or add the Summary as the first action before saving.");
    }

    private sealed record Receipt(int SurveyId, string ActorId, SoilReportAiActionBatch Batch);
    private sealed record RateReceipt(int SurveyId, string ActorId, SoilReportAiRateGroupingBatch Batch);
}
