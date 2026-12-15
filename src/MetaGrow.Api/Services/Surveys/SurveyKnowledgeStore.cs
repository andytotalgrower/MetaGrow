using System.Data;
using MetaGrow.Api.Models;
using Microsoft.Data.SqlClient;

namespace MetaGrow.Api.Services.Surveys;

internal interface ISurveyKnowledgeStore
{
    Task<bool> Refresh(DateOnly day, Func<CancellationToken, Task<SurveyKnowledgeBatch>> build, CancellationToken token);
}

/// <summary>One graph in MetaGrow. The SQL application lock also coordinates separate IIS processes.</summary>
internal sealed class SurveyKnowledgeStore(string _connectionString) : ISurveyKnowledgeStore
{
    public async Task<bool> Refresh(DateOnly day, Func<CancellationToken, Task<SurveyKnowledgeBatch>> build,
        CancellationToken token)
    {
        // Use the same database as the EF application context. Never open the source login for a graph write.
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(token);
        if (!string.Equals(connection.Database, "metagrow", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Survey history requires the MetaGrow database.");

        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(token);
        using var command = new SqlCommand(_claim, connection, transaction) { CommandTimeout = 300 };
        command.Parameters.Add("@day", SqlDbType.Date).Value = day.ToDateTime(TimeOnly.MinValue);
        var status = (int)(await command.ExecuteScalarAsync(token))!;
        // Rollback on disposal releases the transaction-owned lock on every early return or error.
        if (status == 0) return false;
        if (status == 2) return true;

        var batch = await build(token);
        // Retain all eligible keys for withdrawal detection. Only new or revised visits need payloads.
        command.CommandText = "SELECT CaseKey, ContentHash FROM SurveyKnowledgeVisits";
        await using (var reader = await command.ExecuteReaderAsync(token))
        {
            while (await reader.ReadAsync(token))
            {
                var row = batch.Rows.Rows.Find(reader.GetString(0));
                if (row != null && reader.GetString(1) == (string)row["ContentHash"])
                    row["Payload"] = DBNull.Value;
            }
        }

        command.CommandText = """
            CREATE TABLE #Incoming (
                CaseKey varchar(64) COLLATE DATABASE_DEFAULT PRIMARY KEY,
                ContentHash varchar(64) NOT NULL,
                Payload nvarchar(max) NULL
            )
            """;
        // A local temporary table must be created outside a parameterised command's nested scope.
        command.Parameters.Clear();
        await command.ExecuteNonQueryAsync(token);
        using (var copy = new SqlBulkCopy(connection, SqlBulkCopyOptions.Default, transaction)
               { DestinationTableName = "#Incoming", BulkCopyTimeout = 300 })
        {
            foreach (DataColumn column in batch.Rows.Columns) copy.ColumnMappings.Add(column.ColumnName, column.ColumnName);
            await copy.WriteToServerAsync(batch.Rows, token);
        }

        command.CommandText = _publish;
        command.Parameters.Add("@day", SqlDbType.Date).Value = day.ToDateTime(TimeOnly.MinValue);
        command.Parameters.Add("@bananas", SqlDbType.Int).Value = batch.Bananas;
        command.Parameters.Add("@multi", SqlDbType.Int).Value = batch.MultiCrop;
        command.Parameters.Add("@linked", SqlDbType.Int).Value = batch.Linked;
        command.Parameters.Add("@signals", SqlDbType.Int).Value = batch.Signals;
        command.Parameters.Add("@statements", SqlDbType.Int).Value = batch.Statements;
        command.Parameters.Add("@mentions", SqlDbType.Int).Value = batch.Mentions;
        await command.ExecuteNonQueryAsync(token);
        await transaction.CommitAsync(token);
        return true;
    }

    // Recheck the last committed Brisbane date after acquiring the lease. Only the winner reads totalgs.
    private const string _claim = """
        DECLARE @result int;
        EXEC @result = sys.sp_getapplock @Resource = 'MetaGrow.SurveyKnowledge',
            @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 0;
        IF @result < -1 THROW 51000, 'Cannot acquire survey refresh lock.', 1;
        SELECT CASE WHEN @result < 0 THEN 0
            WHEN EXISTS (SELECT 1 FROM SurveyKnowledgeRefreshes WHERE Day >= @day) THEN 2 ELSE 1 END;
        """;

    // All children cascade from their MetaGrow visit. Changed visits and reopened visits are removed
    // in the same transaction as their replacements. Original survey IDs and raw field notes stay out.
    private const string _publish = """
        SET XACT_ABORT ON;
        DECLARE @revised int = (SELECT COUNT(*) FROM #Incoming i
            JOIN SurveyKnowledgeVisits v ON v.CaseKey=i.CaseKey WHERE i.Payload IS NOT NULL);
        DECLARE @removed int = (SELECT COUNT(*) FROM SurveyKnowledgeVisits v
            WHERE NOT EXISTS (SELECT 1 FROM #Incoming i WHERE i.CaseKey=v.CaseKey));
        DECLARE @added int = (SELECT COUNT(*) FROM #Incoming WHERE Payload IS NOT NULL) - @revised;

        IF @added + @revised + @removed > 0
        BEGIN
            DELETE v FROM SurveyKnowledgeVisits v WITH (TABLOCKX)
                LEFT JOIN #Incoming i ON i.CaseKey=v.CaseKey
                WHERE i.CaseKey IS NULL OR i.Payload IS NOT NULL;

            INSERT SurveyKnowledgeVisits
                (CaseKey, Family, Crop, ApplicationId, SiteKey, Visited, Available, ProfileJson, SourceHash, ContentHash)
            SELECT i.CaseKey, j.family, j.crop, j.app, j.site, j.visited, j.available, j.profile, j.sourceHash, i.ContentHash
            FROM #Incoming i CROSS APPLY OPENJSON(i.Payload) WITH
                (family varchar(8), crop nvarchar(max), app int, site varchar(128), visited date, available date,
                 profile nvarchar(max) AS JSON, sourceHash varchar(128)) j
            WHERE i.Payload IS NOT NULL;

            SELECT v.Id, i.Payload INTO #Changed FROM #Incoming i
                JOIN SurveyKnowledgeVisits v ON v.CaseKey=i.CaseKey WHERE i.Payload IS NOT NULL;
            INSERT SurveyKnowledgeDetails (VisitId, Preferred, InterpretationJson, LinksJson, ExamplesJson)
            SELECT c.Id, d.preferred, d.interpretation, d.links, d.examples
            FROM #Changed c CROSS APPLY OPENJSON(c.Payload) WITH
                (preferred bit, interpretation nvarchar(max) AS JSON,
                 links nvarchar(max) AS JSON, examples nvarchar(max) AS JSON) d;

            INSERT SurveyKnowledgeSignals (VisitId, Block, Source, Topic, Qualifier)
            SELECT c.Id, s.Block, s.Source, s.Topic, s.Qualifier
            FROM #Changed c CROSS APPLY OPENJSON(c.Payload, '$.signals') WITH
                (Block int '$[0]', Source nvarchar(128) '$[1]', Topic nvarchar(256) '$[2]', Qualifier nvarchar(128) '$[3]') s;

            INSERT SurveyKnowledgeStatements (VisitId, Ordinal, Section, Kind, Example)
            SELECT c.Id, s.Ordinal, s.Section, s.Kind, s.Example
            FROM #Changed c CROSS APPLY OPENJSON(c.Payload, '$.statements') WITH
                (Ordinal int '$[0]', Section nvarchar(8) '$[1]', Kind nvarchar(128) '$[2]', Example nvarchar(max) '$[3]') s;

            INSERT SurveyKnowledgeMentions (VisitId, Ordinal, Topic)
            SELECT c.Id, s.Ordinal, t.value
            FROM #Changed c CROSS APPLY OPENJSON(c.Payload, '$.statements') WITH
                (Ordinal int '$[0]', Topics nvarchar(max) '$[4]' AS JSON) s CROSS APPLY OPENJSON(s.Topics) t;
        END;

        IF (SELECT COUNT(*) FROM SurveyKnowledgeVisits WHERE Family='B') <> @bananas
            OR (SELECT COUNT(*) FROM SurveyKnowledgeVisits WHERE Family='M') <> @multi
            OR (SELECT COUNT(*) FROM SurveyKnowledgeDetails) <> @bananas + @multi
            OR (SELECT COUNT(*) FROM SurveyKnowledgeDetails WHERE LinksJson IS NOT NULL AND ExamplesJson IS NOT NULL) <> @linked
            OR (SELECT COUNT(*) FROM SurveyKnowledgeSignals) <> @signals
            OR (SELECT COUNT(*) FROM SurveyKnowledgeStatements) <> @statements
            OR (SELECT COUNT(*) FROM SurveyKnowledgeMentions) <> @mentions
            OR EXISTS (SELECT 1 FROM SurveyKnowledgeVisits WHERE Available < Visited OR Visited > @day
                       OR JSON_QUERY(ProfileJson,'$.Signals') IS NULL OR JSON_QUERY(ProfileJson,'$.Links') IS NULL)
            THROW 51001, 'Survey graph verification failed.', 1;

        INSERT SurveyKnowledgeRefreshes
            (Day, CompletedUtc, BananaVisits, MultiCropVisits, LinkedVisits, Signals, Statements, Mentions, Added, Revised, Removed)
        VALUES (@day, SYSUTCDATETIME(), @bananas, @multi, @linked, @signals, @statements, @mentions, @added, @revised, @removed);
        """;
}
