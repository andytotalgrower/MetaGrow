using System.Data;
using ApiModels;
using MetaGrow.Api.Data;
using MetaGrow.Shared.Models;
using Microsoft.EntityFrameworkCore;

namespace MetaGrow.Api.Services.SoilReports;

public sealed partial class SoilReportService
{
    public async Task<SoilReportWorkspace> SetReportDelivery(int surveyId, SoilDeliveryChange change, SoilReportActor actor, string token)
    {
        var state = await State(surveyId);
        CheckExpected(state, change.RevisionId, change.Version);
        var changedAt = await RecordDelivery(state, change.Sent, actor);
        await SyncDelivery(change.RevisionId, token, actor.Id, changedAt);
        return await Workspace(state, (await Current(state))!, actor);
    }

    // Both staff survey screens enter here. A survey without an approved soil revision keeps its ordinary workflow.
    public async Task<ChemistryDeliveryResult> SetChemistryDelivery(int surveyId, SampleSurveyTransitionRequest change, SoilReportActor actor, string token)
    {
        if (change.Category != SampleSurveyCategory.Nutrition ||
            change.Action is not (SampleSurveyWorkflowAction.MarkSent or SampleSurveyWorkflowAction.ReopenForSending))
            throw new ArgumentException("Choose a Chemistry delivery action.");
        var state = await _database.SoilReportStates.SingleOrDefaultAsync(s => s.SurveyId == surveyId);
        if (state?.Status != "Approved" || state.CurrentRevisionId is not Guid revisionId)
        {
            var updated = await _tgs.TransitionSampleSurvey(surveyId, change, token);
            return new(updated ?? throw new InvalidOperationException(_tgs.ErrorMessage ?? "The survey could not be updated."), false);
        }

        // Validate the initiating survey snapshot before recording a delivery on its linked revision.
        var editor = await _tgs.GetSampleSurveyEditor(surveyId)
            ?? throw new InvalidOperationException(_tgs.ErrorMessage ?? "Could not load the Chemistry survey. Reload it and try again.");
        if (change.ExpectedModificationDate.HasValue && editor.ModificationDate != change.ExpectedModificationDate)
            throw new DbUpdateConcurrencyException();
        if (editor.Nutrition is null || SampleSurveyWorkflow.GetTargetStatus(editor.Nutrition.ReportStatusId, change.Action) is null)
            throw new ArgumentException("The Chemistry status changed. Reload the survey.");
        var changedAt = await RecordDelivery(state, change.Action == SampleSurveyWorkflowAction.MarkSent, actor);
        var result = await SyncDelivery(revisionId, token, actor.Id, changedAt);
        if (result is not null) return new(result, false);
        // A worker may have reconciled the instruction between the local commit and the immediate sync.
        var pending = await _database.SoilReportDeliveries.AnyAsync(d => d.RevisionId == revisionId && d.SyncPending);
        return new(pending ? editor : await _tgs.GetSampleSurveyEditor(surveyId) ?? editor, pending);
    }

    private async Task<DateTime> RecordDelivery(SoilReportState state, bool sent, SoilReportActor actor)
    {
        if (state.Status != "Approved" || state.CurrentRevisionId is not Guid id)
            throw new ArgumentException("Approve this revision before recording delivery.");
        var delivery = await _database.SoilReportDeliveries.FindAsync(id);
        var previous = delivery?.Sent;
        if (delivery is null)
        {
            delivery = new() { RevisionId = id };
            _database.Add(delivery);
        }
        var now = DateTime.UtcNow;
        delivery.Sent = sent;
        delivery.SyncPending = true;
        delivery.ActorId = actor.Id;
        delivery.ChangedUtc = delivery.RetryUtc = now;
        state.Version++;
        if (previous != sent)
            AddAudit(state, actor, sent ? "mark-sent" : "reopen-delivery",
                sent ? "Marked sent to client." : "Reopened for sending.");
        // Commit the staff instruction before contacting TgsApi so a network outage cannot lose it.
        await _database.SaveChangesAsync();
        // Reconciliation uses set-based updates. A later action in this scope must read the new pending flag.
        _database.Entry(delivery).State = EntityState.Detached;
        return now;
    }

    public async Task<SampleSurveyEditorDto?> SyncDelivery(Guid revisionId, string token, string expectedActor, DateTime expectedChange)
    {
        // Lock the pending instruction across the remote call. Opposite actions and competing workers
        // cannot reorder it. A retry after a lost response first checks the actual Chemistry state.
        await using var transaction = await _database.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        var pending = _database.SoilReportDeliveries.Where(d => d.RevisionId == revisionId && d.SyncPending &&
            d.ActorId == expectedActor && d.ChangedUtc == expectedChange);
        var retry = DateTime.UtcNow.AddMinutes(5);
        if (await pending.ExecuteUpdateAsync(s => s.SetProperty(d => d.RetryUtc, retry)) == 0) return null;
        var instruction = await pending.AsNoTracking().SingleAsync();
        var surveyId = await _database.SoilReportStates.Where(s => s.CurrentRevisionId == revisionId && s.Status == "Approved")
            .Select(s => (int?)s.SurveyId).SingleOrDefaultAsync();
        SampleSurveyEditorDto? updated = null;
        if (surveyId.HasValue)
        {
            try
            {
                var editor = await _tgs.GetSampleSurveyEditor(surveyId.Value);
                var lane = editor?.Nutrition;
                var action = instruction.Sent ? SampleSurveyWorkflowAction.MarkSent : SampleSurveyWorkflowAction.ReopenForSending;
                var target = instruction.Sent ? MultiCropSurveyStatus.Complete : MultiCropSurveyStatus.ReadyToSend;
                if (lane?.ReportStatusId == target) updated = editor;
                else if (lane is not null && SampleSurveyWorkflow.GetTargetStatus(lane.ReportStatusId, action) == target)
                {
                    var response = await _tgs.TransitionSampleSurvey(surveyId.Value, new()
                    {
                        Category = SampleSurveyCategory.Nutrition, Action = action, ExpectedModificationDate = editor!.ModificationDate
                    }, token);
                    if (response?.Nutrition?.ReportStatusId == target) updated = response;
                }
                // Earlier Chemistry stages must meet their existing lab and QA prerequisites.
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                _logger.LogWarning(ex, "Chemistry delivery sync pending for survey {SurveyId}.", surveyId);
            }
        }
        if (updated is not null || !surveyId.HasValue)
            await pending.ExecuteUpdateAsync(s => s.SetProperty(d => d.SyncPending, false));
        await transaction.CommitAsync();
        return updated;
    }
}
