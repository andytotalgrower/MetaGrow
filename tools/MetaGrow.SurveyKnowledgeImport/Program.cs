using System.Data;
using System.Globalization;
using System.Text.Json;
using MetaGrow.Api.Data;
using MetaGrow.Api.Models;
using MetaGrow.Api.Services.Surveys;
using Metagen.Shared.Configuration;
using Metagen.Shared.Services;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

// Private, one-time bootstrap only. Never start the web host, access totalgs or pass credentials to Python.
if (args is not ["apply" or "verify", var date] ||
    !DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ||
    !Console.IsInputRedirected) throw new ArgumentException("Run via import_sql.py with a verified graph.");

try
{
    var batch = await SurveyKnowledgeBatch.Read(Console.In, default);
    var config = new ConfigurationBuilder().SetBasePath(Directory.GetCurrentDirectory())
        .AddJsonFile("appsettings.json").AddEnvironmentVariables().AddMetagenSharedSettings().Build();
    var connection = MetaGrowDatabase.ConnectionString(new SettingsService(config, new EncryptionService()))
        ?? throw new InvalidOperationException("Missing MetaGrow connection.");
    if (!string.Equals(new SqlConnectionStringBuilder(connection).InitialCatalog, "metagrow", StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException("Unexpected database.");

    await using var database = new ApplicationDbContextDesignFactory().CreateDbContext([]);
    database.Database.SetConnectionString(connection);
    database.Database.SetCommandTimeout(300);
    await database.Database.OpenConnectionAsync();
    var pending = (await database.Database.GetPendingMigrationsAsync()).ToArray();
    if (args[0] == "apply")
    {
        // Do not apply unrelated migrations or replace a graph that is already in service.
        if (pending is ["20261215045919_AddSurveyKnowledge"])
        {
            await database.Database.MigrateAsync();
            Console.WriteLine("Applied AddSurveyKnowledge to MetaGrow.");
        }
        else if (pending.Length != 0) throw new InvalidOperationException("Unexpected pending migrations.");

        var store = new SurveyKnowledgeStore(connection);
        if (!await store.Refresh(day, async token =>
        {
            if (await database.Set<SurveyKnowledgeRefresh>().AnyAsync(token) || await database.Set<SurveyKnowledgeVisit>().AnyAsync(token))
                throw new InvalidOperationException("A graph already exists.");
            return batch;
        }, default)) throw new InvalidOperationException("Refresh in progress.");
    }

    // Compare every column and relationship in the committed SQL graph with the three source files.
    await Compare(database, batch, day);
    Console.WriteLine($"Verified {batch.Bananas} banana and {batch.MultiCrop} multi-crop visits, {batch.Linked} linked visits, " +
        $"{batch.Signals} signals, {batch.Statements} statements and {batch.Mentions} topic mentions.");
    return 0;
}
catch (Exception ex)
{
    // Never put private survey data, database hostnames or connection strings into build logs.
    var cause = ex.GetBaseException();
    Console.Error.WriteLine(cause is SqlException sql ? $"SQL error {sql.Number}, line {sql.LineNumber}." : cause.GetType().Name);
    Console.Error.WriteLine(cause.StackTrace?.Split('\n').LastOrDefault());
    return 1;
}

static async Task Compare(ApplicationDbContext db, SurveyKnowledgeBatch batch, DateOnly day)
{
    db.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
    var marker = await db.Set<SurveyKnowledgeRefresh>().SingleAsync(x => x.Day == day);
    var visits = await db.Set<SurveyKnowledgeVisit>().ToListAsync();
    var details = await db.Set<SurveyKnowledgeDetail>().ToDictionaryAsync(x => x.VisitId);
    var signals = (await db.Set<SurveyKnowledgeSignal>().ToListAsync()).ToLookup(x => x.VisitId);
    var statements = (await db.Set<SurveyKnowledgeStatement>().ToListAsync()).ToLookup(x => x.VisitId);
    var mentions = (await db.Set<SurveyKnowledgeMention>().ToListAsync()).ToLookup(x => (x.VisitId, x.Ordinal));
    if (visits.Count != batch.Rows.Rows.Count || details.Count != visits.Count ||
        marker.BananaVisits != batch.Bananas || marker.MultiCropVisits != batch.MultiCrop || marker.LinkedVisits != batch.Linked)
        throw new InvalidDataException("Visit count mismatch.");

    foreach (var visit in visits)
    {
        var original = batch.Rows.Rows.Find(visit.CaseKey) ?? throw new InvalidDataException("Missing visit.");
        using var document = JsonDocument.Parse((string)original["Payload"]);
        var row = document.RootElement;
        var detail = details[visit.Id];
        string? Json(string name) => row.GetProperty(name).ValueKind == JsonValueKind.Null ? null : row.GetProperty(name).GetRawText();
        if (visit.ContentHash != (string)original["ContentHash"] || visit.SourceHash != row.GetProperty("sourceHash").GetString() ||
            visit.SiteKey != row.GetProperty("site").GetString() || visit.ApplicationId != row.GetProperty("app").GetInt32() ||
            visit.Family != row.GetProperty("family").GetString() || visit.Crop != row.GetProperty("crop").GetString() ||
            visit.Visited.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) != row.GetProperty("visited").GetString() ||
            visit.Available.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) != row.GetProperty("available").GetString() ||
            visit.ProfileJson != Json("profile") || detail.InterpretationJson != Json("interpretation") ||
            detail.Preferred != row.GetProperty("preferred").GetBoolean() ||
            detail.LinksJson != Json("links") || detail.ExamplesJson != Json("examples"))
            throw new InvalidDataException("Profile or library mismatch.");

        var fields = signals[visit.Id].Select(s => (s.Block,s.Source,s.Topic,s.Qualifier)).ToHashSet();
        if (!fields.SetEquals(row.GetProperty("signals").EnumerateArray().Select(s =>
            (s[0].GetInt32(),s[1].GetString()!,s[2].GetString()!,s[3].GetString()!))))
            throw new InvalidDataException("Field signal mismatch.");
        var clauses = statements[visit.Id].ToDictionary(s => s.Ordinal);
        foreach (var expected in row.GetProperty("statements").EnumerateArray())
        {
            var ordinal = expected[0].GetInt32();
            if (!clauses.Remove(ordinal, out var clause) || clause.Section != expected[1].GetString() ||
                clause.Kind != expected[2].GetString() || clause.Example != expected[3].GetString() ||
                !mentions[(visit.Id, ordinal)].Select(m => m.Topic).ToHashSet().SetEquals(
                    expected[4].EnumerateArray().Select(t => t.GetString()!)))
                throw new InvalidDataException("Statement or topic mismatch.");
        }
        if (clauses.Count != 0) throw new InvalidDataException("Unexpected statements.");
    }
}
