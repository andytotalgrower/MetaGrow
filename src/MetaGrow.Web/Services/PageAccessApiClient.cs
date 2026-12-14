using System.Net.Http.Headers;
using MetaGrow.Shared.Models;
using Microsoft.AspNetCore.Components.Authorization;

namespace MetaGrow.Web.Services;

/// <summary>Both writes and admin searches use the current circuit's authenticated API connection.</summary>
public sealed class PageAccessApiClient(IHttpClientFactory _clients, AuthenticationStateProvider _authentication,
    ApiTokenService _tokens)
{
    public async Task RecordAsync(PageVisit visit)
    {
        // A slow logging endpoint should not hold a request for the full report generation timeout.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var response = await PostAsync("page-access", visit, timeout.Token);
        response.EnsureSuccessStatusCode();
    }

    // Stop the HTTP request and response parsing as soon as the admin changes filters.
    public async Task<PageAccessResults> SearchAsync(PageAccessSearch search, CancellationToken cancellationToken)
    {
        using var response = await PostAsync("page-access/search", search, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<PageAccessResults>(cancellationToken)
            ?? throw new InvalidOperationException("No activity results returned.");
    }

    private async Task<HttpResponseMessage> PostAsync<T>(string path, T body, CancellationToken cancellationToken)
    {
        var token = await _tokens.GetAccessTokenAsync((await _authentication.GetAuthenticationStateAsync()).User)
            ?? throw new InvalidOperationException("Your session has expired.");
        using var client = _clients.CreateClient(AuthApiClient.HttpClientName);
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request, cancellationToken);
    }
}
