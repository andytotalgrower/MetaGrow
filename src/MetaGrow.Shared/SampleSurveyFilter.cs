using ApiModels;

namespace MetaGrow.Shared;

public static class SampleSurveyFilter
{
    /// <summary>
    /// The MetaGrow finder is for surveys sent to external laboratories. A mixed
    /// survey remains visible because its non-Metagen samples still need this workflow.
    /// </summary>
    public static bool IsVisibleOnFinder(SampleSurveySummaryDto survey) =>
        survey.HasNutritionSamples;

    public static bool CanImportLabData(SampleSurveySummaryDto survey) =>
        !survey.HasImportedLabData &&
        !survey.SampleTypes.Any(sampleType => sampleType.Id is 30 or 40);

    public static IReadOnlyList<SampleSurveySummaryDto> Apply(
        IEnumerable<SampleSurveySummaryDto> surveys,
        string? propertySearch,
        int? agronomistId,
        string? cropSearch,
        string? workflow,
        int? labId,
        string? soilReportTemplate,
        IReadOnlyDictionary<int, string>? templateNames = null)
    {
        ArgumentNullException.ThrowIfNull(surveys);
        var query = surveys;

        if (!string.IsNullOrWhiteSpace(propertySearch))
        {
            var search = propertySearch.Trim();
            query = query.Where(survey =>
                survey.PropertyName.Contains(search, StringComparison.OrdinalIgnoreCase));
        }

        if (agronomistId.HasValue)
            query = query.Where(survey => survey.AgronomistId == agronomistId.Value);

        if (!string.IsNullOrWhiteSpace(cropSearch))
        {
            // CropNames contains all crops on the survey, including mixed-crop blocks.
            var search = cropSearch.Trim();
            query = query.Where(survey => survey.CropNames?.Contains(search, StringComparison.OrdinalIgnoreCase) == true);
        }

        if (!string.IsNullOrWhiteSpace(workflow))
        {
            query = query.Where(survey =>
                string.Equals(survey.MetagenWorkflowName, workflow, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(survey.NutritionWorkflowName, workflow, StringComparison.OrdinalIgnoreCase));
        }

        if (labId.HasValue)
            query = query.Where(survey => survey.Laboratories.Any(item => item.Id == labId.Value));

        // Exact names keep Horticulture separate from Intensive Horticulture.
        if (!string.IsNullOrWhiteSpace(soilReportTemplate))
            query = query.Where(survey => string.Equals(templateNames?.GetValueOrDefault(survey.SurveyId),
                soilReportTemplate, StringComparison.OrdinalIgnoreCase));

        return query
            .OrderByDescending(RequiresAction)
            .ThenByDescending(survey => survey.SurveyDate)
            .ThenByDescending(survey => survey.SurveyId)
            .ToList();
    }

    public static bool RequiresAction(SampleSurveySummaryDto survey) =>
        IsActionable(survey.MetagenWorkflowName) || IsActionable(survey.NutritionWorkflowName);

    public static string StatusBadgeClass(string? status) =>
        status?.Trim().ToLowerInvariant() switch
        {
            "in transit" => "status-in-transit",
            "at lab" => "status-at-lab",
            "ready for agronomist" => "status-ready",
            "awaiting qa" => "status-awaiting-qa",
            "qa complete, ready to send" => "status-ready-to-send",
            "complete, sent to client" => "status-completed",
            _ => "status-in-progress"
        };

    private static bool IsActionable(string? status) =>
        !string.IsNullOrWhiteSpace(status) &&
        !status.Contains("complete, sent", StringComparison.OrdinalIgnoreCase);
}
