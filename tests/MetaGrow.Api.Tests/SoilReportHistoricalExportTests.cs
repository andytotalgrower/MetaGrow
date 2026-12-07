using System.Security.Cryptography;
using MetaGrow.Api.Services.SoilReports;
using MetaGrow.HistoricalRecommendations.Services;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace MetaGrow.Api.Tests;

/// <summary>The repeatable maintenance path must preserve the source and refuse destructive output choices.</summary>
public sealed class SoilReportHistoricalExportTests
{
    [Fact]
    public async Task Export_preserves_exact_eligible_cases_source_bytes_and_metadata_with_verified_indexes()
    {
        using var fixture = Source();
        var before = File.ReadAllBytes(fixture.Path);
        var timestamp = File.GetLastWriteTimeUtc(fixture.Path);
        var attributes = File.GetAttributes(fixture.Path);
        var original = await fixture.Store().LoadAsync(CancellationToken.None);
        var output = Path.Combine(fixture.DirectoryPath, "compact.sqlite");

        var result = await new HistoricalRecommendationExporter().ExportAsync(fixture.Path, output, CancellationToken.None);

        var compact = await Store(output).LoadAsync(CancellationToken.None);
        Assert.Equal(SoilReportHistoricalCaseFormat.Fingerprint(original.Cases), SoilReportHistoricalCaseFormat.Fingerprint(compact.Cases));
        Assert.Equal(2, result.CaseCount);
        Assert.Equal(2, result.DistinctCropCount);
        Assert.Equal(3, result.DistinctProductCount);
        Assert.Equal(3, result.CaseProductCount);
        Assert.True(result.CasesIdentical); Assert.True(result.SourceUnchanged); Assert.True(result.ReadOnly); Assert.True(result.IndexesVerified);
        Assert.Equal(before, File.ReadAllBytes(fixture.Path));
        Assert.Equal(timestamp, File.GetLastWriteTimeUtc(fixture.Path));
        Assert.Equal(attributes, File.GetAttributes(fixture.Path));
        Assert.True(File.GetAttributes(output).HasFlag(FileAttributes.ReadOnly));
        Assert.Equal(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(output))).ToLowerInvariant(), result.CompactSha256);
        Assert.Equal(result.SourceSha256, original.SourceHash);
        Assert.Equal(result.CompactSha256, compact.SourceHash);
        Assert.Contains(result.IndexPlans, plan => plan.Contains("recommendation_case_products USING PRIMARY KEY", StringComparison.Ordinal));
        Assert.Contains(result.IndexPlans, plan => plan.Contains("recommendation_manifest USING PRIMARY KEY", StringComparison.Ordinal));
        Assert.DoesNotContain(result.IndexPlans, plan => plan.Contains("TEMP B-TREE", StringComparison.OrdinalIgnoreCase));
        using var connection = Open(output);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT count(*) FROM sqlite_schema WHERE type='table' AND name NOT GLOB 'sqlite_*'";
        Assert.Equal(3L, command.ExecuteScalar());
        command.CommandText = "SELECT count(*) FROM sqlite_schema WHERE type='table' AND sql LIKE '%WITHOUT ROWID%'";
        Assert.Equal(3L, command.ExecuteScalar());
        command.CommandText = "SELECT value FROM recommendation_manifest WHERE key='original_source_sha256'";
        Assert.Equal(original.SourceHash, command.ExecuteScalar());
        command.CommandText = "SELECT value FROM recommendation_manifest WHERE key='case_products_sha256'";
        Assert.Equal(result.CaseProductsSha256, command.ExecuteScalar());
        Assert.Empty(Directory.GetFiles(fixture.DirectoryPath, "*.building-*"));
    }

    [Fact]
    public async Task Existing_output_and_source_as_output_are_refused_without_changing_either_file()
    {
        using var fixture = Source();
        var sourceBefore = File.ReadAllBytes(fixture.Path);
        var output = Path.Combine(fixture.DirectoryPath, "existing.sqlite");
        byte[] sentinel = [1, 2, 3, 4]; File.WriteAllBytes(output, sentinel);
        var exporter = new HistoricalRecommendationExporter();
        await Assert.ThrowsAsync<ArgumentException>(() => exporter.ExportAsync(fixture.Path, output, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => exporter.ExportAsync(fixture.Path, fixture.Path, CancellationToken.None));
        Assert.Equal(sourceBefore, File.ReadAllBytes(fixture.Path)); Assert.Equal(sentinel, File.ReadAllBytes(output));
    }

    [Fact]
    public async Task Empty_or_malformed_source_does_not_publish_a_compact_database()
    {
        using var fixture = new SoilReportHistoricalCaseStoreTests.HistoricalDatabase();
        var output = Path.Combine(fixture.DirectoryPath, "empty.sqlite");
        await Assert.ThrowsAsync<InvalidDataException>(() => new HistoricalRecommendationExporter().ExportAsync(fixture.Path, output, CancellationToken.None));
        Assert.False(File.Exists(output));
        File.WriteAllText(fixture.Path, "not SQLite");
        await Assert.ThrowsAsync<SqliteException>(() => new HistoricalRecommendationExporter().ExportAsync(fixture.Path, output, CancellationToken.None));
        Assert.False(File.Exists(output));
    }

    [Fact]
    public async Task A_compact_export_cannot_be_used_as_the_original_archive_on_a_later_rebuild()
    {
        using var fixture = Source();
        var first = Path.Combine(fixture.DirectoryPath, "first.sqlite");
        var second = Path.Combine(fixture.DirectoryPath, "second.sqlite");
        var exporter = new HistoricalRecommendationExporter();
        await exporter.ExportAsync(fixture.Path, first, CancellationToken.None);
        await Assert.ThrowsAsync<InvalidDataException>(() => exporter.ExportAsync(first, second, CancellationToken.None));
        Assert.False(File.Exists(second)); Assert.True(File.GetAttributes(first).HasFlag(FileAttributes.ReadOnly));
    }

    [Fact]
    public async Task Cancellation_never_creates_or_changes_the_destination()
    {
        using var fixture = Source();
        var output = Path.Combine(fixture.DirectoryPath, "cancelled.sqlite");
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new HistoricalRecommendationExporter().ExportAsync(fixture.Path, output, cancellation.Token));
        Assert.False(File.Exists(output));
    }

    private static SoilReportHistoricalCaseStoreTests.HistoricalDatabase Source()
    {
        var fixture = new SoilReportHistoricalCaseStoreTests.HistoricalDatabase();
        fixture.AddCase("valid-one", [100], "Avocado", ["Lime", "Dolomite", "LIME"]);
        fixture.AddCase("valid-two", [101], "Sugar", ["Boron"]);
        fixture.AddCase("ambiguous", [102, 103], "Banana", ["Gypsum"]);
        return fixture;
    }

    private static SoilReportHistoricalCaseStore Store(string path) => new(new ConfigurationBuilder().AddInMemoryCollection(
        new Dictionary<string, string?> { ["MetaGrow:HistoricalRecommendationsPath"] = path }).Build(),
        new TestEnvironment(Path.GetDirectoryName(path)!), NullLogger<SoilReportHistoricalCaseStore>.Instance);

    private static SqliteConnection Open(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        connection.Open(); return connection;
    }

    private sealed class TestEnvironment(string _contentRoot) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Testing";
        public string ApplicationName { get; set; } = "MetaGrow.Api.Tests";
        public string ContentRootPath { get; set; } = _contentRoot;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
