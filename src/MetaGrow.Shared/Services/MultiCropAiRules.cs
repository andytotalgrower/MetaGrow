using ApiModels;
using MetaGrow.Shared.Models;

namespace MetaGrow.Shared.Services;

/// <summary>The editor and API share the same eligibility checks. Never use a vacant legacy second box as spare space.</summary>
public static class MultiCropAiRules
{
    // Match Core's concurrency token for the first edit of a legacy survey.
    public static DateTime Version(GenericSurvey survey) => survey.ModificationDate != default
        ? survey.ModificationDate : survey is BananaSurvey ? survey.SurveyDate : survey.CreationDate;

    // Unlike eligibility, manual editing distinguishes the two legacy inputs.
    public static Dictionary<string, string?> Fields(MultiCropSurvey survey) => new()
    {
        [nameof(survey.KeyFindings1)] = survey.KeyFindings1,
        [nameof(survey.KeyFindings2)] = survey.KeyFindings2,
        [nameof(survey.PlantHealthComments)] = survey.PlantHealthComments,
        [nameof(survey.BeneficialPestComments)] = survey.BeneficialPestComments,
        [nameof(survey.DiseaseComments)] = survey.DiseaseComments,
        [nameof(survey.SoilMoistureComments)] = survey.SoilMoistureComments
    };

    public static string Label(MultiCropSection section) => section switch
    {
        MultiCropSection.KeyFindings => "Key findings",
        MultiCropSection.PlantHealth => "Plant health",
        MultiCropSection.Pests => "Beneficial and pest populations",
        MultiCropSection.Disease => "Disease",
        MultiCropSection.SoilMoisture => "Soil moisture management",
        MultiCropSection.Observations => "Observations",
        _ => throw new ArgumentOutOfRangeException(nameof(section))
    };

    public static string? Text(MultiCropSurvey survey, MultiCropSection section) => section switch
    {
        MultiCropSection.KeyFindings => string.IsNullOrWhiteSpace(survey.KeyFindings1) ? survey.KeyFindings2 : survey.KeyFindings1,
        MultiCropSection.PlantHealth => survey.PlantHealthComments,
        MultiCropSection.Pests => survey.BeneficialPestComments,
        MultiCropSection.Disease => survey.DiseaseComments,
        MultiCropSection.SoilMoisture => survey.SoilMoistureComments,
        _ => throw new ArgumentOutOfRangeException(nameof(section))
    };

    public static MultiCropSection[] EmptySections(MultiCropSurvey survey) =>
        survey.StatusId == MultiCropSurveyStatus.InProgress
            ? Enum.GetValues<MultiCropSection>().Where(section => section != MultiCropSection.Observations &&
                string.IsNullOrWhiteSpace(Text(survey, section))).ToArray()
            : [];

    // The app and the legacy editor can each hold comments. Protect the whole section if any are populated.
    public static MultiCropSection[] EmptySections(BananaSurvey survey) =>
        survey.StatusId == MultiCropSurveyStatus.InProgress && string.IsNullOrWhiteSpace(survey.Comments) &&
        string.IsNullOrWhiteSpace(survey.Comments1) && string.IsNullOrWhiteSpace(survey.Comments2)
            ? [MultiCropSection.Observations] : [];
}
