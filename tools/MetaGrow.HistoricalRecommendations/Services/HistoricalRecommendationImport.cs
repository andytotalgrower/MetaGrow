using System.Data;
using System.Globalization;
using MetaGrow.Api.Data;
using MetaGrow.Api.Models;
using MetaGrow.Api.Services.SoilReports;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;

namespace MetaGrow.HistoricalRecommendations.Services;

/// <summary>One-time transfer of the verified compact export. Existing knowledge can only be verified.</summary>
internal sealed class HistoricalRecommendationImport
{
    private readonly SoilKnowledgeSource _source;
    private readonly SoilReportHistoricalCaseSnapshot _snapshot;

    private HistoricalRecommendationImport(HistoricalArchiveReader.Archive archive)
    {
        // The original graph must first pass the exporter's identity, index and case parity checks.
        var manifest = archive.Manifest ?? throw new InvalidDataException("A verified compact export is required.");
        _snapshot = archive.Snapshot;
        if (_snapshot.Cases.Count == 0) throw new InvalidDataException("No historical cases.");
        _source = new SoilKnowledgeSource
        {
            SourceHash = _snapshot.SourceHash,
            CaseProductsHash = manifest["case_products_sha256"],
            CaseCount = _snapshot.Cases.Count,
            SchemaVersion = int.Parse(manifest["schema_version"], CultureInfo.InvariantCulture),
            ExportRulesVersion = manifest["export_rules_version"],
            ExportedUtc = DateTimeOffset.Parse(manifest["exported_utc"], CultureInfo.InvariantCulture),
            OriginalSourceHash = manifest["original_source_sha256"],
            OriginalSourceBytes = long.Parse(manifest["original_source_bytes"], CultureInfo.InvariantCulture)
        };
    }

    internal static async Task<HistoricalRecommendationImport> ReadAsync(string path, CancellationToken token)
    {
        var reader = new HistoricalArchiveReader(path, NullLogger<HistoricalArchiveReader>.Instance);
        return new(await reader.LoadArchiveAsync(token));
    }

    internal string Summary => $"{_source.CaseCount} cases, {_snapshot.Cases.Select(c => c.Crop).Distinct().Count()} crops, " +
        $"{_snapshot.Cases.SelectMany(c => c.Products).Distinct().Count()} products, " +
        $"{_snapshot.Cases.Sum(c => c.Products.Count)} links. Case digest {_source.CaseProductsHash}.";

    internal async Task ApplyAsync(ApplicationDbContext database, CancellationToken token)
    {
        // Never merge with or replace a previous library. A repeat invocation verifies the exact import.
        await using var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
        if (!await database.Set<SoilKnowledgeSource>().AnyAsync(token))
        {
            database.Add(_source);
            foreach (var item in _snapshot.Cases)
            {
                database.Add(new SoilKnowledgeCase { CaseId = item.CaseId, LabSoilId = item.LabSoilId, Crop = item.Crop });
                foreach (var product in item.Products)
                    database.Add(new SoilKnowledgeProduct { CaseId = item.CaseId, Product = product });
            }
            await database.SaveChangesAsync(token);
        }

        // Re-read untracked rows through the production projection before making any inserts visible.
        await VerifyAsync(database, token);
        await transaction.CommitAsync(token);
    }

    internal async Task VerifyAsync(ApplicationDbContext database, CancellationToken token)
    {
        if (await database.Set<SoilKnowledgeSource>().AsNoTracking().SingleAsync(token) != _source)
            throw new InvalidDataException("The SQL manifest differs from the export.");

        using var cache = new MemoryCache(new MemoryCacheOptions());
        var store = new SoilReportHistoricalCaseStore(database, cache, NullLogger<SoilReportHistoricalCaseStore>.Instance);
        var actual = await store.LoadAsync(token);
        if (actual.SourceHash != _snapshot.SourceHash || actual.Cases.Count != _snapshot.Cases.Count)
            throw new InvalidDataException("The SQL history is incomplete.");

        // Both readers return the original ordinal case order and case-insensitive product order.
        foreach (var (input, output) in _snapshot.Cases.Zip(actual.Cases))
            if (input.CaseId != output.CaseId || input.LabSoilId != output.LabSoilId || input.Crop != output.Crop ||
                !input.Products.SequenceEqual(output.Products, StringComparer.Ordinal))
                throw new InvalidDataException("The SQL case or its products differ from the export.");
    }
}
