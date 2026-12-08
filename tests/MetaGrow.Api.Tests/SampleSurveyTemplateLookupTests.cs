using System.Text.Json;
using MetaGrow.Api.Controllers;
using MetaGrow.Api.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace MetaGrow.Api.Tests;

public sealed class SampleSurveyTemplateLookupTests
{
    [Fact]
    public async Task Finder_returns_only_requested_current_report_templates()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        // The deployed provider uses SQL Server JSON_VALUE. Exercise the same projection and joins in isolation.
        connection.CreateFunction<string, string, string>("JSON_VALUE", (json, path) =>
            JsonSerializer.Deserialize<Dictionary<string, string>>(json)![path[2..]]);
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        SoilReportRevision Revision(int survey, int number, string template) => new()
        {
            Id = Guid.NewGuid(), SurveyId = survey, Number = number, DocumentJson = JsonSerializer.Serialize(new { TemplateName = template })
        };
        var current = Revision(1, 2, "Horticulture");
        var other = Revision(3, 1, "Sugarcane");
        db.SoilReportRevisions.AddRange(Revision(1, 1, "Intensive Horticulture"), current, other);
        db.SoilReportStates.AddRange(new() { SurveyId = 1, CurrentRevisionId = current.Id },
            new() { SurveyId = 2 }, new() { SurveyId = 3, CurrentRevisionId = other.Id });
        await db.SaveChangesAsync();

        var action = await new SampleSurveyTemplatesController(db).Lookup([1, 1, 2, 4], default);
        var names = Assert.IsType<Dictionary<int, string>>(Assert.IsType<OkObjectResult>(action).Value);
        Assert.Equal(new KeyValuePair<int, string>(1, "Horticulture"), Assert.Single(names));
    }
}
