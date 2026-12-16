using MetaGrow.Shared.Models;
using System.Net.Http.Json;
using ApiModels.MetaGrow;
using Microsoft.AspNetCore.Components.Authorization;

namespace MetaGrow.Web.Services;

public sealed class ReportShareApiClient(
    IHttpClientFactory clients,
    AuthenticationStateProvider authenticationState,
    ApiTokenService tokens,
    ILogger<ReportShareApiClient> logger)
{
    private HttpClient Client => clients.CreateClient(AuthApiClient.HttpClientName);

    public Task<(MetaGrowReportShareDto[]?, string?)> GetForSurveyAsync(int surveyId, string reportArea) =>
        SendAuthenticated<MetaGrowReportShareDto[]>(HttpMethod.Get,
            $"report-shares/survey/{surveyId}?reportArea={Uri.EscapeDataString(reportArea)}");

    // Bind document inclusion to the list shown in the dialog, even if preferences change in another tab.
    public Task<(MetaGrowReportShareDto?, string?)> CreateAsync(int surveyId, string reportArea, string? name, Guid? soilRevisionId = null, bool includeDocuments = false) =>
        SendAuthenticated<MetaGrowReportShareDto>(HttpMethod.Post, reportArea == MetaGrowReportAreas.Soil
            ? $"report-shares?includeDocuments={includeDocuments}" : "report-shares",
            new MetaGrowReportShareCreateRequest { SurveyId = surveyId, ReportArea = reportArea, Name = name, SoilRevisionId = soilRevisionId });

    public async Task<string?> RevokeAsync(Guid id)
    {
        var (_, error) = await SendAuthenticated<object>(HttpMethod.Post, $"report-shares/{id}/revoke", new { });
        return error;
    }

    public async Task<(SharedReportAccess?, string?)> ResolveAsync(Guid id, string token)
    {
        try
        {
            var response = await Client.PostAsJsonAsync($"report-shares/{id}/resolve",
                new MetaGrowReportShareResolveRequest { Token = token });
            if (response.IsSuccessStatusCode)
                return (await response.Content.ReadFromJsonAsync<SharedReportAccess>(), null);

            return (null, response.StatusCode == System.Net.HttpStatusCode.NotFound
                ? "This report link is invalid or has been revoked."
                : await ReadError(response));
        }
        catch (HttpRequestException exception)
        {
            logger.LogError(exception, "Could not validate a shared report link with MetaGrow.Api.");
            return (null, "The shared report service could not be reached. Please try again shortly.");
        }
    }

    private async Task<(T?, string?)> SendAuthenticated<T>(HttpMethod method, string path, object? body = null)
    {
        var principal = (await authenticationState.GetAuthenticationStateAsync()).User;
        string? accessToken;
        try { accessToken = await tokens.GetAccessTokenAsync(principal); }
        catch (TokenRefreshUnavailableException exception) { return (default, exception.Message); }
        if (accessToken is null) return (default, "Your session has expired. Please log in again.");

        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        if (body is not null) request.Content = JsonContent.Create(body);

        try
        {
            using var response = await Client.SendAsync(request);
            if (!response.IsSuccessStatusCode) return (default, await ReadError(response));
            if (typeof(T) == typeof(object)) return (default, null);
            return (await response.Content.ReadFromJsonAsync<T>(), null);
        }
        catch (HttpRequestException exception)
        {
            logger.LogError(exception, "Could not reach MetaGrow.Api for report-share request {Path}.", path);
            return (default, "MetaGrow.Api could not be reached. Please try again shortly.");
        }
    }

    private static async Task<string> ReadError(HttpResponseMessage response)
    {
        if (response.StatusCode is System.Net.HttpStatusCode.BadRequest or System.Net.HttpStatusCode.Conflict
            && response.Content.Headers.ContentType?.MediaType == "text/plain")
            return await response.Content.ReadAsStringAsync();
        try
        {
            var error = await response.Content.ReadFromJsonAsync<MetaGrowAuthError>();
            if (error is { Errors.Length: > 0 }) return string.Join(" ", error.Errors);
        }
        catch { }
        return $"Request failed ({(int)response.StatusCode}).";
    }
}
