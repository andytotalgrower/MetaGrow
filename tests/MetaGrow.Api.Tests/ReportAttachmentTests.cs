using System.IO.Compression;
using System.Reflection;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using ApiModels.MetaGrow;
using Metagen.Shared.Services;
using MetaGrow.Api.Controllers;
using MetaGrow.Api.Data;
using MetaGrow.Api.Services;
using MetaGrow.Api.Services.SoilReports;
using MetaGrow.Shared.Models;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace MetaGrow.Api.Tests;

public sealed class ReportAttachmentTests
{
    [Fact]
    public async Task Survey_documents_before_template_selection_follow_the_first_report_without_reupload()
    {
        // A drop on the survey must work before any report exists, without forcing the lab workflow.
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        db.SoilReportDefinitions.AddRange(SoilReportDefinitionTests.SeedDefinitions());
        await db.SaveChangesAsync();
        var tgs = DispatchProxy.Create<ITgsApiService, SoilReportTests.SoilInputs>();
        var stub = (SoilReportTests.SoilInputs)(object)tgs;
        stub.SourceData = SoilReportTests.Source();
        var service = new SoilReportService(db, tgs, new(db), NullLogger<SoilReportService>.Instance);
        var actor = new SoilReportActor("owner", "owner@example.test", false);
        var change = new ReportAttachmentChange(Guid.Empty, 0, [new() { Title = "Blend", UploadIndex = 0, Share = true }]);
        var bytes = "%PDF-1.4 blend %%EOF"u8.ToArray();
        var pending = await service.SavePendingDocuments(10, change, [Upload("blend.pdf", bytes)], actor);
        var file = Assert.Single(pending.Items);
        Assert.Equal(file, Assert.Single((await service.SurveyDocuments(10)).Items));
        Assert.Empty((await service.SurveyDocuments(11)).Items);
        Assert.False(await db.SoilReportStates.AnyAsync());
        Assert.DoesNotContain(nameof(ITgsApiService.GetSoilReportSource), stub.Calls);
        var controller = new SoilReportsController(service, db);
        Assert.Equal(bytes, Assert.IsType<FileContentResult>(await controller.DownloadAttachments(10, Guid.Empty, file.Id)).FileContents);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.SavePendingDocuments(10, change, [], actor));

