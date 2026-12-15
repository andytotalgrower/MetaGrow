using ApiModels;
using MetaGrow.Shared.Models;
using Microsoft.AspNetCore.Components.Authorization;

namespace MetaGrow.Web.Services;

/// <summary>Only MetaGrow.Api sees the provider credential. The client sends section choices, never field evidence.</summary>
public sealed class MultiCropAiApiClient(IHttpClientFactory _clients, AuthenticationStateProvider _authentication, ApiTokenService _tokens)
{
    // This client is circuit-scoped, so drafts never cross users or browser sessions.
    internal SurveySuggestionDrafts Drafts { get; } = new();

    public Task<MultiCropAiBatch> Generate(int id, MultiCropAiRequest request, CancellationToken token, bool banana = false) =>
        Send<MultiCropAiBatch>(id, HttpMethod.Post, "", request, token, banana);

    public Task Validate(int id, MultiCropAiReview review, CancellationToken token, bool banana = false) =>
        Send<bool>(id, HttpMethod.Post, "/validate", review, token, banana);

    // Like an explicit editor save, allow the confirmed write to finish when the review component closes.
    public Task<SurveyReportAcceptanceResult> AcceptReport(int id, SurveyReportAcceptance request, bool banana) =>
        Send<SurveyReportAcceptanceResult>(id, HttpMethod.Put, "/report", request, CancellationToken.None, banana);

    public Task<MultiCropSurveyEditorDto> Save(int id, MultiCropAiReview review, MultiCropSurveyEditorUpdateRequest edit) =>
        Send<MultiCropSurveyEditorDto>(id, HttpMethod.Put, "/editor", new MultiCropAiSave(review, edit), CancellationToken.None);

    // Use the same authenticated client with a survey-specific save contract and receipt.
    public Task<BananaSurveyEditorDto> SaveBanana(int id, MultiCropAiReview review, BananaSurveyEditorUpdateRequest edit) =>
        Send<BananaSurveyEditorDto>(id, HttpMethod.Put, "/editor", new BananaAiSave(review, edit), CancellationToken.None, true);

    private async Task<T> Send<T>(int id, HttpMethod method, string suffix, object body, CancellationToken cancellation, bool banana = false)
    {
        var token = await _tokens.GetAccessTokenAsync((await _authentication.GetAuthenticationStateAsync()).User)
            ?? throw new InvalidOperationException("Your session has expired. Please sign in again.");
        using var request = new HttpRequestMessage(method, $"{(banana ? "banana" : "multi-crop")}/{id}/suggestions{suffix}") { Content = JsonContent.Create(body) };
        request.Headers.Authorization = new("Bearer", token);
        using var client = _clients.CreateClient(AuthApiClient.HttpClientName);
        using var response = await client.SendAsync(request, cancellation);
        if (!response.IsSuccessStatusCode)
        {
            var message = response.StatusCode is System.Net.HttpStatusCode.BadRequest or System.Net.HttpStatusCode.Conflict
                && response.Content.Headers.ContentType?.MediaType == "text/plain"
                ? await response.Content.ReadAsStringAsync(cancellation)
                : response.StatusCode == System.Net.HttpStatusCode.TooManyRequests
                    ? "The suggestion limit was reached. Try again in a minute."
                    : "The survey review request failed. Check your connection and try again.";
            throw new InvalidOperationException(message);
        }
        return await response.Content.ReadFromJsonAsync<T>(cancellation)
            ?? throw new InvalidOperationException("No survey review was returned.");
    }
}
