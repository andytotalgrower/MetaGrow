using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MetaGrow.Api.Models;
using Microsoft.Data.Sqlite;

namespace MetaGrow.Api.Services.SoilReports;

/// <summary>Allows matching to use the local corpus without depending on its SQLite storage.</summary>
public interface ISoilReportHistoricalCaseStore
{
    Task<SoilReportHistoricalCaseSnapshot> LoadAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Reads the separately provisioned historical library without changing it. Identity guardrails select
/// usable examples; old training/rate-review labels are not treated as agronomist approval requirements.
/// </summary>
public sealed partial class SoilReportHistoricalCaseStore(
    IConfiguration _configuration,
    IHostEnvironment _environment,
    ILogger<SoilReportHistoricalCaseStore> _logger) : ISoilReportHistoricalCaseStore
{
    private const long _maximumFileBytes = 2L * 1024 * 1024 * 1024;
    private const int _maximumRows = 100_000;
    private const int _maximumCases = 5_000;
    private static readonly TimeSpan _loadTimeout = TimeSpan.FromSeconds(12);
    private static readonly SoilReportHistoricalCaseSnapshot _empty = new("", Array.Empty<SoilReportHistoricalCase>());
    private readonly SemaphoreSlim _loadGate = new(1, 1);
    private FileStamp? _cachedStamp;
    private SoilReportHistoricalCaseSnapshot _cachedSnapshot = _empty;

    public async Task<SoilReportHistoricalCaseSnapshot> LoadAsync(CancellationToken cancellationToken)
    {
        // Include queueing, streaming the digest and SQLite work in the same bounded operation.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(_loadTimeout);
        var entered = false;
        FileStamp? stamp = null;
        try
        {
            await _loadGate.WaitAsync(deadline.Token);
            entered = true;
            var configuredPath = _configuration["MetaGrow:HistoricalRecommendationsPath"];
            var sourcePath = Path.GetFullPath(string.IsNullOrWhiteSpace(configuredPath)
                ? Path.Combine(_environment.ContentRootPath, "App_Data", "References", "SoilRecommendations.sqlite")
                : Path.IsPathRooted(configuredPath) ? configuredPath : Path.Combine(_environment.ContentRootPath, configuredPath));
            stamp = GetStamp(sourcePath);
            if (stamp is null)
            {
                // Do not cache absence: a corpus installed after startup must become available immediately.
                _cachedStamp = null;
                _cachedSnapshot = _empty;
                return _empty;
            }
            if (stamp == _cachedStamp)
                return _cachedSnapshot;
            if (stamp.Length is <= 0 or > _maximumFileBytes)
                throw new InvalidDataException();

            string sourceHash;
            await using (var stream = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                             128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
                sourceHash = Convert.ToHexString(await SHA256.HashDataAsync(stream, deadline.Token)).ToLowerInvariant();

            // Microsoft.Data.Sqlite's async calls execute synchronously. Run this bounded local read off-thread.
            var cases = await Task.Run(() => ReadCases(sourcePath, deadline.Token), deadline.Token);
            deadline.Token.ThrowIfCancellationRequested();
            if (GetStamp(sourcePath) != stamp)
            {
                _logger.LogWarning("Historical recommendation library changed during loading; examples were omitted.");
                return _empty;
            }

            _cachedSnapshot = new(sourceHash, cases);
            _cachedStamp = stamp;
            _logger.LogInformation("Historical recommendation library loaded {CaseCount} usable cases.", cases.Count);
            return _cachedSnapshot;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Historical recommendation library load exceeded its time limit; examples were omitted.");
            return _empty;
        }
        catch (Exception exception) when (exception is SqliteException or IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Log only the error class: exception text can contain a customer corpus's path or contents.
            _logger.LogWarning("Historical recommendation library unavailable ({FailureType}); examples were omitted.", exception.GetType().Name);
            if (entered && stamp is not null && GetStampSafely(stamp.Path) == stamp)
            {
                _cachedStamp = stamp;
                _cachedSnapshot = _empty;
            }
            return _empty;
        }
        finally
        {
            if (entered)
                _loadGate.Release();
        }
    }

    private static IReadOnlyList<SoilReportHistoricalCase> ReadCases(string sourcePath, CancellationToken cancellationToken)
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = sourcePath,
            Mode = SqliteOpenMode.ReadOnly,
            Cache = SqliteCacheMode.Private,
            Pooling = false,
            DefaultTimeout = 2
        }.ToString();
        using var connection = new SqliteConnection(connectionString);
        connection.Open();
        // Provider Cancel() is a no-op. SQLite's VM callback enforces cancellation even during a long scan.
        SQLitePCL.raw.sqlite3_progress_handler(connection.Handle!, 10_000,
            _ => cancellationToken.IsCancellationRequested ? 1 : 0, null!);
        try
        {
            using (var configuration = connection.CreateCommand())
            {
                configuration.CommandText = "PRAGMA query_only=ON; PRAGMA trusted_schema=OFF;";
                configuration.ExecuteNonQuery();
            }
            // A compact export contains the already-filtered projection, with explicit version/lineage
            // metadata. Keep the graph path for rebuilding exports from the untouched source archive.
            if (IsCompactLibrary(connection))
                return ReadCompactCases(connection, cancellationToken);
            EnsurePhysicalTables(connection);
            var nodes = ReadNodes(connection, cancellationToken);
            var edges = ReadEdges(connection, cancellationToken);
            var cases = new List<SoilReportHistoricalCase>();
            foreach (var entry in nodes.OrderBy(entry => entry.Key, StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var pair = entry.Value;
                if (pair.Type != "LearningPair")
                    continue;
                if (!IsCurrent(pair) || pair.IdentityStatus != "keep_validated_current_sample"
                    || pair.ClusterStatus != "linked" || pair.Crop.Length == 0)
                    continue;

                var samples = Targets(edges, "LEARNING_PAIR_HAS_INPUT_SAMPLE", entry.Key);
                var sets = Targets(edges, "LEARNING_PAIR_HAS_RECOMMENDATION_SET", entry.Key);
                if (samples.Count != 1 || sets.Count != 1
                    || !TryNode(nodes, samples.Single(), "SoilSample", out var sample) || !IsCurrent(sample)
                    || !TryNode(nodes, sets.Single(), "RecommendationSet", out _))
                    continue;

                var labIds = new HashSet<int>();
                var invalidLink = false;
                var clusters = Targets(edges, "SOIL_SAMPLE_MATCHES_REGISTRY_CLUSTER", samples.Single());
                foreach (var clusterId in clusters)
                {
                    if (!TryNode(nodes, clusterId, "RegistryIdentityCluster", out _))
                    {
                        invalidLink = true;
                        continue;
                    }
                    foreach (var cmsId in Targets(edges, "REGISTRY_CLUSTER_HAS_CMS_SOIL_TEST", clusterId))
                    {
                        if (!TryNode(nodes, cmsId, "CMSSoilTest", out var cms) || cms.LabSoilId <= 0)
                            invalidLink = true;
                        else
                            labIds.Add(cms.LabSoilId);
                    }
                }
                // Duplicate CMS nodes for the same lab ID are one identity; different IDs are ambiguous.
                if (invalidLink || labIds.Count != 1)
                    continue;

                var products = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var recommendationId in Targets(edges, "RECOMMENDATION_SET_HAS_RECOMMENDATION", sets.Single()))
                {
                    if (!TryNode(nodes, recommendationId, "Recommendation", out _))
                        continue;
                    foreach (var productId in Targets(edges, "RECOMMENDATION_RECOMMENDS_PRODUCT", recommendationId))
                        if (TryNode(nodes, productId, "Product", out var product) && product.Product.Length > 0)
                            products.Add(product.Product);
                }
                if (products.Count == 0)
                    continue;
                // Only a digest of the private source identifier leaves this loader.
                var caseId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(entry.Key))).ToLowerInvariant();
                cases.Add(new(caseId, labIds.Single(), pair.Crop,
                    Array.AsReadOnly(products.Order(StringComparer.OrdinalIgnoreCase).ToArray())));
                if (cases.Count > _maximumCases)
                    throw new InvalidDataException();
            }
            return cases.AsReadOnly();
        }
        finally
        {
            SQLitePCL.raw.sqlite3_progress_handler(connection.Handle!, 0, null!, null!);
        }
    }

    private static void EnsurePhysicalTables(SqliteConnection connection)
    {
        // Do not execute corpus-owned views, virtual tables or triggers to discover examples.
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name, type, sql FROM sqlite_schema WHERE name IN ('kg_nodes', 'kg_edges')";
        using var reader = command.ExecuteReader();
        var tables = new HashSet<string>(StringComparer.Ordinal);
        while (reader.Read())
        {
            if (reader.GetString(1) != "table" || reader.IsDBNull(2)
                || !reader.GetString(2).TrimStart().StartsWith("CREATE TABLE", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException();
            tables.Add(reader.GetString(0));
        }
        if (tables.Count != 2)
            throw new InvalidDataException();
    }

    private static Dictionary<string, Node> ReadNodes(SqliteConnection connection, CancellationToken cancellationToken)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT CASE WHEN length(node_id) <= 512 THEN node_id END, node_type,
                   CASE WHEN length(properties_json) <= 65536 THEN properties_json END,
                   CASE WHEN length(review_status) <= 512 THEN review_status ELSE 'blocked' END
            FROM kg_nodes
            WHERE node_type IN ('LearningPair','SoilSample','RegistryIdentityCluster','CMSSoilTest',
                                'RecommendationSet','Recommendation','Product') LIMIT $limit
            """;
        command.Parameters.AddWithValue("$limit", _maximumRows + 1);
        using var reader = command.ExecuteReader();
        var nodes = new Dictionary<string, Node>(StringComparer.Ordinal);
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        var duplicateIds = new HashSet<string>(StringComparer.Ordinal);
        var count = 0;
        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++count > _maximumRows)
                throw new InvalidDataException();
            if (reader.IsDBNull(0) || reader.IsDBNull(1))
                continue;
            var id = reader.GetString(0);
            if (!IsIdentifier(id) || duplicateIds.Contains(id))
                continue;
            if (!seenIds.Add(id))
            {
                nodes.Remove(id);
                duplicateIds.Add(id);
                continue;
            }
            if (reader.IsDBNull(2))
                continue;
            var json = reader.GetString(2);
            if (json.Length > 65_536)
                continue;
            try
            {
                using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                    continue;
                var properties = document.RootElement;
                var status = reader.IsDBNull(3) ? "" : reader.GetString(3);
                var labId = int.TryParse(Value(properties, "LabSoilId"), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out var parsedLabId) ? parsedLabId : 0;
                nodes.Add(id, new(reader.GetString(1), CleanText(Value(properties, "report_crop")),
                    CleanText(Value(properties, "normalised_product_name")), Value(properties, "sample_role"),
                    Value(properties, "current_or_historical"), Value(properties, "identity_status"),
                    Value(properties, "registry_identity_cluster_status"),
                    RequiresReview(Value(properties, "manual_review_required")), IsExcludedStatus(status), labId));
            }
            catch (JsonException)
            {
                // One malformed extraction must not hide otherwise usable historical examples.
            }
        }
        return nodes;
    }

    private static Dictionary<(string Type, string From), HashSet<string>> ReadEdges(SqliteConnection connection, CancellationToken cancellationToken)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT edge_type,
                   CASE WHEN length(from_node_id) <= 512 THEN from_node_id END,
                   CASE WHEN length(to_node_id) <= 512 THEN to_node_id END
            FROM kg_edges WHERE edge_type IN (
                'LEARNING_PAIR_HAS_RECOMMENDATION_SET','RECOMMENDATION_SET_HAS_RECOMMENDATION',
                'RECOMMENDATION_RECOMMENDS_PRODUCT','LEARNING_PAIR_HAS_INPUT_SAMPLE',
                'SOIL_SAMPLE_MATCHES_REGISTRY_CLUSTER','REGISTRY_CLUSTER_HAS_CMS_SOIL_TEST') LIMIT $limit
            """;
        command.Parameters.AddWithValue("$limit", _maximumRows + 1);
        using var reader = command.ExecuteReader();
        var edges = new Dictionary<(string Type, string From), HashSet<string>>();
        var count = 0;
        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++count > _maximumRows)
                throw new InvalidDataException();
            if (reader.IsDBNull(0) || reader.IsDBNull(1) || reader.IsDBNull(2))
                continue;
            var from = reader.GetString(1);
            var to = reader.GetString(2);
            if (!IsIdentifier(from) || !IsIdentifier(to))
                continue;
            var key = (reader.GetString(0), from);
            if (!edges.TryGetValue(key, out var targets))
                edges.Add(key, targets = new(StringComparer.Ordinal));
            targets.Add(to);
        }
        return edges;
    }

    private static HashSet<string> Targets(Dictionary<(string Type, string From), HashSet<string>> edges, string type, string from)
        => edges.TryGetValue((type, from), out var targets) ? targets : [];

    private static bool TryNode(Dictionary<string, Node> nodes, string id, string type, out Node node)
    {
        if (nodes.TryGetValue(id, out var found) && found.Type == type && !found.Excluded)
        {
            node = found;
            return true;
        }
        node = null!;
        return false;
    }

    private static bool IsCurrent(Node node)
        => !node.Excluded && !node.RequiresReview && node.SampleRole == "current_sample"
           && (node.CurrentOrHistorical.Length == 0 || node.CurrentOrHistorical is "current" or "current_sample");

    private static bool IsExcludedStatus(string status)
        => new[] { "ambiguous", "context_only", "historical_reference", "candidate", "quarantine", "blocked" }
            .Any(value => status.Contains(value, StringComparison.OrdinalIgnoreCase));

    private static bool RequiresReview(string value)
        // Missing flags occur in older extractions; an explicit but unrecognised flag is uncertain.
        => value.Length > 0 && value != "0" && !value.Equals("false", StringComparison.OrdinalIgnoreCase)
           && !value.Equals("no", StringComparison.OrdinalIgnoreCase);

    private static bool IsIdentifier(string value) => value.Length is > 0 and <= 512 && !value.Any(char.IsControl);

    private static string CleanText(string value)
    {
        // These fields are names, not a channel for historical narrative or embedded instructions.
        if (value.Length > 160 || value.Any(char.IsControl))
            return "";
        var cleaned = string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return cleaned.Equals("unknown", StringComparison.OrdinalIgnoreCase) || cleaned.Equals("n/a", StringComparison.OrdinalIgnoreCase)
            ? "" : cleaned;
    }

    private static string Value(JsonElement properties, string name)
        => properties.TryGetProperty(name, out var value) ? value.ValueKind switch
        {
            JsonValueKind.String => value.GetString()?.Trim() ?? "",
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => ""
        } : "";

    private static FileStamp? GetStamp(string path)
    {
        var file = new FileInfo(path);
        return file.Exists ? new(path, file.Length, file.LastWriteTimeUtc, file.CreationTimeUtc) : null;
    }

    private static FileStamp? GetStampSafely(string path)
    {
        try { return GetStamp(path); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return null; }
    }

    private sealed record FileStamp(string Path, long Length, DateTime ModifiedUtc, DateTime CreatedUtc);
    private sealed record Node(string Type, string Crop, string Product, string SampleRole, string CurrentOrHistorical,
        string IdentityStatus, string ClusterStatus, bool RequiresReview, bool Excluded, int LabSoilId);
}