        await service.SaveSettings(new() { SurveyId = 10, TemplateId = 1, RegionId = 1 }, actor, "test");
        var report = (await service.Open(10, actor, "test")).Document!;
        Assert.Equal(file, Assert.Single(report.Attachments));
        Assert.False(await db.PendingSoilReportAttachments.AnyAsync());
        Assert.Equal(1, await db.ReportAttachmentFiles.CountAsync());
        Assert.IsType<NotFoundResult>(await controller.DownloadAttachments(10, Guid.Empty, file.Id));
        stub.Calls.Clear();
        var current = await service.SurveyDocuments(10);
        Assert.Equal(report.Id, current.RevisionId);
        Assert.Equal(file, Assert.Single(current.Items));
        Assert.Empty(stub.Calls);
        // An editor opened before the first calculation cannot create a second pending list.
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.SavePendingDocuments(10, change, [Upload("new.pdf", bytes)], actor));
        db.ChangeTracker.Clear();
        Assert.Equal(1, await db.ReportAttachmentFiles.CountAsync());
        Assert.False(await db.PendingSoilReportAttachments.AnyAsync());
    }

    [Fact]
    public async Task Multipart_upload_and_metadata_only_removal_work_over_HTTP()
    {
        // Exercise MVC's actual form binding, including the no-files request when removing the last item.
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseTestServer();
        builder.Services.AddControllers().AddApplicationPart(typeof(SoilReportsController).Assembly);
        builder.Services.AddDbContext<ApplicationDbContext>(options => options.UseSqlite(connection));
        builder.Services.AddScoped<SoilReportService>();
        builder.Services.AddScoped<SoilReportDefinitionStore>();
        builder.Services.AddSingleton(DispatchProxy.Create<ITgsApiService, SoilReportTests.SoilInputs>());
        builder.Services.AddAuthentication();
        await using var app = builder.Build();
        app.UseRouting();
        app.Use(async (context, next) =>
        {
            context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "staff"),
                new Claim(ClaimTypes.Email, "staff@example.test"), new Claim(ClaimTypes.Role, MetaGrowRoles.Agronomist)], "Test"));
            await next();
        });
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.Database.EnsureCreatedAsync();
        var revision = Guid.NewGuid();
        db.Users.Add(new() { Id = "staff" });
        db.SoilReportStates.Add(new() { SurveyId = 42, CurrentRevisionId = revision, RevisionNumber = 1 });
        db.SoilReportRevisions.Add(new() { Id = revision, SurveyId = 42, Number = 1, SourceJson = "{}",
            DocumentJson = JsonSerializer.Serialize(new SoilReportDocument { Id = revision, SurveyId = 42, Revision = 1 }) });
        await db.SaveChangesAsync();
        using var client = app.GetTestClient();
        const string path = "/soil-reports/42/attachments";
        var bytes = "%PDF-1.4 test %%EOF"u8.ToArray();
        using var upload = new MultipartFormDataContent();
        upload.Add(new ByteArrayContent(bytes), "files", "my blend.pdf");
        upload.Add(new StringContent(JsonSerializer.Serialize(new ReportAttachmentChange(revision, 0,
            [new() { Title = "Blend", UploadIndex = 0 }]))), "manifest");
        using var saved = await client.PostAsync(path, upload);
        saved.EnsureSuccessStatusCode();
        var workspace = (await saved.Content.ReadFromJsonAsync<SoilReportWorkspace>())!;
        var doc = workspace.Document!;
        var file = Assert.Single(doc.Attachments);
        Assert.Equal(bytes, await client.GetByteArrayAsync($"/soil-reports/42/revisions/{doc.Id}/attachments/{file.Id}"));
        using var remove = new MultipartFormDataContent();
        remove.Add(new StringContent(JsonSerializer.Serialize(new ReportAttachmentChange(doc.Id, workspace.Settings.Version, []))), "manifest");
        using var removed = await client.PostAsync(path, remove);
        removed.EnsureSuccessStatusCode();
        Assert.Empty((await removed.Content.ReadFromJsonAsync<SoilReportWorkspace>())!.Document!.Attachments);
    }

    [Fact]
    public async Task Approved_legacy_report_keeps_advice_and_links_pin_only_the_selected_documents()
    {
        // All persistence is isolated to this test. The TGS stub records any accidental regeneration.
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        db.Users.Add(new() { Id = "staff" });
        var revision = Guid.NewGuid();
        var original = JsonSerializer.Serialize(new SoilReportDocument { Id = revision, SurveyId = 42, Revision = 1,
            InputHash = "unchanged", Actions = [new() { Text = "Reviewed instructions" }],
            Blocks = [new() { LabSoilId = 7, Recommendations = [new() { Rate = 22, Overridden = true }] }] })
            .Replace("\"Attachments\":[],", "");
        db.SoilReportStates.Add(new() { SurveyId = 42, TemplateId = 1, CurrentRevisionId = revision, RevisionNumber = 1, Status = "Approved" });
        db.SoilReportRevisions.Add(new() { Id = revision, SurveyId = 42, Number = 1, DocumentJson = original,
            SourceJson = JsonSerializer.Serialize(new SoilReportSource { Template = new() { Settings = new() { TemplateId = 1 } } }) });
        db.SoilReportAudits.Add(new() { RevisionId = revision, SurveyId = 42, ActorId = "author", Action = "edit" });
        await db.SaveChangesAsync();
        var tgs = DispatchProxy.Create<ITgsApiService, SoilReportTests.SoilInputs>();
        var service = new SoilReportService(db, tgs, new(db), NullLogger<SoilReportService>.Instance);
        var actor = new SoilReportActor("staff", "staff@example.test", false);
        var files = new[] { Upload("blend.pdf", "%PDF-1.4 old %%EOF"u8.ToArray()), Upload("internal.docx", Office("word/document.xml")),
            Upload("blend.pdf", "%PDF-1.4 other %%EOF"u8.ToArray()) };
        var saved = await service.SaveAttachments(42, new(revision, 0, [
            new() { Title = "Blend", UploadIndex = 0, Share = true },
            new() { Title = "Pricing", UploadIndex = 1 },
            new() { Title = "Instructions", UploadIndex = 2, Share = true }]), files, actor);
        var doc = saved.Document!;
        Assert.Equal("Ready for QA", doc.Status);
        Assert.Equal("unchanged", doc.InputHash);
        Assert.Equal("Reviewed instructions", doc.Actions.Single().Text);
        Assert.Equal(22, doc.Blocks.Single().Recommendations.Single().Rate);
        Assert.Equal(original, (await db.SoilReportRevisions.FindAsync(revision))!.DocumentJson);
        Assert.Contains(await SoilReportService.Contributors(db, doc.Id), a => a.ActorId == "author");
        Assert.DoesNotContain(nameof(ITgsApiService.GetSoilReportSource), ((SoilReportTests.SoilInputs)(object)tgs).Calls);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.SaveAttachments(42, new(revision, 0, []), [], actor));

        var controller = new ReportSharesController(db, new ReportShareTokenService(new EphemeralDataProtectionProvider()))
        {
            ControllerContext = new() { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, actor.Id), new Claim(ClaimTypes.Email, actor.Email)], "Test")) } }
        };
        async Task<MetaGrowReportShareDto> Share() => Assert.IsType<MetaGrowReportShareDto>(Assert.IsType<OkObjectResult>(
            (await controller.Create(new() { ReportArea = MetaGrowReportAreas.Soil, SurveyId = 42, SoilRevisionId = doc.Id })).Result).Value);
        var share = await Share();
        var request = new MetaGrowReportShareResolveRequest { Token = share.Token! };
        // A creator whose preview excluded documents cannot accidentally expose them after a preference change.
        var omitted = Assert.IsType<MetaGrowReportShareDto>(Assert.IsType<OkObjectResult>((await controller.Create(new()
            { ReportArea = MetaGrowReportAreas.Soil, SurveyId = 42, SoilRevisionId = doc.Id }, false)).Result).Value);
        Assert.IsType<NotFoundResult>(await controller.DownloadAttachments(omitted.Id, new() { Token = omitted.Token! }, null));
        var hidden = new SoilReportSectionPreference();
        hidden.SetIncluded(SoilReportSection.SupportingDocuments, false);
        await new SoilReportSectionPreferenceStore(db).SaveAsync(actor.Id, 1, hidden);
        Assert.IsType<ConflictObjectResult>((await controller.Create(new()
            { ReportArea = MetaGrowReportAreas.Soil, SurveyId = 42, SoilRevisionId = doc.Id }, true)).Result);
        var noFiles = await Share();
        Assert.IsType<NotFoundResult>(await controller.DownloadAttachments(noFiles.Id, new() { Token = noFiles.Token! }, null));
        var access = Assert.IsType<SharedReportAccess>(Assert.IsType<OkObjectResult>((await controller.Resolve(share.Id, request)).Result).Value);
        Assert.Equal(["Blend", "Instructions"], access.SoilReport!.Attachments.Select(item => item.Title));
        Assert.IsType<NotFoundResult>(await controller.DownloadAttachments(share.Id, request, doc.Attachments[1].Id));
        Assert.IsType<NotFoundResult>(await controller.DownloadAttachments(share.Id, new() { Token = "invalid" }, null));

        // Replacement, removal and reorder cannot change the contents or order of an existing link.
        var next = await service.SaveAttachments(42, new(doc.Id, saved.Settings.Version, [
            new() { ExistingId = doc.Attachments[2].Id, Title = "Instructions", Share = true },
            new() { UploadIndex = 0, Title = "Updated blend", Share = true }]), [Upload("blend.xlsx", Office("xl/workbook.xml"))], actor);
        Assert.Equal(doc.Attachments[2].Id, next.Document!.Attachments[0].Id);
        Assert.IsType<NotFoundResult>(await controller.DownloadAttachments(share.Id, request, next.Document.Attachments[1].Id));
        var old = Assert.IsType<FileContentResult>(await controller.DownloadAttachments(share.Id, request, doc.Attachments[0].Id));
        Assert.Equal("%PDF-1.4 old %%EOF"u8.ToArray(), old.FileContents);
        var download = Assert.IsType<FileStreamResult>(await controller.DownloadAttachments(share.Id, request, null));
        using var zip = new ZipArchive(download.FileStream);
        Assert.Equal(["01 - blend.pdf", "02 - blend.pdf"], zip.Entries.Select(entry => entry.FullName));
        await controller.Revoke(share.Id);
        Assert.IsType<NotFoundResult>(await controller.DownloadAttachments(share.Id, request, null));
        Assert.IsType<NotFoundResult>(await controller.DownloadAttachments(share.Id, request, doc.Attachments[0].Id));
    }

    [Fact]
    public async Task Reject_cross_report_references_and_disguised_or_macro_files()
    {
        // Invalid requests fail before a file is staged for insertion.
        var store = new ReportAttachmentStore(null!);
        await Assert.ThrowsAsync<ArgumentException>(() => store.StageAsync([], [new() { ExistingId = Guid.NewGuid(), Title = "Other" }], [], "staff"));
        foreach (var file in new[] { Upload("bad.docx", "not an office file"u8.ToArray()), Upload("../bad.pdf", "%PDF-1 %%EOF"u8.ToArray()),
            Upload("bad.xlsx", Office("xl/workbook.xml", true)), Upload("bad.pdf", "fake"u8.ToArray()), Upload("bad.exe", [1]) })
            await Assert.ThrowsAsync<ArgumentException>(() => store.StageAsync([], [new() { Title = "Test", UploadIndex = 0 }], [file], "staff"));
    }

    private static IFormFile Upload(string name, byte[] bytes) => new FormFile(new MemoryStream(bytes), 0, bytes.Length, "files", name);

    // Minimal package structure for exercising the format checks without external fixtures.
    private static byte[] Office(string part, bool macro = false)
    {
        using var bytes = new MemoryStream();
        using (var archive = new ZipArchive(bytes, ZipArchiveMode.Create, true))
        {
            foreach (var name in new[] { "[Content_Types].xml", part })
            {
                using var entry = archive.CreateEntry(name).Open();
                entry.Write("<test/>"u8);
            }
            if (macro) archive.CreateEntry("xl/vbaProject.bin");
        }
        return bytes.ToArray();
    }
}
