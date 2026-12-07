using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using ApiModels.MetaGrow;
using MetaGrow.Api.Data;
using MetaGrow.Api.Models;
using MetaGrow.Shared.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace MetaGrow.Api.Services.SoilReports;

/// <summary>Current approved revisions are automatically eligible; no SQLite write or import job is needed.</summary>
public interface ISoilReportApprovedHistoricalCaseStore
{
    Task<SoilReportHistoricalCaseSnapshot> LoadAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Projects immutable saved reports into references, while checking current approval eligibility afresh
/// on every lookup. Cached JSON projections cannot keep a returned or superseded revision eligible.
/// </summary>
public sealed class SoilReportApprovedHistoricalCaseStore(ApplicationDbContext _database, IMemoryCache _cache,
    ILogger<SoilReportApprovedHistoricalCaseStore> _logger) : ISoilReportApprovedHistoricalCaseStore
{
    private const int _maximumDocumentCharacters = 8_000_000;
    private const int _maximumSourceCharacters = 16_000_000;
    private const int _maximumBlocksPerReport = 5_000;
    private const int _maximumProductsPerBlock = 256;
    private static readonly TimeSpan _lookupTimeout = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan _projectionLifetime = TimeSpan.FromMinutes(10);
    private static readonly SoilReportHistoricalCaseSnapshot _empty = new("", Array.Empty<SoilReportHistoricalCase>());

    public async Task<SoilReportHistoricalCaseSnapshot> LoadAsync(CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(_lookupTimeout);
        try
        {
            // Approval is stored outside immutable DocumentJson. Joining both revision ID and survey ID
            // prevents stale serialized status or a mismatched current pointer from authorising a case.
            var approved = await CurrentApproved().Select(revision => new ApprovedHeader(revision.Id,
                revision.SurveyId, revision.Number, revision.InputHash)).ToListAsync(deadline.Token);
            if (approved.Count == 0) return _empty;
            var projections = new Dictionary<Guid, IReadOnlyList<SoilReportHistoricalCase>>();
            var missing = new List<ApprovedHeader>();
            foreach (var header in approved)
            {
                deadline.Token.ThrowIfCancellationRequested();
                if (_cache.TryGetValue(CacheKey(header), out IReadOnlyList<SoilReportHistoricalCase>? projection)
                    && projection is not null)
                    projections[header.RevisionId] = projection;
                else missing.Add(header);
            }

            // Read JSON only on cache misses and stream bounded batches. Never buffer the complete archive
            // of source/document bodies or cache approval status; another API instance can change it.
            foreach (var batch in missing.Chunk(8))
            {
                deadline.Token.ThrowIfCancellationRequested();
                var ids = batch.Select(header => header.RevisionId).ToArray();
                await foreach (var revision in CurrentApproved().Where(revision => ids.Contains(revision.Id))
                    .AsAsyncEnumerable().WithCancellation(deadline.Token))
                {
                    deadline.Token.ThrowIfCancellationRequested();
                    var projection = ProjectSafely(revision, deadline.Token);
                    projections[revision.Id] = projection;
                    var header = new ApprovedHeader(revision.Id, revision.SurveyId, revision.Number, revision.InputHash);
                    _cache.Set(CacheKey(header), projection, new MemoryCacheEntryOptions
                    {
                        AbsoluteExpirationRelativeToNow = _projectionLifetime,
                        // The cache receives a projection only, never the large snapshots or source identities.
                        Size = Math.Max(1, projection.Count)
                    });
                }
            }
            var cases = approved.Where(header => projections.ContainsKey(header.RevisionId))
                .SelectMany(header => projections[header.RevisionId])
                .OrderBy(example => example.CaseId, StringComparer.Ordinal).ToArray();
            _logger.LogInformation("Approved report reference lookup returned {CaseCount} cases from {ReportCount} current approved revisions.",
                cases.Length, approved.Count);
            if (cases.Length == 0) return _empty;
            // Corpus provenance changes with the selected immutable revision content, never with lookup time.
            var hash = SoilReportCalculator.Hash(JsonSerializer.Serialize(cases.Select(example => new
            { example.CaseId, example.Report!.RevisionHash }))).ToLowerInvariant();
            return new(hash, Array.AsReadOnly(cases));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Optional approved report reference lookup exceeded its time limit.");
            return _empty;
        }
        catch (Exception error) when (error is DbException or InvalidOperationException or TimeoutException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Provider errors can include connection details. The normal report/SQLite path must remain usable.
            _logger.LogWarning("Optional approved report reference lookup unavailable ({ErrorType}).", error.GetType().Name);
            return _empty;
        }
    }

    private IQueryable<SoilReportRevision> CurrentApproved() =>
        from state in _database.SoilReportStates.AsNoTracking()
        join revision in _database.SoilReportRevisions.AsNoTracking()
            on new { Id = state.CurrentRevisionId, state.SurveyId }
            equals new { Id = (Guid?)revision.Id, revision.SurveyId }
        where state.Status == "Approved"
            && revision.DocumentJson.Length <= _maximumDocumentCharacters
            && revision.SourceJson.Length <= _maximumSourceCharacters
        select revision;

    private IReadOnlyList<SoilReportHistoricalCase> ProjectSafely(SoilReportRevision revision, CancellationToken cancellationToken)
    {
        try { return Project(revision, cancellationToken); }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException
            or FormatException or OverflowException or NullReferenceException)
        {
            // One damaged older revision must not hide other usable reports. Do not log its JSON or identities.
            _logger.LogWarning("An approved report reference snapshot was omitted ({ErrorType}).", error.GetType().Name);
            return Array.Empty<SoilReportHistoricalCase>();
        }
    }

