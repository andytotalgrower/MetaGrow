using System.Text.Json;
using MetaGrow.Shared.Models;
using MetaGrow.Shared.Services;
using Microsoft.EntityFrameworkCore;

namespace MetaGrow.Api.Services.SoilReports;

public sealed partial class SoilReportService
{
    public async Task<SoilReportDocument> PrepareAiRateGrouping(int surveyId, Guid revisionId, long version, string token, CancellationToken cancellationToken)
    {
        var state = await _database.SoilReportStates.AsNoTracking().SingleOrDefaultAsync(item => item.SurveyId == surveyId, cancellationToken)
            ?? throw new ArgumentException("Open the soil report before grouping rates.");
        CheckExpected(state, revisionId, version);
        var revision = await _database.SoilReportRevisions.AsNoTracking().SingleAsync(item => item.Id == state.CurrentRevisionId, cancellationToken);
        var document = Deserialize<SoilReportDocument>(revision.DocumentJson); document.Status = state.Status;
        if (state.Status is not ("Editing" or "Ready for QA") || !document.Options.IncludeSoil)
            throw new ArgumentException("Return the soil report to editing before grouping recommendation rates.");
        // Reuse fresh-input, snapshot and override validation; the browser supplies no replacement rates or report facts.
        return await PrepareAiDraft(surveyId, SoilReportDraftFactory.Create(document, version), token, cancellationToken);
    }

    public async Task<SoilReportAiRateGroupingResult> ApplyAiRateGrouping(int surveyId, SoilReportAiRateGroupingApply request,
        SoilReportActor actor, string token, CancellationToken cancellationToken)
    {
        if (_aiReceipts is null) throw new InvalidOperationException("AI review validation is not configured.");
        var document = await PrepareAiRateGrouping(surveyId, request.ExpectedRevisionId, request.ExpectedVersion, token, cancellationToken);
        var batch = _aiReceipts.ReadRateGrouping(request.Receipt, surveyId, actor.Id, document, request.ExpectedVersion);
        var selection = request.Selection ?? new();
        if (selection.Product is not null && (string.IsNullOrWhiteSpace(selection.Product) || selection.LabSoilId is not null)
            || selection.LabSoilId is <= 0)
            throw new ArgumentException("Choose a product row, a block column or all remaining AI rates.");
        var selected = batch.Changes.Where(change => (selection.Product is null || change.Product.Equals(selection.Product, StringComparison.OrdinalIgnoreCase))
            && (selection.LabSoilId is null || change.LabSoilId == selection.LabSoilId)).ToList();
        if (selected.Count == 0) throw new ArgumentException("There are no remaining AI rate changes for this row or column.");
        var edit = SoilReportDraftFactory.Create(document, request.ExpectedVersion);
        foreach (var change in selected)
        {
            edit.Overrides.RemoveAll(item => item.LabSoilId == change.LabSoilId && item.Product.Equals(change.Product, StringComparison.OrdinalIgnoreCase));
            edit.Overrides.Add(new() { LabSoilId = change.LabSoilId, Product = change.Product, Rate = change.GroupedRate,
                Reason = "Grouped rate reviewed by agronomist." });
        }
        // Normal Edit saves one new revision plus its audit atomically; existing actions, hidden overrides and source snapshots stay intact.
        edit.Reason = $"Applied {selected.Count} AI rate-grouping changes after agronomist review. Model {batch.Model}; prompt {batch.PromptVersion}; context {batch.ContextHash}. Existing key actions retained for review against the grouped rates.";
        var workspace = await Edit(surveyId, edit, actor);
        var pending = batch.Changes.Except(selected).ToList();
        if (pending.Count == 0) return new(workspace, null);
        // Only this successful, version-checked save can carry unused proposals forward. An unrelated edit still invalidates them.
        // Reissue their receipt against the new saved context, without making another model request or trusting browser rates.
        var current = workspace.Document!;
        var remaining = new SoilReportAiRateGroupingBatch { RevisionId = current.Id, Version = workspace.Settings.Version,
            ContextHash = SoilReportAiRateGrouping.BuildContext(current).Hash, Model = batch.Model, PromptVersion = batch.PromptVersion,
            GeneratedUtc = batch.GeneratedUtc, Changes = pending,
            Products = batch.Products.Where(product => pending.Any(change => change.Product.Equals(product.Product, StringComparison.OrdinalIgnoreCase)
                && change.Crop.Equals(product.Crop, StringComparison.OrdinalIgnoreCase))).ToList(),
            Note = "Selected rates saved. The remaining AI suggestions are still available for review." };
        remaining.Receipt = _aiReceipts.IssueRateGrouping(remaining, surveyId, actor.Id);
        return new(workspace, remaining);
    }

