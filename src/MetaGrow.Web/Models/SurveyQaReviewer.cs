using ApiModels;

namespace MetaGrow.Web.Models;

/// <summary>Identifies the signed-in reviewer for this survey, including the admin creator exception.</summary>
public sealed record SurveyQaReviewer(string Email, Staff? Agronomist, bool IsAdmin, bool CreatedSurvey)
{
    // An admin creator without a linked staff record uses the survey's agronomist for QA attribution.
    public int ActingAgronomistId(GenericSurvey survey) =>
        Agronomist?.StaffId ?? (IsAdmin && CreatedSurvey ? survey.AgronomistId : 0);

    public bool CanCompleteQa(GenericSurvey survey) =>
        MultiCropSurveyWorkflow.CanCompleteQa(survey.AgronomistId, ActingAgronomistId(survey), IsAdmin && CreatedSurvey);

    public string ReviewMessage(GenericSurvey survey)
    {
        if (CanCompleteQa(survey))
            return $"QA will be recorded under {Agronomist?.StaffName ?? survey.AgronomistName}.";

        return Agronomist is null
            ? "Link a confirmed account email to an active agronomist before completing QA."
            : $"{Agronomist.StaffName} is the survey agronomist. Another agronomist must complete QA.";
    }
}
