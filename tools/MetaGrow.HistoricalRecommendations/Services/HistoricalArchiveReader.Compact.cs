using System.Globalization;
using MetaGrow.Api.Models;
using MetaGrow.Api.Services.SoilReports;
using Microsoft.Data.Sqlite;

namespace MetaGrow.HistoricalRecommendations.Services;

public sealed partial class HistoricalArchiveReader
{
    private static readonly string[] _compactTables = ["recommendation_cases", "recommendation_case_products", "recommendation_manifest"];

    private static bool IsCompactLibrary(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA application_id";
        var applicationId = Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        command.CommandText = "PRAGMA user_version";
        var version = Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        command.CommandText = """
            SELECT EXISTS(SELECT 1 FROM sqlite_schema
                WHERE name IN ('recommendation_cases','recommendation_case_products','recommendation_manifest'))
            """;
        var hasCompactTables = Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) != 0;
        if (applicationId != SoilReportHistoricalCaseFormat._applicationId && !hasCompactTables)
            return false;
        // A damaged/future export must not fall back to a graph that could disagree with its manifest.
        if (applicationId != SoilReportHistoricalCaseFormat._applicationId || version != SoilReportHistoricalCaseFormat._schemaVersion)
            throw new InvalidDataException();
        return true;
    }

    private static (IReadOnlyList<SoilReportHistoricalCase>, IReadOnlyDictionary<string, string>) ReadCompactCases(SqliteConnection connection, CancellationToken cancellationToken)
    {
        EnsureCompactTables(connection);
        var manifest = ReadCompactManifest(connection, cancellationToken);
        var cases = new Dictionary<string, (int LabSoilId, string Crop, HashSet<string> Products)>(StringComparer.Ordinal);
        using (var command = connection.CreateCommand())
        {
            // SQL bounds every text cell before materialising it, even for a malformed replacement file.
            command.CommandText = """
                SELECT CASE WHEN typeof(case_id)='text' AND length(case_id)=64 THEN case_id END,
                       CASE WHEN typeof(lab_soil_id)='integer' THEN lab_soil_id END,
                       CASE WHEN typeof(crop)='text' AND length(crop)<=160 THEN crop END
                FROM recommendation_cases ORDER BY case_id LIMIT $limit
                """;
            command.Parameters.AddWithValue("$limit", _maximumCases + 1);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (cases.Count >= _maximumCases || reader.IsDBNull(0) || reader.IsDBNull(1) || reader.IsDBNull(2))
                    throw new InvalidDataException();
                var caseId = reader.GetString(0);
                var labId = reader.GetInt64(1);
                var crop = reader.GetString(2);
                // Exports retain the original opaque ID and canonical names exactly; never silently repair
                // malformed compact data, because it would invalidate the recorded projection fingerprint.
                if (!IsSha256(caseId) || labId is <= 0 or > int.MaxValue || !IsCompactName(crop)
                    || !cases.TryAdd(caseId, ((int)labId, crop, new(StringComparer.OrdinalIgnoreCase))))
                    throw new InvalidDataException();
            }
        }
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT CASE WHEN typeof(case_id)='text' AND length(case_id)=64 THEN case_id END,
                       CASE WHEN typeof(product)='text' AND length(product)<=160 THEN product END
                FROM recommendation_case_products ORDER BY case_id, product LIMIT $limit
                """;
            command.Parameters.AddWithValue("$limit", _maximumRows + 1);
            using var reader = command.ExecuteReader();
            var count = 0;
            while (reader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++count > _maximumRows || reader.IsDBNull(0) || reader.IsDBNull(1))
                    throw new InvalidDataException();
                var caseId = reader.GetString(0);
                var product = reader.GetString(1);
                if (!IsSha256(caseId) || !IsCompactName(product) || !cases.TryGetValue(caseId, out var example)
                    || !example.Products.Add(product))
                    throw new InvalidDataException();
            }
        }
        var result = cases.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => new SoilReportHistoricalCase(
            pair.Key, pair.Value.LabSoilId, pair.Value.Crop,
            Array.AsReadOnly(pair.Value.Products.Order(StringComparer.OrdinalIgnoreCase).ToArray()))).ToList();
        if (result.Any(example => example.Products.Count == 0)
            || !int.TryParse(manifest["case_count"], NumberStyles.None, CultureInfo.InvariantCulture, out var declaredCount)
            || declaredCount != result.Count
            || manifest["case_products_sha256"] != SoilReportHistoricalCaseFormat.Fingerprint(result))
            throw new InvalidDataException();
        return (result.AsReadOnly(), manifest);
    }

    private static void EnsureCompactTables(SqliteConnection connection)
    {
        // Only this deliberately small physical schema belongs in an export. Reject views, virtual tables,
        // triggers and accidental archive tables instead of allowing SQLite-owned code or private extras.
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT name, type, sql FROM sqlite_schema
            WHERE type IN ('table','view','trigger') AND name NOT GLOB 'sqlite_*' LIMIT 5
            """;
        using var reader = command.ExecuteReader();
        var names = new HashSet<string>(StringComparer.Ordinal);
        while (reader.Read())
        {
            if (reader.GetString(1) != "table" || reader.IsDBNull(2)
                || !reader.GetString(2).TrimStart().StartsWith("CREATE TABLE", StringComparison.OrdinalIgnoreCase)
                || !_compactTables.Contains(reader.GetString(0), StringComparer.Ordinal))
                throw new InvalidDataException();
            names.Add(reader.GetString(0));
        }
        if (names.Count != _compactTables.Length)
            throw new InvalidDataException();
    }

    private static Dictionary<string, string> ReadCompactManifest(SqliteConnection connection, CancellationToken cancellationToken)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT CASE WHEN typeof(key)='text' AND length(key)<=80 THEN key END,
                   CASE WHEN typeof(value)='text' AND length(value)<=512 THEN value END
            FROM recommendation_manifest LIMIT 33
            """;
        using var reader = command.ExecuteReader();
        var manifest = new Dictionary<string, string>(StringComparer.Ordinal);
        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (manifest.Count >= 32 || reader.IsDBNull(0) || reader.IsDBNull(1)
                || !manifest.TryAdd(reader.GetString(0), reader.GetString(1)))
                throw new InvalidDataException();
        }
        string[] required = ["schema_version", "export_rules_version", "original_source_sha256", "original_source_bytes",
            "exported_utc", "case_count", "case_products_sha256"];
        if (required.Any(key => !manifest.ContainsKey(key))
            || manifest["schema_version"] != SoilReportHistoricalCaseFormat._schemaVersion.ToString(CultureInfo.InvariantCulture)
            || manifest["export_rules_version"] != SoilReportHistoricalCaseFormat._exportRulesVersion
            || !IsSha256(manifest["original_source_sha256"]) || !IsSha256(manifest["case_products_sha256"])
            || !long.TryParse(manifest["original_source_bytes"], NumberStyles.None, CultureInfo.InvariantCulture, out var sourceBytes) || sourceBytes <= 0
            || !DateTimeOffset.TryParse(manifest["exported_utc"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var exported)
            || exported.Offset != TimeSpan.Zero || !manifest["exported_utc"].Contains('T')
            || !(manifest["exported_utc"].EndsWith('Z') || manifest["exported_utc"].EndsWith("+00:00", StringComparison.Ordinal)))
            throw new InvalidDataException();
        return manifest;
    }

    private static bool IsCompactName(string value) => value.Length > 0 && CleanText(value) == value;
    private static bool IsSha256(string value) => value.Length == 64 && value.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f');
}
