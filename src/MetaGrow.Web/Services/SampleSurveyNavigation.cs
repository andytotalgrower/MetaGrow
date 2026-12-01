using System.Globalization;

namespace MetaGrow.Web.Services;

/// <summary>Return links identify the survey and sampling date so older surveys can be revealed in the finder.</summary>
public static class SampleSurveyNavigation
{
    public static string FinderUrl(int surveyId, DateTime? surveyDate) => $"/surveys/samples?surveyId={surveyId}"
        + (surveyDate is { } date && date != default ? "&surveyDate=" + date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "");
}
