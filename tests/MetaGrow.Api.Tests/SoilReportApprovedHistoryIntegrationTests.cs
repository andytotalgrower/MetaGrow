using System.Text.Json;
using ApiModels.MetaGrow;
using MetaGrow.Api.Models;
using MetaGrow.Api.Services.SoilReports;
using MetaGrow.HistoricalRecommendations.Services;
using MetaGrow.Shared.Models;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;

namespace MetaGrow.Api.Tests;

/// <summary>Exercise the real approved source through matching, prompt evidence and authenticated Save provenance.</summary>
public sealed class SoilReportApprovedHistoryIntegrationTests
{
    [Fact]
    public async Task Imported_history_preserves_matching_and_signed_evidence_until_a_live_approval_takes_priority()
    {
        await using var library = await SoilReportApprovedHistoricalCaseStoreTests.ApprovedLibrary.Create();
        var saved = await HistoricalReport(library, "Awaiting QA");
        var current = CurrentReport();
        var chemistry = Chemistry(saved.Source.Samples[0], current);
        using var export = new SoilReportHistoricalCompactStoreTests.CompactDatabase();
        export.Cases[0] = export.Cases[0] with { Crop = "Banana" };
        export.Rewrite();
        var original = await export.Store().LoadAsync(default);
        var before = await new SoilReportHistoricalRecommendations(new FixtureSeed(original), chemistry,
            NullLogger<SoilReportHistoricalRecommendations>.Instance, library.Store()).LookupAsync(current, "staff-token", default);
        Assert.Single(before.References);

        var import = await HistoricalRecommendationImport.ReadAsync(export.Path, default);
        await import.ApplyAsync(library.Database, default);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var sql = new SoilReportHistoricalCaseStore(library.Database, cache, NullLogger<SoilReportHistoricalCaseStore>.Instance);
        var matcher = new SoilReportHistoricalRecommendations(sql, chemistry,
            NullLogger<SoilReportHistoricalRecommendations>.Instance, library.Store());
        var after = await matcher.LookupAsync(current, "staff-token", default);
        Assert.Equal(before.Hash, after.Hash);
        Assert.Equal(original.SourceHash, Assert.Single(after.References).Value.CorpusHash);

        // Approving a revision for the same lab ID must suppress the imported case without a reimport.
        saved.State.Status = "Approved";
        saved.State.Version++;
        await library.Database.SaveChangesAsync();
        var approved = await matcher.LookupAsync(current, "staff-token", default);
        Assert.NotEmpty(approved.References);
        Assert.All(approved.References.Values, reference => Assert.Equal("metagrow-approved", reference.SourceKind));
    }

