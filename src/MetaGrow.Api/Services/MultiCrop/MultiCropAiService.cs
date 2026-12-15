using System.Security.Cryptography;
using System.Text.Json;
using ApiModels;
using Metagen.Shared.Services;
using MetaGrow.Api.Models;
using MetaGrow.Api.Services.SoilReports;
using MetaGrow.Api.Services.Surveys;
using MetaGrow.Shared.Models;
using MetaGrow.Shared.Services;
using Microsoft.AspNetCore.DataProtection;

namespace MetaGrow.Api.Services.MultiCrop;

/// <summary>Only the API can assemble evidence, authorise a suggestion or save a reviewed draft.</summary>
public sealed class MultiCropAiService(ITgsApiService _core, IOpenAiResponseService _model,
    IDataProtectionProvider _protection, ILogger<MultiCropAiService> _log, SurveyObservationHistory? _history = null)
{
    private readonly ITimeLimitedDataProtector _receipts = _protection.CreateProtector("MetaGrow.MultiCropAi.v1").ToTimeLimitedDataProtector();
    private const string _stale = "The survey or its field readings changed. Reload and review the current survey before using suggestions.";
    private const string _invalid = "The suggestions expired or belong to another review. Request fresh suggestions.";

    private async Task<MultiCropSurveyEditorDto> Editor(int id, DateTime version)
    {
        var editor = await _core.GetMultiCropSurveyEditor(id);
        if (version == default || editor?.Survey.SurveyId != id || editor.Survey.StatusId != MultiCropSurveyStatus.InProgress
            || MultiCropAiRules.Version(editor.Survey) != version) throw new InvalidOperationException(_stale);
        return editor;
    }

    private async Task<MultiCropFieldSheet> Fields(int id, DateTime version, string token)
    {
        var sheet = await _core.GetMultiCropFields(id, token);
        if (sheet?.SurveyId != id || sheet.Version != version || sheet.StatusId != MultiCropSurveyStatus.InProgress)
            throw new InvalidOperationException(_stale);
        return sheet;
    }

    // Only this verified earlier visit can supply paired scores. The graph is for topic ranking only.
    private async Task<MultiCropOnlineReportDto?> Previous(MultiCropSurvey survey)
    {
        var date = survey.SurveyDate.Date;
        if (date <= DateTime.MinValue.AddDays(90)) return null;
        var earlier = (await _core.GetMultiCropSurveySummaries(date.AddDays(-90), date.AddDays(-1)))?
            .Where(s => s.SurveyId != survey.SurveyId && s.StatusId == MultiCropSurveyStatus.Complete && s.PropertyId == survey.PropertyId &&
                s.ApplicationId == survey.ApplicationId && s.CropTypeId == survey.CropTypeId && s.SurveyDate.Date < date)
            .OrderByDescending(s => s.SurveyDate).ThenByDescending(s => s.SurveyId).FirstOrDefault();
        if (earlier is null) return null;
        var previous = await _core.GetMultiCropOnlineReport(earlier.SurveyId);
        return previous?.SurveyId == earlier.SurveyId && previous.StatusId == MultiCropSurveyStatus.Complete &&
            previous.PropertyId == survey.PropertyId && previous.ApplicationId == survey.ApplicationId &&
            previous.CropTypeId == survey.CropTypeId && previous.SurveyDate.Date < date ? previous : null;
    }

    public async Task<MultiCropAiBatch> Generate(int id, MultiCropAiRequest request, string actor, string token, CancellationToken cancellation)
    {
        if (request.Sections is not { Length: > 0 and <= 5 } || request.Guidance is null || request.Guidance.Length > 1500)
            throw new ArgumentException("Select blank report sections and use up to 1,500 characters of guidance.");
        var editor = await Editor(id, request.Version);
        var sections = MultiCropAiRules.EmptySections(editor.Survey).Intersect(request.Sections).ToArray();
        MultiCropAiBatch Empty(string reason) => new("", "", [], [reason]);
        if (sections.Length == 0) return Empty("All requested sections already contain comments.");
        var sheet = await Fields(id, request.Version, token);
        var report = await Report(id, editor.Survey.ModificationDate);
        var previous = await Previous(editor.Survey);
        // Isolate the original Key findings prompt, evidence and schema from every observation-only hint.
        var jobs = new List<(MultiCropAiContext Context, string Input, string Instructions)>();
        SurveyHistoryContext? history = null;
        var observations = sections.Where(s => s != MultiCropSection.KeyFindings).ToArray();
        if (observations.Length > 0)
        {
            var signals = new SurveySignals(editor.ActiveBlockIds.Count);
            // Exclude later revisions from observations while leaving Key findings' original inputs alone.
            var prior = previous?.ModificationDate.Date < editor.Survey.SurveyDate.Date ? previous : null;
            var context = MultiCropAiEvidence.Build(editor, sheet, report, prior, observations, request.Guidance, signals);
            if (context.Facts.Count > 0)
            {
                if (_history is not null) history = await _history.Find(editor.Survey, signals, cancellation);
                jobs.Add((context, MultiCropAiDraft.Input(context, history), MultiCropAiDraft._instructions + "\n" + SurveyObservationHistory._instructions));
            }
        }
        if (sections.Contains(MultiCropSection.KeyFindings))
        {
            var context = MultiCropAiEvidence.Build(editor, sheet, report, previous, [MultiCropSection.KeyFindings], request.Guidance);
            if (context.Facts.Count > 0) jobs.Add((context, MultiCropAiDraft.Input(context, null), MultiCropAiDraft._instructions));
        }
        if (jobs.Count == 0) return Empty("There are no usable field notes, captions or scores in active blocks.");
        if (jobs.All(job => !job.Context.HasPreviousScores)) previous = null;
        var hash = MultiCropAiEvidence.Fingerprint(editor, sheet, previous, report);
        if (MultiCropAiEvidence.Fingerprint(await Editor(id, request.Version), sheet, previous, report) != hash)
            throw new InvalidOperationException(_stale);
        cancellation.ThrowIfCancellationRequested();

        // Only provider calls run concurrently. Core reads and writes remain serial on their scoped client.
        var drafts = await Task.WhenAll(jobs.Select(async job =>
        {
            var response = await _model.GenerateAsync(job.Instructions, job.Input, MultiCropAiDraft.Schema(job.Context), 8000, cancellation, "multi_crop_survey");
            return (response.Model, Proposals: MultiCropAiDraft.Parse(response.Text, job.Context));
        }));
        var proposals = drafts.SelectMany(d => d.Proposals).OrderBy(p => p.Section).ToList();
        var receipt = new MultiCropAiReceipt(id, actor, request.Version, hash, previous?.SurveyId, Guid.NewGuid(), drafts[0].Model, MultiCropAiDraft._version,
            proposals.ToDictionary(p => p.Section, p => SoilReportCalculator.Hash(p.Text)),
            proposals.Where(p => p.Confirm).Select(p => p.Section).ToArray());
        await VerifySource(receipt, token);
        _log.LogInformation("Multi-crop AI generated {Generation} for survey {SurveyId}, actor {Actor}, model {Model}, prompt {Prompt}, source {Source}, sections {Sections}",
            receipt.Generation, id, actor, receipt.Model, receipt.Prompt, hash, string.Join(",", receipt.TextHashes.Keys));
        return new(_receipts.Protect(JsonSerializer.Serialize(receipt), TimeSpan.FromHours(8)), receipt.Model, proposals,
            jobs.SelectMany(job => job.Context.Checks).Distinct().ToList()) { HistoryNote = history?.Description };
    }

    private async Task<MultiCropOnlineReportDto> Report(int id, DateTime version)
    {
        var report = await _core.GetMultiCropOnlineReport(id);
        if (report?.SurveyId != id || report.StatusId != MultiCropSurveyStatus.InProgress || report.ModificationDate != version)
            throw new InvalidOperationException(_stale);
        return report;
    }

    private async Task<MultiCropSurveyEditorDto> VerifySource(MultiCropAiReceipt receipt, string token)
    {
        var previous = receipt.PreviousId is int priorId ? await _core.GetMultiCropOnlineReport(priorId) : null;
        var sheet = await Fields(receipt.SurveyId, receipt.Version, token);
        var editor = await Editor(receipt.SurveyId, receipt.Version);
        var report = await Report(receipt.SurveyId, editor.Survey.ModificationDate);
        if (MultiCropAiEvidence.Fingerprint(editor, sheet, previous, report) != receipt.SourceHash) throw new InvalidOperationException(_stale);
        return editor;
    }

    // Multiple generations may contribute to a save, but the same field can only be accepted once.
    internal async Task<(MultiCropSurveyEditorDto Editor, Dictionary<MultiCropSection, MultiCropAiReceipt> Sources)> Validate(
        int id, MultiCropAiReview review, string actor, string token)
    {
        if (review.Selections is not { Length: > 0 and <= 5 }) throw new ArgumentException(_invalid);
        var sources = new Dictionary<MultiCropSection, MultiCropAiReceipt>();
        foreach (var selection in review.Selections)
        {
            if (selection?.Receipt is not { Length: > 0 and < 12000 } || selection.Sections is not { Length: > 0 and <= 5 })
                throw new ArgumentException(_invalid);
            MultiCropAiReceipt receipt;
            try { receipt = JsonSerializer.Deserialize<MultiCropAiReceipt>(_receipts.Unprotect(selection.Receipt)) ?? throw new JsonException(); }
            catch (Exception ex) when (ex is CryptographicException or JsonException or ArgumentException or FormatException)
            { throw new ArgumentException(_invalid); }
            if (receipt.SurveyId != id || receipt.Actor != actor || receipt.Prompt != MultiCropAiDraft._version ||
                sources.Values.Any(s => s.SourceHash != receipt.SourceHash || s.Version != receipt.Version))
                throw new ArgumentException(_invalid);
            foreach (var section in selection.Sections)
                if (!receipt.TextHashes.ContainsKey(section) || !sources.TryAdd(section, receipt)) throw new ArgumentException(_invalid);
        }
        var editor = await VerifySource(sources.Values.First(), token);
        if (sources.Keys.Except(MultiCropAiRules.EmptySections(editor.Survey)).Any()) throw new InvalidOperationException(_stale);
        return (editor, sources);
    }

    // Like soil key actions, explicit acceptance on the report saves immediately. The editor still stages edits.
    public async Task<SurveyReportAcceptanceResult> AcceptReport(int id, SurveyReportAcceptance request,
        string actor, string email, string token, CancellationToken cancellation)
    {
        var (editor, sources) = await Validate(id, request.Review(), actor, token);
        var receipt = sources.Values.First();
        if (sources.Count > 1 && (receipt.IndividualReview is null || sources.ContainsKey(MultiCropSection.KeyFindings)
            || receipt.IndividualReview.Intersect(sources.Keys).Any()))
            throw new ArgumentException("Accept flagged observations and key findings individually.");
        var edit = new MultiCropSurveyEditorUpdateRequest
        {
            ReportSuggestionsOnly = true, RequiredBlankSections = sources.Keys.Select(s => s.ToString()).ToArray(),
            ExpectedModificationDate = receipt.Version, ModifiedBy = email,
            KeyFindings1 = request.Wording.GetValueOrDefault(MultiCropSection.KeyFindings),
            PlantHealthComments = request.Wording.GetValueOrDefault(MultiCropSection.PlantHealth),
            BeneficialPestComments = request.Wording.GetValueOrDefault(MultiCropSection.Pests),
            DiseaseComments = request.Wording.GetValueOrDefault(MultiCropSection.Disease),
            SoilMoistureComments = request.Wording.GetValueOrDefault(MultiCropSection.SoilMoisture)
        };
        cancellation.ThrowIfCancellationRequested();
        var saved = await _core.UpdateMultiCropSurveyEditor(id, edit) ?? throw new InvalidOperationException(_stale);
        if (saved.Survey.SurveyId != id) throw new InvalidOperationException(_stale);
        var version = MultiCropAiRules.Version(saved.Survey);
        _log.LogInformation("Accepted multi-crop report suggestions {Generation} on survey {SurveyId}, sections {Sections}",
            receipt.Generation, id, string.Join(",", sources.Keys));
        var remaining = receipt.TextHashes.Where(p => !sources.ContainsKey(p.Key) &&
            MultiCropAiRules.EmptySections(saved.Survey).Contains(p.Key)).ToDictionary();
        if (remaining.Count == 0) return new(version);
        try
        {
            // Carry forward only the outstanding proposals, without another paid generation. A mobile correction
            // or caption edit during the save invalidates them even if it did not change the header version.
            var previous = receipt.PreviousId is int priorId ? await _core.GetMultiCropOnlineReport(priorId) : null;
            var sheet = await Fields(id, version, token);
            var report = await Report(id, saved.Survey.ModificationDate);
            if (MultiCropAiEvidence.Fingerprint(saved, sheet, previous, report, editor.Survey, receipt.Version) != receipt.SourceHash)
                return new(version);
            var next = receipt with { Version = version, SourceHash = MultiCropAiEvidence.Fingerprint(saved, sheet, previous, report),
                TextHashes = remaining };
            return new(version, _receipts.Protect(JsonSerializer.Serialize(next), TimeSpan.FromHours(8)));
        }
        catch (Exception error)
        {
            // The selected text is already committed. Never invite a second save when only the recheck failed.
            _log.LogWarning("Remaining suggestions unavailable after saving survey {SurveyId} ({Reason}).", id, error.GetType().Name);
            return new(version);
        }
    }

    public async Task<MultiCropSurveyEditorDto> Save(int id, MultiCropAiSave request, string actor, string email, string token, CancellationToken cancellation)
    {
        var (editor, sources) = await Validate(id, request.Review, actor, token);
        var edit = request.Edit;
        if (edit.ExpectedModificationDate != MultiCropAiRules.Version(editor.Survey) ||
            edit.SurveyDate != editor.Survey.SurveyDate || edit.AgronomistId != editor.Survey.AgronomistId ||
            !editor.ActiveBlockIds.ToHashSet().SetEquals(edit.ActiveBlockIds)) throw new InvalidOperationException(_stale);
        // Core accepts a complete replacement editor. Restore protected fields from the current server
        // read unless the user deliberately changed that particular input alongside the AI review.
        var original = editor.Survey;
        string? Keep(string field, string? saved, string? value) =>
            !string.IsNullOrWhiteSpace(saved) && request.Review.ManualFields?.Contains(field) != true ? saved : value;
        edit.KeyFindings1 = Keep(nameof(edit.KeyFindings1), original.KeyFindings1, edit.KeyFindings1);
        edit.KeyFindings2 = Keep(nameof(edit.KeyFindings2), original.KeyFindings2, edit.KeyFindings2);
        edit.PlantHealthComments = Keep(nameof(edit.PlantHealthComments), original.PlantHealthComments, edit.PlantHealthComments);
        edit.BeneficialPestComments = Keep(nameof(edit.BeneficialPestComments), original.BeneficialPestComments, edit.BeneficialPestComments);
        edit.DiseaseComments = Keep(nameof(edit.DiseaseComments), original.DiseaseComments, edit.DiseaseComments);
        edit.SoilMoistureComments = Keep(nameof(edit.SoilMoistureComments), original.SoilMoistureComments, edit.SoilMoistureComments);

        // Only a user's explicit Save (including the existing save-before-QA) reaches Core's version-checked edit.
        edit.ModifiedBy = email;
        edit.ReportSuggestionsOnly = false;
        // Bind the lock-time guard to verified receipts, ignoring any client-supplied section list.
        edit.RequiredBlankSections = sources.Keys.Select(s => s.ToString()).ToArray();
        cancellation.ThrowIfCancellationRequested();
        var saved = await _core.UpdateMultiCropSurveyEditor(id, edit)
            ?? throw new InvalidOperationException("The survey could not be saved. Check for changes and try again.");
        foreach (var (section, source) in sources)
        {
            var savedHash = SoilReportCalculator.Hash(MultiCropAiRules.Text(saved.Survey, section) ?? "");
            _log.LogInformation("Multi-crop AI saved {Generation} on survey {SurveyId} at {Version} by {Actor}, section {Section}, edited {Edited}, text hash {SavedHash}",
                source.Generation, id, saved.Survey.ModificationDate, actor, section, savedHash != source.TextHashes[section], savedHash);
        }
        return saved;
    }
}
