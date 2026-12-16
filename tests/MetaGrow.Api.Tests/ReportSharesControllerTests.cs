using MetaGrow.Shared.Models;
using System.Security.Claims;
using ApiModels.MetaGrow;
using MetaGrow.Api.Controllers;
using MetaGrow.Api.Data;
using MetaGrow.Api.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace MetaGrow.Api.Tests;

public sealed class ReportSharesControllerTests
{
    [Fact]
    public async Task Shared_soil_sections_follow_the_creator_and_the_linked_revisions_template_without_changing_saved_content()
    {
        // Real persistence stays in an isolated in-memory database; share resolution reads existing preferences only.
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        await using var database = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
        await database.Database.EnsureCreatedAsync();
        database.Users.AddRange(new ApplicationUser { Id = "reviewer" }, new ApplicationUser { Id = "viewer" });
        var revisionId = Guid.NewGuid();
        var documentJson = System.Text.Json.JsonSerializer.Serialize(new SoilReportDocument { Id = revisionId, SurveyId = 44,
            Blocks = [new() { LabSoilId = 1 }, new() { LabSoilId = 2, Excluded = true }],
            Photos = [new(1, "North", "1.jpg", "Visible"), new(2, "South", "2.jpg", "Excluded")],
            BiologicalProducts = [new(Guid.NewGuid(), "Setbest", "Apple", "Flowering", [1], "Reviewed advice", null, true)] });
        database.SoilReportStates.Add(new() { SurveyId = 44, TemplateId = 20, CurrentRevisionId = revisionId });
        database.SoilReportRevisions.Add(new() { Id = revisionId, SurveyId = 44, Number = 1, DocumentJson = documentJson,
            SourceJson = System.Text.Json.JsonSerializer.Serialize(new SoilReportSource { Template = new() { Settings = new() { TemplateId = 20 } } }) });
        await database.SaveChangesAsync();
        var store = new SoilReportSectionPreferenceStore(database);
        var creator = new SoilReportSectionPreference { HiddenSections = [SoilReportSection.History, SoilReportSection.BalanceRecommendations],
            SectionOrder = [SoilReportSection.Cover, SoilReportSection.Notes, SoilReportSection.Summary] };
        await store.SaveAsync("reviewer", 20, creator);
        await store.SaveAsync("viewer", 20, new() { HiddenSections = [SoilReportSection.Summary] });
        var controller = Controller(database);
        var share = Assert.IsType<MetaGrowReportShareDto>(Assert.IsType<OkObjectResult>((await controller.Create(new()
            { SurveyId = 44, ReportArea = MetaGrowReportAreas.Soil, SoilRevisionId = revisionId })).Result).Value);
        // The viewer and a later template change must never replace the linked report creator's presentation settings.
        controller.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "viewer")], "Test"));
        (await database.SoilReportStates.SingleAsync()).TemplateId = 99; await database.SaveChangesAsync();
        var access = Assert.IsType<SharedReportAccess>(Assert.IsType<OkObjectResult>((await controller.Resolve(share.Id, new() { Token = share.Token! })).Result).Value);
        Assert.Equal(creator.HiddenSections, access.SoilSections!.HiddenSections);
        Assert.Equal(creator.OrderedSections, access.SoilSections.OrderedSections);
        Assert.Single(access.SoilReport!.BiologicalProducts);
        Assert.Equal("Visible", Assert.Single(access.SoilReport.Photos!).Comments);
        creator.SetIncluded(SoilReportSection.Photos, false);
        creator.SetIncluded(SoilReportSection.BiologicalProducts, false);
        creator.SetIncluded(SoilReportSection.BalanceRecommendations, true);
        creator.SetIncluded(SoilReportSection.StatusOverview, false); await store.SaveAsync("reviewer", 20, creator);
        access = Assert.IsType<SharedReportAccess>(Assert.IsType<OkObjectResult>((await controller.Resolve(share.Id, new() { Token = share.Token! })).Result).Value);
        Assert.False(access.SoilSections!.Includes(SoilReportSection.StatusOverview));
        Assert.Empty(access.SoilReport!.BiologicalProducts);
        Assert.Empty(access.SoilReport.Photos!);
        // A previously issued unversioned link remains photo-free even if the creator enables photos.
        creator.SetIncluded(SoilReportSection.Photos, true);
        await store.SaveAsync("reviewer", 20, creator);
        var oldShare = await database.ReportShares.SingleAsync();
        oldShare.TokenHash = new ReportShareTokenService(new EphemeralDataProtectionProvider()).HashToken("old-link");
        await database.SaveChangesAsync();
        access = Assert.IsType<SharedReportAccess>(Assert.IsType<OkObjectResult>((await controller.Resolve(share.Id, new() { Token = "old-link" })).Result).Value);
        Assert.Empty(access.SoilReport!.Photos!);
        Assert.Equal(documentJson, (await database.SoilReportRevisions.SingleAsync()).DocumentJson);
    }

    [Theory]
    [InlineData("Editing", true, true)]
    [InlineData("Editing", true, false)]
    [InlineData("Editing", false, true)]
    [InlineData("Ready for QA", true, true)]
    [InlineData("Ready for QA", true, false)]
    [InlineData("Ready for QA", false, true)]
    [InlineData("Awaiting QA", true, true)]
    [InlineData("Awaiting QA", true, false)]
    [InlineData("Awaiting QA", false, true)]
    [InlineData("Approved", true, true)]
    [InlineData("Approved", true, false)]
    [InlineData("Approved", false, true)]
    public async Task Soil_links_work_at_every_status_and_keep_the_original_revision_after_later_edits(string status, bool soil, bool tissue)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        await using var database = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
        await database.Database.EnsureCreatedAsync();
        var revisionId = Guid.NewGuid();
        var document = new SoilReportDocument { Id = revisionId, SurveyId = 44, Revision = 1, PropertyName = "Frozen farm", Trace = [new() { Rule = "internal" }], DefinitionSnapshot = [new() { Key = "internal" }],
            Options = new() { IncludeSoil = soil, IncludeTissue = tissue },
            SampleMatches = [new(1, 2, "North", "manual", "Internal confirmation", "reviewer", "reviewer@example.test")],
            Tissue = new() { Samples = [new() { LabTissueId = 1, BlockName = "North", Values = new() { ["NitrogenPc"] = new() { Value = 3.6 } } }],
                Matches = [new(1, 3, "North", "manual", "Internal tissue confirmation", "reviewer", "reviewer@example.test")] } };
        var state = new SoilReportState { SurveyId = 44, Version = 7, CurrentRevisionId = revisionId, Status = status };
        var evidence = new BiologicalEvidence("internal-edition", new("Evergrow", "Cane", "Planting", "Source wording", "Internal source"),
            new(2026, 12, 8), [], "Weather point", "Calendar", "Rainfall");
        var biological = new BiologicalSuggestion(Guid.NewGuid(), "Evergrow", "Cane", "Planting", [1], "Reviewed wording", evidence, true);
        document.BiologicalProducts = [biological, biological with { Accepted = false, Text = "Dismissed advice" }];
        database.SoilReportStates.Add(state);
        database.SoilReportRevisions.Add(new() { Id = revisionId, SurveyId = 44, Number = 1, DocumentJson = System.Text.Json.JsonSerializer.Serialize(document) });
        // Snapshots are created in Editing; later QA status is recorded against the same revision.
        database.SoilReportAudits.Add(new() { SurveyId = 44, RevisionId = revisionId, Action = status == "Approved" ? "approve" : "calculate", Status = status });
        await database.SaveChangesAsync();
        var controller = new ReportSharesController(database, new ReportShareTokenService(new EphemeralDataProtectionProvider()))
        { ControllerContext = new() { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "reviewer"), new Claim(ClaimTypes.Email, "reviewer@example.test")], "Test")) } } };
        var request = new MetaGrowReportShareCreateRequest { SurveyId = 44, ReportArea = MetaGrowReportAreas.Soil, SoilRevisionId = revisionId };
        var share = Assert.IsType<MetaGrowReportShareDto>(Assert.IsType<OkObjectResult>((await controller.Create(request)).Result).Value);
        Assert.Equal(status, state.Status);
        Assert.Equal(7, state.Version); // Sharing never advances the workflow or invalidates the editor.
        Assert.Single(await database.SoilReportAudits.ToListAsync());
        state.Status = "Editing"; state.CurrentRevisionId = Guid.NewGuid(); await database.SaveChangesAsync();
        var access = Assert.IsType<SharedReportAccess>(Assert.IsType<OkObjectResult>((await controller.Resolve(share.Id, new() { Token = share.Token! })).Result).Value);
        Assert.Equal(revisionId, access.SoilReport!.Id); Assert.Equal(status, access.SoilReport.Status);
        // Public rendering must honour the exact material choices saved in the linked revision.
        Assert.Equal(soil, access.SoilReport.Options.IncludeSoil); Assert.Equal(tissue, access.SoilReport.Options.IncludeTissue);
        Assert.Empty(access.SoilReport.Trace); Assert.Empty(access.SoilReport.DefinitionSnapshot);
        Assert.Empty(access.SoilReport.SampleMatches);
        if (soil)
        {
            var publicProduct = Assert.Single(access.SoilReport.BiologicalProducts);
            Assert.Equal("Reviewed wording", publicProduct.Text);
            Assert.Null(publicProduct.Evidence);
            // Check the wire representation as well as the deserialized object.
            Assert.False(System.Text.Json.JsonSerializer.SerializeToElement(publicProduct).TryGetProperty("Evidence", out _));
        }
        else Assert.Empty(access.SoilReport.BiologicalProducts);
        // Clients receive the frozen tissue reading without internal matching reasons or staff attribution.
        Assert.Empty(access.SoilReport.Tissue.Matches);
        Assert.Equal(3.6, Assert.Single(access.SoilReport.Tissue.Samples).Values["NitrogenPc"].Value);
        Assert.IsType<BadRequestObjectResult>((await controller.Create(request)).Result);
        Assert.IsType<NotFoundResult>((await controller.Resolve(share.Id, new() { Token = "wrong token" })).Result);
        await controller.Revoke(share.Id);
        Assert.IsType<NotFoundResult>((await controller.Resolve(share.Id, new() { Token = share.Token! })).Result);
    }

    [Fact]
    public async Task Shared_soil_status_uses_its_own_revision_audit_and_does_not_invent_approval()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        await using var database = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
        await database.Database.EnsureCreatedAsync();
        var revisionId = Guid.NewGuid();
        database.SoilReportStates.Add(new() { SurveyId = 44, CurrentRevisionId = revisionId });
        database.SoilReportRevisions.Add(new() { Id = revisionId, SurveyId = 44, Number = 1,
            DocumentJson = System.Text.Json.JsonSerializer.Serialize(new SoilReportDocument { Id = revisionId, SurveyId = 44, Status = "Editing" }) });
        await database.SaveChangesAsync();
        var controller = Controller(database);
        var share = Assert.IsType<MetaGrowReportShareDto>(Assert.IsType<OkObjectResult>((await controller.Create(new()
            { SurveyId = 44, ReportArea = MetaGrowReportAreas.Soil, SoilRevisionId = revisionId })).Result).Value);
        // An older snapshot without audit rows keeps its stored status instead of being labelled Approved.
        foreach (var status in new[] { "Editing", "Ready for QA", "Awaiting QA", "Approved" })
        {
            if (status != "Editing")
            {
                database.SoilReportAudits.Add(new() { SurveyId = 44, RevisionId = revisionId, Action = status == "Approved" ? "approve" : "submit", Status = status });
                await database.SaveChangesAsync();
            }
            var access = Assert.IsType<SharedReportAccess>(Assert.IsType<OkObjectResult>((await controller.Resolve(share.Id, new() { Token = share.Token! })).Result).Value);
            Assert.Equal(status, access.SoilReport!.Status);
        }
        // Later edits to a different revision cannot replace this revision's content or status.
        database.SoilReportAudits.Add(new() { SurveyId = 44, RevisionId = Guid.NewGuid(), Action = "return", Status = "Editing" });
        await database.SaveChangesAsync();
        var approved = Assert.IsType<SharedReportAccess>(Assert.IsType<OkObjectResult>((await controller.Resolve(share.Id, new() { Token = share.Token! })).Result).Value);
        Assert.Equal("Approved", approved.SoilReport!.Status);
    }

    [Fact]
    public async Task Soil_sharing_still_rejects_missing_stale_and_unrelated_revisions()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        await using var database = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
        await database.Database.EnsureCreatedAsync();
        var missingId = Guid.NewGuid();
        var state = new SoilReportState { SurveyId = 44, CurrentRevisionId = missingId };
        database.SoilReportStates.Add(state); await database.SaveChangesAsync();
        var controller = Controller(database);
        foreach (var revisionId in new Guid?[] { null, Guid.Empty, Guid.NewGuid(), missingId })
            Assert.IsType<BadRequestObjectResult>((await controller.Create(new()
                { SurveyId = 44, ReportArea = MetaGrowReportAreas.Soil, SoilRevisionId = revisionId })).Result);
        // Even a matching state pointer cannot grant a link to a different survey's revision.
        database.SoilReportStates.Add(new() { SurveyId = 45 });
        database.SoilReportRevisions.Add(new() { Id = missingId, SurveyId = 45, Number = 1, DocumentJson = "{}" });
        await database.SaveChangesAsync();
        Assert.IsType<BadRequestObjectResult>((await controller.Create(new()
            { SurveyId = 44, ReportArea = MetaGrowReportAreas.Soil, SoilRevisionId = missingId })).Result);
        Assert.Empty(await database.ReportShares.ToListAsync());
    }

    [Fact]
    public async Task Permanent_share_can_be_resolved_counted_and_revoked()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options;
        await using var database = new ApplicationDbContext(options);
        await database.Database.EnsureCreatedAsync();

        var tokenService = new ReportShareTokenService(new EphemeralDataProtectionProvider());
        var controller = new ReportSharesController(database, tokenService)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                    [
                        new Claim(ClaimTypes.NameIdentifier, "user-1"),
                        new Claim(ClaimTypes.Email, "agronomist@example.com")
                    ], "Test"))
                }
            }
        };

        var createdResult = await controller.Create(new MetaGrowReportShareCreateRequest
        {
            SurveyId = 57646,
            ReportArea = MetaGrowReportAreas.Banana,
            Name = "Farm hands"
        });
        var created = Assert.IsType<MetaGrowReportShareDto>(
            Assert.IsType<OkObjectResult>(createdResult.Result).Value);
        Assert.NotNull(created.Token);
        Assert.Null(created.RevokedUtc);
        Assert.Equal(MetaGrowReportAreas.Banana, created.ReportArea);

        var resolvedResult = await controller.Resolve(created.Id,
            new MetaGrowReportShareResolveRequest { Token = created.Token });
        var resolved = Assert.IsType<SharedReportAccess>(
            Assert.IsType<OkObjectResult>(resolvedResult.Result).Value);
        Assert.Equal(57646, resolved.SurveyId);
        Assert.Equal(MetaGrowReportAreas.Banana, resolved.ReportArea);

        // Existing links follow their creator's branding even when private previews are enabled.
        database.Users.Add(new ApplicationUser { Id = "user-1" });
        await database.SaveChangesAsync();
        var preferences = new UserPreferenceStore(database);
        await preferences.SaveReportBrandAsync("user-1", ReportBrandPreference._tgs);
        await preferences.SavePreviewFeaturesAsync("user-1", true);
        controller.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity());
        var brandedResult = await controller.Resolve(created.Id, new MetaGrowReportShareResolveRequest { Token = created.Token });
        var branded = Assert.IsType<SharedReportAccess>(Assert.IsType<OkObjectResult>(brandedResult.Result).Value);
        Assert.Equal(ReportBrandPreference._tgs, branded.BrandKey);

        database.ChangeTracker.Clear();
        var persisted = await database.ReportShares.SingleAsync();
        Assert.Equal(2, persisted.ViewCount);
        Assert.NotNull(persisted.LastViewedUtc);

        Assert.IsType<NoContentResult>(await controller.Revoke(created.Id));
        var revokedResult = await controller.Resolve(created.Id,
            new MetaGrowReportShareResolveRequest { Token = created.Token });
        Assert.IsType<NotFoundResult>(revokedResult.Result);
    }

    [Fact]
    public async Task Survey_ids_are_scoped_by_report_area()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options;
        await using var database = new ApplicationDbContext(options);
        await database.Database.EnsureCreatedAsync();

        database.ReportShares.AddRange(
            Share(MetaGrowReportAreas.MultiCrop),
            Share(MetaGrowReportAreas.Banana));
        await database.SaveChangesAsync();

        var controller = new ReportSharesController(
            database,
            new ReportShareTokenService(new EphemeralDataProtectionProvider()));

        var result = await controller.GetForSurvey(42, MetaGrowReportAreas.Banana);
        var shares = Assert.IsType<MetaGrowReportShareDto[]>(
            Assert.IsType<OkObjectResult>(result.Result).Value);

        var share = Assert.Single(shares);
        Assert.Equal(MetaGrowReportAreas.Banana, share.ReportArea);
    }

    // Use the same authenticated staff identity for the draft and stale-revision sharing checks.
    private static ReportSharesController Controller(ApplicationDbContext database) =>
        new(database, new ReportShareTokenService(new EphemeralDataProtectionProvider()))
        {
            ControllerContext = new() { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, "reviewer"), new Claim(ClaimTypes.Email, "reviewer@example.test")], "Test")) } }
        };

    private static ReportShare Share(string reportArea) => new()
    {
        Id = Guid.NewGuid(),
        SurveyId = 42,
        ReportArea = reportArea,
        Name = reportArea,
        TokenHash = Guid.NewGuid().ToString("N"),
        ProtectedToken = "protected",
        CreatedByUserId = "user-1",
        CreatedByEmail = "agronomist@example.com",
        CreatedUtc = DateTime.UtcNow
    };
}
