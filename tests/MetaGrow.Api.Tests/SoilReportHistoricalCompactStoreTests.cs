using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MetaGrow.Api.Models;
using MetaGrow.Api.Services.SoilReports;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace MetaGrow.Api.Tests;

/// <summary>Validate the compact export contract using isolated fixtures, never the downloaded or application corpus.</summary>
public sealed class SoilReportHistoricalCompactStoreTests
{
    [Fact]
    public async Task Compact_cases_preserve_ids_lab_links_corrected_crops_and_product_names()
    {
        using var fixture = new CompactDatabase();
        var snapshot = await fixture.Store().LoadAsync(CancellationToken.None);

        Assert.Equal(Shape(fixture.Cases), Shape(snapshot.Cases));
        Assert.Equal(FileHash(fixture.Path), snapshot.SourceHash);
        // Runtime provenance hashes the deployed bytes; the archived source digest remains separate manifest lineage.
        Assert.NotEqual(CompactDatabase._originalSourceHash, snapshot.SourceHash);
        Assert.Equal(2, snapshot.Cases.Count);
        Assert.Equal(new[] { "Dolomite", "Lime" }, snapshot.Cases.Single(item => item.LabSoilId == 100).Products);
    }

    [Fact]
    public async Task Loading_read_only_compact_source_changes_no_bytes_attributes_or_timestamps()
    {
        using var fixture = new CompactDatabase();
        File.SetAttributes(fixture.Path, File.GetAttributes(fixture.Path) | FileAttributes.ReadOnly);
        var beforeHash = FileHash(fixture.Path);
        var beforeTime = File.GetLastWriteTimeUtc(fixture.Path);

        Assert.Equal(2, (await fixture.Store().LoadAsync(CancellationToken.None)).Cases.Count);

        Assert.Equal(beforeHash, FileHash(fixture.Path));
        Assert.Equal(beforeTime, File.GetLastWriteTimeUtc(fixture.Path));
        Assert.True(File.GetAttributes(fixture.Path).HasFlag(FileAttributes.ReadOnly));
        Assert.Single(Directory.GetFiles(fixture.DirectoryPath));
    }

    [Fact]
    public async Task Compact_cache_is_invalidated_when_a_complete_replacement_arrives()
    {
        using var fixture = new CompactDatabase();
        var store = fixture.Store();
        var before = await store.LoadAsync(CancellationToken.None);

        fixture.Cases.Add(new(Id("third"), 102, "Banana", ["Gypsum"]));
        fixture.Rewrite();
        // Timestamp resolution is independent of the reader's cache contract.
        File.SetLastWriteTimeUtc(fixture.Path, DateTime.UtcNow.AddSeconds(2));
        var after = await store.LoadAsync(CancellationToken.None);

        Assert.Equal(3, after.Cases.Count);
        Assert.NotEqual(before.SourceHash, after.SourceHash);
        Assert.Contains(after.Cases, item => item.LabSoilId == 102 && item.Crop == "Banana");
    }

    [Theory]
    [InlineData("schema_version")]
    [InlineData("export_rules_version")]
    [InlineData("original_source_sha256")]
    [InlineData("original_source_bytes")]
    [InlineData("exported_utc")]
    [InlineData("case_count")]
    [InlineData("case_products_sha256")]
    public async Task Missing_manifest_fields_reject_the_entire_compact_library(string key)
    {
        using var fixture = new CompactDatabase();
        fixture.Execute("DELETE FROM recommendation_manifest WHERE key=$key", ("$key", key));
        await AssertRejected(fixture);
    }

