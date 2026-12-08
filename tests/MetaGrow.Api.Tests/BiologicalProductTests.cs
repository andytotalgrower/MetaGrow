using System.Net;
using System.Net.Http.Json;
using ApiModels;
using ApiModels.MetaGrow;
using MetaGrow.Api.Services;
using MetaGrow.Api.Services.SoilReports;
using MetaGrow.Shared.Models;
using Metagen.Shared.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.EntityFrameworkCore;
using System.Reflection;

namespace MetaGrow.Api.Tests;

public sealed partial class ProductLibraryTests
{
    private sealed class ClimateSettings : ISettingsService
    {
        public string GetSetting(string key) => "";
        public string GetEncryptedSetting(string key) => key == "TgsApiUrl" ? "https://climate.invalid/" : "test";
    }

    [Fact]
    public async Task Pilot_uses_frozen_directions_cited_crop_pages_and_seven_dated_days_without_an_AI_key()
    {
        Guide("Cane planting.pdf", "Cover", "Evergrow for cane planting");
        Guide("Cotton.pdf", "Setbest cotton trial");
        var clock = new Clock();
        await Service(new Inputs(Source), clock).Tick(default);
        var date = new DateOnly(2026, 12, 8);
        var point = new SiloCollectionPointDto(5, "Test district", -18, 146, -18, 146);
        var observations = Enumerable.Range(1, 7).Select(i => new SiloDailyWeatherDto(-18, 146, date.AddDays(-i), "daily_rain", 2, 1, clock.Now.UtcDateTime)).ToList();
        var seasons = new[] { new SiloCropSeasonDto(5, 9, "Sugar", "Planting", 11, 2, true, "", null) };
        using var http = new HttpClient(new Handler(request =>
        {
            object body = request.RequestUri!.AbsolutePath switch
            {
                "/silo/points" => new[] { point },
                "/silo/mapping/12" => new[] { new SiloPropertyCellDto(12,null,null,-18,146,"Corroborated field GPS") },
                "/silo/crop-seasons" => seasons,
                "/silo/mapping/12/rain" => observations,
                _ => throw new InvalidOperationException("Unexpected fixture route")
            };
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(body) };
        }));
        var config = new ConfigurationBuilder().Build();
        var generator = new SoilBiologicalSuggestions(Store, new BiologicalProductClimate(http, new ClimateSettings(), config, new Host(_root)),
            new OpenAiResponseService(config, NullLogger<OpenAiResponseService>.Instance), clock);
        var doc = new SoilReportDocument { Blocks = [
            new() { LabSoilId = 1, Crop = "Sugar", Name = "Cane 1" }, new() { LabSoilId = 2, Crop = "Cotton" },
            new() { LabSoilId = 3, Crop = "Potato", Excluded = true }], SampleMatches = [new(1, 44, "Cane 1", "", "", "", "")] };
        var source = new SoilReportSource { Survey = new() { PropertyId = 12, Samples = [new() { ItemId = 44, CropTypeId = 9 }] } };
        var result = await generator.Generate(doc, source, default);
        var batch = result.Suggestions;
        Assert.Single(batch);
        var planting = Assert.Single(batch, b => b.Timing == "Planting");
        Assert.Contains("4–6 L/ha", planting.Text);
        Assert.Equal(new BiologicalPlanningPeriod(date, date.AddMonths(6)), result.PlanningPeriod);
        Assert.Equal(new BiologicalPlanningPeriod(date, new(2027, 2, 28)), planting.ApplicablePeriod);
        Assert.All(batch, b => Assert.Equal([1], b.LabSoilIds));
        Assert.Contains("14 mm", planting.Evidence!.Rainfall);
        Assert.Contains("Planting", planting.Evidence.Calendar);
        Assert.Equal(2, Assert.Single(planting.Evidence.Guides).Page);
        Assert.Equal(Store.State().Edition, planting.Evidence.Edition);
        doc.BiologicalProducts = batch;
        Assert.Empty((await generator.Generate(doc, source, default)).Suggestions);
        // Refresh the dismissed block while the same direction on another block has saved agronomist wording.
        var accepted = planting with { Id = Guid.NewGuid(), Accepted = true, LabSoilIds = [4], Text = "Reviewed grower advice" };
        doc.Blocks.Add(new() { LabSoilId = 4, Crop = "Sugar", Name = "Cane 4" });
        doc.BiologicalProducts.Add(accepted);
        var refreshed = Assert.Single((await generator.Generate(doc, source, default, includeDismissed: true)).Suggestions);
        Assert.Equal([1], refreshed.LabSoilIds);
        Assert.NotEqual(planting.Id, refreshed.Id);
        Assert.Same(accepted, doc.BiologicalProducts[1]);
    }

    [Fact]
    public async Task Report_7327_uses_one_Ingham_rain_lookup_and_the_South_Davidson_calendar()
    {
        Guide("Cane.pdf", "Evergrow for cane.");
        var clock = new Clock();
        await Service(new Inputs(Source),clock).Tick(default);
        const int property = 2100443953;
        var calendars = new[] {
            new SiloCropSeasonDto(2,9,"Sugar","Harvest",6,11,false,"",null),
            new SiloCropSeasonDto(2,9,"Sugar","Crush",6,11,false,"",null) };
        var requests = new List<Uri>();
        using var http = new HttpClient(new Handler(request => {
            var uri = request.RequestUri!;
            requests.Add(uri);
            object result = uri.AbsolutePath switch {
                "/silo/points" => new[] { new SiloCollectionPointDto(2,"South Davidson Rd",-17.9703872m,145.7793092m,-17.95m,145.80m) },
                "/silo/mapping/2100443953" => new[] { new SiloPropertyCellDto(property,null,null,-18.65m,146.15m,"Confirmed locality (Ingham)") },
                "/silo/crop-seasons" => calendars,
                "/silo/mapping/2100443953/rain" => Array.Empty<SiloDailyWeatherDto>(),
                _ => throw new InvalidOperationException("Unexpected lookup for report 7327.") };
            return new(HttpStatusCode.OK) { Content=JsonContent.Create(result) };
        }));
        var config = new ConfigurationBuilder().Build();
        var service = new SoilBiologicalSuggestions(Store,new(http,new ClimateSettings(),config,new Host(_root)),
            new(config,NullLogger<OpenAiResponseService>.Instance),clock);
        var report = new SoilReportDocument { Blocks = Enumerable.Range(35905,13)
            .Select(id => new SoilReportBlock { BlockId=id,LabSoilId=id,Crop="Sugar" }).ToList() };
        var source = new SoilReportSource { Survey = new() { SurveyId=7327, PropertyId=property } };
        var batch = await service.Generate(report,source,default);
        Assert.Empty(batch.Suggestions);
        Assert.Contains("Ingham",batch.TimingNote);
        Assert.Contains("South Davidson Rd (86 km)",batch.TimingNote);
        Assert.Contains("no documented regional window",batch.TimingNote);
        Assert.Equal("?recipientId=2",Assert.Single(requests,r=>r.AbsolutePath=="/silo/crop-seasons").Query);
        Assert.Contains("latitude=-18.65&longitude=146.15",Assert.Single(requests,r=>r.AbsolutePath.EndsWith("/rain")).Query);
    }

    [Fact]
    public void Setbest_respects_crop_timing_and_more_specific_admin_directions()
    {
        var general = new ProductDirection("Setbest", "Potatoes and tree crops only", "Flowering or setting", "General direction", "Library");
        var specific = general with { Crop = "Apple", Instruction = "Apple direction" };
        Assert.Equal(specific, Assert.Single(SoilBiologicalSuggestions.MatchDirections([general, specific], "Apples", ["tree crops"])));
        Assert.True(SoilBiologicalSuggestions.Eligible(general, "Potatoes", []));
        Assert.False(SoilBiologicalSuggestions.Eligible(general, "Sweet potato", []));
        Assert.False(SoilBiologicalSuggestions.Eligible(general with { Crop = "Cotton" }, "Cotton", []));
        Assert.False(SoilBiologicalSuggestions.Eligible(general with { Timing = "Planting" }, "Potatoes", []));
        Assert.False(SoilBiologicalSuggestions.Eligible(general with { Product = "Other" }, "Potatoes", []));
    }

    [Fact]
    public async Task Cane_requires_operation_specific_evidence_during_the_coming_month()
    {
        Guide("Cane.pdf", "Evergrow planting");
        var clock = new Clock(); // 8 December in Brisbane.
        await Service(new Inputs(Source), clock).Tick(default);
        List<SiloCropSeasonDto> seasons = [];
        SiloCropSeasonDto Season(string phase, byte from, byte to, string crop = "Sugar", int cropId = 9) =>
            new(5, cropId, crop, phase, from, to, to < from, "", null);
        using var http = new HttpClient(new Handler(request =>
        {
            object rows = request.RequestUri!.AbsolutePath switch
            {
                "/silo/points" => new[] { new SiloCollectionPointDto(5, "Fixture", -18, 146, -18, 146) },
                "/silo/crop-seasons" => seasons,
                "/silo/mapping/12" => new[] { new SiloPropertyCellDto(12,null,null,-18,146,"Mapped block boundary") },
                "/silo/mapping/99" => Array.Empty<SiloPropertyCellDto>(),
                "/silo/mapping/12/rain" => Array.Empty<SiloDailyWeatherDto>(),
                _ => throw new InvalidOperationException()
            };
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(rows) };
        }));
        var config = new ConfigurationBuilder().Build();
        var generator = new SoilBiologicalSuggestions(Store, new(http, new ClimateSettings(), config, new Host(_root)),
            new(config, NullLogger<OpenAiResponseService>.Instance), clock);
        var report = new SoilReportDocument { Blocks = [new() { LabSoilId = 1, Crop = "Sugar" }] };
        var source = new SoilReportSource { Survey = new() { PropertyId = 12, PropertyName = "Fixture" } };
        async Task<BiologicalBatch> Generate() => await generator.Generate(report, source, default);
        Assert.Empty((await Generate()).Suggestions);
        seasons = [Season("Planting", 3, 9), Season("Growing", 11, 4), Season("Harvest", 6, 11), Season("Crush", 6, 11), Season("Planting", 12, 1, "Cotton", 17)];
        var december = await Generate();
        var planting = Assert.Single(december.Suggestions);
        Assert.Equal("Planting", planting.Timing);
        Assert.Equal(new BiologicalPlanningPeriod(new(2027, 3, 1), new(2027, 6, 8)), planting.ApplicablePeriod);
        seasons.Add(Season("Ratoon fertiliser", 1, 2));
        var nextMonth = Assert.Single((await Generate()).Suggestions, s => s.Timing == "Ratoon fertiliser");
        Assert.Equal("Ratoon fertiliser", nextMonth.Timing);
        Assert.Equal(new BiologicalPlanningPeriod(new(2027, 1, 1), new(2027, 2, 28)), nextMonth.ApplicablePeriod);
        Assert.DoesNotContain("4–6", nextMonth.Text);
        seasons.Add(Season("Side dressing", 11, 12));
        var side = Assert.Single((await Generate()).Suggestions, s => s.Timing == "Side-dressing");
        Assert.Equal(new BiologicalPlanningPeriod(new(2026, 12, 8), new(2026, 12, 31)), side.ApplicablePeriod);
        source.Survey.PropertyId = 99;
        var unmapped = await Generate();
        Assert.Empty(unmapped.Suggestions);
        Assert.Contains("No supported SILO mapping", unmapped.TimingNote);
        Assert.Equal(new BiologicalPlanningPeriod(new(2028, 1, 31), new(2028, 7, 31)),
            BiologicalPlanningPeriod.StartingNow(DateTimeOffset.Parse("2028-01-30T15:00:00Z")));
    }

    [Fact]
    public void Separate_season_windows_keep_the_ineligible_gap_and_include_leap_day()
    {
        var horizon = BiologicalPlanningPeriod.StartingNow(DateTimeOffset.Parse("2027-08-30T15:00:00Z"));
        var windows = SoilBiologicalSuggestions.ApplicableWindows([
            new(5, 9, "Sugar", "Planting", 10, 10, false, "", null),
            new(5, 9, "Sugar", "Planting", 1, 1, false, "", null),
            new(5, 9, "Sugar", "Planting", 2, 4, false, "", null)], horizon);
        Assert.Equal(new BiologicalPlanningPeriod(new(2027, 8, 31), new(2028, 2, 29)), horizon);
        Assert.Equal([new(new(2027, 10, 1), new(2027, 10, 31)), new(new(2028, 1, 1), new(2028, 2, 29))], windows);
    }

    [Fact]
    public void Reviews_preserve_suggested_timing_and_require_valid_blocks_and_wording()
    {
        var direction = new ProductDirection("Setbest", "Potato", "Flowering", "Source wording", "Agronomist");
        var date = new DateOnly(2026, 12, 8);
        var evidence = new BiologicalEvidence("edition", direction, date, [], "Region", "Season", "Rain");
        var item = new BiologicalSuggestion(Guid.NewGuid(), "Setbest", "Potato", "Flowering", [1, 2], direction.Instruction, evidence);
        var request = new BiologicalRequest(Guid.NewGuid(), 3);
        var receipts = new SoilReportAiReceipts(new EphemeralDataProtectionProvider());
        var token = receipts.IssueBiological(10, "staff", request, [item]);
        var accept = new BiologicalDecision(item.Id, true, "Reviewed wording", [2]);
        var review = new BiologicalReview(request.RevisionId, 3, token, [accept]);
        var trusted = receipts.ReadBiological(10, "staff", review);
        var saved = Assert.Single(SoilReportService.ReviewedProducts(trusted, review.Decisions));
        Assert.Equal("Reviewed wording", saved.Text);
        Assert.Equal([2], saved.LabSoilIds);
        Assert.Equal("Source wording", saved.Evidence!.Direction.Instruction);
        Assert.Equal(item.Timing, saved.Timing);
        Assert.False(Assert.Single(SoilReportService.ReviewedProducts(trusted, [accept with { Accept = false }])).Accepted);
        Assert.Throws<ArgumentException>(() => SoilReportService.ReviewedProducts(trusted, [accept with { Text = " " }]));
        Assert.Throws<ArgumentException>(() => SoilReportService.ReviewedProducts(trusted, [accept with { LabSoilIds = [] }]));
        Assert.Throws<ArgumentException>(() => SoilReportService.ReviewedProducts(trusted, [accept with { LabSoilIds = [42] }]));
        Assert.Throws<ArgumentException>(() => receipts.ReadBiological(11, "staff", review));
        Assert.Throws<ArgumentException>(() => receipts.ReadBiological(10, "other", review));
        Assert.Throws<ArgumentException>(() => receipts.ReadBiological(10, "staff", review with { Version = 4 }));
    }

    [Theory]
    [InlineData("Editing")]
    [InlineData("Ready for QA")]
    [InlineData("Awaiting QA")]
    [InlineData("Approved")]
    public async Task Review_saves_an_immutable_revision_and_preserves_workflow(string status)
    {
        await using var library = await SoilReportApprovedHistoricalCaseStoreTests.ApprovedLibrary.Create();
        var saved = await library.AddReport(status: status);
        var api = DispatchProxy.Create<ITgsApiService, SoilReportTests.SoilInputs>();
        ((SoilReportTests.SoilInputs)(object)api).SourceData = saved.Source;
        var receipts = new SoilReportAiReceipts(new EphemeralDataProtectionProvider());
        var service = new SoilReportService(library.Database, api, new(library.Database), NullLogger<SoilReportService>.Instance, receipts);
        var actor = new SoilReportActor("staff", "staff@example.test", false);
        var request = new BiologicalRequest(saved.Document.Id, saved.State.Version);
        var lab = saved.Document.Blocks.First().LabSoilId;
        var evidence = new BiologicalEvidence("edition", new("Setbest", "Avocado", "Flowering", "Original", "Source"), new(2026, 12, 8), [], "", "", "");
        var item = new BiologicalSuggestion(Guid.NewGuid(), "Setbest", "Avocado", "Flowering", [lab], "Original", evidence);
        var other = item with { Id = Guid.NewGuid(), Timing = "Setting" };
        var review = new BiologicalReview(request.RevisionId, request.Version, receipts.IssueBiological(10, actor.Id, request, [item, other]),
            [new(item.Id, true, "Edited before acceptance", [lab])]);
        if (status is "Awaiting QA" or "Approved")
        {
            await Assert.ThrowsAsync<ArgumentException>(() => service.ReviewBiological(10, review, actor));
            Assert.Equal(1, await library.Database.SoilReportRevisions.CountAsync());
            return;
        }
        var dismissed = await service.ReviewBiological(10, review with { Decisions = [new(item.Id, false, "", [lab])] }, actor);
        var remaining = dismissed.RemainingBiologicalSuggestions!;
        Assert.Equal(other.Id, Assert.Single(remaining.Suggestions).Id);
        var followup = new BiologicalReview(dismissed.Document!.Id, dismissed.Settings.Version, remaining.Receipt,
            [new(other.Id, true, "Second reviewed card", [lab])]);
        Assert.Throws<ArgumentException>(() => receipts.ReadBiological(10, actor.Id, followup with { Receipt = review.Receipt }));
        var second = await service.ReviewBiological(10, followup, actor);
        Assert.Null(second.RemainingBiologicalSuggestions);
        // A refreshed review supersedes the dismissal in the current report while retaining its saved revision.
        var refresh = new BiologicalRequest(second.Document!.Id, second.Settings.Version, IncludeDismissed: true);
        var updated = await service.ReviewBiological(10, review with { RevisionId = refresh.RevisionId, Version = refresh.Version,
            Receipt = receipts.IssueBiological(10, actor.Id, refresh, [item]) }, actor);
        Assert.False(Assert.Single(dismissed.Document.BiologicalProducts).Accepted);
        Assert.NotEqual(dismissed.Document.Id, updated.Document!.Id);
        Assert.Equal(status, updated.Document.Status);
        Assert.Equal("Edited before acceptance", Assert.Single(updated.Document.BiologicalProducts, p => p.Id == item.Id).Text);
        Assert.Equal("Second reviewed card", Assert.Single(updated.Document.BiologicalProducts, p => p.Id == other.Id).Text);
        var original = await library.Database.SoilReportRevisions.AsNoTracking().SingleAsync(r => r.Id == request.RevisionId);
        Assert.Empty(System.Text.Json.JsonSerializer.Deserialize<SoilReportDocument>(original.DocumentJson)!.BiologicalProducts);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.ReviewBiological(10, review, actor));
    }

    [Theory]
    [InlineData("Editing")]
    [InlineData("Ready for QA")]
    [InlineData("Awaiting QA")]
    [InlineData("Approved")]
    public async Task Saved_product_changes_guard_the_revision_blocks_and_approval(string status)
    {
        await using var library = await SoilReportApprovedHistoricalCaseStoreTests.ApprovedLibrary.Create();
        var id = Guid.NewGuid();
        var saved = await library.AddReport(status: status, edit: (_, doc) =>
        {
            doc.Blocks.Add(new() { LabSoilId = 101, Name = "South", Crop = "Avocado" });
            doc.BiologicalProducts.Add(new(id, "Setbest", "Banana", "Flowering", [100], "Original", null, true));
        });
        var api = DispatchProxy.Create<ITgsApiService, SoilReportTests.SoilInputs>();
        ((SoilReportTests.SoilInputs)(object)api).SourceData = saved.Source;
        var service = new SoilReportService(library.Database, api, new(library.Database), NullLogger<SoilReportService>.Instance);
        var actor = new SoilReportActor("staff", "staff@example.test", false);
        var change = new SavedBiologicalChange(saved.Document.Id, saved.State.Version, id, false, "Updated advice", [101]);
        if (status == "Approved")
        {
            await Assert.ThrowsAsync<ArgumentException>(() => service.ChangeBiological(10, change, actor));
            await Assert.ThrowsAsync<ArgumentException>(() => service.ChangeBiological(10, change with { Delete = true }, actor));
            Assert.Equal(1, await library.Database.SoilReportRevisions.CountAsync());
            return;
        }
        await Assert.ThrowsAsync<ArgumentException>(() => service.ChangeBiological(10, change with { LabSoilIds = [999] }, actor));
        var edited = await service.ChangeBiological(10, change, actor);
        var product = Assert.Single(edited.Document!.BiologicalProducts);
        Assert.Equal((id, "Updated advice", "Avocado", "Flowering"), (product.Id, product.Text, product.Crop, product.Timing));
        Assert.Equal([101], product.LabSoilIds);
        Assert.Equal(status == "Awaiting QA" ? "Ready for QA" : status, edited.Document.Status);
        // Confirming an old popup after another save must never delete the newer product.
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.ChangeBiological(10, change with { Delete = true }, actor));
        var removed = await service.ChangeBiological(10, new(edited.Document.Id, edited.Settings.Version, id, true), actor);
        Assert.DoesNotContain(removed.Document!.BiologicalProducts, p => p.Accepted);
        Assert.True(product.Accepted);
        Assert.Equal(3, await library.Database.SoilReportRevisions.CountAsync());
    }

    [Fact]
    public async Task Agronomist_can_save_a_manual_block_recommendation_without_an_AI_receipt()
    {
        await using var library = await SoilReportApprovedHistoricalCaseStoreTests.ApprovedLibrary.Create();
        var saved = await library.AddReport(status: "Editing");
        var api = DispatchProxy.Create<ITgsApiService, SoilReportTests.SoilInputs>();
        ((SoilReportTests.SoilInputs)(object)api).SourceData = saved.Source;
        var service = new SoilReportService(library.Database, api, new(library.Database), NullLogger<SoilReportService>.Instance);
        var actor = new SoilReportActor("staff", "staff@example.test", false);
        var target = saved.Document.ReportedBlocks.First();
        var entry = new ManualBiologicalProduct("Example product", "", "Apply at the reviewed rate.", [target.LabSoilId]);
        var review = new BiologicalReview(saved.Document.Id, saved.State.Version, "", [], entry);
        await Assert.ThrowsAsync<ArgumentException>(() => service.ReviewBiological(10, review with { ManualProduct = entry with { LabSoilIds = [int.MaxValue] } }, actor));
        var updated = await service.ReviewBiological(10, review, actor);
        var product = Assert.Single(updated.Document!.BiologicalProducts);
        Assert.True(product.Accepted);
        Assert.Null(product.Evidence);
        Assert.Equal(entry.Text, product.Text);
        Assert.Equal(target.Crop, product.Crop);
        Assert.Equal(new[] { target.LabSoilId }, product.LabSoilIds);
    }
}
