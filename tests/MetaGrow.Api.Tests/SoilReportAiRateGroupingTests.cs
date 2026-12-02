using System.Reflection;
using System.Text.Json;
using MetaGrow.Api.Controllers;
using MetaGrow.Api.Data;
using MetaGrow.Api.Services;
using MetaGrow.Api.Services.SoilReports;
using MetaGrow.Shared.Models;
using MetaGrow.Shared.Services;
using Metagen.Shared.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Configuration;

namespace MetaGrow.Api.Tests;

public sealed class SoilReportAiRateGroupingTests
{
    [Fact]
    public void Grouping_context_uses_existing_positive_rates_and_separates_products_crops_and_exclusions()
    {
        var document = Document();
        document.Blocks.AddRange([
            new() { LabSoilId = 4, Crop = "Banana", Name = "Excluded", Excluded = true, Recommendations = [new() { Product = "Lime", Rate = 4000 }] },
            new() { LabSoilId = 5, Crop = "Banana", Name = "Zero", Recommendations = [new() { Product = "Lime", Rate = 0 }] },
            new() { LabSoilId = 6, Crop = "Avocado", Name = "Different crop", Recommendations = [new() { Product = "Lime", Rate = 4000 }] },
            new() { LabSoilId = 7, Name = "Unknown crop", Recommendations = [new() { Product = "Lime", Rate = 4000 }] }
        ]);
        document.Blocks[0].Recommendations.Add(new() { Product = "Dolomite", Rate = 250 });
        var context = SoilReportAiRateGrouping.BuildContext(document);
        var group = Assert.Single(context.Groups);
        Assert.Equal("Lime", group.Product); Assert.Equal("Banana", group.Crop);
        Assert.Equal(new double[] { 1000, 2000, 3000 }, group.Rates.Select(rate => rate.RateKgHa));
        Assert.Equal(3, group.Cells.Count);
        var sent = JsonSerializer.Serialize(new { context.Groups, context.Facts });
        Assert.DoesNotContain(document.PropertyName, sent);
        Assert.DoesNotContain(document.AgronomistEmail, sent);
        Assert.DoesNotContain("Excluded", sent);
        Assert.DoesNotContain("Private block", sent);
        Assert.DoesNotContain("LabSoilId", sent);
        Assert.Equal("[B1]", group.Cells[0].Block);
    }

    [Fact]
    public void Valid_grouping_allows_increases_and_decreases_without_mutating_the_report()
    {
        var document = Document(); var before = JsonSerializer.Serialize(document);
        var context = SoilReportAiRateGrouping.BuildContext(document);
        var batch = SoilReportAiRateGrouping.Parse(Proposal(), "model", document, 3, context);
        Assert.Equal(2, batch.Changes.Count);
        Assert.Contains(batch.Changes, change => change.CurrentRate == 1000 && change.GroupedRate == 2000);
        Assert.Contains(batch.Changes, change => change.CurrentRate == 3000 && change.GroupedRate == 2000);
        Assert.Equal(1, Assert.Single(batch.Products).GroupedBands);
        Assert.Contains("Private block 1", batch.Products[0].Explanation);
        Assert.Equal(before, JsonSerializer.Serialize(document));
    }

    [Fact]
    public async Task Already_uniform_rates_return_without_contacting_OpenAI()
    {
        var document = Document();
        foreach (var block in document.Blocks) block.Recommendations[0].Rate = 2000;
        // An unconfigured adapter would throw if the no-change path accidentally attempted a paid request.
        var adapter = new OpenAiResponseService(new ConfigurationBuilder().Build(), NullLogger<OpenAiResponseService>.Instance);
        var batch = await new SoilReportAiRateGrouping(adapter).Generate(document, 3, CancellationToken.None);
        Assert.Empty(batch.Changes); Assert.Empty(batch.Receipt); Assert.NotEmpty(batch.Note);
    }