    [Fact]
    public async Task Approving_a_saved_report_adds_final_writing_examples_to_matching_and_signed_review()
    {
        await using var library = await SoilReportApprovedHistoricalCaseStoreTests.ApprovedLibrary.Create();
        var saved = await HistoricalReport(library, "Awaiting QA");
        var current = CurrentReport();
        var chemistry = Chemistry(saved.Source.Samples[0], current);
        var matcher = Matcher(library, chemistry);
        Assert.Empty((await matcher.LookupAsync(current, "staff-token", CancellationToken.None)).Facts);
        Assert.Equal(0, chemistry.Calls);

        // Approval changes current workflow state only; the final revision still serializes Ready for QA.
        saved.State.Status = "Approved"; saved.State.Version++;
        await library.Database.SaveChangesAsync();
        var history = await matcher.LookupAsync(current, "staff-token", CancellationToken.None);
        var writing = Assert.Single(history.Facts, fact => fact.Text.Contains("Final corrected calcium advice", StringComparison.Ordinal));
        Assert.Contains("Scope: the whole historical report", writing.Text);
        Assert.Contains("Origin: ai-edited", writing.Text);
        Assert.Contains("[historical value]", writing.Text);
        Assert.DoesNotContain("7777", writing.Text);
        Assert.DoesNotContain("Private historical farm", writing.Text);
        Assert.DoesNotContain("North", writing.Text);
        Assert.Contains("final key-action writing examples", history.Note);
        Assert.Equal(new[] { 100, 200 }, chemistry.LastIds.Order());
        Assert.All(history.References.Values, reference =>
        {
            Assert.Equal("metagrow-approved", reference.SourceKind);
            Assert.Equal(saved.State.SurveyId, reference.ReportSurveyId);
            Assert.Equal(saved.Revision.Id, reference.ReportRevisionId);
        });

        var context = SoilReportAiContextBuilder.Build(current, history);
        var reportFact = context.Facts.Single(fact => fact.Text.StartsWith("Crop: Banana. Reviewed soil recommendation:", StringComparison.Ordinal)).Id;
        Assert.Equal(SoilReportAiContextBuilder.Build(current).Hash, context.Hash);
        var batch = SoilReportAiActions.Parse(Output("Overall, follow the reviewed recommendation to support these soils.", reportFact, writing.Id),
            "synthetic-model", current, 3, context);
        var provenance = Assert.Single(batch.Actions[0].AiSource!.HistoricalReferences);
        Assert.Equal("metagrow-approved", provenance.SourceKind);
        Assert.Equal("ai-edited", provenance.ActionOrigin);
        Assert.Equal(saved.Revision.Id, provenance.ReportRevisionId);

        var receipts = new SoilReportAiReceipts(new EphemeralDataProtectionProvider());
        var receipt = receipts.Issue(batch, current.SurveyId, "owner");
        var reviewed = Clone(current); reviewed.Actions = Clone(batch.Actions);
        reviewed.Actions[0].AiSource!.HistoricalReferences[0].SourceKind = "forged";
        reviewed.Actions[0].AiSource!.HistoricalReferences[0].ReportRevisionId = Guid.NewGuid();
        var edit = new SoilReportEdit { ExpectedRevisionId = current.Id, ExpectedVersion = 3, AiSuggestionReceipts = [receipt] };
        receipts.ValidateReview(current, reviewed, edit, "owner");
        var trusted = Assert.Single(reviewed.Actions[0].AiSource!.HistoricalReferences);
        Assert.Equal("metagrow-approved", trusted.SourceKind); Assert.Equal(saved.Revision.Id, trusted.ReportRevisionId);
        // A historical number remains unauthorised even when the real approved source supplies the writing fact.
        Assert.Throws<InvalidOperationException>(() => SoilReportAiActions.Parse(Output("Apply 7777 kg/ha.", reportFact, writing.Id),
            "synthetic-model", current, 3, context));

        saved.State.Status = "Editing"; saved.State.Version++;
        await library.Database.SaveChangesAsync();
        Assert.Empty((await matcher.LookupAsync(current, "staff-token", CancellationToken.None)).Facts);
        Assert.Equal(1, chemistry.Calls);
        // Already-issued evidence is a signed immutable snapshot; accepting it does not re-query the old report.
        receipts.ValidateReview(current, reviewed, edit, "owner");
        Assert.Equal(saved.Revision.Id, reviewed.Actions[0].AiSource!.HistoricalReferences[0].ReportRevisionId);
    }

    [Fact]
    public async Task A_current_survey_cannot_be_its_own_reference_even_when_the_lab_ids_differ()
    {
        await using var library = await SoilReportApprovedHistoricalCaseStoreTests.ApprovedLibrary.Create();
        var saved = await HistoricalReport(library, "Approved");
        var current = CurrentReport(); current.SurveyId = saved.State.SurveyId;
        var chemistry = Chemistry(saved.Source.Samples[0], current);

        Assert.Empty((await Matcher(library, chemistry).LookupAsync(current, "staff-token", CancellationToken.None)).Facts);
        Assert.Equal(0, chemistry.Calls);
    }

