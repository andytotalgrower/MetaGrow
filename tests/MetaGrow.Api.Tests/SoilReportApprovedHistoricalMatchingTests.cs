using System.Data.Common;
using System.Text.Json;
using ApiModels.MetaGrow;
using MetaGrow.Api.Models;
using MetaGrow.Api.Services.SoilReports;
using MetaGrow.Shared.Models;
using Microsoft.Extensions.Logging.Abstractions;

namespace MetaGrow.Api.Tests;

/// <summary>Library growth must preserve fallback, origin diversity, current chemistry and bounded model context.</summary>
public sealed class SoilReportApprovedHistoricalMatchingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Approved_references_remain_usable_when_the_seed_is_absent_or_unreadable(bool unreadable)
    {
        var fixture = new MatchingLibrary(); fixture.AddApproved(100);
        if (unreadable) fixture.Seed.Failure = new IOException("Private archive path");

        var history = await fixture.Lookup();

        Assert.Contains(history.References.Values, reference => reference.SourceKind == "metagrow-approved");
        Assert.Contains(history.Facts, fact => fact.Text.Contains("FINAL KEY ACTION WRITING EXAMPLE", StringComparison.Ordinal));
        Assert.DoesNotContain("Private", history.Note);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Seed_references_remain_usable_when_the_approved_source_is_unavailable(bool databaseFailure)
    {
        var fixture = new MatchingLibrary(); fixture.AddSeed(100);
        fixture.Approved.Failure = databaseFailure ? new SyntheticDatabaseFailure() : new InvalidOperationException("Private database details");

        var history = await fixture.Lookup();

        Assert.Equal("sqlite", Assert.Single(history.References).Value.SourceKind);
        Assert.DoesNotContain("Private", history.Note);
    }

    [Fact]
    public async Task Unrelated_approved_crops_do_not_displace_a_matching_seed_case()
    {
        var fixture = new MatchingLibrary(); fixture.AddSeed(100); fixture.AddApproved(101, crop: "Beans");

        var history = await fixture.Lookup();

        Assert.Equal("sqlite", Assert.Single(history.References).Value.SourceKind);
        Assert.Equal(new[] { 1, 100 }, fixture.Chemistry.LastIds.Order());
    }

    [Fact]
    public async Task The_same_sample_in_both_sources_is_one_precedent_with_approved_provenance()
    {
        var fixture = new MatchingLibrary(); fixture.AddSeed(100); var approved = fixture.AddApproved(100);

        var history = await fixture.Lookup();

        Assert.Single(history.References.Values, reference => reference.ActionOrigin.Length == 0);
        Assert.All(history.References.Values, reference =>
        {
            Assert.Equal("metagrow-approved", reference.SourceKind);
            Assert.Equal(approved.Report!.RevisionId, reference.ReportRevisionId);
            Assert.Equal(approved.Report.RevisionHash, reference.CorpusHash);
        });
    }

    [Fact]
    public async Task A_seed_duplicate_cannot_bypass_an_approved_samples_changed_chemistry_guard()
    {
        var fixture = new MatchingLibrary(); fixture.AddSeed(100); fixture.AddApproved(100);
        fixture.Chemistry.Samples[100].Values["CecMeq"] = 10.001;

        Assert.Empty((await fixture.Lookup()).Facts);
        Assert.Equal(1, fixture.Chemistry.Calls);
    }

    [Fact]
    public async Task A_final_decision_to_recommend_no_products_cannot_resurrect_a_legacy_product()
    {
        var fixture = new MatchingLibrary(); fixture.AddSeed(100);
        var reviewed = fixture.AddApproved(100);
        fixture.Approved.Cases[0] = reviewed with { Products = Array.Empty<string>() };
        // An approved, correctly linked no-product case is authoritative, but supplies no product precedent.
        Assert.Empty((await fixture.Lookup()).Facts);
        Assert.Equal(0, fixture.Chemistry.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Same_or_later_dated_approved_reports_are_not_candidates(bool sameDay)
    {
        var fixture = new MatchingLibrary(); fixture.AddApproved(100,
            date: sameDay ? fixture.Current.SurveyDate : fixture.Current.SurveyDate.AddDays(1));

        Assert.Empty((await fixture.Lookup()).Facts);
        Assert.Equal(0, fixture.Chemistry.Calls);
    }

    [Fact]
    public async Task A_large_approved_report_cannot_dominate_candidates_matches_or_duplicate_its_actions()
    {
        var fixture = new MatchingLibrary(); var revision = Guid.NewGuid();
        for (var index = 0; index < 30; index++) fixture.AddApproved(100 + index, revision: revision);

        var history = await fixture.Lookup();

        Assert.Equal(9, fixture.Chemistry.LastIds.Count); // Eight historical samples plus the current sample.
        Assert.Equal(2, history.References.Values.Count(reference => reference.ActionOrigin.Length == 0));
        var writing = history.Facts.Where(fact => fact.Text.Contains("FINAL KEY ACTION WRITING EXAMPLE", StringComparison.Ordinal)).ToArray();
        Assert.Equal(2, writing.Length);
        Assert.Single(writing, fact => fact.Text.Contains("Heading: Summary.", StringComparison.Ordinal));
        Assert.Single(writing, fact => fact.Text.Contains("Heading: Calcium action.", StringComparison.Ordinal));
        Assert.All(writing, fact => Assert.Contains("Scope: the whole historical report", fact.Text));
    }

    [Fact]
    public async Task Larger_libraries_keep_the_chemistry_request_bounded_and_distributed_across_reports()
    {
        var fixture = new MatchingLibrary();
        fixture.Current.Blocks = Enumerable.Range(1, 40).Select(id => CurrentBlock(id)).ToList();
        foreach (var block in fixture.Current.Blocks) fixture.Chemistry.Samples[block.LabSoilId] = Raw(block.LabSoilId, fixture.Current.SurveyDate);
        for (var report = 0; report < 12; report++)
        {
            var revision = Guid.NewGuid();
            for (var sample = 0; sample < 10; sample++) fixture.AddApproved(1000 + report * 10 + sample,
                surveyId: 100 + report, revision: revision);
        }

        var history = await fixture.Lookup();

        Assert.Equal(96, fixture.Chemistry.LastIds.Count);
        Assert.Equal(32, fixture.Chemistry.LastIds.Count(id => id < 1000));
        var candidates = fixture.Chemistry.LastIds.Where(id => id >= 1000)
            .Select(id => fixture.Approved.Cases.Single(item => item.LabSoilId == id));
        Assert.All(candidates.GroupBy(item => item.Report!.RevisionId), group => Assert.InRange(group.Count(), 1, 8));
        Assert.All(history.References.Values.Where(reference => reference.ActionOrigin.Length == 0)
            .GroupBy(reference => reference.ReportRevisionId), group => Assert.InRange(group.Count(), 1, 2));
    }

    [Fact]
    public async Task Many_saved_actions_produce_at_most_eight_complete_writing_examples()
    {
        var fixture = new MatchingLibrary();
        var actions = Enumerable.Range(0, 50).Select(index => new SoilReportHistoricalKeyAction(
            index == 0 ? "Summary" : "Historical action " + index, "Complete final wording with its application qualification.", "manual")).ToArray();
        fixture.AddApproved(100, actions: actions);

        var history = await fixture.Lookup();

        var writing = history.Facts.Where(fact => fact.Text.Contains("FINAL KEY ACTION WRITING EXAMPLE", StringComparison.Ordinal)).ToArray();
        Assert.Equal(8, writing.Length);
        Assert.All(writing, fact => Assert.Contains("Complete final wording with its application qualification.", fact.Text));
        Assert.True(JsonSerializer.Serialize(history.Facts).Length <= 24_000);
    }

    [Fact]
    public async Task Large_saved_actions_are_kept_whole_or_omitted_to_bound_historical_context()
    {
        var fixture = new MatchingLibrary();
        var advice = new string('a', 4900) + " Preserve this final application qualification.";
        fixture.AddApproved(100, actions: Enumerable.Range(0, 50).Select(index =>
            new SoilReportHistoricalKeyAction(index == 0 ? "Summary" : "Action " + index, advice, "manual")).ToArray());

        var history = await fixture.Lookup();

        var writing = history.Facts.Where(fact => fact.Text.Contains("FINAL KEY ACTION WRITING EXAMPLE", StringComparison.Ordinal)).ToArray();
        Assert.InRange(writing.Length, 1, 8);
        Assert.All(writing, fact => Assert.Contains(advice, fact.Text));
        Assert.True(JsonSerializer.Serialize(history.Facts).Length <= 24_000);
    }

    [Fact]
    public async Task Unrelated_approved_library_changes_do_not_change_selected_reference_evidence()
    {
        var fixture = new MatchingLibrary(); fixture.AddApproved(100);
        var initial = await fixture.Lookup();
        fixture.Approved.SourceHash = "A changed whole-library digest";
        fixture.AddApproved(101, crop: "Beans");

        var later = await fixture.Lookup();

        Assert.Equal(initial.Hash, later.Hash);
        Assert.Equal(initial.References.Values.Select(reference => reference.CorpusHash),
            later.References.Values.Select(reference => reference.CorpusHash));
    }

    private static SoilReportBlock CurrentBlock(int id) => new()
    {
        LabSoilId = id, BlockId = id, Name = "Current block " + id, Crop = "Banana",
        Recommendations = [new() { Product = "Lime", Rate = 2000 }]
    };

    private static SoilReportLabSample Raw(int labId, DateTime date) => new()
    {
        LabSoilId = labId, LabId = 10, LabTestTypeId = 20, SampleType = "Topsoil", SurveyDate = date,
        Values = new() { ["PhCaCl2"] = 5.5, ["OrganicCarbonPc"] = 2, ["CecMeq"] = 10 }
    };

    private sealed class MatchingLibrary
    {
        public SoilReportDocument Current { get; } = new()
        { Id = Guid.NewGuid(), SurveyId = 20, SurveyDate = new DateTime(2026, 1, 10), Blocks = [CurrentBlock(1)] };
        public SeedSource Seed { get; } = new();
        public ApprovedSource Approved { get; } = new();
        public RawChemistry Chemistry { get; } = new();

        public MatchingLibrary() => Chemistry.Samples[1] = Raw(1, Current.SurveyDate);

        public void AddSeed(int labId)
        {
            Chemistry.Samples[labId] = Raw(labId, new DateTime(2024, 1, 10));
            Seed.Cases.Add(new("seed-" + labId, labId, "Banana", ["Lime"]));
        }

        public SoilReportHistoricalCase AddApproved(int labId, string crop = "Banana", int surveyId = 10,
            Guid? revision = null, DateTime? date = null, IReadOnlyList<SoilReportHistoricalKeyAction>? actions = null)
        {
            var when = date ?? new DateTime(2024, 1, 10);
            var raw = Raw(labId, when); Chemistry.Samples[labId] = raw;
            var reportId = revision ?? Guid.NewGuid();
            var example = new SoilReportHistoricalCase("approved-" + labId, labId, crop, ["Lime"])
            {
                Report = new(surveyId, reportId, when, "revision-content-" + reportId, actions ?? [
                    new("Summary", "Overall, these soils have a useful foundation.", "manual"),
                    new("Calcium action", "Final calcium wording with its qualification.", "ai-edited")]),
                ExpectedChemistryHash = SoilReportHistoricalChemistry.Fingerprint(raw)
            };
            Approved.Cases.Add(example); return example;
        }

        public Task<SoilReportHistoricalContext> Lookup() => new SoilReportHistoricalRecommendations(Seed, Chemistry,
            NullLogger<SoilReportHistoricalRecommendations>.Instance, Approved).LookupAsync(Current, "staff-token", CancellationToken.None);
    }

    private sealed class SeedSource : ISoilReportHistoricalCaseStore
    {
        public List<SoilReportHistoricalCase> Cases { get; } = [];
        public Exception? Failure { get; set; }
        public Task<SoilReportHistoricalCaseSnapshot> LoadAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Failure is not null) throw Failure;
            return Task.FromResult(new SoilReportHistoricalCaseSnapshot("seed-corpus", Cases.ToArray()));
        }
    }

    private sealed class ApprovedSource : ISoilReportApprovedHistoricalCaseStore
    {
        public List<SoilReportHistoricalCase> Cases { get; } = [];
        public Exception? Failure { get; set; }
        public string SourceHash { get; set; } = "approved-corpus";
        public Task<SoilReportHistoricalCaseSnapshot> LoadAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Failure is not null) throw Failure;
            return Task.FromResult(new SoilReportHistoricalCaseSnapshot(SourceHash, Cases.ToArray()));
        }
    }

    private sealed class RawChemistry : ISoilReportHistoricalChemistrySource
    {
        public Dictionary<int, SoilReportLabSample> Samples { get; } = [];
        public IReadOnlyCollection<int> LastIds { get; private set; } = [];
        public int Calls { get; private set; }
        public Task<IReadOnlyList<SoilReportLabSample>> GetAsync(IReadOnlyCollection<int> labSoilIds,
            string accessToken, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested(); Calls++; LastIds = labSoilIds.ToArray();
            return Task.FromResult<IReadOnlyList<SoilReportLabSample>>(labSoilIds.Where(Samples.ContainsKey).Select(id => Samples[id]).ToArray());
        }
    }

    private sealed class SyntheticDatabaseFailure : DbException { }
}
