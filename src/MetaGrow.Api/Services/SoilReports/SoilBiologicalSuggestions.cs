using System.Text.Json;
using System.Text.RegularExpressions;
using ApiModels;
using ApiModels.MetaGrow;
using MetaGrow.Api.Services.ProductReferences;
using MetaGrow.Shared.Models;

namespace MetaGrow.Api.Services.SoilReports;

/// <summary>Eligibility and application instructions come from the published library; climate adds dated context.</summary>
public sealed class SoilBiologicalSuggestions(ProductLibraryStore _store, BiologicalProductClimate _climate,
    OpenAiResponseService _ai, TimeProvider _clock)
{
    private sealed record LocatedBlock(SoilReportBlock Block, List<string> Parents, int CropId, BiologicalProductClimate.Location Location, List<ProductDirection> Directions);
    private static string Normal(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "spuds" or "potatoes" => "potato", "sugar" or "cane" or "sugar cane" => "sugarcane",
        "almonds" => "almond", "apples" => "apple", "avocados" => "avocado", "macadamias" => "macadamia",
        "mangoes" or "mangos" => "mango", "pears" => "pear", "peaches" => "peach", "cherries" => "cherry",
        "oranges" => "orange", "lemons" => "lemon", "limes" => "lime", "plums" => "plum",
        "nectarines" => "nectarine", "apricots" => "apricot", "mandarins" => "mandarin",
        "stone fruits" => "stone fruit", "pome fruits" => "pome fruit", "tree crop" => "tree crops", var other => other ?? ""
    };
    private static bool Tree(string crop) => crop is "tree crops" or "citrus" or "almond" or "apple" or "avocado" or "macadamia"
        or "mango" or "pear" or "peach" or "nectarine" or "plum" or "cherry" or "pistachio" or "walnut" or "pecan"
        or "orange" or "mandarin" or "lemon" or "lime" or "lychee" or "olive" or "apricot" or "stone fruit" or "pome fruit";

    internal static bool Eligible(ProductDirection row, string cropName, List<string> parents)
    {
        var crop = Normal(cropName); var scope = Normal(row.Crop);
        if (crop.Length == 0 || scope.Length == 0) return false;
        var exact = scope == crop || parents.Contains(scope);
        if (row.Product.Equals("Evergrow", StringComparison.OrdinalIgnoreCase))
            return (crop == "sugarcane" || parents.Contains("sugarcane")) && exact;
        if (!row.Product.Equals("Setbest", StringComparison.OrdinalIgnoreCase)) return false;
        var potato = crop == "potato" || parents.Contains("potato");
        var tree = Tree(crop) || parents.Any(Tree);
        // Constrain both the crop and timing, even if an old guide or a newly added direction is broader.
        return (potato || tree) && (exact || tree && scope == "tree crops" ||
            scope is "potatoes and tree crops only" or "potatoes and tree crops") &&
            Normal(row.Timing) is "flowering or setting" or "flowering" or "setting" or "fruit set" or "flowering/setting";
    }

    internal static List<ProductDirection> MatchDirections(List<ProductDirection> directions, string crop, List<string> parents)
    {
        // Prefer a crop-specific instruction to a general tree-crop instruction at the same timing.
        // Equally specific conflicting directions have no defensible automatic choice.
        var matches = new List<ProductDirection>();
        foreach (var group in directions.Where(r => Eligible(r, crop, parents)).GroupBy(r => (Normal(r.Product), Normal(r.Timing))))
        {
            int Rank(ProductDirection row)
            {
                var scope = Normal(row.Crop);
                if (scope == Normal(crop)) return int.MaxValue;
                var index = parents.IndexOf(scope);
                return index < 0 ? 0 : parents.Count - index;
            }
            var highest = group.Max(Rank);
            var best = group.Where(row => Rank(row) == highest).ToList();
            if (best.Count == 1) matches.Add(best[0]);
        }
        return matches;
    }

    private static List<string> Parents(SampleSurveyEditorDto survey, SampleSurveyItem? sample, int blockId)
    {
        // Follow the captured crop catalogue through varieties and parent categories without consulting optional crop-stage fields.
        var names = new List<string>();
        if (!string.IsNullOrWhiteSpace(sample?.ParentCropTypeName)) names.Add(Normal(sample.ParentCropTypeName));
        var id = sample?.CropTypeId ?? survey.Blocks.FirstOrDefault(b => b.BlockId == blockId)?.CropTypeId ?? 0;
        var visited = new HashSet<int>();
        while (id > 0 && visited.Add(id) && survey.Crops.FirstOrDefault(c => c.CropTypeId == id) is { } crop)
        {
            if (!string.IsNullOrWhiteSpace(crop.CropTypeName)) names.Add(Normal(crop.CropTypeName));
            id = crop.ParentCropTypeId;
        }
        return names.Distinct().ToList();
    }

    private static bool Active(SiloCropSeasonDto season, int month) => season.CrossesYear
        ? month >= season.StartMonth || month <= season.EndMonth : month >= season.StartMonth && month <= season.EndMonth;

    internal static List<BiologicalPlanningPeriod> ApplicableWindows(List<SiloCropSeasonDto> seasons, BiologicalPlanningPeriod planning)
    {
        // Check every month, including windows wholly inside the horizon. Merge only contiguous eligible dates.
        var windows = new List<BiologicalPlanningPeriod>();
        for (var start = planning.From; start <= planning.Through;)
        {
            var next = new DateOnly(start.Year, start.Month, 1).AddMonths(1);
            var end = next > planning.Through ? planning.Through : next.AddDays(-1);
            if (seasons.Any(season => Active(season, start.Month)))
            {
                if (windows.Count > 0 && windows[^1].Through.AddDays(1) == start)
                    windows[^1] = windows[^1] with { Through = end };
                else windows.Add(new(start, end));
            }
            start = next;
        }
        return windows;
    }

    // Recognise only a matching phase. A generic growing or harvest season does not establish flowering or planting.
    private static bool SamePhase(string timing, string phase) => Normal(timing) switch
    {
        "flowering or setting" or "flowering/setting" => Normal(phase) is "flowering" or "setting" or "fruit set" or "flowering or setting",
        "setting" or "fruit set" => Normal(phase) is "setting" or "fruit set",
        var name => name == Normal(phase)
    };

    // Broad phases such as Growing or Harvest cannot establish a timed cane application, even if a guide mentions them.
    private static string? CaneOperation(string label) => Normal(label) switch
    {
        "planting" or "at planting" => "planting",
        "side-dressing" or "side dressing" or "sidedressing" => "side-dressing",
        "ratoon fertiliser" or "ratoon fertilizer" or "ratoon fertilisation" or "ratoon fertilization" => "ratoon fertiliser",
        _ => null
    };

    internal async Task<BiologicalBatch> Generate(SoilReportDocument document, SoilReportSource source, CancellationToken token, bool includeDismissed = false)
    {
        var planning = BiologicalPlanningPeriod.StartingNow(_clock.GetUtcNow());
        var withheld = new HashSet<string>();
        var edition = _store.Edition(_store.State().Edition) ?? throw new InvalidOperationException("The product reference library has no published edition yet.");
        var candidates = new List<BiologicalSuggestion>();
        var eligible = document.ReportedBlocks.Select(block =>
        {
            var match = document.SampleMatches.FirstOrDefault(m => m.LabSoilId == block.LabSoilId);
            var sample = source.Survey.Samples.FirstOrDefault(s => s.ItemId == match?.SurveyItemId);
            var parents = Parents(source.Survey, sample, block.BlockId);
            // An explicit refresh can revisit dismissals. Accepted advice still covers its original blocks.
            var directions = MatchDirections(edition.Directions, block.Crop, parents).Where(direction =>
                !document.BiologicalProducts.Any(old => (old.Accepted || !includeDismissed) &&
                    old.MatchesDirection(direction.Product, direction.Timing) && old.LabSoilIds.Contains(block.LabSoilId))).ToList();
            return (block, parents, sample, directions);
        }).Where(x => x.directions.Count > 0).ToList();
        if (eligible.Count == 0) return new(candidates, "", planning);
        // Bound the whole optional climate lookup, including reports with many GPS samples.
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(20));
        async Task<List<T>> Climate<T>(string path)
        {
            token.ThrowIfCancellationRequested();
            if (budget.IsCancellationRequested) return [];
            try { return await _climate.Read<T>(path, budget.Token); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { return []; }
        }
        var points = await Climate<SiloCollectionPointDto>("silo/points");
        var propertyId = source.Survey.PropertyId;
        var mappings = await Climate<SiloPropertyCellDto>($"silo/mapping/{propertyId}");
        var located = new List<LocatedBlock>();
        foreach (var (block, parents, sample, directions) in eligible)
        {
            var kind = sample == null ? "" : SoilReportSampleMatcher.SampleBlockType(source,sample);
            var blockId = sample?.BlockId is { } id && id != 0 ? id : block.BlockId;
            var location = BiologicalProductClimate.Locate(points, mappings, propertyId, blockId, kind);
            located.Add(new(block, parents, sample?.CropTypeId ?? 0, location, directions));
        }
        var end = planning.From.AddDays(-1);
        var calendars = new Dictionary<int,List<SiloCropSeasonDto>>();
        foreach (var id in located.Select(b=>b.Location.Calendar?.RecipientId).OfType<int>().Distinct())
            calendars[id] = await Climate<SiloCropSeasonDto>($"silo/crop-seasons?recipientId={id}");
        var rainfall = new Dictionary<(decimal,decimal),string>();
        foreach (var cell in located.Select(b=>b.Location.Cell).OfType<SiloPropertyCellDto>()
            .DistinctBy(c=>(c.GridLatitude,c.GridLongitude)))
        {
            var observations = await Climate<SiloDailyWeatherDto>(FormattableString.Invariant(
                $"silo/mapping/{propertyId}/rain?latitude={cell.GridLatitude}&longitude={cell.GridLongitude}&endDate={end:yyyy-MM-dd}"));
            rainfall[(cell.GridLatitude,cell.GridLongitude)] = BiologicalProductClimate.Rainfall(observations,end);
        }
        var guideHits = new Dictionary<string, List<ProductGuideHit>>(StringComparer.OrdinalIgnoreCase);
        foreach (var direction in edition.Directions)
        foreach (var group in located.Where(b => b.Directions.Contains(direction))
            .GroupBy(b => (b.Block.Crop, b.CropId, Point: b.Location.Calendar?.RecipientId, Lat: b.Location.Cell?.GridLatitude, Lon: b.Location.Cell?.GridLongitude)))
        {
            var seasons = group.Key.Point is int point ? calendars[point] : [];
            var rain = group.Key.Lat is decimal lat && group.Key.Lon is decimal lon ? rainfall[(lat,lon)] : "Local rainfall unavailable.";
            var cropSeasons = seasons.Where(s => s.CropTypeId == group.Key.CropId || Normal(s.CropDescription) == Normal(group.Key.Crop)
                || group.First().Parents.Contains(Normal(s.CropDescription))).ToList();
            var cane = Normal(direction.Product) == "evergrow";
            // A general growing, harvest or crush window cannot establish an individual cane operation.
            // Require positive evidence for that operation on sugarcane at this representative point.
            var operation = CaneOperation(direction.Timing);
            var matching = cropSeasons.Where(s => cane
                ? operation != null && CaneOperation(s.Phase) == operation && (Normal(s.CropDescription) == "sugarcane" || s.CropTypeId > 0 && s.CropTypeId == group.Key.CropId)
                : SamePhase(direction.Timing, s.Phase)).ToList();
            var periods = ApplicableWindows(matching, planning);
            if (periods.Count == 0 && (cane || matching.Count > 0))
            {
                // A cell may have rainfall but no nearby configured calendar. Keep the reason visible to staff.
                if (cane && group.Key.Point is null)
                {
                    foreach (var location in group.Select(b => b.Location.Description)) withheld.Add(location);
                    continue;
                }
                if (cane)
                    foreach (var location in group.Select(b => b.Location.Description)) withheld.Add($"{location}. {rain}");
                if (cane) withheld.Add(matching.Count == 0
                    ? $"{direction.Timing}: no documented regional window for {group.First().Location.Calendar?.PropertyName}."
                    : $"{direction.Timing}: outside the regional window ({string.Join(", ", matching.Select(SeasonMonths).Distinct())}).");
                continue;
            }
            var windows = (matching.Count > 0 ? matching : cropSeasons).Where(s => ApplicableWindows([s], planning).Count > 0)
                .Select(s => $"{s.Phase} ({SeasonMonths(s)})").Distinct().ToList();
            var calendar = windows.Count > 0 ? "Regional crop calendar: " + string.Join(", ", windows) : "No matching regional crop window available for this planning period.";
            if (!guideHits.TryGetValue(direction.Product, out var hits))
                guideHits[direction.Product] = hits = _store.Search(direction.Product, edition.Id).Matches;
            // Cite a product mention in a crop-specific document. Trial excerpts are supporting reading only.
            var aliases = group.First().Parents.Where(s => s is "potato" or "sugarcane" || Tree(s) && s != "tree crops")
                .Append(Normal(group.Key.Crop)).ToList();
            var guides = hits.Where(h => h.Excerpt.Contains(direction.Product, StringComparison.OrdinalIgnoreCase) &&
                Regex.Matches(h.Guide.Folder + "/" + h.Guide.Name, @"[\p{L}]+").Any(word => aliases.Contains(Normal(word.Value))))
                .OrderBy(h => h.Guide.Name.Contains("trial", StringComparison.OrdinalIgnoreCase)).DistinctBy(h => h.Guide.Hash).Take(2)
                .Select(h => new BiologicalGuideCitation(h.Guide.Name, h.Guide.Hash, h.Page, h.Excerpt)).ToList();
            var firstPeriod = periods.FirstOrDefault() ?? planning;
            var evidence = new BiologicalEvidence(edition.Id, direction, firstPeriod.From, guides,
                string.Join("; ", group.Select(b => b.Location.Description).Distinct()), calendar, rain, planning);
            candidates.Add(new(Guid.NewGuid(), direction.Product, group.Key.Crop, direction.Timing, group.Select(b => b.Block.LabSoilId).Distinct().ToList(),
                direction.Instruction, evidence, ApplicablePeriod: firstPeriod, AlternativePeriods: periods.Count > 1 ? periods[1..] : null));
        }
        await Phrase(candidates, token);
        var note = candidates.Count == 0 && withheld.Count > 0
            ? "No supported Evergrow timing in this planning period.\n" + string.Join("\n", withheld)
            : null;
        return new(candidates, "", planning, note);
    }

    private static string SeasonMonths(SiloCropSeasonDto season) =>
        $"{new DateOnly(2000, season.StartMonth, 1):MMM}–{new DateOnly(2000, season.EndMonth, 1):MMM}";

    private async Task Phrase(List<BiologicalSuggestion> suggestions, CancellationToken token)
    {
        if (!_ai.IsConfigured || suggestions.Count == 0) return;
        // Constrain the wording pass to source-backed alternatives. Provider failure leaves the verbatim directions usable.
        var options = suggestions.Select((s, i) => new { index = i, options = new[] { s.Text, $"{s.Product} at {s.Timing.ToLowerInvariant()}. {s.Text}" }, s.Crop, s.Timing }).ToList();
        try
        {
            var response = await _ai.GenerateAsync("Select the clearest grower wording for each direction. Return a JSON array of zero-based option indices in the supplied order. Preserve the supplied directions.", JsonSerializer.Serialize(options), null, 1000, token);
            var choices = JsonSerializer.Deserialize<int[]>(response.Text);
            if (choices?.Length != options.Count || choices.Any(i => i is < 0 or > 1)) return;
            for (var i = 0; i < suggestions.Count; i++) suggestions[i] = suggestions[i] with { Text = options[i].options[choices[i]] };
        }
        catch (Exception ex) when (!token.IsCancellationRequested && ex is InvalidOperationException or JsonException) { }
    }
}
