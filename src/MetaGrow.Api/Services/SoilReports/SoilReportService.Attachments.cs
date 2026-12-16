using ApiModels.MetaGrow;
using MetaGrow.Shared.Models;

namespace MetaGrow.Api.Services.SoilReports;

public sealed partial class SoilReportService
{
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
