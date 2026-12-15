using System.Globalization;
using System.Text.Json;
using MetaGrow.Api.Services.Surveys;
using ApiModels;
using MetaGrow.Api.Models;
using MetaGrow.Api.Services.SoilReports;
using MetaGrow.Shared.Models;

namespace MetaGrow.Api.Services.MultiCrop;

/// <summary>Use Core's report scores and individual field rows together. The printed grid can default missing cells to zero.</summary>
internal static class MultiCropAiEvidence
{
    // A mobile correction can change a plant or note without changing the survey header.
    internal static string Fingerprint(MultiCropSurveyEditorDto editor, MultiCropFieldSheet sheet, MultiCropOnlineReportDto? previous,
        MultiCropOnlineReportDto? report = null, MultiCropSurvey? priorHeader = null, DateTime? priorVersion = null)
    {
        var survey = editor.Survey;
        // After an inline save compare all source readings with the signed original, allowing only the
        // version and report text to have changed. Normal receipt validation always uses the actual header.
        var comments = priorHeader ?? survey;
        return SoilReportCalculator.Hash(JsonSerializer.Serialize(new
        {
            survey.SurveyId, survey.ApplicationId, survey.CropTypeId, survey.PropertyId, survey.SurveyDate, survey.AgronomistId,
            comments.KeyFindings1, comments.KeyFindings2, comments.PlantHealthComments, comments.BeneficialPestComments,
            comments.SoilMoistureComments, comments.DiseaseComments, editor.Recommendations,
            Blocks = editor.Blocks.Where(b => editor.ActiveBlockIds.Contains(b.BlockId)).OrderBy(b => b.BlockId),
            // The draft also cites current report scores, which can change independently of the header.
            Scores = report?.Blocks.OrderBy(b => b.BlockId).Select(b => new { b.BlockId, b.NoPlants, b.SummaryValues }),
            Captions = report?.Photos.OrderBy(p => p.PhotoId).Select(p => new { p.PhotoId, p.BlockId, p.PlantNo, p.Comments }),
            Version = priorVersion ?? sheet.Version, sheet.Fields, Coverage = sheet.Blocks.Where(b => b.Included).OrderBy(b => b.Id),
            // Bind the matched visit's actual scores as well as its version. Historical wording is never needed.
            Previous = previous is null ? null : new { previous.SurveyId, previous.StatusId, previous.ModificationDate,
                previous.ApplicationId, previous.CropTypeId, previous.PropertyId, previous.SurveyDate, previous.Blocks },
            Rows = sheet.Readings.OrderBy(r => r.FieldId).ThenBy(r => r.Id)
        }));
    }

