using System.Text.Json;
using System.Data.Common;
using ApiModels.MetaGrow;
using MetaGrow.Api.Models;
using MetaGrow.Shared.Models;

namespace MetaGrow.Api.Services.SoilReports;

/// <summary>Retrieves a small set of historical precedents without treating old prescriptions as current advice.</summary>
public sealed class SoilReportHistoricalRecommendations(ISoilReportHistoricalCaseStore _cases,
    ISoilReportHistoricalChemistrySource _chemistry, ILogger<SoilReportHistoricalRecommendations> _logger,
    ISoilReportApprovedHistoricalCaseStore _approved)
{
    public const string _factGroup = "Historical examples";
    private const int _maximumActionFacts = 8;
    private const int _maximumHistoricalCharacters = 24_000;

    public async Task<SoilReportHistoricalContext> LookupAsync(SoilReportDocument document, string accessToken,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!document.Options.IncludeSoil) return new() { Note = "Historical soil recommendations are not used for a tissue-only report." };
        try
        {
            // These sources are independent: a missing seed file must not disable approved MetaGrow reports,
            // and a temporary database failure must not discard otherwise usable SQLite precedents.
            var seedTask = LoadOptional(_cases.LoadAsync, "SQLite", cancellationToken);
            var approvedTask = LoadOptional(_approved.LoadAsync, "approved MetaGrow", cancellationToken);
            await Task.WhenAll(seedTask, approvedTask);
            var seed = await seedTask;
            var approved = await approvedTask;
            if (seed.Cases.Count == 0 && approved.Cases.Count == 0)
                return new() { Note = "Historical examples are unavailable; suggestions use the current report." };
            // Bound both the private API request and pairwise ranking. Excluded blocks never seed retrieval.
            var blocks = document.ReportedBlocks.Where(block => block.LabSoilId > 0
                && block.Recommendations.Any(item => item.Rate > 0)).Take(32).ToList();
            var currentIds = document.Blocks.Select(block => block.LabSoilId).ToHashSet();
            // A current approved revision is the more precise source for that laboratory identity. Do not
            // let a duplicate legacy seed bypass a withdrawn product or a changed approved chemistry hash.
            var approvedLabIds = approved.Cases.Select(item => item.LabSoilId).ToHashSet();
            var eligible = approved.Cases.Concat(seed.Cases.Where(item => !approvedLabIds.Contains(item.LabSoilId)))
                .Where(item => !currentIds.Contains(item.LabSoilId)
                && (item.Report is null || item.Report.SurveyId != document.SurveyId
                    && item.Report.SurveyDate.Date < document.SurveyDate.Date)
                && blocks.Any(block => Same(block.Crop, item.Crop) && Products(block, item).Any()))
                .OrderByDescending(item => item.Report is not null).ThenByDescending(item => item.Report?.SurveyDate)
                .ThenBy(item => item.CaseId, StringComparer.Ordinal).ToList();
            var candidates = CandidatePool(eligible);
            if (candidates.Count == 0) return new();
            var ids = candidates.Select(item => item.LabSoilId).Concat(blocks.Select(block => block.LabSoilId)).Distinct().ToArray();
            var samples = await _chemistry.GetAsync(ids, accessToken, cancellationToken);
            // Reject unexpected/duplicate IDs even when a different implementation supplies the typed transport.
            if (samples is null || samples.Any(sample => sample is null || !ids.Contains(sample.LabSoilId))
                || samples.GroupBy(sample => sample.LabSoilId).Any(group => group.Count() != 1))
                return new() { Note = "Historical chemistry could not be verified; suggestions use the current report." };
            var raw = samples.ToDictionary(sample => sample.LabSoilId);
            var matches = new List<Match>();
            foreach (var block in blocks)
            {
                if (!raw.TryGetValue(block.LabSoilId, out var current) || !Usable(current)) continue;
                foreach (var candidate in candidates.Where(item => Same(item.Crop, block.Crop)))
                {
                    if (!raw.TryGetValue(candidate.LabSoilId, out var historical) || !Usable(historical)
                        || current.LabId != historical.LabId || current.LabTestTypeId != historical.LabTestTypeId
                        || Normalize(current.SampleType) != Normalize(historical.SampleType)
                        || historical.SurveyDate.Date >= current.SurveyDate.Date) continue;
                    // An approved recommendation belongs to its frozen chemistry. If Tgs corrects those
                    // results later, skip the old example until a new matching revision is approved.
                    if (candidate.Report is not null && candidate.ExpectedChemistryHash != SoilReportHistoricalChemistry.Fingerprint(historical)) continue;
                    var shared = SoilReportHistoricalChemistry._measureKeys.Where(key => Present(current, key) && Present(historical, key)).ToList();
                    // A lone matching pH is insufficient. Require pH and at least two other explicit readings.
                    if (shared.Select(Family).Distinct().Count() < 3 || !shared.Any(key => key is "PhCaCl2" or "PhH2o")) continue;
                    var distances = shared.GroupBy(Family).Select(group => group.Average(key =>
                        Distance(key, SoilReportHistoricalChemistry.Value(current, key)!.Value, SoilReportHistoricalChemistry.Value(historical, key)!.Value))).ToList();
                    var distance = distances.Average();
                    // This is a conservative retrieval heuristic, not an agronomic target or confidence claim.
                    if (distance > .35 || shared.Any(key =>
                        Distance(key, SoilReportHistoricalChemistry.Value(current, key)!.Value, SoilReportHistoricalChemistry.Value(historical, key)!.Value) > .75)) continue;
                    foreach (var product in Products(block, candidate))
                        matches.Add(new(candidate, block, product, historical, current, shared, distance));
                }
            }
            var selected = SelectMatches(matches);
            if (selected.Count == 0) return new();
            var facts = new List<SoilReportAiFact>();
            var references = new Dictionary<string, SoilReportAiHistoricalReference>();
            var retrieved = DateTime.UtcNow;
            foreach (var match in selected)
            {
                var id = $"H{facts.Count + 1}";
                // Historical identities, sample IDs and rates never enter the prompt. Approved reports add
                // separate sanitized, report-wide wording facts below, rather than attributing prose to this block.
                facts.Add(new(id, _factGroup, $"For crop {match.Block.Crop}, a linked historical recommendation used {match.Product}. "
                    + $"Its earlier raw soil chemistry was comparable on the same laboratory/test type for: {string.Join(", ", match.Measures)}. "
                    + "This is historical precedent only, not evidence of a successful outcome or a new recommendation. "
                    + "Use only the current report to establish deficiencies, products, rates and application qualifications."));
                references[id] = Reference(match, seed.SourceHash, retrieved);
            }
            var actionCount = AddActionFacts(selected, facts, references, seed.SourceHash, retrieved);
            var approvedCount = selected.Count(item => item.Case.Report is not null);
            return new() { Facts = facts, References = references,
                // Retrieval time is useful provenance, but identical evidence must retain the same digest.
                Hash = SoilReportCalculator.Hash(JsonSerializer.Serialize(new { facts, References = references.Select(pair => new
                { FactId = pair.Key, pair.Value.CaseId, pair.Value.CorpusHash, pair.Value.ChemistryHash,
                    pair.Value.SourceKind, pair.Value.ReportSurveyId, pair.Value.ReportRevisionId, pair.Value.ActionOrigin,
                    pair.Value.Crop, pair.Value.Product, pair.Value.MatchedMeasures }) })),
                Note = $"Used {selected.Count} comparable historical recommendation examples ({approvedCount} from approved MetaGrow reports)"
                    + $" and {actionCount} final key-action writing examples alongside the current report; historical rates are not reused." };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Optional historical recommendation lookup timed out.");
            return Unavailable();
        }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidOperationException or ArgumentException or JsonException)
        {
            // Optional history must not break the established report-only workflow. Never log private bodies,
            // filesystem locations, tokens or source exception messages from either upstream system.
            _logger.LogWarning("Optional historical recommendation lookup unavailable ({ErrorType}).", error.GetType().Name);
            return Unavailable();
        }
    }

    private async Task<SoilReportHistoricalCaseSnapshot> LoadOptional(
        Func<CancellationToken, Task<SoilReportHistoricalCaseSnapshot>> load, string source, CancellationToken cancellationToken)
    {
        try { return await load(cancellationToken); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { _logger.LogWarning("Optional {Source} reference lookup timed out.", source); }
        catch (Exception error) when (error is DbException or HttpRequestException or IOException or InvalidOperationException or ArgumentException or JsonException)
        { _logger.LogWarning("Optional {Source} reference lookup unavailable ({ErrorType}).", source, error.GetType().Name); }
        return new("", []);
    }

    private static List<SoilReportHistoricalCase> CandidatePool(List<SoilReportHistoricalCase> eligible)
    {
        // Take turns across originating reports instead of letting a single large survey occupy every Tgs
        // slot. No more than eight samples from one approved revision seed the bounded chemistry request.
        var groups = eligible.GroupBy(item => item.Report is null ? "seed:" + item.LabSoilId : "approved:" + item.Report.RevisionId)
            .Select(group => group.Take(group.First().Report is null ? 64 : 8).ToArray()).ToArray();
        var result = new List<SoilReportHistoricalCase>();
        for (var index = 0; index < 64 && result.Count < 64; index++)
            foreach (var group in groups)
                if (index < group.Length && result.Count < 64) result.Add(group[index]);
        return result;
    }

    private static List<Match> SelectMatches(List<Match> matches)
    {
        var selected = new List<Match>();
        var seen = new HashSet<(int LabId, string Product)>();
        var productCounts = new Dictionary<string, int>();
        var reportCounts = new Dictionary<Guid, int>();
        foreach (var item in matches.OrderBy(item => item.Distance)
            .ThenByDescending(item => item.Measures.Select(Family).Distinct().Count())
            .ThenByDescending(item => item.Case.Report is not null).ThenBy(item => item.Case.CaseId, StringComparer.Ordinal))
        {
            var product = Normalize(item.Product);
            if (seen.Contains((item.Case.LabSoilId, product)) || productCounts.GetValueOrDefault(product) >= 2
                || item.Case.Report is not null && reportCounts.GetValueOrDefault(item.Case.Report.RevisionId) >= 2) continue;
            selected.Add(item); seen.Add((item.Case.LabSoilId, product));
            productCounts[product] = productCounts.GetValueOrDefault(product) + 1;
            if (item.Case.Report is not null) reportCounts[item.Case.Report.RevisionId] = reportCounts.GetValueOrDefault(item.Case.Report.RevisionId) + 1;
            if (selected.Count == 5) break;
        }
        return selected;
    }

    private static int AddActionFacts(List<Match> selected, List<SoilReportAiFact> facts,
        Dictionary<string, SoilReportAiHistoricalReference> references, string seedHash, DateTime retrieved)
    {
        var groups = selected.Where(item => item.Case.Report is not null)
            .GroupBy(item => item.Case.Report!.RevisionId).Select(group => new
            {
                Match = group.First(), Actions = group.First().Case.Report!.Actions
                    .OrderByDescending(action => action.Title.Equals("Summary", StringComparison.OrdinalIgnoreCase))
                    .ThenBy(action => action.Origin == "manual" ? 0 : action.Origin == "ai-edited" ? 1 : 2).Take(50).ToArray()
            }).ToArray();
        var count = 0;
        var characters = JsonSerializer.Serialize(facts).Length;
        for (var index = 0; index < 50 && count < _maximumActionFacts; index++)
            foreach (var group in groups)
            {
                if (index >= group.Actions.Length || count >= _maximumActionFacts) continue;
                var action = group.Actions[index];
                var fact = new SoilReportAiFact($"H{facts.Count + 1}", _factGroup,
                    "FINAL KEY ACTION WRITING EXAMPLE from a previously approved MetaGrow report. "
                    + "Scope: the whole historical report; do not assign it to the matched sample or any current block. "
                    + $"Origin: {action.Origin}. Heading: {action.Title}. Final advice: {action.Text} "
                    + "Use writing style only. Current report facts must independently support every recommendation.");
                var length = JsonSerializer.Serialize(fact).Length + 1; // Include the array separator in the context budget.
                // Keep a complete action including qualifications, or omit it. Truncating an application warning
                // would turn a faithful final example into materially different advice.
                if (characters + length > _maximumHistoricalCharacters) continue;
                facts.Add(fact); characters += length; count++;
                references[fact.Id] = Reference(group.Match, seedHash, retrieved, action.Origin);
            }
        return count;
    }

    private static SoilReportAiHistoricalReference Reference(Match match, string seedHash, DateTime retrieved, string actionOrigin = "") => new()
    {
        CaseId = match.Case.CaseId, SourceKind = match.Case.Report is null ? "sqlite" : "metagrow-approved",
        ReportSurveyId = match.Case.Report?.SurveyId, ReportRevisionId = match.Case.Report?.RevisionId, ActionOrigin = actionOrigin,
        CorpusHash = match.Case.Report?.RevisionHash ?? seedHash,
        ChemistryHash = SoilReportCalculator.Hash(JsonSerializer.Serialize(new
        { Historical = Fingerprint(match.Historical, match.Measures), Current = Fingerprint(match.Current, match.Measures) })),
        Crop = match.Block.Crop, Product = match.Product, MatchedMeasures = match.Measures, RetrievedUtc = retrieved
    };

    private static SoilReportHistoricalContext Unavailable() => new()
    { Note = "Historical examples could not be loaded; suggestions use the current report." };

    private static bool Usable(SoilReportLabSample sample) => sample.Values is not null && sample.LabId > 0 && sample.LabTestTypeId > 0
        && sample.SurveyDate != default && !string.IsNullOrWhiteSpace(sample.SampleType) && string.IsNullOrWhiteSpace(sample.ImportWarning);

    private static IEnumerable<string> Products(SoilReportBlock block, SoilReportHistoricalCase candidate) =>
        block.Recommendations.Where(item => item.Rate > 0 && candidate.Products.Any(product => Same(product, item.Product)))
            .Select(item => item.Product).Distinct(StringComparer.OrdinalIgnoreCase);

    private static bool Present(SoilReportLabSample sample, string key)
    {
        var value = SoilReportHistoricalChemistry.Value(sample, key);
        return value.HasValue && double.IsFinite(value.Value) && value >= 0
            && (key is not ("PhCaCl2" or "PhH2o") || value is > 0 and <= 14);
    }

    private static double Distance(string key, double current, double historical) =>
        key is "PhCaCl2" or "PhH2o" ? Math.Abs(current - historical) / 2
            : Math.Abs(current - historical) / Math.Max(.1, Math.Max(current, historical));

    // Alternate representations of one element are not independent corroborating measurements.
    private static string Family(string key) => key.StartsWith("Phosphorous", StringComparison.Ordinal) ? "Phosphorous"
        : key is "PhCaCl2" or "PhH2o" ? "pH" : key.Replace("Meq", "").Replace("Ppm", "");

    private static object Fingerprint(SoilReportLabSample sample, IReadOnlyList<string> measures) => new
    { sample.LabSoilId, sample.LabId, sample.LabTestTypeId, sample.SampleType, sample.SurveyDate,
        Values = measures.Select(key => new { Key = key, Value = SoilReportHistoricalChemistry.Value(sample, key) }) };

    private static bool Same(string first, string second) => Normalize(first).Length > 0 && Normalize(first) == Normalize(second);
    private static string Normalize(string? value) => string.Join(" ", (value ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();
    private sealed record Match(SoilReportHistoricalCase Case, SoilReportBlock Block, string Product,
        SoilReportLabSample Historical, SoilReportLabSample Current, List<string> Measures, double Distance);
}
