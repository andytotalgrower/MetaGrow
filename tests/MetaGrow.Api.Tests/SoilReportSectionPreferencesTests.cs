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

public sealed class SoilReportSectionPreferencesTests
{
    [Fact]
    public void Legacy_default_order_moves_balancing_but_explicit_custom_order_round_trips()
    {
        var legacy = System.Text.Json.JsonSerializer.Deserialize<SoilReportSectionPreference>(
            """{"SectionOrder":[0,1,2,3,4,5,6,7,8,9]}""")!;
        Assert.Equal(new SoilReportSectionPreference().OrderedSections, legacy.OrderedSections);
        legacy.SectionOrder = Enum.GetValues<SoilReportSection>().ToList();
        var saved = System.Text.Json.JsonSerializer.Serialize(legacy);
        Assert.Equal(legacy.SectionOrder, System.Text.Json.JsonSerializer.Deserialize<SoilReportSectionPreference>(saved)!.SectionOrder);
    }

    [Fact]
    public void Existing_custom_preferences_keep_biological_products_with_balancing_until_changed()
    {
        var saved = System.Text.Json.JsonSerializer.Deserialize<SoilReportSectionPreference>(
            """{"OrderVersion":1,"SectionOrder":[0,9,5,1],"HiddenSections":[5]}""")!;
        Assert.Equal([SoilReportSection.Cover, SoilReportSection.Notes, SoilReportSection.BalanceRecommendations,
            SoilReportSection.BiologicalProducts, SoilReportSection.Summary], saved.SectionOrder);
        Assert.False(saved.Includes(SoilReportSection.BiologicalProducts));
        saved.SetIncluded(SoilReportSection.BiologicalProducts, true);
        var restored = System.Text.Json.JsonSerializer.Deserialize<SoilReportSectionPreference>(System.Text.Json.JsonSerializer.Serialize(saved))!;
        Assert.True(restored.Includes(SoilReportSection.BiologicalProducts));
        Assert.False(restored.Includes(SoilReportSection.BalanceRecommendations));
    }

