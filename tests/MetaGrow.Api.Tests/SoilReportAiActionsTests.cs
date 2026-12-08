using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using ApiModels.MetaGrow;
using MetaGrow.Api.Controllers;
using MetaGrow.Api.Data;
using MetaGrow.Api.Services;
using MetaGrow.Api.Services.SoilReports;
using MetaGrow.Shared.Models;
using Metagen.Shared.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace MetaGrow.Api.Tests;

public sealed class SoilReportAiActionsTests
{
    [Fact]
    public void Approved_benefits_are_separate_evidence_only_for_confirmed_included_deficiencies()
    {
        var document = Document();
        document.Measures.AddRange([new() { Key = "Potassium", Label = "Potassium ppm" }, new() { Key = "Boron", Label = "Boron ppm" }]);
        document.Blocks[0].Values["Potassium"] = new() { Value = 5, Minimum = 10, Maximum = 20 };
        document.Blocks[0].Values["Boron"] = new() { Value = 1, Minimum = 2, Maximum = 3 };
        var context = SoilReportAiContextBuilder.Build(document);
        Assert.Equal(new[] { "G-K", "G-B" }, context.Facts.Where(fact => fact.Block == SoilReportAiAgronomistGuidance._factGroup).Select(fact => fact.Id));
        document.Blocks[0].Values["Potassium"].BelowTargetIsGood = true;
        document.Blocks[0].Values["Boron"].Value = null;
        Assert.DoesNotContain(SoilReportAiContextBuilder.Build(document).Facts, fact => fact.Block == SoilReportAiAgronomistGuidance._factGroup);
        document.Blocks.Add(new() { LabSoilId = 2, Name = "Excluded", Excluded = true,
            Values = new() { ["Boron"] = new() { Value = 1, Minimum = 2, Maximum = 3 } } });
        Assert.DoesNotContain(SoilReportAiContextBuilder.Build(document).Facts, fact => fact.Id == "G-B");
    }

    [Theory]
    [InlineData("Overall, these soils have a useful foundation.", "Sulphur is low. Follow the reviewed recommendation.", true)]
    [InlineData("Overall, these soils have a useful foundation. Targeted improvements are supported.", "Sulphur is low.", false)]
    [InlineData("Overall, targeted improvements are supported.", "Sulphur is low. Check the report. Follow its notes. Use its recommendation.", false)]
    public void Fresh_suggestions_enforce_one_summary_sentence_and_at_most_three_detail_sentences(string summary, string text, bool valid)
    {
        var document = Document();
        var json = JsonSerializer.Serialize(new { summary = new { text = summary, fact_ids = new[] { "F1" } },
            actions = new[] { new { title = "Sulphur", text, fact_ids = new[] { "F1" } } } });
        if (!valid) Assert.Throws<InvalidOperationException>(() => SoilReportAiActions.Parse(json, "model", document, 3, SoilReportAiContextBuilder.Build(document)));
        else Assert.Equal("soil-key-actions-v6", SoilReportAiActions.Parse(json, "model", document, 3, SoilReportAiContextBuilder.Build(document)).PromptVersion);
    }

    [Theory]
    [InlineData(2, true)]
    [InlineData(3, false)]
    public void Summary_metrics_are_only_allowed_with_at_most_two_detailed_items(int detailCount, bool valid)
    {
        var document = Document();
        var titles = new[] { "Sulphur", "Application notes", "Review" };
        var json = JsonSerializer.Serialize(new { summary = new { text = "Overall, the sulphur reading of 5 supports targeted improvement.", fact_ids = new[] { "F1" } },
            actions = titles.Take(detailCount).Select(title => new { title, text = "Follow the reviewed recommendation.", fact_ids = new[] { "F1" } }) });
        if (valid) Assert.Equal(detailCount + 1, SoilReportAiActions.Parse(json, "model", document, 3, SoilReportAiContextBuilder.Build(document)).Actions.Count);
        else Assert.Throws<InvalidOperationException>(() => SoilReportAiActions.Parse(json, "model", document, 3, SoilReportAiContextBuilder.Build(document)));
    }

