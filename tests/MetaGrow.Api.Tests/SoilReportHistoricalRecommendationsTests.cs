using System.Text.Json;
using ApiModels.MetaGrow;
using MetaGrow.Api.Models;
using MetaGrow.Api.Services.SoilReports;
using MetaGrow.Shared.Models;
using Microsoft.Extensions.Logging.Abstractions;

namespace MetaGrow.Api.Tests;

/// <summary>Exercise retrieval with in-memory sources only: no customer database, TgsApi or OpenAI requests.</summary>
public sealed class SoilReportHistoricalRecommendationsTests
{
    [Fact]
    public async Task Comparable_earlier_chemistry_matches_current_crop_and_product_with_private_provenance()
    {
        var fixture = new LookupFixture();
        fixture.Cases.Snapshot = new("corpus-v1", [new("opaque-case", 100, "  avocado  ", ["  LIME "])]);
        // Old source labels and metadata must never leak into the model-facing fact text.
        fixture.Chemistry.Samples[1].BlockName = "Private historical block";
        fixture.Chemistry.Samples[1].SampleReference = "Private sample reference";
        fixture.Chemistry.Samples[1].Metadata["instructions"] = JsonSerializer.SerializeToElement("Private source prose; apply 999 t/ha");

        var context = await fixture.Lookup();

        var fact = Assert.Single(context.Facts);
        var reference = Assert.Single(context.References).Value;
        Assert.Equal(SoilReportHistoricalRecommendations._factGroup, fact.Block);
        Assert.Contains("Avocado", fact.Text);
        Assert.Contains("Lime", fact.Text);
        Assert.Contains("historical precedent only", fact.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Private", fact.Text);
        Assert.DoesNotContain("999", fact.Text);
        Assert.DoesNotContain("opaque-case", fact.Text);
        Assert.Equal("opaque-case", reference.CaseId);
        Assert.Equal("corpus-v1", reference.CorpusHash);
        Assert.Equal("Avocado", reference.Crop);
        Assert.Equal("Lime", reference.Product);
        Assert.Equal(new[] { "PhCaCl2", "OrganicCarbonPc", "CecMeq" }, reference.MatchedMeasures);
        Assert.NotEmpty(reference.ChemistryHash);
        Assert.NotEmpty(context.Hash);
        Assert.NotEqual(default, reference.RetrievedUtc);
        Assert.Equal("delegated-test-token", fixture.Chemistry.AccessToken);
        Assert.Equal(new[] { 1, 100 }, fixture.Chemistry.RequestedIds.Order());
    }

    [Fact]
    public async Task Different_crops_products_and_nonpositive_recommendations_do_not_seed_retrieval()
    {
        var fixture = new LookupFixture();
        fixture.Document.Blocks[0].Recommendations.Add(new() { Product = "Gypsum", Rate = 0 });
        fixture.Cases.Snapshot = new("source", [
            new("different-crop", 100, "Sugar", ["Lime"]),
            new("different-product", 101, "Avocado", ["Dolomite"]),
            new("zero-rate", 102, "Avocado", ["Gypsum"])]);

        Assert.Empty((await fixture.Lookup()).Facts);
        Assert.Equal(0, fixture.Chemistry.Calls);
    }

    [Fact]
    public async Task Current_sample_ids_are_not_precedents_and_excluded_blocks_cannot_seed_a_match()
    {
        var fixture = new LookupFixture();
        fixture.Document.Blocks.Add(new() { LabSoilId = 2, Crop = "Banana", Excluded = true,
            Recommendations = [new() { Product = "Boron", Rate = 1 }] });
        fixture.Cases.Snapshot = new("source", [
            new("current", 1, "Avocado", ["Lime"]),
            new("excluded-current", 2, "Avocado", ["Lime"]),
            new("excluded-crop", 103, "Banana", ["Boron"]),
            new("valid", 100, "Avocado", ["Lime"])]);

        Assert.Single((await fixture.Lookup()).Facts);
        Assert.Equal(new[] { 1, 100 }, fixture.Chemistry.RequestedIds.Order());
    }

    [Fact]
    public async Task Tissue_only_reports_and_empty_corpora_do_not_fetch_raw_chemistry()
    {
        var fixture = new LookupFixture();
        fixture.Document.Options.IncludeSoil = false;
        Assert.Empty((await fixture.Lookup()).Facts);
        Assert.Equal(0, fixture.Cases.Calls);
        fixture.Document.Options.IncludeSoil = true;
        fixture.Cases.Snapshot = new("empty", []);
        Assert.Empty((await fixture.Lookup()).Facts);
        Assert.Equal(0, fixture.Chemistry.Calls);
    }

    [Fact]
    public async Task Retrieval_bounds_requests_and_returns_at_most_two_precedents_per_product()
    {
        var fixture = new LookupFixture();
        fixture.Document.Blocks = Enumerable.Range(1, 40).Select(id => Block(id)).ToList();
        fixture.Cases.Snapshot = new("source", Enumerable.Range(100, 90)
            .Select(id => new SoilReportHistoricalCase("case-" + id, id, "Avocado", ["Lime"])).ToArray());
        fixture.Chemistry.Samples = Enumerable.Range(1, 40).Select(id => Sample(id, false))
            .Concat(Enumerable.Range(100, 90).Select(id => Sample(id, true))).ToList();
        fixture.Chemistry.ReturnRequestedOnly = true;

        var context = await fixture.Lookup();

        Assert.Equal(96, fixture.Chemistry.RequestedIds.Count);
        Assert.Equal(32, fixture.Chemistry.RequestedIds.Count(id => id < 100));
        Assert.Equal(64, fixture.Chemistry.RequestedIds.Count(id => id >= 100));
        Assert.Equal(2, context.Facts.Count);
        Assert.Equal(2, context.References.Values.Select(item => item.CaseId).Distinct().Count());
    }

    [Fact]
    public async Task At_most_five_product_precedents_are_forwarded_to_the_model()
    {
        var fixture = new LookupFixture();
        var products = Enumerable.Range(1, 8).Select(index => "Current product " + index).ToArray();
        fixture.Document.Blocks[0].Recommendations = products.Select(product => new SoilReportRecommendation
            { Product = product, Rate = 1 }).ToList();
        fixture.Cases.Snapshot = new("source", [new("case", 100, "Avocado", products)]);

        var context = await fixture.Lookup();

        Assert.Equal(5, context.Facts.Count);
        Assert.Equal(5, context.References.Count);
    }

    [Theory]
    [InlineData("different-lab")]
    [InlineData("different-test")]
    [InlineData("different-sample-type")]
    [InlineData("same-day")]
    [InlineData("future-date")]
    [InlineData("missing-date")]
    [InlineData("missing-lab")]
    [InlineData("missing-test")]
    [InlineData("blank-sample-type")]
    [InlineData("import-warning")]
    [InlineData("no-current-chemistry")]
    public async Task Incompatible_or_unverifiable_samples_are_not_presented_as_examples(string reason)
    {
        var fixture = new LookupFixture();
        var historical = fixture.Chemistry.Samples[1];
        switch (reason)
        {
            case "different-lab": historical.LabId++; break;
            case "different-test": historical.LabTestTypeId++; break;
            case "different-sample-type": historical.SampleType = "Subsoil"; break;
            case "same-day": historical.SurveyDate = fixture.Chemistry.Samples[0].SurveyDate.AddHours(1); break;
            case "future-date": historical.SurveyDate = fixture.Chemistry.Samples[0].SurveyDate.AddDays(1); break;
            case "missing-date": historical.SurveyDate = default; break;
            case "missing-lab": historical.LabId = 0; break;
            case "missing-test": historical.LabTestTypeId = 0; break;
            case "blank-sample-type": historical.SampleType = ""; fixture.Chemistry.Samples[0].SampleType = ""; break;
            case "import-warning": historical.ImportWarning = "Source cannot be interpreted reliably"; break;
            case "no-current-chemistry": fixture.Chemistry.Samples.RemoveAt(0); break;
        }

        Assert.Empty((await fixture.Lookup()).Facts);
    }

    [Fact]
    public async Task Missing_values_do_not_count_as_zero_but_explicit_laboratory_zero_does()
    {
        var fixture = new LookupFixture();
        fixture.Chemistry.Samples[0].Values["CecMeq"] = null;
        fixture.Chemistry.Samples[1].Values["CecMeq"] = 0;
        Assert.Empty((await fixture.Lookup()).Facts);

        fixture.Chemistry.Samples[0].Values["CecMeq"] = 0;
        var reference = Assert.Single((await fixture.Lookup()).References).Value;
        Assert.Contains("CecMeq", reference.MatchedMeasures);
    }

    [Theory]
    [InlineData("without-ph")]
    [InlineData("only-two-readings")]
    [InlineData("negative-reading")]
    [InlineData("nonfinite-reading")]
    [InlineData("different-ph-representation")]
    [InlineData("substantially-different")]
    [InlineData("invalid-ph")]
    public async Task Weak_or_noncomparable_chemistry_does_not_become_a_precedent(string reason)
    {
        var fixture = new LookupFixture();
        var historical = fixture.Chemistry.Samples[1];
        switch (reason)
        {
            case "without-ph": historical.Values.Remove("PhCaCl2"); break;
            case "only-two-readings": historical.Values.Remove("CecMeq"); break;
            case "negative-reading": historical.Values["CecMeq"] = -1; break;
            case "nonfinite-reading": historical.Values["CecMeq"] = double.NaN; break;
            case "different-ph-representation": historical.Values.Remove("PhCaCl2"); historical.Values["PhH2o"] = 5.5; break;
            case "substantially-different": historical.Values["PhCaCl2"] = 8; break;
            case "invalid-ph": historical.Values["PhCaCl2"] = 0; break;
        }

        Assert.Empty((await fixture.Lookup()).Facts);
    }

    [Fact]
    public async Task Alternate_representations_do_not_count_as_independent_measurement_families()
    {
        var fixture = new LookupFixture();
        foreach (var sample in fixture.Chemistry.Samples)
            sample.Values = new() { ["PhCaCl2"] = 5.5, ["PhH2o"] = 6.3, ["CalciumMeq"] = 10, ["CalciumPpm"] = 2004 };
        // Two pH methods and two calcium representations are still only two independent families.
        Assert.Empty((await fixture.Lookup()).Facts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Unexpected_or_duplicate_raw_sample_ids_fail_closed_without_breaking_report_suggestions(bool duplicate)
    {
        var fixture = new LookupFixture();
        fixture.Chemistry.Samples.Add(Sample(duplicate ? 100 : 999, true));

        var context = await fixture.Lookup();

        Assert.Empty(context.Facts);
        Assert.Contains("suggestions use the current report", context.Note);
    }

    [Theory]
    [InlineData("http")]
    [InlineData("io")]
    [InlineData("invalid")]
    [InlineData("argument")]
    [InlineData("json")]
    [InlineData("timeout")]
    public async Task Optional_source_failures_preserve_the_report_only_workflow(string failure)
    {
        var fixture = new LookupFixture();
        fixture.Chemistry.Failure = failure switch
        {
            "http" => new HttpRequestException("private upstream details"),
            "io" => new IOException("private file path"),
            "invalid" => new InvalidOperationException("private raw body"),
            "argument" => new ArgumentException("private raw body"),
            "json" => new JsonException("private raw body"),
            _ => new OperationCanceledException("optional source timed out")
        };

        var context = await fixture.Lookup();

        Assert.Empty(context.Facts);
        Assert.Empty(context.References);
        Assert.Contains("suggestions use the current report", context.Note);
        Assert.DoesNotContain("private", context.Note);
    }

    [Fact]
    public async Task A_case_store_failure_preserves_the_report_only_workflow()
    {
        var fixture = new LookupFixture();
        fixture.Cases.Failure = new IOException("private library path");

        Assert.Empty((await fixture.Lookup()).Facts);
        Assert.Equal(0, fixture.Chemistry.Calls);
    }

    [Fact]
    public async Task Caller_cancellation_is_propagated_to_optional_sources_and_not_silenced()
    {
        var fixture = new LookupFixture();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Lookup(cancellation.Token));
        Assert.Equal(0, fixture.Cases.Calls);

        using var active = new CancellationTokenSource();
        fixture.Chemistry.OnFetch = () => active.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Lookup(active.Token));
        Assert.Equal(active.Token, fixture.Chemistry.CancellationToken);
    }

    [Fact]
    public async Task Hashes_are_stable_for_unchanged_evidence_and_change_with_corpus_or_chemistry()
    {
        var fixture = new LookupFixture();
        var first = await fixture.Lookup();
        var repeated = await fixture.Lookup();
        Assert.Equal(first.Hash, repeated.Hash);
        Assert.Equal(first.References["H1"].ChemistryHash, repeated.References["H1"].ChemistryHash);

        fixture.Cases.Snapshot = fixture.Cases.Snapshot with { SourceHash = "new-corpus" };
        var newCorpus = await fixture.Lookup();
        Assert.NotEqual(first.Hash, newCorpus.Hash);
        Assert.Equal(first.References["H1"].ChemistryHash, newCorpus.References["H1"].ChemistryHash);

        fixture.Chemistry.Samples[1].Values["CecMeq"] = 10.1;
        var changedChemistry = await fixture.Lookup();
        Assert.NotEqual(newCorpus.Hash, changedChemistry.Hash);
        Assert.NotEqual(newCorpus.References["H1"].ChemistryHash, changedChemistry.References["H1"].ChemistryHash);
    }

    // Only the current report controls products/rates. Synthetic raw samples contain no historical advice.
    private static SoilReportBlock Block(int id) => new()
    {
        LabSoilId = id, Crop = "Avocado", Name = "Current block " + id,
        Recommendations = [new() { Product = "Lime", Rate = 2, CalculatedRate = 2 }]
    };

    private static SoilReportLabSample Sample(int id, bool historical) => new()
    {
        LabSoilId = id, LabId = 10, LabTestTypeId = 20, SampleType = "Topsoil",
        SurveyDate = new DateTime(historical ? 2024 : 2026, 1, 10),
        Values = new() { ["PhCaCl2"] = 5.5, ["OrganicCarbonPc"] = 2, ["CecMeq"] = 10 }
    };

    private sealed class LookupFixture
    {
        public SoilReportDocument Document { get; } = new() { Blocks = [Block(1)] };
        public FakeCaseStore Cases { get; } = new();
        public FakeChemistrySource Chemistry { get; } = new();

        public Task<SoilReportHistoricalContext> Lookup(CancellationToken cancellationToken = default) =>
            new SoilReportHistoricalRecommendations(Cases, Chemistry, NullLogger<SoilReportHistoricalRecommendations>.Instance, new EmptyApprovedStore())
                .LookupAsync(Document, "delegated-test-token", cancellationToken);
    }

    private sealed class EmptyApprovedStore : ISoilReportApprovedHistoricalCaseStore
    {
        public Task<SoilReportHistoricalCaseSnapshot> LoadAsync(CancellationToken cancellationToken) => Task.FromResult(new SoilReportHistoricalCaseSnapshot("", []));
    }

    private sealed class FakeCaseStore : ISoilReportHistoricalCaseStore
    {
        public SoilReportHistoricalCaseSnapshot Snapshot { get; set; } = new("source", [new("case", 100, "Avocado", ["Lime"])]);
        public Exception? Failure { get; set; }
        public int Calls { get; private set; }

        public Task<SoilReportHistoricalCaseSnapshot> LoadAsync(CancellationToken cancellationToken)
        {
            Calls++;
            cancellationToken.ThrowIfCancellationRequested();
            if (Failure is not null) throw Failure;
            return Task.FromResult(Snapshot);
        }
    }

    private sealed class FakeChemistrySource : ISoilReportHistoricalChemistrySource
    {
        public List<SoilReportLabSample> Samples { get; set; } = [Sample(1, false), Sample(100, true)];
        public Exception? Failure { get; set; }
        public Action? OnFetch { get; set; }
        public bool ReturnRequestedOnly { get; set; }
        public int Calls { get; private set; }
        public string AccessToken { get; private set; } = "";
        public CancellationToken CancellationToken { get; private set; }
        public IReadOnlyCollection<int> RequestedIds { get; private set; } = [];

        public Task<IReadOnlyList<SoilReportLabSample>> GetAsync(IReadOnlyCollection<int> labSoilIds,
            string accessToken, CancellationToken cancellationToken)
        {
            Calls++;
            RequestedIds = labSoilIds.ToArray();
            AccessToken = accessToken;
            CancellationToken = cancellationToken;
            OnFetch?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();
            if (Failure is not null) throw Failure;
            return Task.FromResult<IReadOnlyList<SoilReportLabSample>>(ReturnRequestedOnly
                ? Samples.Where(sample => labSoilIds.Contains(sample.LabSoilId)).ToArray() : Samples);
        }
    }
}
