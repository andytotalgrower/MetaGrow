using System.Reflection;
using System.Text.Json;
using ApiModels;
using ApiModels.MetaGrow;
using MetaGrow.Api.Data;
using MetaGrow.Api.Services.ReportReminders;
using MetaGrow.Api.Services.SoilReports;
using MetaGrow.Shared.Models;
using Metagen.Shared.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace MetaGrow.Api.Tests;

public sealed class ReportReminderDeliveryTests
{
    [Theory]
    [InlineData("2026-12-07T20:29:59Z", "2026-12-07T05:30:00Z")]
    [InlineData("2026-12-07T20:30:00Z", "2026-12-07T20:30:00Z")]
    [InlineData("2026-12-08T05:30:00Z", "2026-12-08T05:30:00Z")]
    public void Slots_follow_Brisbane_wall_time(string now, string expected) =>
        Assert.Equal(DateTimeOffset.Parse(expected).UtcDateTime, ReportReminderService.LatestSlotUtc(DateTimeOffset.Parse(now).UtcDateTime));

    [Fact]
    public async Task Digest_keeps_fixed_cutoff_and_retries_only_failed_recipients()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        var clock = new TestClock { Now = DateTimeOffset.Parse("2026-12-07T20:25:00Z") };
        var cutoff = clock.Now.UtcDateTime.AddDays(-7);
        AddReport(db, 1, "Awaiting QA", cutoff);
        AddReport(db, 2, "Approved", cutoff.AddTicks(-1));
        var sent = AddReport(db, 3, "Approved", cutoff.AddHours(1));
        db.Add(new SoilReportDelivery { RevisionId = sent, Sent = true });
        foreach (var role in MetaGrowRoles.All) db.Roles.Add(new() { Id = role, Name = role });
        AddUser(db, "admin", true, MetaGrowRoles.Admin, MetaGrowRoles.Agronomist);
        AddUser(db, "manager", true, MetaGrowRoles.AgricultureManager);
        AddUser(db, "agronomist", true, MetaGrowRoles.Agronomist);
        AddUser(db, "unconfirmed", false, MetaGrowRoles.Admin);
        AddUser(db, "accountant", true, MetaGrowRoles.Accountant);
        await db.SaveChangesAsync();
        var api = DispatchProxy.Create<ITgsApiService, SurveyApi>();
        var transport = (SurveyApi)api;
        // Much older surveys remain actionable, even if a soil record has the same numeric ID.
        transport.Surveys.AddRange([new() { SurveyId = 1, Area = IncompleteSurveyArea.Banana, StatusId = 20, SurveyDate = new(2017, 1, 1), PropertyName = "A&B" },
            new() { SurveyId = 2, Area = IncompleteSurveyArea.MultiCrop, StatusId = 30, SurveyDate = new(2018, 1, 1) }]);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
            { ["WebBaseUrl"] = "https://portal.test", ["ReportReminders:Enabled"] = "true" }).Build();
        var mail = new TestMail();
        var service = new ReportReminderService(db, new(db, api, config), mail, config, clock, NullLogger<ReportReminderService>.Instance);
        await service.TickAsync(default);
        Assert.Empty(mail.Accepted);
        clock.Now = clock.Now.AddMinutes(5);
        await service.TickAsync(default);
        Assert.Equal(2, mail.Accepted.Count);
        clock.Now = clock.Now.AddMinutes(11);
        await service.TickAsync(default);
        await service.TickAsync(default);
        Assert.Equal(new[] { "admin@test.invalid", "agronomist@test.invalid", "manager@test.invalid" }, mail.Accepted.Order().ToArray());
        var morning = await db.ReportReminderRuns.SingleAsync();
        Assert.Contains("2 awaiting QA, 1 ready to send", morning.Subject);
        Assert.Contains("A&amp;B", morning.Html);
        foreach (var path in new[] { "/surveys/banana/1/report", "/surveys/multicrop/2/report", "/surveys/samples/1/soil-report" })
            Assert.Contains("https://portal.test" + path, morning.Html);
        Assert.DoesNotContain("/surveys/samples/2/", morning.Html);
        Assert.DoesNotContain("/surveys/samples/3/", morning.Html);
        // An item that qualified at launch remains on the digest weeks later.
        db.ChangeTracker.Clear();
        clock.Now = clock.Now.AddDays(21);
        await service.TickAsync(default);
        Assert.Equal(2, await db.ReportReminderRuns.CountAsync());
        Assert.Equal(morning.Html, (await db.ReportReminderRuns.OrderByDescending(r => r.SlotUtc).FirstAsync()).Html);
        Assert.Equal(cutoff, (await db.ReportReminderSchedules.SingleAsync()).LaunchUtc.AddDays(-7));
    }

    [Fact]
    public async Task Qa_only_email_omits_the_delivery_stage_and_empty_report_types()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        var api = DispatchProxy.Create<ITgsApiService, SurveyApi>();
        ((SurveyApi)api).Surveys.Add(new() { SurveyId = 7, Area = IncompleteSurveyArea.MultiCrop, StatusId = MultiCropSurveyStatus.AwaitingQa });
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["WebBaseUrl"] = "https://portal.test" }).Build();

        var (subject, html) = await new ReportReminderDigest(db, api, config).BuildAsync(DateTime.UtcNow.AddDays(-7), default);
        Assert.Equal("MetaGrow reminders — 1 awaiting QA", subject);
        Assert.Contains("<h2>Awaiting QA (1)</h2>", html);
        Assert.Contains("<h3>Multi-crop surveys (1)</h3>", html);
        Assert.Contains("https://portal.test/surveys/multicrop/7/report", html);
        Assert.DoesNotContain("Ready to send", html);
        Assert.DoesNotContain("Banana", html);
        Assert.DoesNotContain("Soil", html);
    }

    [Fact]
    public async Task Preview_uses_only_the_test_mailbox_and_live_launch_has_its_own_cutoff()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        var clock = new TestClock { Now = DateTimeOffset.Parse("2026-12-07T20:30:12Z") };
        AddReport(db, 9, "Approved", clock.Now.UtcDateTime.AddDays(-6));
        db.Roles.Add(new() { Id = MetaGrowRoles.Admin, Name = MetaGrowRoles.Admin });
        AddUser(db, "admin", true, MetaGrowRoles.Admin);
        await db.SaveChangesAsync();
        var api = DispatchProxy.Create<ITgsApiService, SurveyApi>();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
            { ["WebBaseUrl"] = "https://portal.test", ["ReportReminders:PreviewRecipient"] = "preview@test.invalid" }).Build();
        var mail = new TestMail();
        var service = new ReportReminderService(db, new(db, api, config), mail, config, clock, NullLogger<ReportReminderService>.Instance);
        await service.TickAsync(default);
        Assert.Empty(await db.ReportReminderSchedules.ToListAsync());
        config["ReportReminders:Enabled"] = "true";
        await service.TickAsync(default);
        Assert.Equal("preview@test.invalid", Assert.Single(mail.Accepted));
        Assert.Equal("MetaGrow reminders — 1 ready to send", mail.LastSubject);
        Assert.Contains("<h2>Ready to send to client (1)</h2>", mail.LastBody);
        Assert.DoesNotContain("Awaiting QA", mail.LastBody);

        // The previewed report is outside the live cutoff. A failed read must not announce an empty queue.
        clock.Now = clock.Now.AddDays(3);
        config["ReportReminders:PreviewRecipient"] = "";
        ((SurveyApi)api).SurveyReadError = "Survey queue unavailable";
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.TickAsync(default));
        Assert.Single(mail.Accepted);
        Assert.False(await db.ReportReminderRuns.AnyAsync(r => r.Mode == "live"));
        ((SurveyApi)api).SurveyReadError = null;
        await service.TickAsync(default);
        await service.TickAsync(default);
        Assert.Equal(clock.Now.UtcDateTime, (await db.ReportReminderSchedules.FindAsync("live"))!.LaunchUtc);
        Assert.Equal(new[] { "preview@test.invalid", "admin@test.invalid" }, mail.Accepted.ToArray());
        Assert.Equal("MetaGrow reminders — Nothing awaiting action", mail.LastSubject);
        Assert.Equal("<p>There is nothing awaiting action.</p>", mail.LastBody);
        // Moving historic soil work back into a live delivery stage makes it actionable again.
        db.Add(new SoilReportAudit { SurveyId = 9, RevisionId = (await db.SoilReportStates.SingleAsync()).CurrentRevisionId,
            Action = "reopen-delivery", Status = "Approved", OccurredUtc = clock.Now.UtcDateTime });
        await db.SaveChangesAsync();
        clock.Now = clock.Now.AddHours(9);
        await service.TickAsync(default);
        Assert.Equal(new[] { "preview@test.invalid", "admin@test.invalid", "admin@test.invalid" }, mail.Accepted.ToArray());
        Assert.Contains("https://portal.test/surveys/samples/9/soil-report", mail.LastBody);
    }

    [Fact]
    public async Task Delivery_links_both_directions_and_recovers_without_repeating_QA()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        var revision = AddReport(db, 7, "Approved", DateTime.UtcNow);
        await db.SaveChangesAsync();
        var api = DispatchProxy.Create<ITgsApiService, SurveyApi>();
        var transport = (SurveyApi)api;
        var service = new SoilReportService(db, api, new(db), NullLogger<SoilReportService>.Instance);
        var actor = new SoilReportActor("staff", "staff@test.invalid", false);
        transport.Offline = true;
        var result = await service.SetReportDelivery(7, new(revision, 1, true), actor, "staff-token");
        Assert.True(result.SentToClient && result.SurveyDeliveryPending);
        transport.Offline = false;
        var instruction = await db.SoilReportDeliveries.AsNoTracking().SingleAsync();
        // A pending delivery cannot advance Chemistry past missing lab work or peer QA.
        transport.Editor.Nutrition!.ReportStatusId = MultiCropSurveyStatus.InProgress;
        Assert.Null(await service.SyncDelivery(revision, "staff-token", actor.Id, instruction.ChangedUtc));
        Assert.True((await db.SoilReportDeliveries.AsNoTracking().SingleAsync()).SyncPending);
        Assert.Equal(MultiCropSurveyStatus.InProgress, transport.Editor.Nutrition.ReportStatusId);
        transport.Editor.Nutrition.ReportStatusId = MultiCropSurveyStatus.ReadyToSend;
        Assert.NotNull(await service.SyncDelivery(revision, "staff-token", actor.Id, instruction.ChangedUtc));
        Assert.False((await db.SoilReportDeliveries.AsNoTracking().SingleAsync()).SyncPending);
        Assert.Equal(MultiCropSurveyStatus.Complete, transport.Editor.Nutrition!.ReportStatusId);
        await service.SetChemistryDelivery(7, new() { Category = SampleSurveyCategory.Nutrition,
            Action = SampleSurveyWorkflowAction.ReopenForSending }, actor, "staff-token");
        Assert.False((await db.SoilReportDeliveries.AsNoTracking().SingleAsync()).Sent);
        await service.SetChemistryDelivery(7, new() { Category = SampleSurveyCategory.Nutrition,
            Action = SampleSurveyWorkflowAction.MarkSent }, actor, "staff-token");
        Assert.True((await db.SoilReportDeliveries.AsNoTracking().SingleAsync()).Sent);
        Assert.Equal(2, await db.SoilReportAudits.CountAsync(a => a.Action == "mark-sent" && a.ActorId == actor.Id));
        Assert.Single(await db.SoilReportAudits.Where(a => a.Action == "reopen-delivery").ToListAsync());
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.SetReportDelivery(7, new(Guid.NewGuid(), 1, true), actor, "staff-token"));
        var latest = await service.Open(7, actor, "staff-token");
        Assert.True(latest.SentToClient);
        var replacement = await service.Transition(7, new() { Action = "return", Note = "Prepare an amended client report.",
            ExpectedVersion = latest.Settings.Version, ExpectedRevisionId = revision }, actor, "staff-token");
        Assert.NotEqual(revision, replacement.Document!.Id);
        Assert.False(replacement.SentToClient);
        Assert.True((await db.SoilReportDeliveries.AsNoTracking().SingleAsync()).Sent);
    }

    private static Guid AddReport(ApplicationDbContext db, int id, string status, DateTime entered)
    {
        var key = Guid.NewGuid();
        db.Add(new SoilReportState { SurveyId = id, CurrentRevisionId = key, Status = status, Version = 1, RevisionNumber = 1 });
        db.Add(new SoilReportRevision { Id = key, SurveyId = id, Number = 1, SourceJson = "{}", DocumentJson =
            JsonSerializer.Serialize(new SoilReportDocument { Id = key, SurveyId = id, PropertyName = $"Farm {id}", SurveyDate = entered.AddYears(-1) }) });
        db.Add(new SoilReportAudit { RevisionId = key, SurveyId = id, Action = status == "Approved" ? "approve" : "submit", Status = status, OccurredUtc = entered });
        return key;
    }

    private static void AddUser(ApplicationDbContext db, string id, bool confirmed, params string[] roles)
    {
        db.Users.Add(new() { Id = id, Email = id + "@test.invalid", EmailConfirmed = confirmed });
        foreach (var role in roles) db.UserRoles.Add(new IdentityUserRole<string> { UserId = id, RoleId = role });
    }

    public class SurveyApi : DispatchProxy
    {
        public List<IncompleteSurveySummaryDto> Surveys { get; } = [];
        public string? SurveyReadError { get; set; }
        public bool Offline { get; set; }
        public SampleSurveyEditorDto Editor { get; } = new() { SurveyId = 7,
            Nutrition = new() { ReportStatusId = MultiCropSurveyStatus.ReadyToSend } };
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method!.Name)
            {
                case "get_ErrorMessage": return SurveyReadError;
                case nameof(ITgsApiService.GetIncompleteSurveySummaries): return Task.FromResult(Surveys);
                case nameof(ITgsApiService.GetSampleSurveyEditor): return Task.FromResult(Offline ? null : Editor);
                case nameof(ITgsApiService.GetActiveTgsStaff): return Task.FromResult(new List<Staff>());
                case nameof(ITgsApiService.TransitionSampleSurvey):
                    var change = (SampleSurveyTransitionRequest)args![1]!;
                    Assert.Equal(SampleSurveyCategory.Nutrition, change.Category);
                    Assert.Equal("staff-token", args[2]);
                    Editor.Nutrition!.ReportStatusId = SampleSurveyWorkflow.GetTargetStatus(Editor.Nutrition.ReportStatusId, change.Action)!.Value;
                    return Task.FromResult(Editor);
                default: throw new NotSupportedException(method.Name);
            }
        }
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class TestMail : IGraphMailService
    {
        public List<string> Accepted { get; } = [];
        public string LastSubject { get; private set; } = "";
        public string LastBody { get; private set; } = "";
        private bool _failedOnce;
        public bool IsConfigured => true;
        public Task SendMailAsync(IEnumerable<string> to, string subject, string htmlBody, IEnumerable<string>? cc = null,
            bool saveToSentItems = false, IDictionary<string, byte[]>? attachments = null, CancellationToken cancellationToken = default)
        {
            var address = Assert.Single(to);
            if (address == "manager@test.invalid" && !_failedOnce) { _failedOnce = true; throw new HttpRequestException("Transient failure"); }
            Accepted.Add(address);
            LastSubject = subject;
            LastBody = htmlBody;
            return Task.CompletedTask;
        }
    }
}
