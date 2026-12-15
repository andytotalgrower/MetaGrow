using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace MetaGrow.Api.Services.Surveys;

// This boundary has no survey mutation operations. Tests substitute invented batches here.
internal interface ISurveyKnowledgeSource
{
    Task CopyCompleted(TextWriter writer, DateOnly through, CancellationToken token);
}

/// <summary>Stream the original refresh SELECTs directly to the builder without persisting raw survey text.</summary>
internal sealed class SurveyKnowledgeSource(IConfiguration _configuration) : ISurveyKnowledgeSource
{
    internal static SqlConnectionStringBuilder ReadOnlyConnection(string? configured)
    {
        // Never reuse the application's migration connection. Provision this login with read permissions only.
        if (string.IsNullOrWhiteSpace(configured)) throw new InvalidOperationException("Missing SurveyKnowledgeReadOnly connection.");
        var settings = new SqlConnectionStringBuilder(configured)
        {
            ApplicationIntent = ApplicationIntent.ReadOnly,
            ApplicationName = "MetaGrow Survey Knowledge",
            ConnectTimeout = 15,
            ConnectRetryCount = 0,
            Enlist = false,
            PersistSecurityInfo = false
        };
        if (!string.Equals(settings.InitialCatalog, "totalgs", StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrWhiteSpace(settings.AttachDBFilename))
            throw new InvalidDataException("Expected the read-only survey catalogue.");
        return settings;
    }

    internal static IEnumerable<(string Label, string Query)> Batches()
    {
        // Compile the fixed statements into the API. No caller or configuration value can supply a query.
        using var stream = typeof(SurveyKnowledgeSource).Assembly.GetManifestResourceStream("MetaGrow.SurveyRefreshQueries.json")!;
        using var document = JsonDocument.Parse(stream);
        foreach (var batch in document.RootElement.EnumerateArray())
            yield return (batch.GetProperty("Label").GetString()!, batch.GetProperty("Query").GetString()!);
    }

    public async Task CopyCompleted(TextWriter writer, DateOnly through, CancellationToken token)
    {
        var settings = ReadOnlyConnection(_configuration.GetConnectionString("SurveyKnowledgeReadOnly"));
        await using var connection = new SqlConnection(settings.ConnectionString);
        await connection.OpenAsync(token);
        if (!string.Equals(connection.Database, "totalgs", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();

        foreach (var (label, query) in Batches())
        {
            await using var command = connection.CreateCommand();
            command.CommandTimeout = 150;
            command.CommandText = query + " FOR JSON PATH";
            command.Parameters.Add("@cutoff", SqlDbType.Date).Value = through.AddDays(1).ToDateTime(TimeOnly.MinValue);
            await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess, token);
            await writer.WriteAsync(("{\"label\":\"" + label + "\",\"rows\":").AsMemory(), token);
            // SQL Server may split a JSON document across many rows, even in the middle of a string.
            var any = false;
            while (await reader.ReadAsync(token))
            {
                var fragment = reader.GetString(0);
                any |= fragment.Length > 0;
                await writer.WriteAsync(fragment.AsMemory(), token);
            }
            await writer.WriteLineAsync((any ? "}" : "[]}").AsMemory(), token);
        }
        // A broken connection or cancelled export must never look like a complete stream.
        await writer.WriteLineAsync("{\"label\":\"complete\",\"rows\":[]}".AsMemory(), token);
    }
}
