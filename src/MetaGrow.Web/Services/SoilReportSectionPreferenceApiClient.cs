using System.Net.Http.Headers;
using MetaGrow.Shared.Models;
using Microsoft.AspNetCore.Components.Authorization;

namespace MetaGrow.Web.Services;

/// <summary>Template IDs keep personal preferences stable when a template's display name changes.</summary>
public sealed class SoilReportSectionPreferenceApiClient(IHttpClientFactory _clients, AuthenticationStateProvider _authentication, ApiTokenService _tokens)
{
    public async Task<SoilReportSectionPreference> GetAsync(int templateId)
    {
        using var response = await SendAsync(HttpMethod.Get, templateId);
        return await response.Content.ReadFromJsonAsync<SoilReportSectionPreference>()
            ?? throw new InvalidOperationException("No report section preferences were returned.");
    }

    public async Task SaveAsync(int templateId, SoilReportSectionPreference preference)
    {
        using var response = await SendAsync(HttpMethod.Put, templateId, preference);
    }

    public async Task<SoilReportSectionDefaults> GetDefaultsAsync(int templateId)
    {
        using var response = await SendAsync(HttpMethod.Get, templateId, defaults: true);
        return await response.Content.ReadFromJsonAsync<SoilReportSectionDefaults>()
            ?? throw new InvalidOperationException("No template defaults were returned.");
    }

    public async Task SaveDefaultsAsync(int templateId, SoilReportSectionDefaults defaults)
    {
        using var response = await SendAsync(HttpMethod.Put, templateId, defaults, true);
    }

    public async Task ResetAsync(int templateId)
    {
        using var response = await SendAsync(HttpMethod.Delete, templateId);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, int templateId, object? preference = null, bool defaults = false)
    {
        var token = await _tokens.GetAccessTokenAsync((await _authentication.GetAuthenticationStateAsync()).User)
            ?? throw new InvalidOperationException("Your session has expired. Please sign in again.");
        using var request = new HttpRequestMessage(method, $"report-preferences/soil-sections/{templateId}" + (defaults ? "/defaults" : ""));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (preference is not null) request.Content = JsonContent.Create(preference);
        using var client = _clients.CreateClient(AuthApiClient.HttpClientName);
        var response = await client.SendAsync(request);
        if (response.IsSuccessStatusCode) return response;
        var message = response.StatusCode == System.Net.HttpStatusCode.Conflict ? "Template defaults changed. Reload before saving." : null;
        response.Dispose();
        throw new InvalidOperationException(message ?? "Report section preferences could not be loaded or saved. Please try again.");
    }
}