    [Fact]
    public void Sentence_limits_do_not_mistake_a_reviewed_decimal_rate_for_a_sentence_boundary()
    {
        var document = Document(); document.Blocks[0].Recommendations[0].Rate = 2500;
        var context = SoilReportAiContextBuilder.Build(document);
        var rate = context.Facts.Single(fact => fact.Text.Contains("2.5 to 2.5 t/ha")).Id;
        var json = JsonSerializer.Serialize(new { summary = new { text = "Overall, targeted improvements are supported.", fact_ids = new[] { "F1" } },
            actions = new[] { new { title = "Sulphur", text = "Sulphur is low in [B1]. Preserve the report's application qualifications. Use its reviewed rate of 2.5 t/ha.", fact_ids = new[] { "F1", rate } } } });
        Assert.Equal(2, SoilReportAiActions.Parse(json, "model", document, 3, context).Actions.Count);
    }

    [Theory]
    [InlineData(5, 5, true)]
    [InlineData(6, 6, false)]
    [InlineData(1, 6, false)]
    [InlineData(0, 6, true)]
    public void Broad_actions_refer_to_the_recommendations_table_instead_of_listing_more_than_five_blocks(int named, int covered, bool valid)
    {
        var document = Document(); var first = document.Blocks[0];
        document.Blocks = Enumerable.Range(1, 6).Select(index => new SoilReportBlock { LabSoilId = index, Name = $"Block {index}",
            Crop = first.Crop, Values = Clone(first.Values), Recommendations = Clone(first.Recommendations) }).ToList();
        var context = SoilReportAiContextBuilder.Build(document);
        var ids = context.Facts.Where(fact => fact.Text.Contains("measured")).Take(covered).Select(fact => fact.Id).ToArray();
        var text = named == 0 ? "Sulphur is low in the affected blocks. See the product recommendations table."
            : $"Sulphur is low in {string.Join(", ", Enumerable.Range(1, named).Select(index => $"[B{index}]"))}. See the product recommendations table.";
        var json = JsonSerializer.Serialize(new { summary = new { text = "Overall, targeted improvements are supported.", fact_ids = new[] { "F1" } },
            actions = new[] { new { title = "Sulphur", text, fact_ids = ids } } });
        if (valid) Assert.Equal(2, SoilReportAiActions.Parse(json, "model", document, 3, context).Actions.Count);
        else Assert.Throws<InvalidOperationException>(() => SoilReportAiActions.Parse(json, "model", document, 3, context));
    }

    [Fact]
    public void General_benefit_guidance_must_be_paired_with_actual_report_evidence()
    {
        var document = Document(); document.Measures = [new() { Key = "Boron", Label = "Boron ppm" }];
        document.Blocks[0].Values = new() { ["Boron"] = new() { Value = 1, Minimum = 2, Maximum = 3 } };
        document.Blocks[0].Recommendations[0].Product = "Boron Elemental";
        var context = SoilReportAiContextBuilder.Build(document);
        string Output(string[] evidence) => JsonSerializer.Serialize(new { summary = new { text = "Overall, targeted improvements are supported.", fact_ids = new[] { "F1" } },
            actions = new[] { new { title = "Boron Elemental (B)", text = "Boron is low. Sufficient boron helps with calcium uptake. Use the reviewed Boron Elemental recommendation.", fact_ids = evidence } } });
        Assert.Throws<InvalidOperationException>(() => SoilReportAiActions.Parse(Output(["G-B"]), "model", document, 3, context));
        var batch = SoilReportAiActions.Parse(Output(["F1", "F2", "G-B"]), "model", document, 3, context);
        Assert.Contains(batch.Actions[1].AiSource!.Evidence, fact => fact.Contains("Agronomist-approved general benefit"));
        Assert.Equal(14, document.Blocks[0].Recommendations[0].Rate);
    }

