using ApiModels.MetaGrow;
using MetaGrow.Api.Data;
using MetaGrow.Shared.Models;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace MetaGrow.Api.Services.SoilReports;

public sealed partial class SoilReportService
{
    // The survey editor must never open/recalculate a report just to list its documents.
    public async Task<SurveyReportDocuments> SurveyDocuments(int surveyId)
    {
        var state = await _database.SoilReportStates.AsNoTracking().SingleOrDefaultAsync(row => row.SurveyId == surveyId);
        if (state?.CurrentRevisionId is Guid id)
        {
            var revision = await Current(state) ?? throw new ArgumentException("The saved report could not be found.");
            return new(id, state.Version, state.Status, Deserialize<SoilReportDocument>(revision.DocumentJson).Attachments);
        }
        var pending = await _database.PendingSoilReportAttachments.AsNoTracking().SingleOrDefaultAsync(row => row.SurveyId == surveyId);
        return new(Guid.Empty, pending?.Version ?? 0, "Pending", pending is null ? [] : Deserialize<List<ReportAttachment>>(pending.AttachmentsJson));
    }

    public async Task<SurveyReportDocuments> SavePendingDocuments(int surveyId, ReportAttachmentChange change,
        IReadOnlyList<IFormFile> uploads, SoilReportActor actor)
    {
        var survey = await _tgs.GetSampleSurveyEditor(surveyId);
        if (survey?.SurveyId != surveyId || SoilReportSampleMatcher.SoilSamples(new() { Survey = survey }).Count == 0)
            throw new ArgumentException("A sample survey with soil samples is required.");
        var pending = await _database.PendingSoilReportAttachments.SingleOrDefaultAsync(row => row.SurveyId == surveyId);
        if (change.RevisionId != Guid.Empty || (pending?.Version ?? 0) != change.Version) throw new DbUpdateConcurrencyException();
        var items = await new ReportAttachmentStore(_database).StageAsync(
            pending is null ? [] : Deserialize<List<ReportAttachment>>(pending.AttachmentsJson), change.Items, uploads, actor.Id);
        if (pending is null)
        {
            pending = new() { SurveyId = surveyId };
            _database.PendingSoilReportAttachments.Add(pending);
        }
        pending.Version++;
        pending.AttachmentsJson = JsonSerializer.Serialize(items);
        pending.UpdatedById = actor.Id;
        pending.UpdatedBy = actor.Email;
        pending.UpdatedUtc = DateTime.UtcNow;

        // Lock the pending entry before checking for a concurrent first calculation. If the report
        // won the race the entire upload rolls back, and the editor reloads the real revision.
        await using var transaction = await _database.Database.BeginTransactionAsync();
        await _database.SaveChangesAsync();
        if (await _database.SoilReportStates.AnyAsync(row => row.SurveyId == surveyId && row.CurrentRevisionId != null))
            throw new DbUpdateConcurrencyException();
        await transaction.CommitAsync();
        return new(Guid.Empty, pending.Version, "Pending", items);
    }

    public async Task<SoilReportWorkspace> SaveAttachments(int surveyId, ReportAttachmentChange change,
        IReadOnlyList<IFormFile> uploads, SoilReportActor actor)
    {
        var state = await State(surveyId);
        CheckExpected(state, change.RevisionId, change.Version);
        var current = await Current(state) ?? throw new ArgumentException("Open a saved report first.");
        var document = Deserialize<SoilReportDocument>(current.DocumentJson);
        var oldCount = document.Attachments.Count;
        document.Attachments = await new ReportAttachmentStore(_database).StageAsync(document.Attachments, change.Items, uploads, actor.Id);

        // Clone the reviewed snapshot directly. No lab refresh, rate calculation or AI generation is involved.
        var previous = state.Status;
        if (previous is "Approved" or "Awaiting QA") state.Status = "Ready for QA";
        var revision = await AddRevision(state, Deserialize<SoilReportSource>(current.SourceJson), document, actor);
        if (previous != state.Status)
            AddAudit(state, actor, "return", "Supporting documents changed. Preview and resubmit for peer QA.", previous);
        AddAudit(state, actor, "edit", $"Supporting documents changed from revision {current.Number} ({oldCount} to {document.Attachments.Count} files, " +
            $"{uploads.Count} uploaded, {document.Attachments.Count(file => file.Share)} for growers).", previous);
        // A file-only revision must not allow the preceding reviewer to approve their own advice.
        foreach (var contributor in (await Contributors(_database, current.Id)).DistinctBy(item => item.ActorId))
            if (contributor.ActorId != actor.Id)
                AddAudit(state, new(contributor.ActorId, contributor.Actor, false), "carry-review", $"Existing review carried forward from revision {current.Number}.");
        await _database.SaveChangesAsync();
        return await Workspace(state, revision, actor);
    }
}
