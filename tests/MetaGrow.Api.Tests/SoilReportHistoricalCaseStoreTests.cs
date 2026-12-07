using System.Security.Cryptography;
using System.Text.Json;
using MetaGrow.Api.Services.SoilReports;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace MetaGrow.Api.Tests;

public sealed class SoilReportHistoricalCaseStoreTests
{
    [Fact]
    public async Task Current_sample_with_one_lab_identity_keeps_corrected_crop_and_deduplicates_products()
    {
        using var fixture = new HistoricalDatabase();
        fixture.AddCase("private-source/report.sqlite|case-one", [100], "Avocado", ["Lime", "LIME", "Dolomite"]);
        var store = fixture.Store();

        var snapshot = await store.LoadAsync(CancellationToken.None);
        var example = Assert.Single(snapshot.Cases);
        Assert.Equal(100, example.LabSoilId);
        // SUGAR in the source metadata is stale; the report's corrected crop identifies this historical case.
        Assert.Equal("Avocado", example.Crop);
        Assert.Equal(2, example.Products.Count);
        Assert.Contains(example.Products, product => product.Equals("Lime", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("Dolomite", example.Products);
        Assert.DoesNotContain("private-source", example.CaseId);
        Assert.DoesNotContain("report.sqlite", example.CaseId);
        Assert.NotEmpty(snapshot.SourceHash);
        Assert.Equal(snapshot.SourceHash, (await store.LoadAsync(CancellationToken.None)).SourceHash);
    }

    [Theory]
    [InlineData("historical_reference", "keep_validated_current_sample", false)]
    [InlineData("unknown_role", "keep_validated_current_sample", false)]
    [InlineData("current_sample", "ambiguous_match", false)]
    [InlineData("current_sample", "context_only", false)]
    [InlineData("current_sample", "keep_validated_current_sample", true)]
    public async Task Uncertain_identity_or_non_current_sample_does_not_become_a_comparable_case(string role, string identity, bool requiresReview)
    {
        using var fixture = new HistoricalDatabase();
        fixture.AddCase("uncertain-case", [100], "Avocado", ["Lime"], role, identity, requiresReview);
        Assert.Empty((await fixture.Store().LoadAsync(CancellationToken.None)).Cases);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task Invalid_lab_identifiers_are_excluded(int labId)
    {
        using var fixture = new HistoricalDatabase();
        fixture.AddCase("invalid-lab", [labId], "Avocado", ["Lime"]);
        Assert.Empty((await fixture.Store().LoadAsync(CancellationToken.None)).Cases);
    }

    [Fact]
    public async Task Missing_or_ambiguous_lab_links_are_excluded_but_duplicate_links_to_the_same_lab_are_one_identity()
    {
        using var fixture = new HistoricalDatabase();
        fixture.AddCase("missing-lab", [], "Avocado", ["Lime"]);
        fixture.AddCase("ambiguous-lab", [100, 101], "Avocado", ["Lime"]);
        fixture.AddCase("duplicate-lab", [102, 102], "Avocado", ["Lime"]);

        var example = Assert.Single((await fixture.Store().LoadAsync(CancellationToken.None)).Cases);
        Assert.Equal(102, example.LabSoilId);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public async Task A_case_without_a_report_crop_is_not_a_comparable_example(string crop)
    {
        using var fixture = new HistoricalDatabase();
        fixture.AddCase("no-crop", [100], crop, ["Lime"]);
        Assert.Empty((await fixture.Store().LoadAsync(CancellationToken.None)).Cases);
    }

    [Fact]
    public async Task A_case_without_a_product_recommendation_is_not_returned()
    {
        using var fixture = new HistoricalDatabase();
        fixture.AddCase("no-product", [100], "Avocado", []);
        Assert.Empty((await fixture.Store().LoadAsync(CancellationToken.None)).Cases);
    }

    [Fact]
    public async Task A_malformed_case_does_not_discard_other_usable_examples()
    {
        using var fixture = new HistoricalDatabase();
        fixture.AddCase("good-case", [100], "Avocado", ["Lime"]);
        fixture.AddCase("bad-case", [101], "Banana", ["Boron"]);
        using (var connection = fixture.Open())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "UPDATE kg_nodes SET properties_json='{not json' WHERE node_id='pair:bad-case'";
            command.ExecuteNonQuery();
        }

        var example = Assert.Single((await fixture.Store().LoadAsync(CancellationToken.None)).Cases);
        Assert.Equal(100, example.LabSoilId);
    }

    [Fact]
    public async Task Loading_a_read_only_library_preserves_its_bytes_timestamp_and_file_attributes()
    {
        using var fixture = new HistoricalDatabase();
        fixture.AddCase("read-only-case", [100], "Avocado", ["Lime"]);
        File.SetAttributes(fixture.Path, File.GetAttributes(fixture.Path) | FileAttributes.ReadOnly);
        var beforeHash = SHA256.HashData(await File.ReadAllBytesAsync(fixture.Path));
        var beforeTime = File.GetLastWriteTimeUtc(fixture.Path);

        Assert.Single((await fixture.Store().LoadAsync(CancellationToken.None)).Cases);

        Assert.Equal(beforeHash, SHA256.HashData(await File.ReadAllBytesAsync(fixture.Path)));
        Assert.Equal(beforeTime, File.GetLastWriteTimeUtc(fixture.Path));
        Assert.True(File.GetAttributes(fixture.Path).HasFlag(FileAttributes.ReadOnly));
        Assert.Single(Directory.GetFiles(fixture.DirectoryPath));
    }

    [Fact]
    public async Task A_changed_source_file_invalidates_the_cached_snapshot()
    {
        using var fixture = new HistoricalDatabase();
        fixture.AddCase("first", [100], "Avocado", ["Lime"]);
        var store = fixture.Store();
        var first = await store.LoadAsync(CancellationToken.None);
        Assert.Single(first.Cases);

        fixture.AddCase("second", [101], "Banana", ["Boron Elemental"]);
        // Deliberately change this synthetic fixture's stamp, independently of filesystem timestamp resolution.
        File.SetLastWriteTimeUtc(fixture.Path, DateTime.UtcNow.AddSeconds(2));
        var second = await store.LoadAsync(CancellationToken.None);

        Assert.Equal(2, second.Cases.Count);
        Assert.NotEqual(first.SourceHash, second.SourceHash);
        Assert.Contains(second.Cases, example => example.LabSoilId == 101 && example.Crop == "Banana");
    }

    [Fact]
    public async Task A_missing_library_leaves_generation_available_and_can_be_loaded_when_it_arrives()
    {
        using var fixture = new HistoricalDatabase();
        File.Delete(fixture.Path);
        var store = fixture.Store();
        Assert.Empty((await store.LoadAsync(CancellationToken.None)).Cases);

        fixture.CreateSchema();
        fixture.AddCase("arrived-later", [100], "Avocado", ["Lime"]);
        Assert.Single((await store.LoadAsync(CancellationToken.None)).Cases);
    }

    [Fact]
    public async Task Malformed_or_unrelated_database_files_leave_generation_available()
    {
        using var fixture = new HistoricalDatabase();
        File.WriteAllText(fixture.Path, "This is an isolated malformed test fixture, not SQLite.");
        Assert.Empty((await fixture.Store().LoadAsync(CancellationToken.None)).Cases);

        File.Delete(fixture.Path);
        using (var connection = fixture.Open())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "CREATE TABLE unrelated (value TEXT)";
            command.ExecuteNonQuery();
        }
        Assert.Empty((await fixture.Store().LoadAsync(CancellationToken.None)).Cases);
    }

    /// <summary>Owns a synthetic graph in a unique temporary directory; no application or downloaded database is opened.</summary>
    // Reuse one synthetic graph shape for reader and exporter tests so their eligibility assumptions agree.
    internal sealed class HistoricalDatabase : IDisposable
    {
        public string DirectoryPath { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "MetaGrow-history-tests-" + Guid.NewGuid().ToString("N"));
        public string Path => System.IO.Path.Combine(DirectoryPath, "synthetic.sqlite");

        public HistoricalDatabase()
        {
            Directory.CreateDirectory(DirectoryPath);
            CreateSchema();
        }

        public SoilReportHistoricalCaseStore Store() => new(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["MetaGrow:HistoricalRecommendationsPath"] = Path }).Build(),
            new TestEnvironment(DirectoryPath), NullLogger<SoilReportHistoricalCaseStore>.Instance);

        public SqliteConnection Open()
        {
            var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path, Pooling = false }.ToString());
            connection.Open();
            return connection;
        }

        public void CreateSchema()
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE kg_nodes (node_id TEXT, node_type TEXT, node_key TEXT, display_name TEXT,
                    source_system TEXT, source_table TEXT, source_id TEXT, dataset_layer TEXT,
                    review_status TEXT, confidence TEXT, created_by_process TEXT, properties_json TEXT);
                CREATE TABLE kg_edges (edge_id TEXT, edge_type TEXT, from_node_id TEXT, to_node_id TEXT,
                    source_system TEXT, source_table TEXT, source_id TEXT, evidence_id TEXT, dataset_layer TEXT,
                    review_status TEXT, confidence TEXT, created_by_process TEXT, properties_json TEXT);
                """;
            command.ExecuteNonQuery();
        }

        public void AddCase(string caseKey, int[] labIds, string crop, string[] products,
            string role = "current_sample", string identity = "keep_validated_current_sample", bool requiresReview = false)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction();
            void Node(string id, string type, object properties, string status = "eligible_after_identity_guardrails")
            {
                using var command = connection.CreateCommand(); command.Transaction = transaction;
                command.CommandText = "INSERT INTO kg_nodes (node_id,node_type,review_status,properties_json) VALUES ($id,$type,$status,$json)";
                command.Parameters.AddWithValue("$id", id); command.Parameters.AddWithValue("$type", type);
                command.Parameters.AddWithValue("$status", status); command.Parameters.AddWithValue("$json", JsonSerializer.Serialize(properties));
                command.ExecuteNonQuery();
            }
            void Edge(string type, string from, string to)
            {
                using var command = connection.CreateCommand(); command.Transaction = transaction;
                command.CommandText = "INSERT INTO kg_edges (edge_id,edge_type,from_node_id,to_node_id) VALUES ($id,$type,$from,$to)";
                command.Parameters.AddWithValue("$id", Guid.NewGuid().ToString()); command.Parameters.AddWithValue("$type", type);
                command.Parameters.AddWithValue("$from", from); command.Parameters.AddWithValue("$to", to); command.ExecuteNonQuery();
            }
            var pair = "pair:" + caseKey; var sample = "sample:" + caseKey; var cluster = "cluster:" + caseKey; var set = "set:" + caseKey;
            Node(pair, "LearningPair", new { learning_pair_id = caseKey, report_crop = crop, cms_crop = "SUGAR", sample_role = role,
                current_or_historical = role, identity_status = identity, registry_identity_cluster_status = "linked", manual_review_required = requiresReview });
            Node(sample, "SoilSample", new { crop, sample_role = role, current_or_historical = role, manual_review_required = requiresReview });
            Node(cluster, "RegistryIdentityCluster", new { });
            Node(set, "RecommendationSet", new { learning_pair_id = caseKey }, "product_rate_review_required");
            Edge("LEARNING_PAIR_HAS_RECOMMENDATION_SET", pair, set);
            Edge("LEARNING_PAIR_HAS_RECOMMENDATION_SET", pair, set); // Duplicate extracted edges must not duplicate a case.
            Edge("LEARNING_PAIR_HAS_INPUT_SAMPLE", pair, sample);
            Edge("SOIL_SAMPLE_MATCHES_REGISTRY_CLUSTER", sample, cluster);
            for (var index = 0; index < labIds.Length; index++)
            {
                var lab = $"lab:{caseKey}:{index}";
                Node(lab, "CMSSoilTest", new { LabSoilId = labIds[index], CustomerName = "Private fixture grower" }, "active");
                Edge("REGISTRY_CLUSTER_HAS_CMS_SOIL_TEST", cluster, lab);
            }
            for (var index = 0; index < products.Length; index++)
            {
                var recommendation = $"recommendation:{caseKey}:{index}"; var product = $"product:{caseKey}:{index}";
                Node(recommendation, "Recommendation", new { normalised_product_name = products[index], recommendation_set_id = set }, "product_rate_review_required");
                Node(product, "Product", new { normalised_product_name = products[index] });
                Edge("RECOMMENDATION_SET_HAS_RECOMMENDATION", set, recommendation);
                Edge("RECOMMENDATION_RECOMMENDS_PRODUCT", recommendation, product);
            }
            transaction.Commit();
        }

        public void Dispose()
        {
            // Only exact files inside this fixture's unique temporary directory are deleted; no recursive cleanup is used.
            foreach (var filename in Directory.GetFiles(DirectoryPath))
            {
                File.SetAttributes(filename, FileAttributes.Normal);
                File.Delete(filename);
            }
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