    [Fact]
    public void A_known_cell_from_a_different_product_cannot_be_assigned_to_this_group()
    {
        var document = Document();
        foreach (var block in document.Blocks) block.Recommendations.Add(new() { Product = "Zinc", Rate = block.LabSoilId * 10 });
        var context = SoilReportAiRateGrouping.BuildContext(document); Assert.Equal(2, context.Groups.Count);
        var json = """{"groups":[{"group_id":"G1","rate_groups":[{"rate_id":"R2","cell_ids":["C1","C2","C4"]}],"reason":"Review grouping."},{"group_id":"G2","rate_groups":[{"rate_id":"R2","cell_ids":["C3","C5","C6"]}],"reason":"Review grouping."}]}""";
        Assert.Throws<InvalidOperationException>(() => SoilReportAiRateGrouping.Parse(json, "model", document, 3, context));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"groups\":[null]}")]
    [InlineData("{\"groups\":[]}")]
    [InlineData("{\"groups\":[{\"group_id\":\"G1\",\"rate_groups\":[null],\"reason\":\"Review\"}]}")]
    public void Malformed_or_incomplete_model_output_is_rejected(string json)
    {
        var document = Document();
        Assert.Throws<InvalidOperationException>(() => SoilReportAiRateGrouping.Parse(json, "model", document, 3, SoilReportAiRateGrouping.BuildContext(document)));
    }

    [Theory]
    [InlineData("R99", "C1,C2,C3")]
    [InlineData("R2", "C1,C2")]
    [InlineData("R2", "C1,C1,C3")]
    [InlineData("R2", "C1,C2,C99")]
    [InlineData("R2", "C1,C2,C3,C4")]
    public void Invented_rates_missing_cells_and_duplicate_or_foreign_assignments_are_rejected(string rate, string cells)
    {
        var document = Document();
        var json = JsonSerializer.Serialize(new { groups = new[] { new { group_id = "G1", reason = "Review grouped rates.",
            rate_groups = new[] { new { rate_id = rate, cell_ids = cells.Split(',') } } } } });
        Assert.Throws<InvalidOperationException>(() => SoilReportAiRateGrouping.Parse(json, "model", document, 3, SoilReportAiRateGrouping.BuildContext(document)));
    }

    [Fact]
    public void Changing_rates_without_reducing_bands_is_rejected_but_unchanged_assignments_are_allowed()
    {
        var document = Document(); var context = SoilReportAiRateGrouping.BuildContext(document);
        string Output(string[] cells) => JsonSerializer.Serialize(new { groups = new[] { new { group_id = "G1", reason = "Keep existing exceptions.",
            rate_groups = cells.Select((cell, index) => new { rate_id = $"R{index + 1}", cell_ids = new[] { cell } }) } } });
        var unchanged = SoilReportAiRateGrouping.Parse(Output(["C1", "C2", "C3"]), "model", document, 3, context);
        Assert.Empty(unchanged.Changes); Assert.NotEmpty(unchanged.Note);
        Assert.Throws<InvalidOperationException>(() => SoilReportAiRateGrouping.Parse(Output(["C2", "C1", "C3"]), "model", document, 3, context));
    }

    [Theory]
    [InlineData("Approved", true)]
    [InlineData("Awaiting QA", true)]
    [InlineData("Editing", false)]
    public void Frozen_or_tissue_only_reports_cannot_group_soil_rates(string status, bool includeSoil)
    {
        var document = Document(); document.Status = status; document.Options.IncludeSoil = includeSoil;
        Assert.Throws<ArgumentException>(() => SoilReportAiRateGrouping.BuildContext(document));
    }

    [Fact]
    public void Protected_preview_is_bound_to_the_actor_survey_revision_version_and_current_context()
    {
        var document = Document(); var context = SoilReportAiRateGrouping.BuildContext(document);
        var batch = SoilReportAiRateGrouping.Parse(Proposal(), "model", document, 3, context);
        var receipts = new SoilReportAiReceipts(new EphemeralDataProtectionProvider());
        var receipt = receipts.IssueRateGrouping(batch, 10, "owner");
        Assert.Equal(2, receipts.ReadRateGrouping(receipt, 10, "owner", document, 3).Changes.Count);
        Assert.Throws<ArgumentException>(() => receipts.ReadRateGrouping(receipt, 10, "other", document, 3));
        Assert.Throws<ArgumentException>(() => receipts.ReadRateGrouping(receipt, 11, "owner", document, 3));
        Assert.Throws<ArgumentException>(() => receipts.ReadRateGrouping(receipt, 10, "owner", document, 4));
        Assert.Throws<ArgumentException>(() => receipts.ReadRateGrouping("invalid", 10, "owner", document, 3));
        document.Id = Guid.NewGuid();
        Assert.Throws<ArgumentException>(() => receipts.ReadRateGrouping(receipt, 10, "owner", document, 3));
        document.Id = batch.RevisionId; document.Blocks[0].Recommendations[0].Rate = 1500;
        Assert.Throws<ArgumentException>(() => receipts.ReadRateGrouping(receipt, 10, "owner", document, 3));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Applying_all_or_selected_columns_and_rows_saves_reviewed_rates_and_preserves_other_content(bool partial)
    {
        // Only an isolated in-memory database is used. The Tgs proxy permits read calls only.
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        await using var database = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
        await database.Database.EnsureCreatedAsync();
        database.SoilReportDefinitions.AddRange(SoilReportDefinitionTests.SeedDefinitions());
        database.Users.Add(new() { Id = "owner", Email = "owner@example.test", EmailConfirmed = true }); await database.SaveChangesAsync();
        var source = SoilReportTests.Source();
        source.Products.Add(new() { SoilTestProductId = 2, ProductName = "Zinc", DisplayOrder = 2 });
        for (var index = 1; index < 4; index++)
        {
            var sample = Clone(source.Samples[0]); sample.LabSoilId += index; sample.BlockId += index;
            sample.BlockName = $"Block {index + 1}"; sample.SampleReference = (123 + index).ToString(); source.Samples.Add(sample);
            var item = Clone(source.Survey.Samples[0]); item.ItemId += index; item.BlockId += index;
            item.BlockName = sample.BlockName; item.LabRefNo = sample.SampleReference; item.BarcodeId += index; source.Survey.Samples.Add(item);
            var block = Clone(source.Survey.Blocks[0]); block.BlockId += index; block.BlockName = sample.BlockName; source.Survey.Blocks.Add(block);
        }
        var api = DispatchProxy.Create<ITgsApiService, SoilReportTests.SoilInputs>();
        var fake = (SoilReportTests.SoilInputs)(object)api; fake.SourceData = source;
        var receipts = new SoilReportAiReceipts(new EphemeralDataProtectionProvider());
        var service = new SoilReportService(database, api, new(database), NullLogger<SoilReportService>.Instance, receipts);
        var actor = new SoilReportActor("owner", "owner@example.test", false);
        await service.SaveSettings(new() { SurveyId = 10, TemplateId = 1 }, actor, "test");
        var workspace = await service.Open(10, actor, "test");
        var edit = SoilReportDraftFactory.Create(workspace.Document!, workspace.Settings.Version);
        edit.Actions = [new() { Title = "Summary", Text = "Keep this reviewed summary." }, new() { Title = "Manual", Text = "Keep the existing advice." }];
        edit.Options.ShowHistory = false; edit.ExcludedLabSoilIds = [103]; edit.Reason = "Review rates and advice";
        edit.Overrides = [new() { LabSoilId = 100, Product = "Sulphur", Rate = 7, Reason = "Reviewed low rate" },
            new() { LabSoilId = 101, Product = "Sulphur", Rate = 14, Reason = "Reviewed middle rate" },
            new() { LabSoilId = 102, Product = "Sulphur", Rate = 21, Reason = "Reviewed high rate" },
            new() { LabSoilId = 103, Product = "Sulphur", Rate = 9, Reason = "Preserve hidden edit" },
            new() { LabSoilId = 100, Product = "Zinc", Rate = 1, Reason = "Reviewed low rate" },
            new() { LabSoilId = 101, Product = "Zinc", Rate = 2, Reason = "Reviewed middle rate" },
            new() { LabSoilId = 102, Product = "Zinc", Rate = 3, Reason = "Reviewed high rate" }];
        workspace = await service.Edit(10, edit, actor);
        var oldId = workspace.Document!.Id; var version = workspace.Settings.Version;
        var oldRevision = await database.SoilReportRevisions.AsNoTracking().SingleAsync(item => item.Id == oldId);
        var oldJson = oldRevision.DocumentJson; var oldSource = oldRevision.SourceJson;
        var revisionCount = await database.SoilReportRevisions.CountAsync();
        var document = await service.PrepareAiRateGrouping(10, oldId, version, "test", CancellationToken.None);
        var output = """{"groups":[{"group_id":"G1","rate_groups":[{"rate_id":"R2","cell_ids":["C1","C2","C3"]}],"reason":"Group sulphur for review."},{"group_id":"G2","rate_groups":[{"rate_id":"R2","cell_ids":["C4","C5","C6"]}],"reason":"Group zinc for review."}]}""";
        var batch = SoilReportAiRateGrouping.Parse(output, "model", document, version, SoilReportAiRateGrouping.BuildContext(document));
        Assert.Equal(revisionCount, await database.SoilReportRevisions.CountAsync());
        var request = new SoilReportAiRateGroupingApply(oldId, version, receipts.IssueRateGrouping(batch, 10, actor.Id),
            partial ? new(LabSoilId: 100) : null);
        foreach (var invalid in new SoilReportRateGroupingSelection[] { new("Sulphur", 100), new(Product: ""), new(Product: "Not in preview"), new(LabSoilId: 0), new(LabSoilId: 999) })
            await Assert.ThrowsAsync<ArgumentException>(() => service.ApplyAiRateGrouping(10, request with { Selection = invalid }, actor, "test", CancellationToken.None));
        Assert.Equal(revisionCount, await database.SoilReportRevisions.CountAsync());
        // Fresh lab changes block application without creating a revision; a stale preview cannot silently win.
        source.Samples[0].Values["SulphurPpm"] = 9;
        await Assert.ThrowsAsync<ArgumentException>(() => service.ApplyAiRateGrouping(10, request, actor, "test", CancellationToken.None));
        Assert.Equal(revisionCount, await database.SoilReportRevisions.CountAsync()); source.Samples[0].Values["SulphurPpm"] = 5;
        var result = await service.ApplyAiRateGrouping(10, request, actor, "test", CancellationToken.None);
        var saved = result.Workspace;
        var firstSavedId = saved.Document!.Id;
        Assert.Equal(revisionCount + 1, await database.SoilReportRevisions.CountAsync());
        if (partial)
        {
            // The column tick applies both products for one block; another block retains its original reviewed rates.
            Assert.Equal(14, saved.Document!.Blocks.Single(block => block.LabSoilId == 100).Recommendations.Single(item => item.Product == "Sulphur").Rate);
            Assert.Equal(2, saved.Document.Blocks.Single(block => block.LabSoilId == 100).Recommendations.Single(item => item.Product == "Zinc").Rate);
            Assert.Equal(21, saved.Document.Blocks.Single(block => block.LabSoilId == 102).Recommendations.Single(item => item.Product == "Sulphur").Rate);
            var remaining = Assert.IsType<SoilReportAiRateGroupingBatch>(result.Remaining);
            Assert.Equal(2, remaining.Changes.Count); Assert.All(remaining.Changes, change => Assert.Equal(102, change.LabSoilId));
            Assert.Equal(saved.Document.Id, remaining.RevisionId); Assert.Equal(saved.Settings.Version, remaining.Version);
            Assert.NotEqual(batch.ContextHash, remaining.ContextHash);
            Assert.Equal(2, receipts.ReadRateGrouping(remaining.Receipt, 10, actor.Id, saved.Document, saved.Settings.Version).Changes.Count);
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.ApplyAiRateGrouping(10, request, actor, "test", CancellationToken.None));
            // A product-row tick saves only that product, retaining the other proposal with a new protected receipt.
            result = await service.ApplyAiRateGrouping(10, new(remaining.RevisionId, remaining.Version, remaining.Receipt, new(Product: "Sulphur")), actor, "test", CancellationToken.None);
            saved = result.Workspace;
            Assert.Equal(3, saved.Document!.Blocks.Single(block => block.LabSoilId == 102).Recommendations.Single(item => item.Product == "Zinc").Rate);
            remaining = Assert.IsType<SoilReportAiRateGroupingBatch>(result.Remaining);
            Assert.Equal("Zinc", Assert.Single(remaining.Changes).Product);
            result = await service.ApplyAiRateGrouping(10, new(remaining.RevisionId, remaining.Version, remaining.Receipt), actor, "test", CancellationToken.None);
            saved = result.Workspace;
            Assert.Equal(revisionCount + 3, await database.SoilReportRevisions.CountAsync());
        }
        Assert.Null(result.Remaining);
        Assert.NotEqual(oldId, saved.Document!.Id); Assert.Equal("Ready for QA", saved.Document.Status);
        Assert.All(saved.Document.ReportedBlocks, block => { Assert.Equal(14, block.Recommendations.Single(item => item.Product == "Sulphur").Rate); Assert.Equal(2, block.Recommendations.Single(item => item.Product == "Zinc").Rate); });
        Assert.Equal(JsonSerializer.Serialize(edit.Actions), JsonSerializer.Serialize(saved.Document.Actions));
        Assert.False(saved.Document.Options.ShowHistory);
        var hidden = saved.Document.Blocks.Single(block => block.LabSoilId == 103);
        Assert.True(hidden.Excluded); Assert.Equal(9, hidden.Recommendations.Single().Rate);
        Assert.Equal("Preserve hidden edit", hidden.Recommendations[0].Reason);
        var frozen = await database.SoilReportRevisions.AsNoTracking().SingleAsync(item => item.Id == oldId);
        Assert.Equal(oldJson, frozen.DocumentJson); Assert.Equal(oldSource, frozen.SourceJson);
        Assert.Contains(await database.SoilReportAudits.ToListAsync(), audit => audit.Action == "edit" && audit.RevisionId == firstSavedId
            && audit.Reason.Contains("AI rate-grouping") && audit.Reason.Contains(batch.ContextHash));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.ApplyAiRateGrouping(10, request, actor, "test", CancellationToken.None));
        Assert.All(fake.Calls, call => Assert.StartsWith("Get", call));
    }

    [Fact]
    public void Apply_does_not_consume_the_paid_generation_rate_limit() =>
        Assert.NotNull(typeof(SoilReportAiController).GetMethod(nameof(SoilReportAiController.ApplyRateGrouping))!.GetCustomAttribute<DisableRateLimitingAttribute>());

    internal static SoilReportDocument Document() => new()
    {
        Id = Guid.NewGuid(), SurveyId = 10, InputHash = "test", PropertyName = "Private farm", AgronomistEmail = "private@example.test",
        Blocks = Enumerable.Range(1, 3).Select(index => new SoilReportBlock { LabSoilId = index, Crop = "Banana", Name = $"Private block {index}",
            Recommendations = [new() { Product = "Lime", Rate = index * 1000, CalculatedRate = index * 1000 }] }).ToList()
    };
    private static string Proposal() => """{"groups":[{"group_id":"G1","rate_groups":[{"rate_id":"R2","cell_ids":["C1","C2","C3"]}],"reason":"Use the middle existing rate for [B1] and neighbouring blocks, with increases and decreases for review."}]}""";
    private static T Clone<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value))!;
}
