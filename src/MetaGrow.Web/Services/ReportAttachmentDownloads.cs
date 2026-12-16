using System.Net.Http.Headers;
using ApiModels.MetaGrow;

namespace MetaGrow.Web.Services;

/// <summary>Stream files through the web host without passing large downloads through the Blazor circuit.</summary>
public static class ReportAttachmentDownloads
{
    public static void MapReportAttachmentDownloads(this WebApplication app)
    {
        app.MapGet("/downloads/soil/{surveyId:int}/{revision:guid}/{fileId:guid?}", async (int surveyId, Guid revision,
            Guid? fileId, HttpContext context, ApiTokenService tokens, IHttpClientFactory clients) =>
        {
            var access = await tokens.GetAccessTokenAsync(context.User);
            if (string.IsNullOrEmpty(access)) { context.Response.StatusCode = 401; return; }
            using var request = new HttpRequestMessage(HttpMethod.Get, $"soil-reports/{surveyId}/revisions/{revision}/attachments/{fileId}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
            await StreamAsync(context, clients, request);
        }).RequireAuthorization();

        // Keep the share secret out of paths, referrers and query strings, even for PDF viewing.
        app.MapPost("/downloads/shared/{shareId:guid}/{fileId:guid?}", async (Guid shareId, Guid? fileId,
            MetaGrowReportShareResolveRequest body, HttpContext context, IHttpClientFactory clients) =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"report-shares/{shareId}/attachments/{fileId}")
                { Content = JsonContent.Create(body) };
            await StreamAsync(context, clients, request);
        }).AllowAnonymous();
    }

    private static async Task StreamAsync(HttpContext context, IHttpClientFactory clients, HttpRequestMessage request)
    {
        using var client = clients.CreateClient(AuthApiClient.HttpClientName);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, context.RequestAborted);
        context.Response.StatusCode = (int)response.StatusCode;
        if (!response.IsSuccessStatusCode) return;
        context.Response.Headers.CacheControl = "private, no-store";
        context.Response.Headers.XContentTypeOptions = "nosniff";
        context.Response.Headers.ContentDisposition = response.Content.Headers.ContentDisposition?.ToString();
        context.Response.ContentType = response.Content.Headers.ContentType?.MediaType ?? "application/octet-stream";
        await response.Content.CopyToAsync(context.Response.Body, context.RequestAborted);
    }
}
