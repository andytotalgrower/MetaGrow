using System.Text.Json;
using MetaGrow.Api.Models;
using MetaGrow.Api.Services.SoilReports;
using MetaGrow.Shared.Models;
using Microsoft.AspNetCore.DataProtection;

namespace MetaGrow.Api.Tests;

/// <summary>History can inform wording without authorising new numbers or weakening signed Save validation.</summary>
public sealed class SoilReportAiHistoryTests
{
    [Fact]
    public void History_is_separately_pinned_and_only_cited_references_are_saved()
    {
        var document = Document();
        var context = SoilReportAiContextBuilder.Build(document, History());
        Assert.Equal(SoilReportAiContextBuilder.Build(document).Hash, context.Hash);
        Assert.Equal("historical-hash", context.HistoricalHash);
        var batch = SoilReportAiActions.Parse(Output("Use the reviewed recommendation.", ["F1", "H1"]), "model", document, 3, context);
        Assert.Single(batch.Actions[0].AiSource!.HistoricalReferences);
        Assert.Equal("opaque-case", batch.Actions[0].AiSource!.HistoricalReferences[0].CaseId);
        Assert.Equal("historical-hash", batch.Actions[0].AiSource!.HistoricalContextHash);
        Assert.Contains("Historical examples:", batch.Actions[0].AiSource!.Evidence.Last());
        var uncited = SoilReportAiActions.Parse(Output("Use the reviewed recommendation.", ["F1"]), "model", document, 3, context);
        Assert.Empty(uncited.Actions[0].AiSource!.HistoricalReferences);
    }

    [Theory]
    [InlineData("Use the reviewed recommendation.", "H1")]
    [InlineData("Use 999 kg/ha.", "F1,H1")]
    public void History_cannot_replace_current_evidence_or_authorise_historical_numbers(string text, string ids)
    {
        var document = Document();
        var context = SoilReportAiContextBuilder.Build(document, History());
        Assert.Throws<InvalidOperationException>(() => SoilReportAiActions.Parse(Output(text, ids.Split(',')), "model", document, 3, context));
    }

    [Fact]
    public void Signed_history_metadata_survives_save_and_cannot_be_forged_by_the_client()
    {
        var document = Document();
        var context = SoilReportAiContextBuilder.Build(document, History());
        var batch = SoilReportAiActions.Parse(Output("Use the reviewed recommendation.", ["F1", "H1"]), "model", document, 3, context);
        var receipts = new SoilReportAiReceipts(new EphemeralDataProtectionProvider());
        var token = receipts.Issue(batch, document.SurveyId, "owner");
        var reviewed = Clone(document); reviewed.Actions = Clone(batch.Actions);
        reviewed.Actions[0].Text = "Agronomist edited the wording.";
        reviewed.Actions[0].AiSource!.HistoricalReferences[0].CorpusHash = "forged";
        reviewed.Actions[0].AiSource!.HistoricalContextHash = "forged";
        var edit = new SoilReportEdit { ExpectedRevisionId = document.Id, ExpectedVersion = 3, AiSuggestionReceipts = [token] };
        receipts.ValidateReview(document, reviewed, edit, "owner");
        Assert.Equal("corpus-hash", reviewed.Actions[0].AiSource!.HistoricalReferences[0].CorpusHash);
        Assert.Equal("historical-hash", reviewed.Actions[0].AiSource!.HistoricalContextHash);
        Assert.Equal("Agronomist edited the wording.", reviewed.Actions[0].Text);
        // Once persisted, retained provenance remains editable without reloading SQLite or fetching TgsApi.
        var saved = Clone(reviewed); var later = Clone(saved); later.Actions[0].Text = "Later review.";
        receipts.ValidateReview(saved, later, new(), "other");
        Assert.Equal("corpus-hash", later.Actions[0].AiSource!.HistoricalReferences[0].CorpusHash);
        reviewed.Blocks[0].Recommendations[0].Rate++;
        Assert.Throws<ArgumentException>(() => receipts.ValidateReview(document, reviewed, edit, "owner"));
    }

    [Fact]
    public void Optional_history_is_omitted_if_it_would_exceed_the_existing_context_limit()
    {
        var document = Document(); var history = History();
        history.Facts[0] = history.Facts[0] with { Text = new string('a', 180_000) };
        var context = SoilReportAiContextBuilder.Build(document, history);
        Assert.DoesNotContain(context.Facts, fact => fact.Id.StartsWith('H'));
        Assert.Empty(context.HistoricalReferences); Assert.Empty(context.HistoricalHash);
        Assert.Contains("omitted", context.HistoricalNote);
        Assert.Equal(SoilReportAiContextBuilder.Build(document).Hash, context.Hash);
    }

    [Theory]
    [InlineData("[historical block]")]
    [InlineData("[historical identity]")]
    [InlineData("[historical value]")]
    public void Historical_redaction_markers_cannot_become_grower_facing_advice(string marker)
    {
        var document = Document();
        Assert.Throws<InvalidOperationException>(() => SoilReportAiActions.Parse(
            Output($"Overall, improve {marker} using the reviewed recommendation.", ["F1", "H1"]),
            "model", document, 3, SoilReportAiContextBuilder.Build(document, History())));
    }

    [Fact]
    public void Historical_wording_is_not_assigned_to_a_current_block_with_the_same_name()
    {
        var document = Document(); document.Blocks[0].Name = "Lime";
        var history = History();
        history.Facts[0] = history.Facts[0] with { Text = "Lime was part of the whole historical report." };
        var context = SoilReportAiContextBuilder.Build(document, history);
        Assert.Equal("Lime was part of the whole historical report.", context.Facts.Single(fact => fact.Id == "H1").Text);
        Assert.DoesNotContain("[B1]", context.Facts.Single(fact => fact.Id == "H1").Text);
    }

    private static SoilReportDocument Document() => new()
    {
        Id = Guid.NewGuid(), SurveyId = 10, InputHash = "input-hash", Options = new() { IncludeSoil = true },
        Blocks = [new() { LabSoilId = 1, Name = "North", Crop = "Avocado",
            Recommendations = [new() { Product = "Lime", Rate = 2000 }] }]
    };

    private static SoilReportHistoricalContext History() => new()
    {
        Hash = "historical-hash", Note = "Used a comparable historical example.",
        // A synthetic old number deliberately proves historical content cannot authorise a prescription.
        Facts = [new("H1", SoilReportHistoricalRecommendations._factGroup, "Historical Lime example 999; not a current prescription.")],
        References = new() { ["H1"] = new() { CaseId = "opaque-case", CorpusHash = "corpus-hash", ChemistryHash = "chemistry-hash" } }
    };

    private static string Output(string text, string[] ids) => JsonSerializer.Serialize(new
    { summary = new { text, fact_ids = ids }, actions = Array.Empty<object>() });
    private static T Clone<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value))!;
}
