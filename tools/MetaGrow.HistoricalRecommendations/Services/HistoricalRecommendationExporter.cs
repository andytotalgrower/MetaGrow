using System.Globalization;
using System.Security.Cryptography;
using MetaGrow.Api.Models;
using MetaGrow.Api.Services.SoilReports;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace MetaGrow.HistoricalRecommendations.Services;

/// <summary>Offline export only: the web application retains a strictly read-only library service.</summary>
public sealed class HistoricalRecommendationExporter
{
    public async Task<HistoricalRecommendationExportResult> ExportAsync(string sourcePath, string outputPath,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        sourcePath = Path.GetFullPath(sourcePath);
        outputPath = Path.GetFullPath(outputPath);
        var sourceState = State(sourcePath);
        if (string.Equals(sourcePath, outputPath, StringComparison.OrdinalIgnoreCase)
            || File.Exists(outputPath) || Directory.Exists(outputPath) || !Directory.Exists(Path.GetDirectoryName(outputPath)))
            throw new ArgumentException("Choose a new output file in an existing directory, distinct from the original archive.");
        EnsureGraphSource(sourcePath);
        var original = await Load(sourcePath, cancellationToken);
        // The production store safely returns empty on failures. An export must fail rather than silently
        // replace a working library with an empty result from a missing, damaged or ineligible source.
        if (original.SourceHash.Length != 64 || original.Cases.Count == 0)
            throw new InvalidDataException("The source archive did not return usable cases.");
        var projectionHash = SoilReportHistoricalCaseFormat.Fingerprint(original.Cases);
        var directory = Path.GetDirectoryName(outputPath)!;
        var temporaryPath = Path.Combine(directory, Path.GetFileName(outputPath) + ".building-" + Guid.NewGuid().ToString("N"));
        var created = false;
        try
        {
            // Own a unique staging file; never open an existing destination in SQLite write mode.
            using (new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None)) { }
            created = true;
            WriteCompact(temporaryPath, original, sourceState.Length, projectionHash, cancellationToken);
            var indexPlans = CheckStructureAndIndexes(temporaryPath);
            File.SetAttributes(temporaryPath, File.GetAttributes(temporaryPath) | FileAttributes.ReadOnly);
            var compact = await Load(temporaryPath, cancellationToken);
            if (compact.Cases.Count != original.Cases.Count
                || SoilReportHistoricalCaseFormat.Fingerprint(compact.Cases) != projectionHash)
                throw new InvalidDataException("Compact export did not return identical cases through the production reader.");
            var sourceHashAfter = await Hash(sourcePath, cancellationToken);
            if (sourceState != State(sourcePath) || sourceHashAfter != original.SourceHash)
                throw new InvalidDataException("The source archive changed during export.");
            // Publish only after validation, without overwriting an output that appeared while exporting.
            File.Move(temporaryPath, outputPath, overwrite: false);
            created = false;
            return new(sourceState.Length, new FileInfo(outputPath).Length, compact.Cases.Count,
                compact.Cases.Select(item => item.Crop).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                compact.Cases.SelectMany(item => item.Products).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                compact.Cases.Sum(item => item.Products.Count), original.SourceHash, compact.SourceHash, projectionHash,
                SourceUnchanged: true, CasesIdentical: true,
                ReadOnly: File.GetAttributes(outputPath).HasFlag(FileAttributes.ReadOnly), IndexesVerified: true, indexPlans);
        }
        finally
        {
            if (created && File.Exists(temporaryPath))
            {
                // Only the exact staging path created by this invocation may be cleaned up on failure.
                File.SetAttributes(temporaryPath, File.GetAttributes(temporaryPath) & ~FileAttributes.ReadOnly);
                File.Delete(temporaryPath);
            }
        }
    }

    private static void EnsureGraphSource(string path)
    {
        using var connection = OpenReadOnly(path);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT count(*) FROM sqlite_schema WHERE type='table' AND name IN ('kg_nodes','kg_edges')
            """;
        if (Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture) != 2)
            throw new InvalidDataException("Rebuild from the original graph archive, not another compact export.");
        command.CommandText = "PRAGMA application_id";
        if (Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) == SoilReportHistoricalCaseFormat._applicationId)
            throw new InvalidDataException("Rebuild from the original graph archive, not another compact export.");
    }

    private static void WriteCompact(string path, SoilReportHistoricalCaseSnapshot original, long sourceBytes,
        string projectionHash, CancellationToken cancellationToken)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = path, Mode = SqliteOpenMode.ReadWrite, Pooling = false, Cache = SqliteCacheMode.Private }.ToString());
        connection.Open();
        using (var settings = connection.CreateCommand())
        {
            // No WAL or mutable sidecar is needed for a completed read-only artifact.
            settings.CommandText = $"PRAGMA journal_mode=DELETE; PRAGMA foreign_keys=ON; PRAGMA application_id={SoilReportHistoricalCaseFormat._applicationId}; PRAGMA user_version={SoilReportHistoricalCaseFormat._schemaVersion};";
            settings.ExecuteNonQuery();
        }
        using var transaction = connection.BeginTransaction();
        using (var schema = connection.CreateCommand())
        {
            schema.Transaction = transaction;
            // WITHOUT ROWID stores each table in its primary-key B-tree, avoiding redundant rowid/index copies.
            // The products' leading case_id also indexes the foreign key and ordered per-case product reads.
            schema.CommandText = """
                CREATE TABLE recommendation_cases (
                    case_id TEXT NOT NULL PRIMARY KEY,
                    lab_soil_id INTEGER NOT NULL CHECK(lab_soil_id>0),
                    crop TEXT NOT NULL CHECK(length(crop)>0)
                ) WITHOUT ROWID;
                CREATE TABLE recommendation_case_products (
                    case_id TEXT NOT NULL REFERENCES recommendation_cases(case_id),
                    product TEXT NOT NULL CHECK(length(product)>0),
                    PRIMARY KEY(case_id, product)
                ) WITHOUT ROWID;
                CREATE TABLE recommendation_manifest (
                    key TEXT NOT NULL PRIMARY KEY,
                    value TEXT NOT NULL
                ) WITHOUT ROWID;
                """;
            schema.ExecuteNonQuery();
        }
        foreach (var example in original.Cases.OrderBy(item => item.CaseId, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            Insert(connection, transaction, "INSERT INTO recommendation_cases (case_id,lab_soil_id,crop) VALUES ($id,$lab,$crop)",
                ("$id", example.CaseId), ("$lab", example.LabSoilId), ("$crop", example.Crop));
            foreach (var product in example.Products.Order(StringComparer.Ordinal))
                Insert(connection, transaction, "INSERT INTO recommendation_case_products (case_id,product) VALUES ($id,$product)",
                    ("$id", example.CaseId), ("$product", product));
        }
        var manifest = new Dictionary<string, string>
        {
            ["schema_version"] = SoilReportHistoricalCaseFormat._schemaVersion.ToString(CultureInfo.InvariantCulture),
            ["export_rules_version"] = SoilReportHistoricalCaseFormat._exportRulesVersion,
            ["original_source_sha256"] = original.SourceHash,
            ["original_source_bytes"] = sourceBytes.ToString(CultureInfo.InvariantCulture),
            ["exported_utc"] = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
            ["case_count"] = original.Cases.Count.ToString(CultureInfo.InvariantCulture),
            ["case_products_sha256"] = projectionHash
        };
        foreach (var pair in manifest)
            Insert(connection, transaction, "INSERT INTO recommendation_manifest (key,value) VALUES ($key,$value)",
                ("$key", pair.Key), ("$value", pair.Value));
        transaction.Commit();
    }

    private static void Insert(SqliteConnection connection, SqliteTransaction transaction, string sql,
        params (string Name, object Value)[] parameters)
    {
        using var command = connection.CreateCommand(); command.Transaction = transaction; command.CommandText = sql;
        foreach (var parameter in parameters) command.Parameters.AddWithValue(parameter.Name, parameter.Value);
        command.ExecuteNonQuery();
    }

    private static IReadOnlyList<string> CheckStructureAndIndexes(string path)
    {
        using var connection = OpenReadOnly(path);
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA integrity_check";
        if (!string.Equals(command.ExecuteScalar()?.ToString(), "ok", StringComparison.Ordinal)) throw new InvalidDataException();
        command.CommandText = "PRAGMA foreign_key_check";
        using (var reader = command.ExecuteReader())
            if (reader.Read()) throw new InvalidDataException();
        var plans = new List<string>();
        string[] queries = [
            "SELECT case_id, lab_soil_id, crop FROM recommendation_cases ORDER BY case_id",
            "SELECT case_id, product FROM recommendation_case_products ORDER BY case_id, product",
            "SELECT product FROM recommendation_case_products WHERE case_id=$id ORDER BY product",
            "SELECT value FROM recommendation_manifest WHERE key='case_count'"
        ];
        for (var index = 0; index < queries.Length; index++)
        {
            command.Parameters.Clear(); command.CommandText = "EXPLAIN QUERY PLAN " + queries[index];
            if (index == 2) command.Parameters.AddWithValue("$id", new string('0', 64));
            using var reader = command.ExecuteReader();
            var details = new List<string>();
            while (reader.Read()) details.Add(reader.GetString(3));
            if (details.Count == 0 || details.Any(detail => detail.Contains("TEMP B-TREE", StringComparison.OrdinalIgnoreCase))
                || index >= 2 && !details.Any(detail => detail.Contains("SEARCH", StringComparison.OrdinalIgnoreCase)
                    && detail.Contains("USING PRIMARY KEY", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("The compact schema does not support its expected indexed reads.");
            plans.AddRange(details);
        }
        return plans.AsReadOnly();
    }

    private static SqliteConnection OpenReadOnly(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false, Cache = SqliteCacheMode.Private }.ToString());
        try
        {
            connection.Open();
            using var command = connection.CreateCommand(); command.CommandText = "PRAGMA query_only=ON; PRAGMA trusted_schema=OFF;";
            command.ExecuteNonQuery();
            return connection;
        }
        catch { connection.Dispose(); throw; }
    }

    private static Task<SoilReportHistoricalCaseSnapshot> Load(string path, CancellationToken cancellationToken) =>
        new SoilReportHistoricalCaseStore(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["MetaGrow:HistoricalRecommendationsPath"] = path }).Build(),
            new ExportEnvironment(Path.GetDirectoryName(path)!), NullLogger<SoilReportHistoricalCaseStore>.Instance).LoadAsync(cancellationToken);

    private static SourceState State(string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists) throw new FileNotFoundException("The source archive is missing.");
        return new(file.Length, file.LastWriteTimeUtc, file.CreationTimeUtc, file.Attributes);
    }

    private static async Task<string> Hash(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken)).ToLowerInvariant();
    }

    private sealed record SourceState(long Length, DateTime LastWriteUtc, DateTime CreatedUtc, FileAttributes Attributes);

    private sealed class ExportEnvironment(string _contentRoot) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "OfflineExport";
        public string ApplicationName { get; set; } = "MetaGrow.HistoricalRecommendations";
        public string ContentRootPath { get; set; } = _contentRoot;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}

/// <summary>Aggregate verification only; do not export customer/case content into maintenance logs.</summary>
public sealed record HistoricalRecommendationExportResult(long OriginalSourceBytes, long CompactBytes, int CaseCount,
    int DistinctCropCount, int DistinctProductCount, int CaseProductCount, string SourceSha256, string CompactSha256,
    string CaseProductsSha256, bool SourceUnchanged, bool CasesIdentical, bool ReadOnly, bool IndexesVerified,
    IReadOnlyList<string> IndexPlans);
