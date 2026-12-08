using System.Net.Http.Headers;
using ApiModels.MetaGrow;
using MetaGrow.Shared.Models;
using Microsoft.AspNetCore.Components.Authorization;

namespace MetaGrow.Web.Services;

/// <summary>Keep library access on the signed-in staff member's API token, including links to archived guides.</summary>
public sealed class ProductLibraryApiClient(IHttpClientFactory _clients, AuthenticationStateProvider _auth, ApiTokenService _tokens)
{
    public async Task<ProductLibraryStatus> Status(CancellationToken cancellationToken = default) =>
        await Read<ProductLibraryStatus>("status", cancellationToken);
    public async Task<ProductLibraryResults> Search(string query, CancellationToken cancellationToken = default) =>
        await Read<ProductLibraryResults>("search?q=" + Uri.EscapeDataString(query), cancellationToken);

    private async Task<T> Read<T>(string path, CancellationToken cancellationToken)
    {
        using var response = await Send(HttpMethod.Get, path, cancellationToken: cancellationToken);
        return await response.Content.ReadFromJsonAsync<T>(cancellationToken) ?? throw new InvalidOperationException("No library data was returned.");
    }

    public async Task Queue(ProductLibrarySyncRequest body)
    {
        using var response = await Send(HttpMethod.Post, "sync", body);
    }

    public async Task SaveDirection(SaveProductDirection change)
    {
        using var response = await Send(HttpMethod.Post, "directions", change);
    }

    private async Task<HttpResponseMessage> Send(HttpMethod method, string path, object? body = null, CancellationToken cancellationToken = default)
    {
        var token = await _tokens.GetAccessTokenAsync((await _auth.GetAuthenticationStateAsync()).User)
            ?? throw new InvalidOperationException("Your session has expired. Please sign in again.");
        using var client = _clients.CreateClient(AuthApiClient.HttpClientName);
        using var request = new HttpRequestMessage(method, "product-references/" + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body != null) request.Content = JsonContent.Create(body);
        var response = await client.SendAsync(request, cancellationToken);
        if (response.IsSuccessStatusCode) return response;
        using (response)
        {
            var message = response.StatusCode is System.Net.HttpStatusCode.BadRequest or System.Net.HttpStatusCode.Conflict
                && response.Content.Headers.ContentType?.MediaType == "text/plain"
                ? await response.Content.ReadAsStringAsync() : "The library request could not be completed.";
            throw new InvalidOperationException(message);
        }
    }
}

public static class ProductGuideDownloads
{
    public static void MapProductGuideDownloads(this WebApplication app)
    {
        // Proxy the PDF as a stream so neither an access token nor a temporary Graph URL reaches the browser.
        app.MapGet("/downloads/product-guides/{edition:guid}/{hash}.pdf", async (Guid edition, string hash, HttpContext context,
            ApiTokenService tokens, IHttpClientFactory clients, CancellationToken token) =>
        {
            if (hash.Length != 64 || !hash.All(Uri.IsHexDigit)) { context.Response.StatusCode = 404; return; }
            var access = await tokens.GetAccessTokenAsync(context.User);
            if (string.IsNullOrEmpty(access)) { context.Response.StatusCode = 401; return; }
            using var client = clients.CreateClient(AuthApiClient.HttpClientName);
            using var request = new HttpRequestMessage(HttpMethod.Get, $"product-references/editions/{edition:N}/guides/{hash}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            context.Response.StatusCode = (int)response.StatusCode;
            if (!response.IsSuccessStatusCode) return;
            context.Response.Headers.CacheControl = "private, no-store";
            context.Response.ContentType = "application/pdf";
            context.Response.ContentLength = response.Content.Headers.ContentLength;
            await response.Content.CopyToAsync(context.Response.Body, token);
        }).RequireAuthorization(policy => policy.RequireRole(MetaGrowRoles.Admin, MetaGrowRoles.AgricultureManager, MetaGrowRoles.Agronomist));
    }
}