    internal static MultiCropAiContext Build(MultiCropSurveyEditorDto editor, MultiCropFieldSheet sheet,
        MultiCropOnlineReportDto report, MultiCropOnlineReportDto? previous, MultiCropSection[] sections, string guidance,
        SurveySignals? signals = null)
    {
        var survey = editor.Survey;
        var blocks = editor.Blocks.Where(b => b.IsActive && editor.ActiveBlockIds.Contains(b.BlockId))
            .Where(b => sheet.Blocks.Any(s => s.Id == b.BlockId && s.Included)).OrderBy(b => b.BlockId).ToArray();
        var aliases = blocks.Select((b, i) => (b.BlockId, Alias: $"[B{i + 1}]")).ToDictionary(x => x.BlockId, x => x.Alias);
        var names = blocks.ToDictionary(b => aliases[b.BlockId], b => b.BlockName);
        var facts = new List<MultiCropAiFact>();
        var checks = new List<string>();
        var readings = sheet.Readings.ToLookup(r => r.BlockId);
        var definitions = sheet.Fields.ToDictionary(f => f.Id);
        var missing = new List<string>();
        var hasPreviousScores = false;
        var measures = new Dictionary<string, List<string>>();
        void Add(string block, string kind, string text) => facts.Add(new($"F{facts.Count + 1}", block, kind, text));

        // Free text can contain identifiers or copied aliases. Never send excluded block names, billing or contact fields.
        var Clean = SurveyText.Cleaner(survey, aliases, editor.Blocks.Select(b => (b.BlockId, b.BlockName))
            .Concat(sheet.Blocks.Select(b => (b.Id, b.Name))), survey.AgronomistPhone, survey.ClientPurchaseOrderRef,
            sheet.PropertyName, report.PropertyName, report.AgronomistName, report.AgronomistPhone, survey.ClientGuid);

        // Photo text is observation evidence only. Excluded blocks, files, links and images stay local.
        if (signals is not null)
            foreach (var photo in report.Photos.OrderBy(p => p.PhotoId))
            {
                if (string.IsNullOrWhiteSpace(photo.Comments)) continue;
                var blockId = photo.BlockId ?? 0;
                if (blockId != 0 && !aliases.ContainsKey(blockId)) continue;
                var caption = Clean(photo.Comments);
                if (!SurveyText.Usable(caption)) continue;
                Add(aliases.GetValueOrDefault(blockId, "Survey"), "Photo caption", caption);
                if (blockId != 0) signals.Note(blockId, caption);
            }

        foreach (var block in blocks)
        {
            var alias = aliases[block.BlockId];
            var rows = readings[block.BlockId].ToArray();
            if (rows.Length == 0) { missing.Add(block.BlockName); continue; }
            foreach (var note in rows.Where(r => r.FieldId == 0 && !string.IsNullOrWhiteSpace(r.Text)))
            {
                if (note.Text!.Trim().Length < 3) { checks.Add($"Clarify the short note in {block.BlockName}, plant {note.PlantNo}."); continue; }
                var cleaned = Clean(note.Text);
                if (signals is not null && !SurveyText.Usable(cleaned)) continue;
                Add(alias, $"Plant note {note.PlantNo}", cleaned);
                signals?.Note(block.BlockId, cleaned);
            }

            var summary = report.Blocks.FirstOrDefault(b => b.BlockId == block.BlockId);
            var prior = previous?.Blocks.FirstOrDefault(b => b.BlockId == block.BlockId && b.NoPlants == block.NoPlants);
            foreach (var group in rows.Where(r => r.FieldId != 0).GroupBy(r => r.FieldId))
            {
                if (!definitions.TryGetValue(group.Key, out var field) || !field.Available) continue;
                // Growth is block-wide. Earlier plant entries are retained for corrections but never summarised.
                var current = field.BlockWide ? [group.MaxBy(r => r.PlantNo)!] : group.ToArray();
                var positive = current.Where(r => r.Number > 0).ToArray();
                var moisture = field.Name.Contains("moisture", StringComparison.OrdinalIgnoreCase);
                if (positive.Length == 0)
                {
                    if (moisture && current.Any(r => r.Number == 0))
                        checks.Add($"Confirm the zero moisture reading in {block.BlockName}.");
                    continue;
                }
                var metric = summary?.SummaryValues.FirstOrDefault(m => m.MetricLabel.Equals(field.Name, StringComparison.OrdinalIgnoreCase));
                var kind = moisture ? "Moisture score" : field.GroupCode.ToUpperInvariant() switch
                {
                    "GRO" => "Growth score", "DIS" => "Disease score", "BENE" => "Beneficial score", "PEST" => "Pest score", _ => "Reading"
                };
                var text = field.Name;
                double? before = null;
                if (metric?.Value is > 0)
                {
                    text += " report score " + metric.Value.Value.ToString("0.##", CultureInfo.InvariantCulture);
                    // Match by stored identity and sampling basis. Never reuse a previous report's prose or its zero defaults.
                    var old = prior?.SummaryValues.FirstOrDefault(m => m.MetricCode == metric.MetricCode &&
                        m.MetricLabel == metric.MetricLabel && m.ScaleText == metric.ScaleText && m.Value > 0);
                    if (old is not null)
                    {
                        hasPreviousScores = true;
                        before = (double?)old.Value;
                        text += ", previous score " + old.Value!.Value.ToString("0.##", CultureInfo.InvariantCulture);
                    }
                }
                else if (field.BlockWide) text += " field score " + positive[0].Number!.Value.ToString(CultureInfo.InvariantCulture);
                else text += $" positive entries on {positive.Select(r => r.PlantNo).Distinct().Count()} plants";
                signals?.Reading(block.BlockId, field.Name, $"{field.Id}:{block.NoPlants}", (double?)metric?.Value, before);
                Add(alias, kind, text);
                if (!measures.TryGetValue(field.Name, out var observed)) measures[field.Name] = observed = [];
                observed.Add(alias);
            }
        }

        if (missing.Count > 0) checks.Add($"No field rows for {string.Join(", ", missing)}. Check coverage before describing the whole survey.");
        if (facts.Count == 0) return new(survey.CropTypeName ?? "", sections, names, facts, checks);
        foreach (var measure in measures.Where(m => m.Value.Count > 1))
            Add("Survey", "Coverage", $"{measure.Key} had positive readings in {measure.Value.Distinct().Count()} blocks.");
        Add("Survey", "Scope", $"{blocks.Length} active selected blocks. {blocks.Length - missing.Count} blocks had field rows.");
        // Use a reviewed action's priority only when all affected blocks are present. Rates, products and
        // schedules stay in the recommendation editor, where the agronomist can check the complete programme.
        foreach (var recommendation in editor.Recommendations.Where(r => signals is null && r.Blocks.Count > 0 && r.Blocks.All(b => aliases.ContainsKey(b.BlockId))))
        {
            var actions = recommendation.Items.Where(i => i.SprayProductRefId == 0 && !string.IsNullOrWhiteSpace(i.ActionName))
                .Select(i => i.ActionName).Append(recommendation.Notes).Where(s => !string.IsNullOrWhiteSpace(s));
            var priority = Clean(string.Join(". ", actions));
            if (priority.Length > 0)
                Add("Survey", "Saved priority", $"{string.Join(", ", recommendation.Blocks.Select(b => aliases[b.BlockId]))} · {priority}");
        }
        if (!string.IsNullOrWhiteSpace(guidance)) Add("Survey", "Agronomist guidance", Clean(guidance));
        return new(survey.CropTypeName ?? "", sections, names, facts, checks, hasPreviousScores);
    }
}