    [Fact]
    public void Context_omits_identities_exclusions_and_theoretical_rates_but_preserves_inverse_null_and_zero()
    {
        var document = Document();
        document.Blocks.Add(new() { LabSoilId = 2, Name = "Excluded block", Excluded = true,
            Recommendations = [new() { Product = "Excluded product", Rate = 999 }] });
        document.Blocks[0].Requirements.Add(new() { Key = "Sulphur", Amount = 456789 });
        document.Blocks[0].Values["Sodium"] = new() { Value = 0, Minimum = 1, Maximum = 2, BelowTargetIsGood = true };
        document.Blocks[0].Values["Missing"] = new() { Value = null, Minimum = 1, Maximum = 2 };
        document.Measures.AddRange([new() { Key = "Sodium", Label = "Sodium %" }, new() { Key = "Missing", Label = "Missing ppm" }]);
        var context = SoilReportAiContextBuilder.Build(document);
        var sent = JsonSerializer.Serialize(context.Facts);
        foreach (var privateText in new[] { document.PropertyName, document.AgronomistEmail, document.AgronomistPhone,
            document.Blocks[0].SampleReference, "Excluded product", "Excluded block", "456789" }) Assert.DoesNotContain(privateText, sent);
        Assert.Contains("measured 0", sent); Assert.Contains("below target is good: True", sent);
        Assert.Contains("measured not reported", sent); Assert.Contains("severity unrated", sent);
        Assert.DoesNotContain(document.Blocks[0].Name, sent);
        Assert.Equal(document.Blocks[0].Name, context.BlockNames["[B1]"]);
    }

    [Fact]
    public void Context_uses_selected_material_and_actual_reviewed_rates_and_hashes_relevant_changes()
    {
        var document = Document(); document.Blocks[0].Recommendations[0].Rate = 7;
        document.Tissue.Measures = [new() { Key = "N", Label = "Tissue nitrogen %" }];
        document.Tissue.Samples = [new() { SoilLabIds = [1], SamplePart = "Leaf", Values = new() { ["N"] = new() { Value = 3 } } }];
        var first = SoilReportAiContextBuilder.Build(document);
        Assert.Contains(first.Facts, fact => fact.Text.Contains("7 kg/ha"));
        Assert.DoesNotContain(first.Facts, fact => fact.Text.Contains("14 kg/ha"));
        document.Actions.Add(new() { Title = "Manual", Text = "Retain" });
        Assert.Equal(first.Hash, SoilReportAiContextBuilder.Build(document).Hash);
        document.Options.IncludeSoil = false;
        var tissue = SoilReportAiContextBuilder.Build(document);
        Assert.NotEqual(first.Hash, tissue.Hash);
        Assert.All(tissue.Facts, fact => Assert.Contains("Tissue", fact.Text));
        Assert.DoesNotContain(tissue.Facts, fact => fact.Text.Contains("kg/ha"));
    }

    [Fact]
    public void Parse_resolves_block_aliases_and_retains_exact_supporting_evidence()
    {
        var document = Document(); var context = SoilReportAiContextBuilder.Build(document);
        var json = """{"summary":{"text":"The report identifies a clear opportunity for targeted improvement.","fact_ids":["F1"]},"actions":[{"title":"Sulphur","text":"[B1]: follow the reviewed Sulphur recommendation of 14 kg/ha.","fact_ids":["F2"]}]}""";
        var batch = SoilReportAiActions.Parse(json, "test-model", document, 3, context);
        Assert.Equal("Summary", batch.Actions[0].Title);
        var action = Assert.Single(batch.Actions, action => action.Title == "Sulphur");
        Assert.Contains("North", action.Text); Assert.DoesNotContain("[B1]", action.Text);
        Assert.Equal(document.InputHash, action.AiSource!.InputHash);
        Assert.Contains("14 kg/ha", Assert.Single(action.AiSource.Evidence));
        Assert.Equal(3, batch.Version); Assert.Equal(context.Hash, batch.ContextHash);
    }