    [Fact]
    public async Task Personal_template_preferences_round_trip_without_affecting_other_users_or_templates()
    {
        // Exercise real Identity storage in isolation; never connect these tests to an application database.
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var database = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
        await database.Database.EnsureCreatedAsync();
        database.Users.AddRange(new ApplicationUser { Id = "one" }, new ApplicationUser { Id = "two" });
        await database.SaveChangesAsync();
        var store = new SoilReportSectionPreferenceStore(database);
        var controller = new SoilReportSectionPreferencesController(database, store)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "one")], "Test"))
            } }
        };
        var preference = new SoilReportSectionPreference { ShowPlannedEffect = false };
        preference.SetIncluded(SoilReportSection.Summary, false);
        preference.SetIncluded(SoilReportSection.IndividualBlockDetails, true);
        // Order uses the same personal/template persistence as visibility; the cover cannot move.
        for (var move = 0; move < 4; move++) preference.Move(SoilReportSection.BalanceRecommendations, -1);
        Assert.IsType<NoContentResult>(await controller.Save(20, preference));
        database.ChangeTracker.Clear();
        var saved = Assert.IsType<SoilReportSectionPreference>(Assert.IsType<OkObjectResult>((await controller.Get(20)).Result).Value);
        Assert.False(saved.Includes(SoilReportSection.Summary));
        Assert.False(saved.ShowPlannedEffect);
        Assert.True((await store.GetAsync("two", 20)).ShowPlannedEffect);
        Assert.True(saved.Includes(SoilReportSection.IndividualBlockDetails));
        Assert.Equal(SoilReportSection.Cover, saved.OrderedSections[0]);
        Assert.Equal(SoilReportSection.BalanceRecommendations, saved.OrderedSections[1]);
        Assert.Equal(preference.SectionOrder, saved.SectionOrder);
        Assert.True((await store.GetAsync("two", 20)).Includes(SoilReportSection.Summary));
        Assert.True((await store.GetAsync("one", 21)).Includes(SoilReportSection.Summary));

        Assert.IsType<BadRequestObjectResult>(await controller.Save(20, new() { HiddenSections = Enum.GetValues<SoilReportSection>().ToList() }));
        Assert.IsType<BadRequestObjectResult>(await controller.Save(20, new() { HiddenSections = [(SoilReportSection)999] }));
        Assert.IsType<BadRequestObjectResult>(await controller.Save(0, new()));
        Assert.IsType<BadRequestObjectResult>(await controller.Save(20, new() { HiddenSections = null! }));
        Assert.IsType<BadRequestObjectResult>(await controller.Save(20, new() { SectionOrder = [(SoilReportSection)999] }));
        Assert.IsType<BadRequestObjectResult>(await controller.Save(20, new() { SectionOrder = [SoilReportSection.Summary, SoilReportSection.Summary] }));
        Assert.False((await store.GetAsync("one", 20)).Includes(SoilReportSection.Summary));
        // Restoring predefined defaults replaces the existing entry rather than creating a duplicate.
        Assert.IsType<NoContentResult>(await controller.Save(20, new()));
        Assert.Single(await database.UserTokens.ToListAsync());
        Assert.True((await store.GetAsync("one", 20)).Includes(SoilReportSection.Summary));
        Assert.False((await store.GetAsync("one", 20)).Includes(SoilReportSection.IndividualBlockDetails));

        // Personal overrides win; accounts without an override follow the manager's saved defaults.
        var defaults = new SoilReportSectionDefaults();
        defaults.Preference.SetIncluded(SoilReportSection.Summary, false);
        var sugarIndex = defaults.Preference.SectionOrder.IndexOf(SoilReportSection.SugarInputs);
        for (var move = 1; move < sugarIndex; move++) defaults.Preference.Move(SoilReportSection.SugarInputs, -1);
        Assert.IsType<NoContentResult>(await controller.SaveDefaults(20, defaults));
        database.ChangeTracker.Clear();
        Assert.True((await store.GetAsync("one", 20)).Includes(SoilReportSection.Summary));
        Assert.False((await store.GetAsync("two", 20)).Includes(SoilReportSection.Summary));
        Assert.Equal(SoilReportSection.SugarInputs, (await store.GetAsync("two", 20)).OrderedSections[1]);
        Assert.Equal(SoilReportSection.Summary, (await store.GetAsync("one", 20)).OrderedSections[1]);
        Assert.True((await store.GetAsync("two", 21)).Includes(SoilReportSection.Summary));
        Assert.IsType<ConflictObjectResult>(await controller.SaveDefaults(20, defaults));
        Assert.IsType<NoContentResult>(await controller.Reset(20));
        Assert.False((await store.GetAsync("one", 20)).Includes(SoilReportSection.Summary));
        Assert.Equal(SoilReportSection.SugarInputs, (await store.GetAsync("one", 20)).OrderedSections[1]);
        var current = await store.GetDefaultsAsync(20);
        Assert.Equal(1, current.Version);
        current.Preference.SetIncluded(SoilReportSection.Summary, true);
        Assert.IsType<NoContentResult>(await controller.SaveDefaults(20, current));
        Assert.True((await store.GetAsync("one", 20)).Includes(SoilReportSection.Summary));
        Assert.Single(await database.SoilReportSectionDefaults.ToListAsync());

        controller.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity());
        Assert.IsType<UnauthorizedResult>((await controller.Get(20)).Result);
        Assert.IsType<UnauthorizedResult>(await controller.Save(20, new()));
        Assert.IsType<UnauthorizedResult>(await controller.Reset(20));
        Assert.IsType<UnauthorizedResult>(await controller.SaveDefaults(20, new()));
    }

    [Fact]
    public void Shared_defaults_updates_require_admin_or_agriculture_manager()
    {
        // Verify the server guard as well as the page guard; hiding a link is not authorization.
        var policy = typeof(SoilReportSectionPreferencesController).GetMethod(nameof(SoilReportSectionPreferencesController.SaveDefaults))!
            .GetCustomAttributes(typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute), false)
            .Cast<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>().Single();
        Assert.Equal(ApiModels.MetaGrow.MetaGrowRoles.Admin + "," + ApiModels.MetaGrow.MetaGrowRoles.AgricultureManager, policy.Roles);
    }
}
