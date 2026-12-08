using System.Security.Claims;
using ApiModels;
using ApiModels.MetaGrow;
using Metagen.Shared.Services;
using MetaGrow.Web.Models;
using Microsoft.AspNetCore.Components.Authorization;

namespace MetaGrow.Web.Services;

/// <summary>Shares reviewer identity and workflow rules across the banana and multi-crop reports and editors.</summary>
public sealed class SurveyWorkflowClient(
    AuthenticationStateProvider _authentication, AccountApiClient _accounts, ApiTokenService _tokens, ITgsApiService _api)
{
    // Survey IDs belong to separate datasets. Use the report's survey type for the initial lookup.
    public async Task<(GenericSurvey Survey, IReadOnlyList<Staff> Agronomists)> GetReportSurveyAsync(MetaGrowSurveyType surveyType, int surveyId)
    {
        switch (surveyType)
        {
            case MetaGrowSurveyType.Banana:
                var banana = await _api.GetBananaSurveyEditor(surveyId);
                if (banana is not null) return (banana.Survey, banana.Agronomists);
                break;
            case MetaGrowSurveyType.MultiCrop:
                var multiCrop = await _api.GetMultiCropSurveyEditor(surveyId);
                if (multiCrop is not null) return (multiCrop.Survey, multiCrop.Agronomists);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(surveyType));
        }

        throw new InvalidOperationException(_api.ErrorMessage ?? "Could not load the survey. Reload the report and try again.");
    }

    // Report sign-off uses the same typed transition as its editor without saving any editor fields.
    public async Task<(GenericSurvey? Survey, string? Error)> CompleteReportQaAsync(
        GenericSurvey survey, SurveyQaReviewer reviewer, double qaHours) =>
        await TransitionReportAsync(survey, reviewer, MultiCropSurveyWorkflowAction.CompleteQa, qaHours);

    public async Task<(GenericSurvey? Survey, string? Error)> MarkReportSentAsync(MetaGrowSurveyType type, int id, DateTime version)
    {
        var (survey, agronomists) = await GetReportSurveyAsync(type, id);
        if (survey.StatusId != MultiCropSurveyStatus.ReadyToSend || version == default || version != survey.ModificationDate)
            return (null, "The survey has changed. Reload the report before marking it sent.");
        var reviewer = await GetReviewerAsync(survey, agronomists);
        return await TransitionReportAsync(survey, reviewer, MultiCropSurveyWorkflowAction.MarkSent, survey.QaHours);
    }

    private async Task<(GenericSurvey? Survey, string? Error)> TransitionReportAsync(
        GenericSurvey survey, SurveyQaReviewer reviewer, MultiCropSurveyWorkflowAction action, double qaHours)
    {
        switch (survey)
        {
            case BananaSurvey banana:
                var bananaResult = await TransitionAsync(banana, reviewer, action, qaHours);
                return (bananaResult.Editor?.Survey, bananaResult.Error);
            case MultiCropSurvey multiCrop:
                var multiCropResult = await TransitionAsync(multiCrop, reviewer, action, qaHours);
                return (multiCropResult.Editor?.Survey, multiCropResult.Error);
            default:
                throw new ArgumentOutOfRangeException(nameof(survey));
        }
    }

    public async Task<SurveyQaReviewer> GetReviewerAsync(GenericSurvey survey, IReadOnlyList<Staff> agronomists)
    {
        var user = (await _authentication.GetAuthenticationStateAsync()).User;
        var email = user.FindFirstValue(ClaimTypes.Email) ?? user.Identity?.Name;
        var emails = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(email)) emails.Add(email.Trim());

        // Confirmed aliases can identify both the staff record and the original survey creator.
        var (additionalEmails, _) = await _accounts.GetEmailsAsync();
        foreach (var address in additionalEmails?.Where(item => item.IsConfirmed) ?? [])
            emails.Add(address.Email.Trim());

        var agronomist = agronomists.FirstOrDefault(staff =>
            !string.IsNullOrWhiteSpace(staff.Email) && emails.Contains(staff.Email.Trim()));
        var createdSurvey = !string.IsNullOrWhiteSpace(survey.CreatedBy) && emails.Contains(survey.CreatedBy.Trim());
        return new(email ?? "MetaGrow", agronomist, user.IsInRole(MetaGrowRoles.Admin), createdSurvey);
    }

    public async Task<(MultiCropSurveyEditorDto? Editor, string? Error)> TransitionAsync(
        MultiCropSurvey survey, SurveyQaReviewer reviewer, MultiCropSurveyWorkflowAction action, double qaHours)
    {
        var (accessToken, error) = await AuthorizeTransitionAsync(survey, reviewer, action, qaHours);
        if (error is not null) return (null, error);

        var updated = await _api.TransitionMultiCropSurvey(survey.SurveyId, new MultiCropSurveyTransitionRequest
        {
            Action = action,
            ActingAgronomistId = reviewer.ActingAgronomistId(survey),
            QaHours = qaHours,
            ExpectedModificationDate = survey.ModificationDate,
            ModifiedBy = reviewer.Email
        }, accessToken);
        return (updated, updated is null ? _api.ErrorMessage ?? "The survey status could not be changed." : null);
    }

    public async Task<(BananaSurveyEditorDto? Editor, string? Error)> TransitionAsync(
        BananaSurvey survey, SurveyQaReviewer reviewer, MultiCropSurveyWorkflowAction action, double qaHours)
    {
        var (accessToken, error) = await AuthorizeTransitionAsync(survey, reviewer, action, qaHours);
        if (error is not null) return (null, error);

        var updated = await _api.TransitionBananaSurvey(survey.SurveyId, new BananaSurveyTransitionRequest
        {
            Action = action,
            ActingAgronomistId = reviewer.ActingAgronomistId(survey),
            QaHours = qaHours,
            ExpectedModificationDate = survey.ModificationDate,
            ModifiedBy = reviewer.Email
        }, accessToken);
        return (updated, updated is null ? _api.ErrorMessage ?? "The survey status could not be changed." : null);
    }

    private async Task<(string? Token, string? Error)> AuthorizeTransitionAsync(
        GenericSurvey survey, SurveyQaReviewer reviewer, MultiCropSurveyWorkflowAction action, double qaHours)
    {
        if (action != MultiCropSurveyWorkflowAction.CompleteQa) return (null, null);
        if (!reviewer.CanCompleteQa(survey)) return (null, reviewer.ReviewMessage(survey));
        if (!IsQuarterHour(qaHours)) return (null, "Enter zero or more QA hours in quarter-hour increments.");
        if (!reviewer.IsAdmin) return (null, null);

        // TgsApi verifies the admin creator exception using the user's own access token.
        var user = (await _authentication.GetAuthenticationStateAsync()).User;
        var token = await _tokens.GetAccessTokenAsync(user);
        return string.IsNullOrWhiteSpace(token)
            ? (null, "Your session has expired. Sign in again before completing QA.")
            : (token, null);
    }

    // TgsApi accepts survey, report and QA hours in 15-minute increments, including zero.
    public static bool IsQuarterHour(double value) =>
        value >= 0 && Math.Abs(value * 4 - Math.Round(value * 4)) < 0.0001;
}
