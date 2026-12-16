using System.Security.Claims;
using MetaGrow.Api.Controllers;
using MetaGrow.Api.Data;
using MetaGrow.Api.Services;
using MetaGrow.Shared.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace MetaGrow.Api.Tests;

public sealed class ReportPreferencesTests
{
    [Fact]
    public async Task Preference_is_persisted_per_user_and_invalid_values_do_not_overwrite_it()
    {
        // An isolated in-memory database verifies persistence without touching application data.
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options;
        await using var database = new ApplicationDbContext(options);
        await database.Database.EnsureCreatedAsync();
        database.Users.AddRange(new ApplicationUser { Id = "one" }, new ApplicationUser { Id = "two" });
        await database.SaveChangesAsync();
        var store = new UserPreferenceStore(database);
        var controller = new UserPreferencesController(database, store)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "one")], "Test"))
            } }
        };

        Assert.Equal(ReportBrandPreference._metagen, await store.GetReportBrandAsync("one"));
        Assert.IsType<NoContentResult>(await controller.Save(new() { BrandKey = ReportBrandPreference._tgs }));
        database.ChangeTracker.Clear();
        Assert.Equal(ReportBrandPreference._tgs, await store.GetReportBrandAsync("one"));
        Assert.Equal(ReportBrandPreference._metagen, await store.GetReportBrandAsync("two"));
        Assert.IsType<BadRequestObjectResult>(await controller.Save(new() { BrandKey = "invalid" }));
        Assert.Equal(ReportBrandPreference._tgs, await store.GetReportBrandAsync("one"));
        Assert.IsType<NoContentResult>(await controller.Save(new() { BrandKey = ReportBrandPreference._metagen }));
        Assert.Single(await database.UserTokens.ToListAsync());

        controller.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity());
        Assert.IsType<UnauthorizedResult>((await controller.Get()).Result);
        Assert.IsType<UnauthorizedResult>(await controller.Save(new() { BrandKey = ReportBrandPreference._tgs }));
    }

    [Fact]
    public async Task Preview_is_opt_in_per_account_and_opt_out_prevents_new_survey_requests()
    {
        // Simulate a second device with a fresh context over the same in-memory Identity store.
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options;
        await using var database = new ApplicationDbContext(options);
        await database.Database.EnsureCreatedAsync();
        database.Users.AddRange(new ApplicationUser { Id = "one" }, new ApplicationUser { Id = "two" });
        await database.SaveChangesAsync();
        var store = new UserPreferenceStore(database);
        var context = new ControllerContext { HttpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "one")], "Test"))
        } };
        var preferences = new UserPreferencesController(database, store) { ControllerContext = context };
        var suggestions = new MultiCropAiController(null!, database, store) { ControllerContext = context };
        var request = new MultiCropAiRequest(DateTime.UtcNow, [MultiCropSection.PlantHealth], "");

        Assert.Equal(false, Assert.IsType<OkObjectResult>((await preferences.GetPreviewFeatures()).Result).Value);
        Assert.Empty(database.UserTokens);
        Assert.IsType<ConflictObjectResult>(await suggestions.Generate(1, request, default));
        await store.SaveReportBrandAsync("one", ReportBrandPreference._tgs);
        Assert.IsType<NoContentResult>(await preferences.SavePreviewFeatures(true));
        await using var otherDevice = new ApplicationDbContext(options);
        var otherStore = new UserPreferenceStore(otherDevice);
        Assert.True(await otherStore.GetPreviewFeaturesAsync("one"));
        Assert.False(await otherStore.GetPreviewFeaturesAsync("two"));
        await otherStore.SavePreviewFeaturesAsync("one", false);
        Assert.IsType<ConflictObjectResult>(await suggestions.GenerateBanana(1, request, null!, default));
        Assert.Equal(ReportBrandPreference._tgs, await store.GetReportBrandAsync("one"));

        context.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity());
        Assert.IsType<UnauthorizedResult>((await preferences.GetPreviewFeatures()).Result);
        Assert.IsType<UnauthorizedResult>(await preferences.SavePreviewFeatures(true));
    }
}
