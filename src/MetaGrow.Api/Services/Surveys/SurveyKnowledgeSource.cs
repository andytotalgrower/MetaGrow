using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using Metagen.Shared.Services;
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
    internal const string _connectionSetting = "TgsApiDbConnectionString";

    internal static SqlConnectionStringBuilder ReadOnlyConnection(IConfiguration configuration)
    {
        var encrypted = configuration[_connectionSetting];
        if (string.IsNullOrWhiteSpace(encrypted))
            throw new InvalidOperationException($"{_connectionSetting} is not configured.");

        // Match TgsApi.Core's repositories. Keep the mutable key index local to this background operation.
        SqlConnectionStringBuilder settings;
        try
        {
            var encryption = new EncryptionService { KI = 5 };
            settings = new SqlConnectionStringBuilder(encryption.Decrypt(encrypted));
        }
        catch (Exception error) when (error is FormatException or CryptographicException or ArgumentException)
        {
            // Decryption and connection parsing errors can contain sensitive input. Never log it or try plaintext.
            throw new InvalidOperationException($"Invalid encrypted {_connectionSetting}.");
        }
        if (!string.Equals(settings.InitialCatalog, "totalgs", StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrWhiteSpace(settings.AttachDBFilename))
            throw new InvalidDataException("Expected the read-only survey catalogue.");

        // The shared login can have write rights. Only the embedded SELECT batches below use this connection.
        settings.ApplicationIntent = ApplicationIntent.ReadOnly;
        settings.ApplicationName = "MetaGrow Survey Knowledge";
        settings.ConnectTimeout = 15;
        settings.ConnectRetryCount = 0;
        settings.Enlist = false;
        settings.PersistSecurityInfo = false;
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
        var settings = ReadOnlyConnection(_configuration);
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
