using System.Text.Json;
using MetaGrow.Api.Data;
using MetaGrow.HistoricalRecommendations.Services;
using Metagen.Shared.Configuration;
using Metagen.Shared.Services;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace MetaGrow.HistoricalRecommendations;

/// <summary>Explicit maintenance commands. Never starts the API host, TgsApi or a model request.</summary>
public static class Program
{
    private const string _migration = "20261215052250_AddSoilKnowledge";

    public static async Task<int> Main(string[] args)
    {
        try
        {
            if (args is ["--source", var source, "--output", var output])
            {
                var result = await new HistoricalRecommendationExporter().ExportAsync(source, output, CancellationToken.None);
                Console.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
                return 0;
            }
            if (args is not ["--check" or "--apply" or "--verify", var path])
            {
                Console.Error.WriteLine("Usage: --source <graph> --output <new-export> or --check|--apply|--verify <compact-export>");
                return 2;
            }

            // Validate before resolving any credentials. The check command is entirely offline.
            var import = await HistoricalRecommendationImport.ReadAsync(path, CancellationToken.None);
            Console.WriteLine($"Validated compact export. {import.Summary}");
            if (args[0] == "--check") return 0;

            await using var database = await OpenMetaGrowAsync();
            if (args[0] == "--apply")
            {
                // Refuse any unrelated migrations, including on an uninitialised or out-of-date database.
                var pending = (await database.Database.GetPendingMigrationsAsync()).ToArray();
                if (pending is [_migration])
                {
                    await database.Database.MigrateAsync();
                    Console.WriteLine("Applied AddSoilKnowledge to MetaGrow.");
                }
                else if (pending.Length != 0) throw new InvalidOperationException("Unexpected pending migrations.");
                await import.ApplyAsync(database, CancellationToken.None);
            }

            // Use a new cache for the committed readback. No source rows or credentials enter logs.
            await import.VerifyAsync(database, CancellationToken.None);
            Console.WriteLine($"Verified MetaGrow manifest, all cases and all products. {import.Summary}");
            return 0;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            var cause = error.GetBaseException();
            Console.Error.WriteLine(cause is SqlException sql ? $"SQL error {sql.Number}, line {sql.LineNumber}."
                : $"Historical recommendation operation failed ({cause.GetType().Name}).");
            return 1;
        }
    }

    private static async Task<ApplicationDbContext> OpenMetaGrowAsync()
    {
        // Match the API's encrypted settings and explicitly guard both the configured and opened database.
        var config = new ConfigurationBuilder().SetBasePath(Directory.GetCurrentDirectory())
            .AddJsonFile("appsettings.json").AddEnvironmentVariables().AddMetagenSharedSettings().Build();
        var connection = MetaGrowDatabase.ConnectionString(new SettingsService(config, new EncryptionService()))
            ?? throw new InvalidOperationException("Missing MetaGrow connection.");
        if (!string.Equals(new SqlConnectionStringBuilder(connection).InitialCatalog, "metagrow", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Unexpected database.");

        var database = new ApplicationDbContextDesignFactory().CreateDbContext([]);
        try
        {
            database.Database.SetConnectionString(connection);
            await database.Database.OpenConnectionAsync();
            if (!string.Equals(database.Database.GetDbConnection().Database, "metagrow", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Unexpected database.");
            return database;
        }
        catch
        {
            await database.DisposeAsync();
            throw;
        }
    }
}