    private static IReadOnlyList<SoilReportHistoricalCase> Project(SoilReportRevision revision, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var document = JsonSerializer.Deserialize<SoilReportDocument>(revision.DocumentJson);
        var source = JsonSerializer.Deserialize<SoilReportSource>(revision.SourceJson);
        cancellationToken.ThrowIfCancellationRequested();
        if (revision.Id == Guid.Empty || revision.SurveyId <= 0 || revision.Number <= 0
            || document is null || source is null || document.Options is null || !document.Options.IncludeSoil
            || document.Blocks is null || document.Actions is null || source.Samples is null || source.Survey is null
            || document.Id != revision.Id || document.SurveyId != revision.SurveyId
            || source.Survey.SurveyId != revision.SurveyId || document.Revision != revision.Number
            || string.IsNullOrWhiteSpace(revision.InputHash) || revision.InputHash.Length > 64
            || document.InputHash != revision.InputHash || document.SurveyDate == default
            || source.Survey.SurveyDate.Date != document.SurveyDate.Date
            || document.Blocks.Count > _maximumBlocksPerReport || source.Samples.Count > _maximumBlocksPerReport)
            return Array.Empty<SoilReportHistoricalCase>();

        // A duplicate raw result or duplicate block binding is an ambiguous identity, even if the rows
        // happen to share a product name. Skip that lab identity rather than choosing the first row.
        var rawById = source.Samples.Where(sample => sample is not null && sample.LabSoilId > 0)
            .GroupBy(sample => sample.LabSoilId).Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single());
        var uniqueBlocks = document.Blocks.Where(block => block is not null && block.LabSoilId > 0)
            .GroupBy(block => block.LabSoilId).Where(group => group.Count() == 1).Select(group => group.Single());
        var actions = SoilReportHistoricalActionSanitizer.Sanitize(document);
        cancellationToken.ThrowIfCancellationRequested();
        var report = new SoilReportHistoricalApprovedReport(revision.SurveyId, revision.Id, document.SurveyDate,
            SoilReportCalculator.Hash(revision.SourceJson + revision.DocumentJson).ToLowerInvariant(),
            Array.AsReadOnly(actions.ToArray()));
        var result = new List<SoilReportHistoricalCase>();
        foreach (var block in uniqueBlocks.Where(block => !block.Excluded))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (block.Recommendations is null || block.Recommendations.Count > _maximumProductsPerBlock
                || !rawById.TryGetValue(block.LabSoilId, out var raw) || raw.Values is null
                || raw.SampleSurveyId > 0 && raw.SampleSurveyId != revision.SurveyId)
                continue;
            var crop = Name(block.Crop);
            var products = block.Recommendations.Where(item => item is not null && double.IsFinite(item.Rate) && item.Rate > 0)
                .Select(item => Name(item.Product)).Where(name => name.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
            if (crop.Length == 0) continue;
            // Keep valid blocks even when the final decision is to recommend no products. They retain the
            // report's final actions and prevent a duplicate legacy case resurrecting a withdrawn product;
            // the matcher still requires a positive shared product before supplying a product precedent.
            var key = "metagrow:" + revision.Id.ToString("N") + ":" + block.LabSoilId.ToString(CultureInfo.InvariantCulture);
            result.Add(new(SoilReportCalculator.Hash(key).ToLowerInvariant(), block.LabSoilId, crop, Array.AsReadOnly(products))
            { Report = report, ExpectedChemistryHash = SoilReportHistoricalChemistry.Fingerprint(raw) });
        }
        return result.AsReadOnly();
    }

    private static string Name(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 160 || value.Any(char.IsControl)) return "";
        var name = string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return name.Equals("unknown", StringComparison.OrdinalIgnoreCase) || name.Equals("n/a", StringComparison.OrdinalIgnoreCase) ? "" : name;
    }

    private static object CacheKey(ApprovedHeader header) =>
        (typeof(SoilReportApprovedHistoricalCaseStore), header.RevisionId, header.InputHash);

    private sealed record ApprovedHeader(Guid RevisionId, int SurveyId, int Number, string InputHash);
}