    /// <summary>Uses the frozen server snapshot and existing override validation; browser-supplied readings are never accepted.</summary>
    public async Task<SoilReportDocument> PrepareAiDraft(int surveyId, SoilReportEdit edit, string token, CancellationToken cancellationToken)
    {
        var state = await _database.SoilReportStates.AsNoTracking().SingleOrDefaultAsync(item => item.SurveyId == surveyId, cancellationToken)
            ?? throw new ArgumentException("Open the soil report before requesting AI suggestions.");
        CheckExpected(state, edit.ExpectedRevisionId, edit.ExpectedVersion);
        var revision = await _database.SoilReportRevisions.AsNoTracking().SingleAsync(item => item.Id == state.CurrentRevisionId, cancellationToken);
        var document = Deserialize<SoilReportDocument>(revision.DocumentJson);
        document.Status = state.Status;
        // An empty submitted revision may receive an unsaved AI draft, but its frozen content is not changed here.
        if (!SoilReportAiDraftRules.CanRequestSuggestions(document))
            throw new ArgumentException("Return the report to editing before generating key actions.");
        var (_, fresh) = await Calculate(state, token);
        if (fresh.InputHash != revision.InputHash)
            throw new ArgumentException("Report inputs changed. Reopen the report and review the new calculation before generating key actions.");
        // Validate all review choices, including removed products, against the saved product catalogue.
        ApplyEdit(document, Deserialize<ApiModels.MetaGrow.SoilReportSource>(revision.SourceJson), edit);
        return document;
    }

    private SoilReportAiActionBatch? ValidateAiReview(SoilReportDocument document, SoilReportEdit edit, string previousJson, string actorId)
    {
        if (_aiReceipts is not null)
            return _aiReceipts.ValidateReview(Deserialize<SoilReportDocument>(previousJson), document, edit, actorId);
        else if (document.Actions.Any(action => action.AiSource is not null))
            throw new ArgumentException("AI review validation is not configured.");
        return null;
    }

    private void AuditAiAcceptance(MetaGrow.Api.Data.SoilReportState state, SoilReportDocument document, string previousJson, SoilReportActor actor)
    {
        var previousIds = Deserialize<SoilReportDocument>(previousJson).Actions.Where(action => action.AiSource is not null)
            .Select(action => action.AiSource!.SuggestionId).ToHashSet();
        var accepted = document.Actions.Where(action => action.AiSource is not null && !previousIds.Contains(action.AiSource.SuggestionId)).ToList();
        if (accepted.Count == 0) return;
        var reason = $"Accepted {accepted.Count} AI-assisted actions after agronomist review. Generations: {string.Join(", ", accepted.Select(action => action.AiSource!.GenerationId).Distinct())}. Models: {string.Join(", ", accepted.Select(action => action.AiSource!.Model).Distinct())}. Original model, prompt, context and evidence are retained in the revision.";
        // The existing audit column is bounded; complete provenance remains in revision JSON.
        AddAudit(state, actor, "ai-accept", reason[..Math.Min(reason.Length, 1000)]);
    }
}
