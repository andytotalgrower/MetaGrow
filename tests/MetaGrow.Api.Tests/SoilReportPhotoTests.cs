using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ApiModels;
using ApiModels.MetaGrow;
using MetaGrow.Api.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MetaGrow.Api.Services.SoilReports;
using MetaGrow.Shared.Models;
using Metagen.Shared.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace MetaGrow.Api.Tests;

public sealed class SoilReportPhotoTests
{
    [Fact]
    public async Task Approved_report_opens_with_photos_without_writing_or_calling_the_calculation_service()
    {
        // Use an isolated legacy revision and no calculation dependencies. Only the photo read is available.
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var database = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
        await database.Database.EnsureCreatedAsync();
        var id = Guid.NewGuid();
        var saved = JsonSerializer.Serialize(new SoilReportDocument { Id = id, SurveyId = 44, Revision = 7,
            Actions = [new() { Text = "Reviewed advice" }], Blocks = [new() { LabSoilId = 5, Name = "North" }],
            SampleMatches = [new(5, 9, "North", "manual", "")] }).Replace("\"Photos\":null,", "");
        database.SoilReportStates.Add(new() { SurveyId = 44, TemplateId = 1, CurrentRevisionId = id, Status = "Approved" });
        database.SoilReportRevisions.Add(new() { Id = id, SurveyId = 44, Number = 7, DocumentJson = saved,
            SourceJson = JsonSerializer.Serialize(new SoilReportSource { Survey = new() { SurveyId = 44 } }) });
        await database.SaveChangesAsync();
        database.ChangeTracker.Clear();
        using var client = new HttpClient(new PhotoResponse());
        var service = new SoilReportService(database, null!, null!, NullLogger<SoilReportService>.Instance,
            _photos: new SoilReportPhotos(client, new Settings(), NullLogger<SoilReportPhotos>.Instance));
        var opened = (await service.Open(44, new("owner", "staff@example.test", false), "")).Document!;
        Assert.Equal(2, opened.ReportedPhotos.Count);
        Assert.Equal(id, opened.Id);
        Assert.Equal("Approved", opened.Status);
        Assert.Equal("Reviewed advice", Assert.Single(opened.Actions).Text);
        Assert.False(database.ChangeTracker.HasChanges());
        Assert.Equal(saved, (await database.SoilReportRevisions.AsNoTracking().SingleAsync()).DocumentJson);
        Assert.False(await database.SoilReportAudits.AnyAsync());
    }

    [Fact]
    public async Task Legacy_document_gets_photos_without_recalculation_and_snapshots_do_not_refetch()
    {
        // Two survey items share the same block. Only the saved match belongs in the gallery.
        var document = new SoilReportDocument { SurveyId = 44, Revision = 7, InputHash = "original", Status = "Approved",
            Blocks = [new() { LabSoilId = 5, Name = "North" }], SampleMatches = [new(5, 9, "North", "manual", "")],
            Actions = [new() { Text = "Keep this advice" }] };
        var source = new SoilReportSource { Survey = new() { SurveyId = 44 } };
        var handler = new PhotoResponse();
        using var client = new HttpClient(handler);
        var service = new SoilReportPhotos(client, new Settings(), NullLogger<SoilReportPhotos>.Instance);
        var saved = JsonSerializer.Serialize(document);
        await service.PopulateAsync(document, source);
        Assert.Equal(["First", "Second"], document.ReportedPhotos.Select(photo => photo.Comments));
        Assert.EndsWith("/Sample/9.a%20b.jpg", document.ReportedPhotos[0].Url);
        Assert.EndsWith("/Sample/9.b.jpg", document.ReportedPhotos[1].Url);
        var snapshot = JsonSerializer.Deserialize<SoilReportDocument>(JsonSerializer.Serialize(document))!;
        await service.PopulateAsync(snapshot, source);
        snapshot.Photos = [];
        await service.PopulateAsync(snapshot, source);
        Assert.Equal(1, handler.Calls);
        document.Photos = null;
        Assert.Equal(saved, JsonSerializer.Serialize(document));
    }

    [Fact]
    public void Before_match_snapshots_only_unique_soil_samples_are_safe()
    {
        var document = new SoilReportDocument { Blocks = [new() { LabSoilId = 5, BlockId = 12, Name = "North" }] };
        var source = new SoilReportSource();
        source.Survey.LabTestTypes.Add(new() { TestTypeId = 10, LabTestTypeId = 3 });
        source.Survey.Samples.Add(new() { ItemId = 9, BlockId = 12, TestTypeId = 3 });
        var photos = new List<SampleSurveyItemPhoto> { new() { ItemId = 9, FileName = "old.jpg" } };
        Assert.Single(SoilReportPhotos.Match(document, source, photos));
        source.Survey.Samples.Add(new() { ItemId = 10, BlockId = 12, TestTypeId = 3 });
        Assert.Empty(SoilReportPhotos.Match(document, source, photos));
    }

    private sealed class PhotoResponse : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.EndsWith("/survey/sample/photo/bysurvey/44", request.RequestUri!.AbsolutePath);
            Assert.Equal("Basic", request.Headers.Authorization?.Scheme);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new SampleSurveyItemPhoto[]
            {
                new() { ItemId = 9, FileName = "9.b.jpg", Comments = "Second", DisplayOrder = 2 },
                new() { ItemId = 8, FileName = "other.jpg" }, new() { ItemId = 9, FileName = "../invalid.jpg" },
                new() { ItemId = 9, FileName = "a b.jpg", Comments = "First", DisplayOrder = 1 }
            }) });
        }
    }

    private sealed class Settings : ISettingsService
    {
        public string GetSetting(string key) => throw new InvalidOperationException();
        public string GetEncryptedSetting(string key) => key == "TgsApiUrl" ? "https://localhost/" : "test";
    }
}
