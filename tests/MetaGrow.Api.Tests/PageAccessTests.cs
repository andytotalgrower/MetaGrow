using System.Reflection;
using System.Security.Claims;
using ApiModels.MetaGrow;
using MetaGrow.Api.Controllers;
using MetaGrow.Api.Data;
using MetaGrow.Shared.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace MetaGrow.Api.Tests;

public sealed class PageAccessTests
{
    [Fact]
    public void Reading_activity_requires_the_admin_role_even_for_authenticated_users()
    {
        Assert.NotNull(typeof(PageAccessController).GetCustomAttribute<AuthorizeAttribute>());
        var action = typeof(PageAccessController).GetMethod(nameof(PageAccessController.Search))!;
        Assert.Equal(MetaGrowRoles.Admin, action.GetCustomAttribute<AuthorizeAttribute>()?.Roles);
    }

    [Fact]
    public async Task Only_known_pages_are_saved_with_the_server_time_and_authenticated_id()
    {
        await using var db = await CreateDatabase();
        var controller = CreateController(db);
        Assert.IsType<BadRequestObjectResult>(await controller.Record(new("a@example.test"), default));
        Assert.IsType<BadRequestObjectResult>(await controller.Record(new("BananaReport", -1), default));
        Assert.IsType<NoContentResult>(await controller.Record(new("BananaReport", 73), default));
        controller.HttpContext.User = new ClaimsPrincipal();
        Assert.IsType<UnauthorizedResult>(await controller.Record(new("Banana"), default));
        var visit = await db.PageAccessLogs.AsNoTracking().SingleAsync();
        Assert.Equal("account-1", visit.UserId);
        Assert.Equal("BananaReport", visit.PageKey);
        Assert.Equal(73, visit.SurveyId);
        Assert.Equal(new TestClock().GetUtcNow().UtcDateTime, visit.AccessedUtc);
        Assert.Equal(["AccessedUtc", "Id", "PageKey", "SurveyId", "UserId"],
            db.Model.FindEntityType(typeof(PageAccessLog))!.GetProperties().Select(property => property.Name).Order());
    }

    [Fact]
    public async Task Either_current_address_finds_the_same_visit_and_other_accounts_are_excluded()
    {
        await using var db = await CreateDatabase();
        var user = new ApplicationUser { Id = "account-1", Email = "main@example.test", NormalizedEmail = "MAIN@EXAMPLE.TEST" };
        db.Users.Add(user);
        db.UserEmailAddresses.AddRange(
            new UserEmailAddress { UserId = user.Id, Email = user.Email, NormalizedEmail = user.NormalizedEmail, IsPrimary = true, IsConfirmed = true },
            new UserEmailAddress { UserId = user.Id, Email = "alias@example.test", NormalizedEmail = "ALIAS@EXAMPLE.TEST" });
        db.PageAccessLogs.Add(new() { UserId = "removed", PageKey = "Banana" });
        var controller = CreateController(db);
        await controller.Record(new("MultiCropFields", 42), default);

        foreach (var term in new[] { "  AliAs@", "main@example.test", "@example", "account-1" })
        {
            var visit = Assert.Single((await Search(controller, new(User: term))).Rows);
            Assert.Equal("Multi-crop surveys", visit.Area);
            Assert.Equal("Field data", visit.Page);
            Assert.Equal(["main@example.test", "alias@example.test"], visit.Emails.Select(address => address.Email));
            Assert.False(visit.Emails.Last().IsConfirmed);
        }
        // A new address should appear on old visits without rewriting any historical record.
        var alias = user.EmailAddresses.Single(address => !address.IsPrimary);
        alias.Email = "changed@example.test";
        alias.NormalizedEmail = "CHANGED@EXAMPLE.TEST";
        await db.SaveChangesAsync();
        Assert.Empty((await Search(controller, new(User: "alias@"))).Rows);
        Assert.Single((await Search(controller, new(User: "changed@"))).Rows);
        Assert.Empty(Assert.Single((await Search(controller, new(Area: "Banana surveys"))).Rows).Emails);
    }

    [Fact]
    public async Task Brisbane_days_include_midnight_and_paging_handles_identical_timestamps_and_new_arrivals()
    {
        await using var db = await CreateDatabase();
        var controller = CreateController(db);
        var midnight = new TestClock().GetUtcNow().UtcDateTime;
        foreach (var instant in new[] { midnight.AddTicks(-1), midnight.AddDays(1).AddTicks(-1), midnight.AddDays(1) })
            db.PageAccessLogs.Add(new() { UserId = "account-1", PageKey = "Samples", AccessedUtc = instant });
        for (var index = 0; index < 50; index++)
            db.PageAccessLogs.Add(new() { UserId = "account-1", PageKey = "Samples", AccessedUtc = midnight });
        await db.SaveChangesAsync();
        var day = new DateOnly(2026, 12, 14);
        var filter = new PageAccessSearch(From: day, To: day);
        var first = await Search(controller, filter);
        Assert.Equal(50, first.Rows.Length);
        Assert.NotNull(first.Next);
        Assert.Equal(midnight.AddDays(1).AddTicks(-1), first.Rows[0].AccessedUtc);
        await controller.Record(new("Banana"), default);
        var second = await Search(controller, filter with { Before = first.Next });
        Assert.Null(second.Next);
        var remaining = Assert.Single(second.Rows);
        Assert.Equal(midnight, remaining.AccessedUtc);
        Assert.True(remaining.Id < first.Rows.Last().Id);
        Assert.IsType<BadRequestObjectResult>((await controller.Search(filter with { From = day.AddDays(1) }, default)).Result);
    }

    // Each test owns a transient connection. No API startup, migrations or configured server are involved.
    private static async Task<ApplicationDbContext> CreateDatabase()
    {
        var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite("Data Source=:memory:").Options);
        await db.Database.OpenConnectionAsync();
        await db.Database.EnsureCreatedAsync();
        return db;
    }

    private static PageAccessController CreateController(ApplicationDbContext db) => new(db, new TestClock())
    {
        ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "account-1"),
                    new Claim(ClaimTypes.Email, "main@example.test")], "Test"))
            }
        }
    };

    private static async Task<PageAccessResults> Search(PageAccessController controller, PageAccessSearch filter) =>
        Assert.IsType<PageAccessResults>(Assert.IsType<OkObjectResult>((await controller.Search(filter, default)).Result).Value);

    private sealed class TestClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 13, 14, 0, 0, TimeSpan.Zero);
    }
}
