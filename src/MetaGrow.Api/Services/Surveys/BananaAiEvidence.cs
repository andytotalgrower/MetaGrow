using System.Globalization;
using System.Text.Json;
using ApiModels;
using MetaGrow.Api.Models;
using MetaGrow.Api.Services.SoilReports;
using MetaGrow.Shared.Models;

namespace MetaGrow.Api.Services.Surveys;

/// <summary>Use a fixed list of readings. Summary dictionaries also contain spray decisions which must stay local.</summary>
internal static class BananaAiEvidence
{
    private static readonly (string Field, string Topic, string Measure, string Label)[] _plantFields =
    [
        ("StemDecay", "stem decay", "stem", "Stem decay score"),
        ("RedSpider", "red spider mite", "mite", "Red spider mite score"),
        ("TropicalSpeckle", "speckle", "speck", "Tropical speckle score"),
        ("SoilMoisture", "moisture", "moisture", "Soil moisture score"),
        ("Production", "bunch size", "prod", "Bunch size in hands"),
        ("ThirdTopHand", "finger counts", "topHand", "Finger count on third top hand"),
        ("SecondBottomHand", "finger counts", "bottomHand", "Finger count on second bottom hand"),
        ("ScabMothBunch", "scab moth", "scab", "Scab moth bunch score")
    ];

    // Detect mobile corrections, caption edits, changes in eligibility and edits to either legacy comment.
    internal static string Fingerprint(BananaSurveyEditorDto editor, BananaFieldSheet sheet, BananaOnlineReportDto report,
        BananaFieldSheet? prior)
    {
        var survey = editor.Survey;
        static object Fields(BananaFieldSheet source) => new
        {
            source.SurveyId, source.VisitVersion, source.VisitDate, source.StatusId,
            Blocks = source.Blocks.OrderBy(b => b.Id).Select(b => new { b.Id, b.Name, b.Active, b.PlantCount,
                b.Ler, b.Se, b.SummaryVersion, Summary = b.Summary.OrderBy(x => x.Key) }),
            Plants = source.Plants.OrderBy(p => p.LeafId).Select(p => new { p.LeafId, p.BlockId, p.PlantNo, p.Version,
                Values = p.Values.OrderBy(x => x.Key) })
        };
        return SoilReportCalculator.Hash(JsonSerializer.Serialize(new
        {
            survey.SurveyId, survey.PropertyId, survey.AgronomistId, survey.SurveyDate, survey.Comments,
            survey.Comments1, survey.Comments2, survey.KeyFindings, editor.PhotoCount, Blocks = editor.Blocks.OrderBy(b => b.BlockId),
            Excluded = editor.FingerCountExcludedBlockIds.Order(), Current = Fields(sheet),
            Previous = prior is null ? null : Fields(prior),
            Captions = report.Photos.OrderBy(p => p.PhotoId).Select(p => new { p.PhotoId, p.BlockId, p.PlantNo, p.Comments })
        }));
    }

