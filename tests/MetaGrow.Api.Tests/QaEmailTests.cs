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
    [InlineData("banana", MetaGrowRoles.Admin, "monitor@example.test", 1, true)]
    [InlineData("multicrop", MetaGrowRoles.AgricultureManager, "monitor@example.test", 1, true)]
    [InlineData("soil", MetaGrowRoles.Agronomist, "monitor@example.test", 1, false)]
    [InlineData("banana", MetaGrowRoles.Agronomist, "monitor@example.test", 0, false)]
    [InlineData("multicrop", MetaGrowRoles.Agronomist, "REVIEWER@example.test", 1, false)]
    [InlineData("banana", MetaGrowRoles.Agronomist, "monitor@example.test", null, false)]
    public async Task Verified_owner_can_request_peer_QA_once_after_submission(string kind, string reviewerRole,
        string monitor, int? secondsUntilExpiry, bool expectCopy)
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
        // Freeze time so the exact expiry boundary is covered even after the monitoring period ends.
        var clock = new TestClock();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
        {
            ["WebBaseUrl"] = "https://grow.example.test",
            ["QaEmail:MonitoringBcc"] = monitor,
            ["QaEmail:MonitoringUntil"] = secondsUntilExpiry is int seconds ? clock.GetUtcNow().AddSeconds(seconds).ToString("O") : null
        }).Build();
        var service = new QaEmailService(db, api, new(http, new Credential(), config, NullLogger<QaMailbox>.Instance, clock), clock);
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
        // Only Graph receives the extra address, never the reviewer list, message body or receipt.
        var copies = message.GetProperty("bccRecipients").EnumerateArray().ToArray();
        if (expectCopy)
            Assert.Equal(monitor, Assert.Single(copies).GetProperty("emailAddress").GetProperty("address").GetString());
        else
            Assert.Empty(copies);
        Assert.DoesNotContain(monitor, message.GetProperty("body").GetProperty("content").GetString());
        Assert.Equal("reviewer@example.test", (await db.QaEmailReceipts.SingleAsync()).RecipientEmail);
        var path = kind == "soil" ? "samples/10/soil-report" : $"{kind}/10/report";
        var html = message.GetProperty("body").GetProperty("content").GetString()!;
        Assert.Contains($"href=\"https://grow.example.test/surveys/{path}\"", html);
        var attachments = message.GetProperty("attachments").EnumerateArray().ToArray();
        if (kind == "soil")
        {
            // The soil workflow retains its original text link and no image.
            Assert.Empty(attachments);
            Assert.Contains("Open Soil report #10", html);
            Assert.DoesNotContain("QA REQUEST", html);
            return;
        }

        // Match the rendered header to the actual inline attachment sent to Graph.
        var logo = Assert.Single(attachments);
        Assert.True(logo.GetProperty("isInline").GetBoolean());
        Assert.Equal("image/png", logo.GetProperty("contentType").GetString());
        Assert.NotEmpty(logo.GetProperty("contentBytes").GetBytesFromBase64());
        Assert.Contains($"src=\"cid:{logo.GetProperty("contentId").GetString()}\"", html);
        var report = kind == "banana" ? "Banana report #10" : "Multi-crop report #10";
        Assert.Contains($"{report} · Creek & <Hill>", message.GetProperty("subject").GetString());
        Assert.Contains(report, html);
        Assert.Contains("Creek &amp; &lt;Hill&gt;", html);
        Assert.Contains("Open report in MetaGrow</a>", html);
        Assert.Contains("Reply to this email to contact Owner", html);
        Assert.Contains("'Segoe UI',Arial,sans-serif", html);
    }

    private sealed class TestClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2027, 1, 15, 5, 0, 0, TimeSpan.Zero);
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
                Survey = new() { StatusId = Status, AgronomistId = 1, ModificationDate = Modified, PropertyName = "Creek & <Hill>" } }),
            nameof(ITgsApiService.GetMultiCropSurveyEditor) => Task.FromResult<MultiCropSurveyEditorDto?>(new() { Agronomists = Source.Survey.Agronomists,
                Survey = new() { StatusId = Status, AgronomistId = 1, ModificationDate = Modified, PropertyName = "Creek & <Hill>" } }),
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
