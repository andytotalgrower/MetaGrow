using System.Text.Json;
using ApiModels.MetaGrow;
using MetaGrow.Api.Data;
using MetaGrow.Api.Services.SoilReports;
using MetaGrow.Shared.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;

namespace MetaGrow.Api.Tests;

/// <summary>Approval eligibility is live workflow state; the immutable revision preserves the final reviewed content.</summary>
public sealed class SoilReportApprovedHistoricalCaseStoreTests
{
    [Fact]
    public async Task Existing_approved_revision_is_automatically_available_despite_its_stale_serialized_status()
    {
        await using var fixture = await ApprovedLibrary.Create();
        var saved = await fixture.AddReport();
        Assert.Equal("Ready for QA", saved.Document.Status);

        var snapshot = await fixture.Store().LoadAsync(CancellationToken.None);

        var example = Assert.Single(snapshot.Cases);
        Assert.Equal(100, example.LabSoilId);
        Assert.Equal("Banana", example.Crop);
        Assert.Equal(new[] { "Lime" }, example.Products);
        Assert.NotEmpty(example.ExpectedChemistryHash);
        Assert.Equal(SoilReportHistoricalChemistry.Fingerprint(saved.Source.Samples[0]), example.ExpectedChemistryHash);
        Assert.NotNull(example.Report);
        Assert.Equal(saved.Revision.Id, example.Report!.RevisionId);
        Assert.Equal(saved.State.SurveyId, example.Report.SurveyId);
        Assert.Equal(saved.Document.SurveyDate, example.Report.SurveyDate);
        Assert.NotEmpty(example.Report.RevisionHash);
        Assert.Equal(new[] { "Summary", "Lime" }, example.Report.Actions.Select(action => action.Title));
        Assert.Contains(example.Report.Actions, action => action.Text.Contains("Final reviewed advice", StringComparison.Ordinal));
        Assert.NotEmpty(snapshot.SourceHash);
    }

    [Theory]
    [InlineData("Editing")]
    [InlineData("Ready for QA")]
    [InlineData("Awaiting QA")]
    public async Task Serialized_approval_cannot_promote_an_unapproved_workflow_state(string status)
    {
        await using var fixture = await ApprovedLibrary.Create();
        await fixture.AddReport(status: status, edit: (_, document) => document.Status = "Approved");

        Assert.Empty((await fixture.Store().LoadAsync(CancellationToken.None)).Cases);
    }

    [Fact]
    public async Task New_approval_is_seen_without_rewriting_the_revision_or_restarting_the_source()
    {
        await using var fixture = await ApprovedLibrary.Create();
        var saved = await fixture.AddReport(status: "Awaiting QA");
        var store = fixture.Store();
        Assert.Empty((await store.LoadAsync(CancellationToken.None)).Cases);
        var originalJson = saved.Revision.DocumentJson;

        saved.State.Status = "Approved";
        saved.State.Version++;
        await fixture.Database.SaveChangesAsync();

        var example = Assert.Single((await store.LoadAsync(CancellationToken.None)).Cases);
        Assert.Equal(saved.Revision.Id, example.Report!.RevisionId);
        Assert.Equal(originalJson, saved.Revision.DocumentJson);
    }

    [Fact]
    public async Task Returning_to_editing_withdraws_cached_examples_immediately()
    {
        await using var fixture = await ApprovedLibrary.Create();
        var saved = await fixture.AddReport();
        var store = fixture.Store();
        Assert.Single((await store.LoadAsync(CancellationToken.None)).Cases);

        saved.State.Status = "Editing";
        saved.State.Version++;
        await fixture.Database.SaveChangesAsync();

        Assert.Empty((await store.LoadAsync(CancellationToken.None)).Cases);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("null")]
    [InlineData("another-survey")]
    public async Task An_invalid_current_revision_pointer_cannot_keep_cached_examples_eligible(string problem)
    {
        await using var fixture = await ApprovedLibrary.Create();
        var saved = await fixture.AddReport();
        var store = fixture.Store();
        Assert.Single((await store.LoadAsync(CancellationToken.None)).Cases);
        if (problem == "another-survey")
        {
            var other = await fixture.AddReport(surveyId: 11, labId: 101, status: "Editing");
            saved.State.CurrentRevisionId = other.Revision.Id;
        }
        else saved.State.CurrentRevisionId = problem == "null" ? null : Guid.NewGuid();
        saved.State.Version++;
        await fixture.Database.SaveChangesAsync();

        Assert.Empty((await store.LoadAsync(CancellationToken.None)).Cases);
    }