    internal static MultiCropAiContext Build(BananaSurveyEditorDto editor, BananaFieldSheet sheet, BananaOnlineReportDto report,
        BananaFieldSheet? prior, SurveySignals signals, string guidance)
    {
        var survey = editor.Survey;
        var blocks = sheet.Blocks.Where(b => b.Active && editor.Blocks.Any(e => e.BlockId == b.Id && e.IsActive))
            .OrderBy(b => b.Id).ToArray();
        var aliases = blocks.Select((b, i) => (b.Id, Alias: $"[B{i + 1}]")).ToDictionary(x => x.Id, x => x.Alias);
        var names = blocks.ToDictionary(b => aliases[b.Id], b => b.Name);
        var clean = SurveyText.Cleaner(survey, aliases, editor.Blocks.Select(b => (b.BlockId, b.BlockName))
            .Concat(sheet.Blocks.Select(b => (b.Id, b.Name))), survey.ClientPurchaseOrderRef, sheet.PropertyName,
            report.PropertyName, report.AgronomistName, report.AgronomistPhone);
        var facts = new List<MultiCropAiFact>();
        var checks = new List<string>();
        var paired = false;
        void Add(int block, string kind, string text) =>
            facts.Add(new($"F{facts.Count + 1}", aliases.GetValueOrDefault(block, "Survey"), kind, text));
        void Note(int block, string kind, string? value)
        {
            if (string.IsNullOrWhiteSpace(value) || block != 0 && !aliases.ContainsKey(block)) return;
            var text = clean(value);
            if (!SurveyText.Usable(text)) return;
            Add(block, kind, text);
            if (block != 0) signals.Note(block, text);
        }
        foreach (var photo in report.Photos.OrderBy(p => p.PhotoId))
            Note(photo.BlockId, "Photo caption", photo.Comments);

        foreach (var block in blocks)
        {
            var plants = sheet.Plants.Where(p => p.BlockId == block.Id).OrderBy(p => p.PlantNo).ToArray();
            var before = prior?.Blocks.FirstOrDefault(b => b.Id == block.Id && b.Active && b.PlantCount == block.PlantCount);
            var oldPlants = before is null ? [] : prior!.Plants.Where(p => p.BlockId == block.Id).ToArray();
            foreach (var plant in plants)
            {
                Note(block.Id, $"Plant note {plant.PlantNo}", plant.Values.GetValueOrDefault("Notes"));
                var code = plant.Values.GetValueOrDefault("RustThrips");
                if (code is "P" or "M")
                {
                    signals.Score(block.Id, "rust thrips", "rt", null, null);
                    Add(block.Id, $"Plant {plant.PlantNo}", code == "P" ? "Rust thrips present on pseudostem" : "Rust thrips feeding marks only");
                }
            }

            // A measurement needs a positive current value. Only matched samples may support a comparison.
            void Measure(string topic, string key, string label, double? current, double? previous)
            {
                if (current is not > 0 || !double.IsFinite(current.Value)) return;
                var text = label + " " + current.Value.ToString("0.##", CultureInfo.InvariantCulture);
                if (previous > 0 && double.IsFinite(previous.Value))
                {
                    text += ", previous " + previous.Value.ToString("0.##", CultureInfo.InvariantCulture);
                    paired = true;
                }
                signals.Score(block.Id, topic, key, current, previous);
                Add(block.Id, "Block reading", text);
            }
            Measure("leaf emergence", "ler", "Leaf emergence rate", block.Ler, before?.Ler);
            Measure("Sigatoka", "se", "Sigatoka SE score", block.Se, before?.Se);
            Measure("visible spot", "ypc", "Visible spot unbunched per cent", Number(block.Summary, "YSLpc"), Number(before?.Summary, "YSLpc"));
            Measure("visible spot", "bpc", "Visible spot bunched per cent", Number(block.Summary, "BPLpc"), Number(before?.Summary, "BPLpc"));
            foreach (var field in _plantFields)
            {
                if (field.Topic == "finger counts" && editor.FingerCountExcludedBlockIds.Contains(block.Id)) continue;
                var now = Positive(plants, field.Field);
                var old = Positive(oldPlants, field.Field);
                // A median of positive entries describes the recorded readings only, never prevalence across plants.
                Measure(field.Topic, field.Measure, field.Label + " (positive entries, median)", Median(now),
                    // A prior sheet does not carry that visit's finger-count exclusions.
                    field.Topic != "finger counts" && old.Length == now.Length && oldPlants.Length == plants.Length ? Median(old) : null);
            }
        }
        if (facts.Count > 0) Note(0, "Agronomist guidance", guidance);
        return new("Banana", [MultiCropSection.Observations], names, facts, checks, paired);
    }

    private static double? Number(Dictionary<string, string?>? values, string key) =>
        double.TryParse(values?.GetValueOrDefault(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            && double.IsFinite(value) ? value : null;
    private static double[] Positive(BananaFieldPlant[] plants, string key) => plants.Select(p => Number(p.Values, key))
        .Where(x => x > 0).Select(x => x!.Value).Order().ToArray();
    private static double? Median(double[] values) => values.Length == 0 ? null :
        (values[values.Length / 2] + values[(values.Length - 1) / 2]) / 2;
}