    [Theory]
    [InlineData("schema_version", "2")]
    [InlineData("export_rules_version", "unknown-rules")]
    [InlineData("original_source_sha256", "not-a-source-hash")]
    [InlineData("original_source_bytes", "0")]
    [InlineData("original_source_bytes", "not-a-byte-count")]
    [InlineData("exported_utc", "not-a-date")]
    [InlineData("exported_utc", "2026-12-03T00:00:00+10:00")]
    [InlineData("case_count", "-1")]
    [InlineData("case_count", "3")]
    [InlineData("case_products_sha256", "not-a-case-hash")]
    [InlineData("case_products_sha256", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public async Task Invalid_or_inconsistent_manifest_fields_reject_the_entire_compact_library(string key, string value)
    {
        using var fixture = new CompactDatabase();
        fixture.Execute("UPDATE recommendation_manifest SET value=$value WHERE key=$key", ("$key", key), ("$value", value));
        await AssertRejected(fixture);
    }

    [Theory]
    [InlineData("PRAGMA application_id=0")]
    [InlineData("PRAGMA application_id=123")]
    [InlineData("PRAGMA user_version=0")]
    [InlineData("PRAGMA user_version=2")]
    [InlineData("DROP TABLE recommendation_manifest")]
    [InlineData("CREATE TABLE unrelated_private_data(value TEXT)")]
    [InlineData("CREATE VIEW arbitrary_view AS SELECT * FROM recommendation_cases")]
    [InlineData("DROP TABLE recommendation_case_products; CREATE VIEW recommendation_case_products AS SELECT case_id, 'Lime' AS product FROM recommendation_cases")]
    public async Task Unknown_schema_or_executable_schema_objects_are_not_treated_as_a_valid_export(string sql)
    {
        using var fixture = new CompactDatabase();
        fixture.Execute(sql);
        await AssertRejected(fixture);
    }

    [Theory]
    [InlineData("UPDATE recommendation_cases SET lab_soil_id=0")]
    [InlineData("UPDATE recommendation_cases SET lab_soil_id=-1")]
    [InlineData("UPDATE recommendation_cases SET lab_soil_id=2147483648")]
    [InlineData("UPDATE recommendation_cases SET lab_soil_id='bad-lab-id'")]
    [InlineData("UPDATE recommendation_cases SET crop=''")]
    [InlineData("UPDATE recommendation_cases SET crop=' Avocado '")]
    [InlineData("UPDATE recommendation_cases SET crop='unknown'")]
    [InlineData("UPDATE recommendation_cases SET case_id='private-original-case-name' WHERE lab_soil_id=100")]
    [InlineData("UPDATE recommendation_case_products SET product='' WHERE product='Lime'")]
    [InlineData("UPDATE recommendation_case_products SET product=' Lime ' WHERE product='Lime'")]
    [InlineData("DELETE FROM recommendation_case_products")]
    [InlineData("INSERT INTO recommendation_case_products VALUES ('bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb','Boron')")]
    public async Task Invalid_rows_or_orphan_products_reject_the_whole_export_instead_of_silently_changing_cases(string sql)
    {
        using var fixture = new CompactDatabase();
        fixture.Execute(sql);
        await AssertRejected(fixture);
    }

    [Fact]
    public async Task Case_payload_changes_require_a_matching_manifest_fingerprint()
    {
        using var fixture = new CompactDatabase();
        fixture.Execute("UPDATE recommendation_cases SET crop='Mango' WHERE lab_soil_id=100");
        await AssertRejected(fixture);
    }

    [Theory]
    [InlineData("INSERT INTO recommendation_cases SELECT * FROM recommendation_cases WHERE lab_soil_id=100")]
    [InlineData("INSERT INTO recommendation_case_products SELECT * FROM recommendation_case_products LIMIT 1")]
    [InlineData("INSERT INTO recommendation_case_products SELECT case_id,'LIME' FROM recommendation_case_products WHERE product='Lime'")]
    [InlineData("INSERT INTO recommendation_manifest SELECT * FROM recommendation_manifest WHERE key='schema_version'")]
    public async Task Duplicate_rows_in_malformed_unconstrained_tables_are_rejected(string sql)
    {
        // The export writer creates constraints. The reader must also reject a malformed replacement that omits them.
        using var fixture = new CompactDatabase(constrained: false);
        fixture.Execute(sql);
        await AssertRejected(fixture);
    }

    [Fact]
    public async Task A_valid_empty_export_is_distinguishable_from_a_corrupt_library()
    {
        using var fixture = new CompactDatabase();
        fixture.Cases.Clear(); fixture.Rewrite();

        var snapshot = await fixture.Store().LoadAsync(CancellationToken.None);

        Assert.Empty(snapshot.Cases);
        Assert.Equal(FileHash(fixture.Path), snapshot.SourceHash);
    }

    [Fact]
    public async Task Synthetic_graph_and_its_compact_projection_return_identical_eligible_cases()
    {
        using var graph = new CompactDatabase();
        graph.WriteGraph();
        var legacy = await graph.Store().LoadAsync(CancellationToken.None);
        Assert.Equal(2, legacy.Cases.Count);

        using var compact = new CompactDatabase();
        compact.Cases.Clear(); compact.Cases.AddRange(legacy.Cases); compact.Rewrite();
        var exported = await compact.Store().LoadAsync(CancellationToken.None);

        Assert.Equal(Shape(legacy.Cases), Shape(exported.Cases));
        Assert.NotEqual(legacy.SourceHash, exported.SourceHash);
        Assert.DoesNotContain(exported.Cases, item => item.LabSoilId is 777 or 888);
    }

    private static async Task AssertRejected(CompactDatabase fixture)
    {
        var snapshot = await fixture.Store().LoadAsync(CancellationToken.None);
        Assert.Empty(snapshot.Cases);
        Assert.Empty(snapshot.SourceHash);
    }

    // Independent field-wise shape makes parity assertions compare product contents, not list references.
    private static string Shape(IEnumerable<SoilReportHistoricalCase> cases) => JsonSerializer.Serialize(cases.OrderBy(item => item.CaseId, StringComparer.Ordinal)
        .Select(item => new { item.CaseId, item.LabSoilId, item.Crop, Products = item.Products.Order(StringComparer.Ordinal) }));
    private static string Id(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    private static string FileHash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    /// <summary>Every write is confined to this fixture's synthetic temporary database.</summary>
    private sealed class CompactDatabase : IDisposable
    {
        public const string _originalSourceHash = "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc";
        private readonly bool _constrained;
        public string DirectoryPath { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "MetaGrow-compact-history-tests-" + Guid.NewGuid().ToString("N"));
        public string Path => System.IO.Path.Combine(DirectoryPath, "synthetic.sqlite");
        public List<SoilReportHistoricalCase> Cases { get; } = [new(Id("first"), 100, "Avocado", ["Dolomite", "Lime"]),
            new(Id("second"), 101, "Banana", ["Boron Elemental"])];

        public CompactDatabase(bool constrained = true)
        {
            _constrained = constrained;
            Directory.CreateDirectory(DirectoryPath);
            Rewrite();
        }

        public SoilReportHistoricalCaseStore Store() => new(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["MetaGrow:HistoricalRecommendationsPath"] = Path }).Build(),
            new TestEnvironment(DirectoryPath), NullLogger<SoilReportHistoricalCaseStore>.Instance);

        public void Rewrite()
        {
            if (File.Exists(Path)) File.Delete(Path);
            using var connection = Open();
            using var transaction = connection.BeginTransaction();
            Command(connection, transaction, "PRAGMA application_id=1296520008; PRAGMA user_version=1; "
                + "CREATE TABLE recommendation_cases(case_id TEXT NOT NULL" + (_constrained ? " PRIMARY KEY" : "") + ",lab_soil_id INTEGER NOT NULL,crop TEXT NOT NULL); "
                + "CREATE TABLE recommendation_case_products(case_id TEXT NOT NULL,product TEXT NOT NULL" + (_constrained ? ",PRIMARY KEY(case_id,product),FOREIGN KEY(case_id) REFERENCES recommendation_cases(case_id)" : "") + "); "
                + "CREATE TABLE recommendation_manifest(key TEXT NOT NULL" + (_constrained ? " PRIMARY KEY" : "") + ",value TEXT NOT NULL);");
            foreach (var item in Cases)
            {
                Command(connection, transaction, "INSERT INTO recommendation_cases VALUES ($id,$lab,$crop)", ("$id", item.CaseId), ("$lab", item.LabSoilId), ("$crop", item.Crop));
                foreach (var product in item.Products)
                    Command(connection, transaction, "INSERT INTO recommendation_case_products VALUES ($id,$product)", ("$id", item.CaseId), ("$product", product));
            }
            var manifest = new Dictionary<string, string>
            {
                ["schema_version"] = "1", ["export_rules_version"] = "soil-history-cases-v1",
                ["original_source_sha256"] = _originalSourceHash, ["original_source_bytes"] = "408641536",
                ["exported_utc"] = "2026-12-03T00:00:00.0000000Z", ["case_count"] = Cases.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["case_products_sha256"] = SoilReportHistoricalCaseFormat.Fingerprint(Cases)
            };
            foreach (var pair in manifest)
                Command(connection, transaction, "INSERT INTO recommendation_manifest VALUES ($key,$value)", ("$key", pair.Key), ("$value", pair.Value));
            transaction.Commit();
        }

        public void Execute(string sql, params (string Name, object Value)[] parameters)
        {
            using var connection = Open(); Command(connection, null, sql, parameters);
        }

        public void WriteGraph()
        {
            File.Delete(Path);
            using var connection = Open(); using var transaction = connection.BeginTransaction();
            Command(connection, transaction, "CREATE TABLE kg_nodes(node_id TEXT,node_type TEXT,review_status TEXT,properties_json TEXT); "
                + "CREATE TABLE kg_edges(edge_type TEXT,from_node_id TEXT,to_node_id TEXT);");
            void Node(string id, string type, object properties) => Command(connection, transaction,
                "INSERT INTO kg_nodes VALUES ($id,$type,'eligible_after_identity_guardrails',$json)", ("$id", id), ("$type", type), ("$json", JsonSerializer.Serialize(properties)));
            void Edge(string type, string from, string to) => Command(connection, transaction,
                "INSERT INTO kg_edges VALUES ($type,$from,$to)", ("$type", type), ("$from", from), ("$to", to));
            void Add(string key, int[] labIds, string crop, string[] products)
            {
                var pair = "pair:" + key; var sample = "sample:" + key; var cluster = "cluster:" + key; var set = "set:" + key;
                Node(pair, "LearningPair", new { report_crop = crop, cms_crop = "SUGAR", sample_role = "current_sample", current_or_historical = "current", identity_status = "keep_validated_current_sample", registry_identity_cluster_status = "linked", manual_review_required = false });
                Node(sample, "SoilSample", new { sample_role = "current_sample", current_or_historical = "current", manual_review_required = false });
                Node(cluster, "RegistryIdentityCluster", new { }); Node(set, "RecommendationSet", new { });
                Edge("LEARNING_PAIR_HAS_INPUT_SAMPLE", pair, sample); Edge("LEARNING_PAIR_HAS_RECOMMENDATION_SET", pair, set);
                Edge("SOIL_SAMPLE_MATCHES_REGISTRY_CLUSTER", sample, cluster);
                for (var index = 0; index < labIds.Length; index++)
                {
                    var lab = $"lab:{key}:{index}"; Node(lab, "CMSSoilTest", new { LabSoilId = labIds[index] });
                    Edge("REGISTRY_CLUSTER_HAS_CMS_SOIL_TEST", cluster, lab);
                }
                for (var index = 0; index < products.Length; index++)
                {
                    var recommendation = $"rec:{key}:{index}"; var product = $"product:{key}:{index}";
                    Node(recommendation, "Recommendation", new { }); Node(product, "Product", new { normalised_product_name = products[index] });
                    Edge("RECOMMENDATION_SET_HAS_RECOMMENDATION", set, recommendation); Edge("RECOMMENDATION_RECOMMENDS_PRODUCT", recommendation, product);
                }
            }
            Add("first", [100], "Avocado", ["Dolomite", "Lime", "LIME"]);
            Add("second", [101], "Banana", ["Boron Elemental"]);
            Add("ambiguous", [777, 888], "Sugar", ["Gypsum"]);
            transaction.Commit();
        }

        private SqliteConnection Open()
        {
            // Deliberately permit malformed fixture links so reader validation, rather than the fixture's
            // foreign-key enforcement, is what rejects orphaned or conflicting replacement data.
            var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path, Pooling = false, ForeignKeys = false }.ToString());
            connection.Open(); return connection;
        }

        private static void Command(SqliteConnection connection, SqliteTransaction? transaction, string sql, params (string Name, object Value)[] parameters)
        {
            using var command = connection.CreateCommand(); command.Transaction = transaction; command.CommandText = sql;
            foreach (var parameter in parameters) command.Parameters.AddWithValue(parameter.Name, parameter.Value);
            command.ExecuteNonQuery();
        }

        public void Dispose()
        {
            // Delete only exact files in this test's own temporary directory; no recursive customer-data cleanup.
            foreach (var filename in Directory.GetFiles(DirectoryPath))
            { File.SetAttributes(filename, FileAttributes.Normal); File.Delete(filename); }
            Directory.Delete(DirectoryPath);
        }
    }

    private sealed class TestEnvironment(string _contentRoot) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Testing";
        public string ApplicationName { get; set; } = "MetaGrow.Api.Tests";
        public string ContentRootPath { get; set; } = _contentRoot;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