    [Theory]
    [InlineData("F999", "[B1]: apply Sulphur at 14 kg/ha.")]
    [InlineData("F2", "[B1]: apply Sulphur at 999 kg/ha.")]
    [InlineData("F2", "[B99]: follow the existing recommendation.")]
    public void Parse_rejects_unknown_evidence_invented_numbers_and_unknown_blocks(string factId, string text)
    {
        var document = Document();
        var json = JsonSerializer.Serialize(new { summary = new { text = "A clear basis for improvement.", fact_ids = new[] { "F1" } }, actions = new[] { new { title = "Advice", text, fact_ids = new[] { factId } } } });
        Assert.Throws<InvalidOperationException>(() => SoilReportAiActions.Parse(json, "model", document, 3, SoilReportAiContextBuilder.Build(document)));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"actions\":[null]}")]
    [InlineData("not json")]
    public void Parse_fails_closed_for_unusable_output(string json)
    {
        var document = Document();
        Assert.Throws<InvalidOperationException>(() => SoilReportAiActions.Parse(json, "model", document, 3, SoilReportAiContextBuilder.Build(document)));
    }

    [Fact]
    public void Summary_is_required_and_reviewed_rate_ranges_include_explicit_tonne_equivalents()
    {
        var document = Document(); document.Blocks[0].Recommendations[0].Rate = 2500;
        var context = SoilReportAiContextBuilder.Build(document);
        Assert.Contains(context.Facts, fact => fact.Block == "Report" && fact.Text.Contains("2.5 to 2.5 t/ha"));
        Assert.Throws<InvalidOperationException>(() => SoilReportAiActions.Parse(
            """{"actions":[{"title":"Advice","text":"Follow the report.","fact_ids":["F1"]}]}""", "model", document, 3, context));
        var batch = SoilReportAiActions.Parse("""{"summary":{"text":"There is a clear basis for targeted improvements.","fact_ids":["F1"]},"actions":[]}""", "model", document, 3, context);
        Assert.Equal("Summary", Assert.Single(batch.Actions).Title);
    }

    [Fact]
    public async Task Empty_submitted_report_gets_an_unsaved_draft_and_saving_creates_a_new_audited_qa_revision()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        await using var database = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
        await database.Database.EnsureCreatedAsync();
        database.SoilReportDefinitions.AddRange(SoilReportDefinitionTests.SeedDefinitions());
        database.Users.Add(new() { Id = "owner", Email = "owner@example.test", EmailConfirmed = true }); await database.SaveChangesAsync();
        var api = DispatchProxy.Create<ITgsApiService, SoilReportTests.SoilInputs>();
        ((SoilReportTests.SoilInputs)(object)api).SourceData = SoilReportTests.Source();
        var receipts = new SoilReportAiReceipts(new EphemeralDataProtectionProvider());
        var service = new SoilReportService(database, api, new(database), NullLogger<SoilReportService>.Instance, receipts);
        var actor = new SoilReportActor("owner", "owner@example.test", false);
        await service.SaveSettings(new() { SurveyId = 10, TemplateId = 1 }, actor, "test");
        var workspace = await service.Open(10, actor, "test");
        var review = Edit(workspace.Document!, workspace.Settings.Version); review.Reason = "Reviewed the report";
        workspace = await service.Edit(10, review, actor);
        workspace = await service.Transition(10, new() { Action = "submit", PreviewConfirmed = true,
            ExpectedRevisionId = workspace.Document!.Id, ExpectedVersion = workspace.Settings.Version, Note = "Ready for peer QA" }, actor, "test");
        var submittedId = workspace.Document!.Id;
        var frozen = (await database.SoilReportRevisions.AsNoTracking().SingleAsync(item => item.Id == submittedId)).DocumentJson;
        var edit = Edit(workspace.Document, workspace.Settings.Version);
        var document = await service.PrepareAiDraft(10, edit, "test", CancellationToken.None);
        Assert.Equal("Awaiting QA", document.Status); Assert.Empty(document.Actions);
        Assert.Equal("Awaiting QA", (await database.SoilReportStates.SingleAsync()).Status);
        edit.Actions = [new() { Title = "Manual", Text = "Not an authenticated AI review" }]; edit.Reason = "Review";
        await Assert.ThrowsAsync<ArgumentException>(() => service.Edit(10, edit, actor));
        var batch = SoilReportAiActions.Parse("""{"summary":{"text":"A clear basis for targeted improvement.","fact_ids":["F1"]},"actions":[]}""",
            "model", document, edit.ExpectedVersion, SoilReportAiContextBuilder.Build(document));
        // Accept the opening Summary first. Only a signed sibling may continue into the next revision.
        var detail = Clone(batch.Actions[0]);
        detail.Title = "Sulphur";
        detail.AiSource!.SuggestionId = Guid.NewGuid();
        detail.AiSource.OriginalTitle = detail.Title;
        batch.Actions.Add(detail);
        var originalReceipt = receipts.Issue(batch, 10, actor.Id);
        edit.Actions = [batch.Actions[0]];
        edit.AiSuggestionReceipts = [originalReceipt];
        edit.RemainingAiSuggestionIds = [detail.AiSource.SuggestionId, Guid.NewGuid()];
        workspace = await service.Edit(10, edit, actor);
        Assert.Equal("Ready for QA", workspace.Document!.Status); Assert.NotEqual(submittedId, workspace.Document.Id);
        Assert.Equal("Summary", workspace.Document.Actions[0].Title);
        Assert.Equal(frozen, (await database.SoilReportRevisions.AsNoTracking().SingleAsync(item => item.Id == submittedId)).DocumentJson);
        Assert.Contains(await database.SoilReportAudits.ToListAsync(), audit => audit.Action == "return"
            && audit.PreviousStatus == "Awaiting QA" && audit.RevisionId == workspace.Document.Id);
        var remaining = Assert.IsType<SoilReportAiActionBatch>(workspace.RemainingKeyActionSuggestions);
        Assert.Equal(detail.AiSource.SuggestionId, Assert.Single(remaining.Actions).AiSource!.SuggestionId);
        var next = Edit(workspace.Document, workspace.Settings.Version);
        next.Reason = "Accepted the remaining suggestion.";
        next.Actions.Add(remaining.Actions.Single());
        next.AiSuggestionReceipts = [originalReceipt];
        await Assert.ThrowsAsync<ArgumentException>(() => service.Edit(10, next, actor));
        next.AiSuggestionReceipts = [remaining.Receipt];
        workspace = await service.Edit(10, next, actor);
        Assert.Null(workspace.RemainingKeyActionSuggestions);
        Assert.Equal(new[] { "Summary", "Sulphur" }, workspace.Document!.Actions.Select(action => action.Title));
        // Once actions exist on a submitted revision, normal workflow protection applies again.
        workspace = await service.Transition(10, new() { Action = "submit", PreviewConfirmed = true,
            ExpectedRevisionId = workspace.Document.Id, ExpectedVersion = workspace.Settings.Version, Note = "Resubmitted" }, actor, "test");
        await Assert.ThrowsAsync<ArgumentException>(() => service.PrepareAiDraft(10, Edit(workspace.Document!, workspace.Settings.Version), "test", CancellationToken.None));
    }

    [Theory]
    [InlineData("Editing")]
    [InlineData("Ready for QA")]
    [InlineData("Awaiting QA")]
    [InlineData("Approved")]
    public async Task Saved_action_changes_preserve_evidence_and_rates_and_require_the_current_unapproved_revision(string status)
    {
        await using var library = await SoilReportApprovedHistoricalCaseStoreTests.ApprovedLibrary.Create();
        var saved = await library.AddReport(status: status, edit: (_, doc) =>
            doc.Actions[1].AiSource = new() { SuggestionId = Guid.NewGuid(), OriginalText = "Original advice" });
        var api = DispatchProxy.Create<ITgsApiService, SoilReportTests.SoilInputs>();
        ((SoilReportTests.SoilInputs)(object)api).SourceData = saved.Source;
        var service = new SoilReportService(library.Database, api, new(library.Database), NullLogger<SoilReportService>.Instance);
        var actor = new SoilReportActor("staff", "staff@example.test", false);
        var change = new SoilReportActionChange(saved.Document.Id, saved.State.Version, 1, false, "Calcium", "Reviewed wording.");
        if (status == "Approved")
        {
            await Assert.ThrowsAsync<ArgumentException>(() => service.ChangeAction(10, change, actor));
            await Assert.ThrowsAsync<ArgumentException>(() => service.ChangeAction(10, change with { Delete = true }, actor));
            Assert.Equal(1, await library.Database.SoilReportRevisions.CountAsync());
            return;
        }
        await Assert.ThrowsAsync<ArgumentException>(() => service.ChangeAction(10, change with { ActionIndex = 0, Delete = true }, actor));
        var edited = await service.ChangeAction(10, change, actor);
        Assert.Equal("Ready for QA", edited.Document!.Status);
        Assert.Equal("Calcium", edited.Document.Actions[1].Title);
        Assert.Equal("Reviewed wording.", edited.Document.Actions[1].Text);
        Assert.Equal(JsonSerializer.Serialize(saved.Document.Actions[1].AiSource), JsonSerializer.Serialize(edited.Document.Actions[1].AiSource));
        Assert.Equal(JsonSerializer.Serialize(saved.Document.Blocks), JsonSerializer.Serialize(edited.Document.Blocks));
        Assert.Equal(status == "Awaiting QA", await library.Database.SoilReportAudits.AnyAsync(row => row.Action == "return"));
        // An index from the old revision must never remove an action in the new revision.
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.ChangeAction(10, change with { Delete = true }, actor));
        var removed = await service.ChangeAction(10, change with { Delete = true, ExpectedRevisionId = edited.Document.Id,
            ExpectedVersion = edited.Settings.Version }, actor);
        Assert.Equal("Summary", Assert.Single(removed.Document!.Actions).Title);
        var original = await library.Database.SoilReportRevisions.AsNoTracking().SingleAsync(row => row.Id == saved.Document.Id);
        Assert.Equal("Lime", JsonSerializer.Deserialize<SoilReportDocument>(original.DocumentJson)!.Actions[1].Title);
    }

    [Fact]
    public async Task Moving_saved_actions_preserves_their_contents_and_pins_the_opening_summary()
    {
        await using var library = await SoilReportApprovedHistoricalCaseStoreTests.ApprovedLibrary.Create();
        var saved = await library.AddReport(status: "Awaiting QA", edit: (_, doc) =>
            doc.Actions.Add(new() { Title = "Boron", Text = "Reviewed wording", AiSource = new() { SuggestionId = Guid.NewGuid() } }));
        var api = DispatchProxy.Create<ITgsApiService, SoilReportTests.SoilInputs>();
        ((SoilReportTests.SoilInputs)(object)api).SourceData = saved.Source;
        var service = new SoilReportService(library.Database, api, new(library.Database), NullLogger<SoilReportService>.Instance);
        var actor = new SoilReportActor("staff", "staff@example.test", false);
        var move = new SoilReportActionChange(saved.Document.Id, saved.State.Version, 2, false, MoveOffset: -1);
        // Invalid direct API requests must not create revisions or withdraw a submitted report.
        foreach (var invalid in new[] { move with { ActionIndex = 0, MoveOffset = 1 }, move with { ActionIndex = 1 },
            move with { MoveOffset = 1 }, move with { MoveOffset = -2 }, move with { Delete = true }, move with { Text = "Another edit" } })
            await Assert.ThrowsAsync<ArgumentException>(() => service.ChangeAction(10, invalid, actor));
        Assert.Equal(1, await library.Database.SoilReportRevisions.CountAsync());
        var moved = await service.ChangeAction(10, move, actor);
        Assert.Equal("Ready for QA", moved.Document!.Status);
        Assert.Equal(new[] { "Summary", "Boron", "Lime" }, moved.Document.Actions.Select(action => action.Title));
        Assert.Equal(JsonSerializer.Serialize(saved.Document.Actions[2]), JsonSerializer.Serialize(moved.Document.Actions[1]));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.ChangeAction(10, move, actor));
        var restored = await service.ChangeAction(10, move with { ExpectedRevisionId = moved.Document.Id,
            ExpectedVersion = moved.Settings.Version, ActionIndex = 1, MoveOffset = 1 }, actor);
        Assert.Equal(JsonSerializer.Serialize(saved.Document.Actions), JsonSerializer.Serialize(restored.Document!.Actions));
    }

    [Theory]
    [InlineData("soil-key-actions-v2")]
    [InlineData("soil-key-actions-v3")]
    [InlineData("soil-key-actions-v4")]
    [InlineData("soil-key-actions-v5")]
    [InlineData("soil-key-actions-v6")]
    public void Receipts_allow_human_edits_replace_untrusted_metadata_and_reject_changed_context_or_actor(string promptVersion)
    {
        var previous = Document(); var reviewed = Clone(previous); var receipts = new SoilReportAiReceipts(new EphemeralDataProtectionProvider());
        var batch = Batch(previous); batch.PromptVersion = promptVersion;
        foreach (var action in batch.Actions) action.AiSource!.PromptVersion = promptVersion;
        var receipt = receipts.Issue(batch, previous.SurveyId, "owner");
        reviewed.Actions = Clone(batch.Actions); reviewed.Actions[0].Text = "Agronomist-edited advice";
        reviewed.Actions[0].AiSource!.Model = "forged-model";
        var edit = Edit(previous); edit.AiSuggestionReceipts = ["removed-invalid-receipt", receipt];
        receipts.ValidateReview(previous, reviewed, edit, "owner");
        Assert.Equal("model", reviewed.Actions[0].AiSource!.Model); Assert.Equal("Agronomist-edited advice", reviewed.Actions[0].Text);
        Assert.Equal(batch.Actions[0].Text, reviewed.Actions[0].AiSource!.OriginalText);
        reviewed.Actions[0].Title = "Renamed without summary";
        Assert.Throws<ArgumentException>(() => receipts.ValidateReview(previous, reviewed, edit, "owner"));
        reviewed.Actions[0].Title = "Summary";
        Assert.Throws<ArgumentException>(() => receipts.ValidateReview(previous, reviewed, edit, "other"));
        reviewed.Blocks[0].Recommendations[0].Rate = 22;
        Assert.Throws<ArgumentException>(() => receipts.ValidateReview(previous, reviewed, edit, "owner"));
    }

    [Fact]
    public void Saved_ai_advice_remains_editable_without_receipts_but_duplicate_sources_are_rejected()
    {
        var previous = Document(); previous.Actions = Batch(previous).Actions;
        var reviewed = Clone(previous); reviewed.Actions[0].Text = "Reviewed again later";
        var receipts = new SoilReportAiReceipts(new EphemeralDataProtectionProvider());
        receipts.ValidateReview(previous, reviewed, Edit(previous), "other");
        Assert.Equal("Reviewed again later", reviewed.Actions[0].Text);
        reviewed.Actions.Add(Clone(reviewed.Actions[0]));
        Assert.Throws<ArgumentException>(() => receipts.ValidateReview(previous, reviewed, Edit(previous), "other"));
    }

    [Fact]
    public async Task Draft_preparation_uses_frozen_inputs_validates_overrides_and_never_saves_a_revision()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        await using var database = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
        await database.Database.EnsureCreatedAsync();
        database.SoilReportDefinitions.AddRange(SoilReportDefinitionTests.SeedDefinitions());
        database.Users.Add(new() { Id = "owner", Email = "owner@example.test", EmailConfirmed = true }); await database.SaveChangesAsync();
        var api = DispatchProxy.Create<ITgsApiService, SoilReportTests.SoilInputs>();
        var source = SoilReportTests.Source(); ((SoilReportTests.SoilInputs)(object)api).SourceData = source;
        var receipts = new SoilReportAiReceipts(new EphemeralDataProtectionProvider());
        var service = new SoilReportService(database, api, new(database), NullLogger<SoilReportService>.Instance, receipts);
        var actor = new SoilReportActor("owner", "owner@example.test", false);
        await service.SaveSettings(new() { SurveyId = 10, TemplateId = 1 }, actor, "test");
        var workspace = await service.Open(10, actor, "test"); var edit = Edit(workspace.Document!, workspace.Settings.Version);
        edit.Overrides = [new() { LabSoilId = 100, Product = "Sulphur", Rate = 7, Reason = "Reviewed rate" }];
        var before = await database.SoilReportRevisions.CountAsync();
        var document = await service.PrepareAiDraft(10, edit, "test", CancellationToken.None);
        Assert.Equal(7, document.Blocks[0].Recommendations.Single().Rate);
        Assert.Equal(before, await database.SoilReportRevisions.CountAsync());
        edit.ExpectedVersion++;
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.PrepareAiDraft(10, edit, "test", CancellationToken.None));
        edit.ExpectedVersion--;
        // Accept through the real edit path, then prove provenance is frozen internally and removed from shares.
        var context = SoilReportAiContextBuilder.Build(document);
        var factId = context.Facts.First(fact => fact.Text.Contains("Reviewed soil recommendation")).Id;
        var output = JsonSerializer.Serialize(new { summary = new { text = "Follow the reviewed recommendation.", fact_ids = new[] { factId } }, actions = Array.Empty<object>() });
        var batch = SoilReportAiActions.Parse(output, "model", document, edit.ExpectedVersion, context);
        edit.Actions = Clone(batch.Actions); edit.AiSuggestionReceipts = [receipts.Issue(batch, 10, actor.Id)]; edit.Reason = "Reviewed AI wording and rates";
        var saved = await service.Edit(10, edit, actor);
        Assert.Equal("Ready for QA", saved.Document!.Status);
        Assert.NotNull(Assert.Single(saved.Document.Actions).AiSource);
        Assert.Single(await database.SoilReportAudits.Where(audit => audit.Action == "ai-accept").ToListAsync());
        var shares = new ReportSharesController(database, new ReportShareTokenService(new EphemeralDataProtectionProvider()))
        { ControllerContext = new() { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, actor.Id), new Claim(ClaimTypes.Email, actor.Email)], "test")) } } };
        var share = Assert.IsType<MetaGrowReportShareDto>(Assert.IsType<OkObjectResult>((await shares.Create(new()
            { SurveyId = 10, ReportArea = MetaGrowReportAreas.Soil, SoilRevisionId = saved.Document.Id })).Result).Value);
        var access = Assert.IsType<SharedReportAccess>(Assert.IsType<OkObjectResult>((await shares.Resolve(share.Id, new() { Token = share.Token! })).Result).Value);
        Assert.Null(Assert.Single(access.SoilReport!.Actions).AiSource);
        // The public report can render the common note without exposing the signed product evidence.
        Assert.True(access.SoilReport.ShowProductTableActionNote);
        Assert.NotNull(Assert.Single(JsonSerializer.Deserialize<SoilReportDocument>((await database.SoilReportRevisions.AsNoTracking()
            .SingleAsync(revision => revision.Id == saved.Document.Id)).DocumentJson)!.Actions).AiSource);
        edit.ExpectedRevisionId = saved.Document.Id; edit.ExpectedVersion = saved.Settings.Version;
        source.Samples[0].Values["SulphurPpm"] = 9;
        await Assert.ThrowsAsync<ArgumentException>(() => service.PrepareAiDraft(10, edit, "test", CancellationToken.None));
    }

    [Fact]
    public async Task Missing_key_has_a_safe_message_and_ai_endpoints_require_staff_and_paid_request_limits()
    {
        var adapter = new OpenAiResponseService(new ConfigurationBuilder().Build(), NullLogger<OpenAiResponseService>.Instance);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => adapter.GenerateAsync("test", "test", null, 100, CancellationToken.None));
        Assert.Contains("MetaGrow__OpenAIKey", error.Message);
        var roles = typeof(SoilReportAiController).GetCustomAttribute<AuthorizeAttribute>()!.Roles!;
        Assert.Contains("Agronomist", roles); Assert.DoesNotContain("Grower", roles);
        Assert.Equal("soil-report-ai", typeof(SoilReportAiController).GetCustomAttribute<EnableRateLimitingAttribute>()!.PolicyName);
    }

    private static SoilReportDocument Document() => new()
    {
        Id = Guid.NewGuid(), SurveyId = 10, InputHash = "input-hash", PropertyName = "Private farm",
        Agronomist = "Private agronomist", AgronomistEmail = "private@example.test", AgronomistPhone = "0400111222",
        Options = new() { IncludeSoil = true, IncludeTissue = true }, Measures = [new() { Key = "Sulphur", Label = "Sulphur ppm" }],
        Blocks = [new() { LabSoilId = 1, Name = "North", Crop = "Avocado", SampleReference = "REF-PRIVATE-123",
            Values = new() { ["Sulphur"] = new() { Value = 5, Minimum = 10, Maximum = 20, Target = 12 } },
            Recommendations = [new() { Product = "Sulphur", Rate = 14, CalculatedRate = 14 }] }]
    };

    private static SoilReportAiActionBatch Batch(SoilReportDocument document) => SoilReportAiActions.Parse(
        """{"summary":{"text":"[B1]: follow the reviewed recommendation.","fact_ids":["F2"]},"actions":[]}""",
        "model", document, 3, SoilReportAiContextBuilder.Build(document));
    private static SoilReportEdit Edit(SoilReportDocument document, long version = 3) => new()
    { ExpectedRevisionId = document.Id, ExpectedVersion = version, Actions = Clone(document.Actions), Options = Clone(document.Options) };
    private static T Clone<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value))!;
}