    [Fact]
    public async Task Corrected_Tgs_chemistry_cannot_reinterpret_an_old_approved_recommendation()
    {
        await using var library = await SoilReportApprovedHistoricalCaseStoreTests.ApprovedLibrary.Create();
        var saved = await HistoricalReport(library, "Approved");
        var current = CurrentReport();
        var chemistry = Chemistry(saved.Source.Samples[0], current);
        // The difference is tiny enough to pass the normal similarity threshold; only snapshot identity rejects it.
        chemistry.Samples[100].Values["CalciumMeq"] = 4.001;

        Assert.Empty((await Matcher(library, chemistry).LookupAsync(current, "staff-token", CancellationToken.None)).Facts);
        Assert.Equal(1, chemistry.Calls);
    }

    private static Task<SoilReportApprovedHistoricalCaseStoreTests.SavedReport> HistoricalReport(
        SoilReportApprovedHistoricalCaseStoreTests.ApprovedLibrary library, string status) => library.AddReport(status: status,
        edit: (source, document) =>
        {
            source.Survey.SurveyDate = new DateTime(2024, 1, 10);
            source.Samples[0].SurveyDate = source.Survey.SurveyDate;
            document.SurveyDate = source.Survey.SurveyDate;
            document.Blocks[0].SampleDate = source.Survey.SurveyDate;
            document.Actions[1] = new() { Title = "Lime", Text = "Final corrected calcium advice for North on Private historical farm: apply 7777 kg/ha.",
                AiSource = new() { OriginalTitle = "Lime", OriginalText = "Original AI draft wording." } };
        });

    private static SoilReportDocument CurrentReport() => new()
    {
        Id = Guid.NewGuid(), SurveyId = 20, Revision = 1, InputHash = new string('b', 64), SurveyDate = new DateTime(2026, 1, 10),
        Options = new() { IncludeSoil = true, IncludeTissue = false },
        Blocks = [new() { LabSoilId = 200, BlockId = 2, Name = "Current block", Crop = "Banana",
            SampleDate = new DateTime(2026, 1, 10), SampleType = "Topsoil",
            Recommendations = [new() { Product = "Lime", Rate = 2000, CalculatedRate = 2000 }] }]
    };

    private static SoilReportHistoricalRecommendations Matcher(
        SoilReportApprovedHistoricalCaseStoreTests.ApprovedLibrary library, FakeChemistrySource chemistry) =>
        new(new FixtureSeed(new("", [])), chemistry, NullLogger<SoilReportHistoricalRecommendations>.Instance, library.Store());

    private static FakeChemistrySource Chemistry(SoilReportLabSample historical, SoilReportDocument current)
    {
        var raw = Clone(historical); raw.LabSoilId = current.Blocks[0].LabSoilId; raw.SampleSurveyId = current.SurveyId;
        raw.SurveyDate = current.SurveyDate;
        return new() { Samples = new() { [historical.LabSoilId] = Clone(historical), [raw.LabSoilId] = raw } };
    }

    private static string Output(string text, params string[] facts) => JsonSerializer.Serialize(new
    { summary = new { text, fact_ids = facts }, actions = Array.Empty<object>() });
    private static T Clone<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value))!;

    private sealed class FixtureSeed(SoilReportHistoricalCaseSnapshot _snapshot) : ISoilReportHistoricalCaseStore
    {
        public Task<SoilReportHistoricalCaseSnapshot> LoadAsync(CancellationToken cancellationToken) =>
            Task.FromResult(_snapshot);
    }

    private sealed class FakeChemistrySource : ISoilReportHistoricalChemistrySource
    {
        public Dictionary<int, SoilReportLabSample> Samples { get; init; } = [];
        public int Calls { get; private set; }
        public IReadOnlyCollection<int> LastIds { get; private set; } = [];

        public Task<IReadOnlyList<SoilReportLabSample>> GetAsync(IReadOnlyCollection<int> labSoilIds,
            string accessToken, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested(); Calls++; LastIds = labSoilIds.ToArray();
            Assert.Equal("staff-token", accessToken);
            return Task.FromResult<IReadOnlyList<SoilReportLabSample>>(labSoilIds.Where(Samples.ContainsKey).Select(id => Samples[id]).ToArray());
        }
    }
}
