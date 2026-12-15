using System.Data.Common;
using MetaGrow.Api.Data;
using MetaGrow.Api.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace MetaGrow.Api.Services.SoilReports;

/// <summary>Supplies the verified historical export independently of current approved revisions.</summary>
public interface ISoilReportHistoricalCaseStore
{
    Task<SoilReportHistoricalCaseSnapshot> LoadAsync(CancellationToken cancellationToken);
}

/// <summary>Reads only the imported MetaGrow reference tables. Chemistry is fetched separately for each user.</summary>
public sealed class SoilReportHistoricalCaseStore(ApplicationDbContext _database, IMemoryCache _cache,
    ILogger<SoilReportHistoricalCaseStore> _logger) : ISoilReportHistoricalCaseStore
{
    private static readonly SoilReportHistoricalCaseSnapshot _empty = new("", []);
    private static readonly TimeSpan _loadTimeout = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan _projectionLifetime = TimeSpan.FromMinutes(10);

    public async Task<SoilReportHistoricalCaseSnapshot> LoadAsync(CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(_loadTimeout);
        try
        {
            // Recheck the manifest on each lookup. A missing or replaced import must invalidate the
            // cached projection immediately on every server, even when an older entry is still warm.
            var source = await _database.Set<SoilKnowledgeSource>().AsNoTracking().SingleOrDefaultAsync(deadline.Token);
            if (source is null) return _empty;
            if (source.SchemaVersion != SoilReportHistoricalCaseFormat._schemaVersion ||
                source.ExportRulesVersion != SoilReportHistoricalCaseFormat._exportRulesVersion ||
                source.CaseCount is <= 0 or > SoilReportHistoricalCaseFormat._maximumCases ||
                !IsHash(source.SourceHash) || !IsHash(source.CaseProductsHash) || !IsHash(source.OriginalSourceHash))
                throw new InvalidDataException();

            // Value equality includes the original file digest and exact exported case fingerprint.
            if (_cache.TryGetValue(source, out SoilReportHistoricalCaseSnapshot? cached) && cached is not null)
                return cached;

            var snapshot = await ReadVerifiedAsync(_database, source, deadline.Token);
            _cache.Set(source, snapshot, new MemoryCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = _projectionLifetime, Size = snapshot.Cases.Count
            });
            return snapshot;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Imported soil history exceeded its time limit.");
            return _empty;
        }
        catch (Exception error) when (error is DbException or InvalidDataException or InvalidOperationException or TimeoutException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // A failed import must never block approved history or log private case/connection details.
            _logger.LogWarning("Imported soil history unavailable ({ErrorType}).", error.GetType().Name);
            return _empty;
        }
    }

    private static async Task<SoilReportHistoricalCaseSnapshot> ReadVerifiedAsync(ApplicationDbContext database,
        SoilKnowledgeSource source, CancellationToken cancellationToken)
    {
        // The importer uses this same uncached projection before commit. Reject partial reads and
        // altered links as a whole instead of allowing a subset to influence recommendation matching.
        var cases = await database.Set<SoilKnowledgeCase>().AsNoTracking()
            .OrderBy(item => item.CaseId).Take(source.CaseCount + 1).ToListAsync(cancellationToken);
        var links = await database.Set<SoilKnowledgeProduct>().AsNoTracking()
            .OrderBy(item => item.CaseId).ThenBy(item => item.Product)
            .Take(SoilReportHistoricalCaseFormat._maximumRows + 1).ToListAsync(cancellationToken);
        if (cases.Count != source.CaseCount || links.Count > SoilReportHistoricalCaseFormat._maximumRows)
            throw new InvalidDataException();

        // Reapply the exporter's ordinal order independently of the SQL Server collation.
        var products = links.ToLookup(item => item.CaseId, item => item.Product, StringComparer.Ordinal);
        var result = cases.OrderBy(item => item.CaseId, StringComparer.Ordinal).Select(item =>
            new SoilReportHistoricalCase(item.CaseId, item.LabSoilId, item.Crop,
                Array.AsReadOnly(products[item.CaseId].Order(StringComparer.OrdinalIgnoreCase).ToArray()))).ToArray();
        cancellationToken.ThrowIfCancellationRequested();
        if (result.Any(item => !IsHash(item.CaseId) || item.Products.Count == 0) ||
            result.Sum(item => item.Products.Count) != links.Count ||
            SoilReportHistoricalCaseFormat.Fingerprint(result) != source.CaseProductsHash)
            throw new InvalidDataException();

        return new(source.SourceHash, Array.AsReadOnly(result));
    }

    private static bool IsHash(string value) =>
        value.Length == 64 && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
}
