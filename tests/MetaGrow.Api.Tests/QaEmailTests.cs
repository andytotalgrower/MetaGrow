using System.Net;
using System.Reflection;
using System.Text.Json;
using ApiModels;
using ApiModels.MetaGrow;
using Azure.Core;
using MetaGrow.Api.Data;
using MetaGrow.Api.Services.QaEmail;
using MetaGrow.Shared.Models;
using Metagen.Shared.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace MetaGrow.Api.Tests;

public sealed class QaEmailTests
{
    [Theory]
    [InlineData("banana", MetaGrowRoles.Admin)]
    [InlineData("multicrop", MetaGrowRoles.AgricultureManager)]
    [InlineData("soil", MetaGrowRoles.Agronomist)]
    public async Task Verified_owner_can_request_peer_QA_once_after_submission(string kind, string reviewerRole)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        var api = DispatchProxy.Create<ITgsApiService, Surveys>();
        var surveys = (Surveys)(object)api;
        foreach (var role in new[] { MetaGrowRoles.Agronomist, reviewerRole, "Grower" }.Distinct())
            db.Roles.Add(new IdentityRole(role) { Id = role });
        foreach (var (user, role) in new[] { ("owner", MetaGrowRoles.Agronomist), ("reviewer", reviewerRole), ("grower", "Grower") })
        {
            db.Users.Add(new() { Id = user, Email = $"{user}@example.test", EmailConfirmed = true });
            db.UserRoles.Add(new IdentityUserRole<string> { UserId = user, RoleId = role });
        }
        var revision = Guid.NewGuid();
        var state = new SoilReportState { SurveyId = 10, CurrentRevisionId = revision, Version = 1, Status = "Ready for QA" };
        db.SoilReportStates.Add(state);
        db.SoilReportRevisions.Add(new() { Id = revision, SurveyId = 10, DocumentJson = JsonSerializer.Serialize(new SoilReportDocument
            { Id = revision, PropertyName = "Test farm" }), SourceJson = JsonSerializer.Serialize(surveys.Source) });
        await db.SaveChangesAsync();
        var graph = new Graph();
        using var http = new HttpClient(graph);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
            { ["WebBaseUrl"] = "https://grow.example.test" }).Build();
        var service = new QaEmailService(db, api, new(http, new Credential(), config, NullLogger<QaMailbox>.Instance), TimeProvider.System);
        var options = await service.Handle(kind, 10, "owner", null);
        Assert.Equal("reviewer", Assert.Single(options.Recipients).Id);
        var version = kind == "soil" ? state.Version : surveys.Modified.Ticks;
        var request = new QaEmailRequest("reviewer", version);
        await Assert.ThrowsAsync<ArgumentException>(() => service.Handle(kind, 10, "owner", request));
        surveys.Status = MultiCropSurveyStatus.AwaitingQa;
        state.Status = "Awaiting QA";
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.Handle(kind, 10, "reviewer", request));
        await Assert.ThrowsAsync<ArgumentException>(() => service.Handle(kind, 10, "owner", request with { Version = version - 1 }));
        await Assert.ThrowsAsync<ArgumentException>(() => service.Handle(kind, 10, "owner", request with { RecipientId = "grower" }));

        // A definite rejection is retryable. A repeated click after acceptance cannot produce another message.
        Assert.Equal("Failed", (await service.Handle(kind, 10, "owner", request)).Outcome);
        graph.Status = HttpStatusCode.Accepted;
        Assert.Equal("Accepted", (await service.Handle(kind, 10, "owner", request)).Outcome);
        Assert.Equal("Accepted", (await service.Handle(kind, 10, "owner", request)).Outcome);
        Assert.Equal(2, graph.Calls);
        Assert.Equal("https://graph.microsoft.com/v1.0/users/donotreply@metagen.com.au/sendMail", Uri.UnescapeDataString(graph.Uri!));
        var message = JsonDocument.Parse(graph.Body!).RootElement.GetProperty("message");
        Assert.Contains("Owner", message.GetProperty("subject").GetString());
        Assert.Equal("owner@example.test", message.GetProperty("replyTo")[0].GetProperty("emailAddress").GetProperty("address").GetString());
        Assert.Equal("reviewer@example.test", message.GetProperty("toRecipients")[0].GetProperty("emailAddress").GetProperty("address").GetString());
        var path = kind == "soil" ? "samples/10/soil-report" : $"{kind}/10/report";
        Assert.Contains($"https://grow.example.test/surveys/{path}", message.GetProperty("body").GetProperty("content").GetString());
    }

    public class Surveys : DispatchProxy
    {
        public SoilReportSource Source { get; } = SoilReportTests.Source();
        public DateTime Modified { get; } = new(2026, 12, 8);
        public int Status { get; set; } = MultiCropSurveyStatus.InProgress;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch
        {
            nameof(ITgsApiService.GetActiveTgsStaff) => Task.FromResult<List<Staff>?>(Source.Survey.Agronomists),
            nameof(ITgsApiService.GetBananaSurveyEditor) => Task.FromResult<BananaSurveyEditorDto?>(new() { Agronomists = Source.Survey.Agronomists,
                Survey = new() { StatusId = Status, AgronomistId = 1, ModificationDate = Modified } }),
            nameof(ITgsApiService.GetMultiCropSurveyEditor) => Task.FromResult<MultiCropSurveyEditorDto?>(new() { Agronomists = Source.Survey.Agronomists,
                Survey = new() { StatusId = Status, AgronomistId = 1, ModificationDate = Modified } }),
            _ => throw new NotSupportedException(method.Name)
        };
    }

    // No mail or authentication leaves the test process.
    private sealed class Graph : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public string? Uri { get; private set; }
        public string? Body { get; private set; }
        public HttpStatusCode Status { get; set; } = HttpStatusCode.Forbidden;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            Uri = request.RequestUri!.AbsoluteUri;
            Body = await request.Content!.ReadAsStringAsync(token);
            return new(Status);
        }
    }

    private sealed class Credential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext context, CancellationToken token) => new("test", DateTimeOffset.MaxValue);
        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext context, CancellationToken token) => ValueTask.FromResult(GetToken(context, token));
    }
}
