using System.Net.Http.Headers;
using ApiModels.MetaGrow;
using MetaGrow.Shared.Models;
using Microsoft.AspNetCore.Components.Authorization;

namespace MetaGrow.Web.Services;

/// <summary>All report persistence uses the MetaGrow API and the current user's identity.</summary>
public sealed class SoilReportApiClient(IHttpClientFactory _clients, AuthenticationStateProvider _authentication, ApiTokenService _tokens)
{
    public Task<SoilReportSourceOptions> Options() => Send<SoilReportSourceOptions>(HttpMethod.Get, "options");
    // All three workflow editors use this authenticated handoff after the saved transition.
    public Task<QaEmailOptions> QaRecipients(string kind, int id) => Send<QaEmailOptions>(HttpMethod.Get, $"qa-email/{kind}/{id}");
    public Task<QaEmailOptions> SendQaEmail(string kind, int id, QaEmailRequest request) =>
        Send<QaEmailOptions>(HttpMethod.Post, $"qa-email/{kind}/{id}", request);
    public Task<List<SoilReportListItem>> List(string status) => Send<List<SoilReportListItem>>(HttpMethod.Get, "?status=" + Uri.EscapeDataString(status));
    public async Task<Dictionary<int, string>> SurveyTemplates(IEnumerable<int> surveyIds, CancellationToken token)
    {
        // A property link can span many years. Fetch only the surveys in the finder, in bounded batches.
        var names = new Dictionary<int, string>();
        foreach (var batch in surveyIds.Distinct().Chunk(500))
        {
            var found = await Send<Dictionary<int, string>>(HttpMethod.Post, "survey-templates", batch, token);
            foreach (var row in found) names[row.Key] = row.Value;
        }
        return names;
    }
    public Task<SoilReportSettings> Settings(int surveyId) => Send<SoilReportSettings>(HttpMethod.Get, $"{surveyId}/settings");
    public Task<SoilReportPreparation> Preparation(int surveyId) => Send<SoilReportPreparation>(HttpMethod.Get, $"{surveyId}/preparation");
    public Task<SoilReportMatchingReview> Matching(int surveyId, bool tissue = false) => Send<SoilReportMatchingReview>(HttpMethod.Get, $"{surveyId}/{(tissue ? "tissue-matching" : "matching")}");
    public Task<SoilReportSettings> SaveMatching(int surveyId, SoilReportMatchingChange change, bool tissue = false) => Send<SoilReportSettings>(HttpMethod.Put, $"{surveyId}/{(tissue ? "tissue-matching" : "matching")}", change);
    public Task<SoilReportSettings> SaveNotSampled(int surveyId, SoilReportNotSampledChange change) => Send<SoilReportSettings>(HttpMethod.Put, $"{surveyId}/not-sampled", change);
    public Task<SoilReportSettings> SaveSettings(SoilReportSettings settings) => Send<SoilReportSettings>(HttpMethod.Put, $"{settings.SurveyId}/settings", settings);
    public Task<SoilReportWorkspace> Open(int surveyId) => Send<SoilReportWorkspace>(HttpMethod.Post, $"{surveyId}/open");
    public Task<BiologicalBatch> SuggestBiological(int surveyId, BiologicalRequest request) =>
        Send<BiologicalBatch>(HttpMethod.Post, $"{surveyId}/biological-suggestions", request);
    public Task<SoilReportWorkspace> ReviewBiological(int surveyId, BiologicalReview review) =>
        Send<SoilReportWorkspace>(HttpMethod.Put, $"{surveyId}/biological-review", review);
    public Task<SoilReportWorkspace> ChangeBiological(int surveyId, SavedBiologicalChange change) =>
        Send<SoilReportWorkspace>(HttpMethod.Put, $"{surveyId}/saved-biological-product", change);
    // Model calls are explicit endpoints; the page can request an unsaved draft when an incomplete report has no actions.
    public Task<SoilReportAiConnectionResult> CheckAiConnection() => Send<SoilReportAiConnectionResult>(HttpMethod.Post, "ai/connection-test");
    public Task<SoilReportAiActionBatch> SuggestActions(int surveyId, SoilReportEdit edit) => Send<SoilReportAiActionBatch>(HttpMethod.Post, $"{surveyId}/ai-actions", edit);
    public Task<SoilReportAiRateGroupingBatch> GroupRates(int surveyId, Guid revisionId, long version) =>
        Send<SoilReportAiRateGroupingBatch>(HttpMethod.Post, $"{surveyId}/ai-rate-grouping", new SoilReportAiRateGroupingRequest(revisionId, version));
    // Rates displayed by the browser are never trusted for Apply: only the protected server-issued proposal is sent.
    public Task<SoilReportAiRateGroupingResult> ApplyRateGrouping(int surveyId, SoilReportAiRateGroupingBatch batch, SoilReportRateGroupingSelection selection) =>
        Send<SoilReportAiRateGroupingResult>(HttpMethod.Post, $"{surveyId}/ai-rate-grouping/apply", new SoilReportAiRateGroupingApply(batch.RevisionId, batch.Version, batch.Receipt, selection));
    public Task<SoilReportWorkspace> Save(int surveyId, SoilReportEdit edit) => Send<SoilReportWorkspace>(HttpMethod.Put, $"{surveyId}", edit);
    // This operation accepts only the selected saved action and its revision guard.
    public Task<SoilReportWorkspace> ChangeAction(int surveyId, SoilReportActionChange change) =>
        Send<SoilReportWorkspace>(HttpMethod.Put, $"{surveyId}/saved-action", change);
    public Task<SoilReportWorkspace> Transition(int surveyId, SoilReportTransition request) => Send<SoilReportWorkspace>(HttpMethod.Post, $"{surveyId}/workflow", request);
    public Task<SoilReportWorkspace> SetDelivery(int surveyId, SoilDeliveryChange change) =>
        Send<SoilReportWorkspace>(HttpMethod.Post, $"{surveyId}/delivery", change);
    // Both survey entry points route Chemistry delivery through MetaGrow so it is recorded against the current soil revision.
    public async Task<ChemistryDeliveryResult> TransitionSurvey(Metagen.Shared.Services.ITgsApiService tgs, int surveyId,
        ApiModels.SampleSurveyTransitionRequest change, string token)
    {
        if (change.Category == ApiModels.SampleSurveyCategory.Nutrition &&
            change.Action is ApiModels.SampleSurveyWorkflowAction.MarkSent or ApiModels.SampleSurveyWorkflowAction.ReopenForSending)
            return await Send<ChemistryDeliveryResult>(HttpMethod.Post, $"{surveyId}/chemistry-delivery", change);
        var survey = await tgs.TransitionSampleSurvey(surveyId, change, token);
        return new(survey ?? throw new InvalidOperationException(tgs.ErrorMessage ?? "The Sample survey status could not be changed."), false);
    }
    public Task<List<SoilReportAuditEntry>> History(int surveyId) => Send<List<SoilReportAuditEntry>>(HttpMethod.Get, $"{surveyId}/history");
    public Task<List<SoilReportRevisionSummary>> Revisions(int surveyId) => Send<List<SoilReportRevisionSummary>>(HttpMethod.Get, $"{surveyId}/revisions");
    public Task<SoilReportDocument> Revision(int surveyId, Guid id) => Send<SoilReportDocument>(HttpMethod.Get, $"{surveyId}/revisions/{id}");