    [Fact]
    public async Task A_new_current_revision_replaces_the_old_examples_without_duplicating_them()
    {
        await using var fixture = await ApprovedLibrary.Create();
        var saved = await fixture.AddReport();
        var store = fixture.Store();
        var old = Assert.Single((await store.LoadAsync(CancellationToken.None)).Cases);
        var replacementDocument = Clone(saved.Document);
        replacementDocument.Id = Guid.NewGuid();
        replacementDocument.Revision = 2;
        replacementDocument.Actions[1].Text = "Replacement reviewed advice for the grower.";
        replacementDocument.Blocks[0].Recommendations[0].Product = "Dolomite";
        var replacement = new SoilReportRevision
        {
            Id = replacementDocument.Id, SurveyId = saved.State.SurveyId, Number = 2,
            InputHash = replacementDocument.InputHash, SourceJson = saved.Revision.SourceJson,
            DocumentJson = JsonSerializer.Serialize(replacementDocument), CreatedUtc = DateTime.UtcNow
        };
        fixture.Database.SoilReportRevisions.Add(replacement);
        saved.State.CurrentRevisionId = replacement.Id; saved.State.RevisionNumber = 2; saved.State.Version++;
        await fixture.Database.SaveChangesAsync();

        var next = Assert.Single((await store.LoadAsync(CancellationToken.None)).Cases);
        Assert.NotEqual(old.CaseId, next.CaseId);
        Assert.Equal(replacement.Id, next.Report!.RevisionId);
        Assert.Equal(new[] { "Dolomite" }, next.Products);
        Assert.Contains(next.Report.Actions, action => action.Text.Contains("Replacement reviewed advice", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Final_saved_products_and_key_actions_preserve_human_edits_and_action_origin()
    {
        await using var fixture = await ApprovedLibrary.Create();
        await fixture.AddReport(edit: (_, document) =>
        {
            document.Blocks[0].Recommendations = [new() { Product = "Dolomite", Rate = 1500, CalculatedRate = 2000,
                Overridden = true, Reason = "Final agronomist rate" }, new() { Product = "Lime", Rate = 0, CalculatedRate = 1000 }];
            document.Actions[1] = new() { Title = "Dolomite", Text = "The agronomist's final corrected advice.", AiSource = new()
                { OriginalTitle = "Lime", OriginalText = "Original unreviewed model wording." } };
            document.Actions.Add(new() { Title = "Reviewed AI", Text = "Reviewed wording retained.",
                AiSource = new() { OriginalTitle = "Reviewed AI", OriginalText = "Reviewed wording retained." } });
        });

        var example = Assert.Single((await fixture.Store().LoadAsync(CancellationToken.None)).Cases);
        Assert.Equal(new[] { "Dolomite" }, example.Products);
        Assert.Contains(example.Report!.Actions, action => action.Text == "The agronomist's final corrected advice." && action.Origin == "ai-edited");
        Assert.Contains(example.Report.Actions, action => action.Title == "Summary" && action.Origin == "manual");
        Assert.Contains(example.Report.Actions, action => action.Title == "Reviewed AI" && action.Origin == "ai-reviewed");
        Assert.DoesNotContain(example.Report.Actions, action => action.Text.Contains("Original unreviewed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Included_soil_blocks_keep_the_final_no_product_decision_as_well_as_positive_recommendations()
    {
        await using var fixture = await ApprovedLibrary.Create();
        await fixture.AddReport(edit: (source, document) =>
        {
            // The immutable raw lab crop is not authoritative after the survey crop was corrected.
            source.Samples[0].LabCrop = "SUGAR";
            AddBlock(source, document, 101, "Excluded", "Grapes", excluded: true);
            AddBlock(source, document, 102, "No recommendation", "Avocado");
            document.Blocks.Last().Recommendations[0].Rate = 0;
            AddBlock(source, document, 103, "Other included", "Citrus");
        });

        var cases = (await fixture.Store().LoadAsync(CancellationToken.None)).Cases;
        Assert.Equal(3, cases.Count);
        Assert.Equal(new[] { 100, 102, 103 }, cases.Select(item => item.LabSoilId).Order());
        Assert.Empty(cases.Single(item => item.LabSoilId == 102).Products);
        Assert.Equal("Banana", cases.Single(item => item.LabSoilId == 100).Crop);
        Assert.Equal("Citrus", cases.Single(item => item.LabSoilId == 103).Crop);
        Assert.All(cases, item => Assert.Equal(new[] { "Summary", "Lime" }, item.Report!.Actions.Select(action => action.Title)));
    }

    [Fact]
    public async Task Tissue_only_approved_reports_do_not_enter_the_soil_reference_library()
    {
        await using var fixture = await ApprovedLibrary.Create();
        await fixture.AddReport(edit: (_, document) => document.Options.IncludeSoil = false);
        Assert.Empty((await fixture.Store().LoadAsync(CancellationToken.None)).Cases);
    }

    [Theory]
    [InlineData("missing-raw-sample")]
    [InlineData("duplicate-raw-sample")]
    [InlineData("invalid-lab-id")]
    [InlineData("empty-crop")]
    [InlineData("duplicate-report-sample")]
    public async Task Ambiguous_or_incomplete_sample_bindings_are_not_reference_cases(string problem)
    {
        await using var fixture = await ApprovedLibrary.Create();
        await fixture.AddReport(edit: (source, document) =>
        {
            switch (problem)
            {
                case "missing-raw-sample": source.Samples.Clear(); break;
                case "duplicate-raw-sample": source.Samples.Add(Clone(source.Samples[0])); break;
                case "invalid-lab-id": document.Blocks[0].LabSoilId = 0; break;
                case "empty-crop": document.Blocks[0].Crop = " "; break;
                case "duplicate-report-sample": document.Blocks.Add(Clone(document.Blocks[0])); break;
            }
        });
        Assert.Empty((await fixture.Store().LoadAsync(CancellationToken.None)).Cases);
    }

    [Theory]
    [InlineData("document-id")]
    [InlineData("document-survey")]
    [InlineData("source-survey")]
    [InlineData("input-hash")]
    [InlineData("revision-number")]
    [InlineData("survey-date")]
    public async Task Mismatched_revision_snapshots_are_not_used(string problem)
    {
        await using var fixture = await ApprovedLibrary.Create();
        var saved = await fixture.AddReport();
        switch (problem)
        {
            case "document-id": saved.Document.Id = Guid.NewGuid(); break;
            case "document-survey": saved.Document.SurveyId++; break;
            case "source-survey": saved.Source.Survey.SurveyId++; break;
            case "input-hash": saved.Document.InputHash = "different-inputs"; break;
            case "revision-number": saved.Document.Revision++; break;
            case "survey-date": saved.Document.SurveyDate = saved.Document.SurveyDate.AddDays(1); break;
        }
        saved.Revision.DocumentJson = JsonSerializer.Serialize(saved.Document);
        saved.Revision.SourceJson = JsonSerializer.Serialize(saved.Source);
        await fixture.Database.SaveChangesAsync();

        Assert.Empty((await fixture.Store().LoadAsync(CancellationToken.None)).Cases);
    }

    [Theory]
    [InlineData("document")]
    [InlineData("source")]
    [InlineData("null-document")]
    [InlineData("null-source")]
    public async Task A_malformed_approved_revision_does_not_hide_other_valid_reports(string problem)
    {
        await using var fixture = await ApprovedLibrary.Create();
        await fixture.AddReport(surveyId: 10);
        var invalid = await fixture.AddReport(surveyId: 11, labId: 101);
        if (problem is "document" or "null-document") invalid.Revision.DocumentJson = problem == "document" ? "{not JSON" : "null";
        else invalid.Revision.SourceJson = problem == "source" ? "{not JSON" : "null";
        await fixture.Database.SaveChangesAsync();

        Assert.Equal(10, Assert.Single((await fixture.Store().LoadAsync(CancellationToken.None)).Cases).Report!.SurveyId);
    }

    [Fact]
    public async Task Stable_immutable_projections_are_read_only_and_keep_exact_case_provenance()
    {
        await using var fixture = await ApprovedLibrary.Create();
        var saved = await fixture.AddReport();
        var sourceJson = saved.Revision.SourceJson; var documentJson = saved.Revision.DocumentJson;
        var beforeRevisions = await fixture.Database.SoilReportRevisions.CountAsync();
        var store = fixture.Store();

        var first = await store.LoadAsync(CancellationToken.None);
        var second = await store.LoadAsync(CancellationToken.None);

        Assert.Equal(first.SourceHash, second.SourceHash);
        Assert.Equal(first.Cases[0].CaseId, second.Cases[0].CaseId);
        Assert.Equal(first.Cases[0].Report!.RevisionHash, second.Cases[0].Report!.RevisionHash);
        Assert.Equal(sourceJson, saved.Revision.SourceJson); Assert.Equal(documentJson, saved.Revision.DocumentJson);
        Assert.Equal(beforeRevisions, await fixture.Database.SoilReportRevisions.CountAsync());
        Assert.False(fixture.Database.ChangeTracker.HasChanges());
    }

    [Fact]
    public async Task Caller_cancellation_is_not_converted_into_an_empty_successful_library()
    {
        await using var fixture = await ApprovedLibrary.Create();
        await fixture.AddReport();
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Store().LoadAsync(cancellation.Token));
    }

    [Fact]
    public void Chemistry_fingerprint_ignores_private_metadata_and_dictionary_casing_but_preserves_assay_identity()
    {
        var sample = SoilReportTests.Source().Samples[0]; sample.SampleType = "Topsoil";
        var original = SoilReportHistoricalChemistry.Fingerprint(sample);
        var same = Clone(sample);
        same.BlockName = "Another private block name"; same.SampleReference = "Another private reference";
        same.LabCrop = "An old laboratory crop label";
        same.Metadata["CustomerName"] = JsonSerializer.SerializeToElement("Private grower");
        same.Values = same.Values.ToDictionary(pair => pair.Key.ToLowerInvariant(), pair => pair.Value);
        same.SampleType = "  TOPSOIL  ";
        Assert.Equal(original, SoilReportHistoricalChemistry.Fingerprint(same));

        same.LabTestTypeId++;
        Assert.NotEqual(original, SoilReportHistoricalChemistry.Fingerprint(same));
    }

    [Fact]
    public void Chemistry_fingerprint_detects_changed_readings_dates_and_missing_versus_zero()
    {
        var sample = SoilReportTests.Source().Samples[0]; sample.SampleType = "Topsoil";
        sample.Values["BoronPpm"] = null;
        var original = SoilReportHistoricalChemistry.Fingerprint(sample);
        var zero = Clone(sample); zero.Values["BoronPpm"] = 0;
        Assert.NotEqual(original, SoilReportHistoricalChemistry.Fingerprint(zero));
        var changed = Clone(sample); changed.Values["CalciumMeq"] = 4.1;
        Assert.NotEqual(original, SoilReportHistoricalChemistry.Fingerprint(changed));
        var later = Clone(sample); later.SurveyDate = later.SurveyDate.AddDays(1);
        Assert.NotEqual(original, SoilReportHistoricalChemistry.Fingerprint(later));
    }

    private static void AddBlock(SoilReportSource source, SoilReportDocument document, int labId, string name,
        string crop, bool excluded = false)
    {
        var raw = Clone(source.Samples[0]); raw.LabSoilId = labId; raw.BlockId = labId; raw.BlockName = name;
        var block = Clone(document.Blocks[0]); block.LabSoilId = labId; block.BlockId = labId; block.Name = name;
        block.Crop = crop; block.Excluded = excluded;
        source.Samples.Add(raw); document.Blocks.Add(block);
    }

    private static T Clone<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value))!;

    // The integration tests reuse this synthetic library so eligibility and matching share one saved-report shape.
    internal sealed record SavedReport(SoilReportState State, SoilReportRevision Revision, SoilReportSource Source, SoilReportDocument Document);

    internal sealed class ApprovedLibrary : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly MemoryCache _cache = new(new MemoryCacheOptions());
        public ApplicationDbContext Database { get; }

        private ApprovedLibrary(SqliteConnection connection, ApplicationDbContext database) => (_connection, Database) = (connection, database);

        public static async Task<ApprovedLibrary> Create()
        {
            var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
            var database = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
            await database.Database.EnsureCreatedAsync();
            return new(connection, database);
        }

        public SoilReportApprovedHistoricalCaseStore Store() => new(Database, _cache,
            NullLogger<SoilReportApprovedHistoricalCaseStore>.Instance);

        public async Task<SavedReport> AddReport(int surveyId = 10, int labId = 100, string status = "Approved",
            Action<SoilReportSource, SoilReportDocument>? edit = null)
        {
            var source = SoilReportTests.Source();
            source.Survey.SurveyId = surveyId;
            source.Samples[0].SampleSurveyId = surveyId; source.Samples[0].LabSoilId = labId;
            source.Samples[0].SampleType = "Topsoil"; source.Samples[0].LabCrop = "SUGAR";
            foreach (var sample in source.Survey.Samples) sample.SurveyId = surveyId;
            source.Products = [new() { SoilTestProductId = 1, ProductName = "Lime" }, new() { SoilTestProductId = 2, ProductName = "Dolomite" }];
            var document = new SoilReportDocument
            {
                Id = Guid.NewGuid(), Revision = 1, SurveyId = surveyId, InputHash = new string('a', 64), Status = "Ready for QA",
                SurveyDate = source.Survey.SurveyDate, PropertyName = "Private historical farm", Agronomist = "Private agronomist",
                Options = new() { IncludeSoil = true, IncludeTissue = false },
                Blocks = [new() { LabSoilId = labId, BlockId = 1, Name = "North", Crop = "Banana", SampleType = "Topsoil",
                    SampleDate = source.Samples[0].SurveyDate, Laboratory = "Test laboratory",
                    Recommendations = [new() { Product = "Lime", Rate = 1000, CalculatedRate = 1000 }] }],
                Actions = [new() { Title = "Summary", Text = "Overall, these soils have useful strengths." },
                    new() { Title = "Lime", Text = "Final reviewed advice supports improving calcium availability." }]
            };
            edit?.Invoke(source, document);
            var revision = new SoilReportRevision
            {
                Id = document.Id, SurveyId = surveyId, Number = 1, InputHash = document.InputHash,
                DocumentJson = JsonSerializer.Serialize(document), SourceJson = JsonSerializer.Serialize(source), CreatedUtc = DateTime.UtcNow,
                CreatedBy = "private@example.test"
            };
            var state = new SoilReportState { SurveyId = surveyId, Status = status, CurrentRevisionId = revision.Id,
                RevisionNumber = 1, Version = 1, TemplateId = 1 };
            Database.SoilReportStates.Add(state); Database.SoilReportRevisions.Add(revision);
            await Database.SaveChangesAsync();
            return new(state, revision, source, document);
        }

        public async ValueTask DisposeAsync()
        {
            _cache.Dispose(); await Database.DisposeAsync(); await _connection.DisposeAsync();
        }
    }
}