    // Send bytes outside JSON so attachments never inflate a report workspace or its revision history.
    public Task<SoilReportWorkspace> SaveAttachments(int surveyId, MultipartFormDataContent body) =>
        Send<SoilReportWorkspace>(HttpMethod.Post, $"{surveyId}/attachments", body);

    // Before the first calculation the server returns only the pending document list.
    public Task<SurveyReportDocuments> SurveyDocuments(int surveyId) =>
        Send<SurveyReportDocuments>(HttpMethod.Get, $"{surveyId}/attachments");

    public Task<SurveyReportDocuments> SavePendingDocuments(int surveyId, MultipartFormDataContent body) =>
        Send<SurveyReportDocuments>(HttpMethod.Post, $"{surveyId}/attachments", body);

    private async Task<T> Send<T>(HttpMethod method, string path, object? body = null, CancellationToken cancellationToken = default)
    {
        var token = await _tokens.GetAccessTokenAsync((await _authentication.GetAuthenticationStateAsync()).User)
            ?? throw new InvalidOperationException("Your session has expired. Please sign in again.");
        using var request = new HttpRequestMessage(method, "soil-reports/" + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) request.Content = body as HttpContent ?? JsonContent.Create(body);
        using var client = _clients.CreateClient(AuthApiClient.HttpClientName);
        using var response = await client.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var message = response.StatusCode is System.Net.HttpStatusCode.BadRequest or System.Net.HttpStatusCode.Conflict
                && response.Content.Headers.ContentType?.MediaType == "text/plain"
                ? await response.Content.ReadAsStringAsync() : "The soil report request could not be completed. Refresh and try again.";
            throw new InvalidOperationException(message);
        }
        return await response.Content.ReadFromJsonAsync<T>(cancellationToken) ?? throw new InvalidOperationException("No soil report data was returned.");
    }
}
