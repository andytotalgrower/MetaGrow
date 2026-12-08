using System.Net.Http.Headers;
using System.Text.Json;
using Azure.Core;
using Azure.Identity;
using Metagen.Shared.Services;
using MetaGrow.Shared.Models;

namespace MetaGrow.Api.Services.ProductReferences;

internal sealed record GuideFile(string Id, string Name, string Folder, long Size, string Tag);

internal interface IProductGuideSource
{
    Task<List<GuideFile>> List(CancellationToken token);
    Task Download(GuideFile file, Stream destination, CancellationToken token);
}

/// <summary>A synced folder can bootstrap a workstation or serve an explicitly configured service host.</summary>
internal sealed class LocalGuideSource(string _root) : IProductGuideSource
{
    public Task<List<GuideFile>> List(CancellationToken token)
    {
        // OneDrive Files On-Demand entries themselves can be reparse points. Skip symbolic links only.
        var files = new List<GuideFile>();
        var folders = new Stack<DirectoryInfo>();
        folders.Push(new(_root));
        while (folders.TryPop(out var folder))
        foreach (var entry in folder.EnumerateFileSystemInfos())
        {
            token.ThrowIfCancellationRequested();
            if (entry.LinkTarget is not null) continue;
            if (entry is DirectoryInfo child) { folders.Push(child); continue; }
            if (entry is not FileInfo file || !file.Extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase)) continue;
            var id = Path.GetRelativePath(_root, file.FullName).Replace('\\', '/');
            files.Add(new(id, file.Name, Path.GetDirectoryName(id)?.Replace('\\', '/') ?? "", file.Length, file.LastWriteTimeUtc.Ticks.ToString()));
        }
        return Task.FromResult(files);
    }

    public async Task Download(GuideFile file, Stream destination, CancellationToken token)
    {
        using var input = File.OpenRead(Path.Combine(_root, file.Id));
        await input.CopyToAsync(destination, token);
    }
}

/// <summary>Address by drive and folder ID so ordinary renames and moves within the library need no reconfiguration.</summary>
internal sealed class GraphGuideSource(HttpClient _http, TokenCredential _credential, ProductLibraryReconnect _source) : IProductGuideSource
{
    // Resolve the Sales library's browser link only at connection time. Persist the resulting stable IDs before nightly scans.
    internal static async Task<ProductLibraryReconnect> Resolve(HttpClient http, TokenCredential credential, string folderUrl, CancellationToken token)
    {
        var link = new Uri(folderUrl);
        if (link.Scheme != "https" || link.Host != "metagenaus.sharepoint.com")
            throw new InvalidDataException("Choose a folder in the Metagen SharePoint tenant.");
        // OneDrive's browser view carries the path in id, while direct links have no query string.
        var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(link.Query);
        var path = query.TryGetValue("id", out var itemPath) && itemPath.Count == 1 && !string.IsNullOrWhiteSpace(itemPath[0])
            ? itemPath[0]! : Uri.UnescapeDataString(link.AbsolutePath);
        var parts = path.Trim('/').Split('/');
        if (parts.Length < 4 || parts[0] != "sites" || parts.Any(p => p is "" or "." or ".."))
            throw new InvalidDataException("Choose the crop guide folder in a SharePoint site library.");
        var access = await credential.GetTokenAsync(new TokenRequestContext(["https://graph.microsoft.com/.default"]), token);
        async Task<JsonElement> Read(string route)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://graph.microsoft.com/v1.0/" + route);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access.Token);
            using var response = await http.SendAsync(request, token);
            response.EnsureSuccessStatusCode();
            using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(token), cancellationToken: token);
            return doc.RootElement.Clone();
        }
        var site = await Read($"sites/{link.Host}:/{parts[0]}/{Uri.EscapeDataString(parts[1])}?$select=id");
        // The supplied Sales link uses the default library. A replacement link can identify another drive on the site.
        var siteRoute = "sites/" + Uri.EscapeDataString(site.GetProperty("id").GetString()!);
        var driveRoute = siteRoute + "/drive";
        if (!parts[2].Equals("Shared Documents", StringComparison.OrdinalIgnoreCase))
        {
            var libraryPath = "/" + string.Join('/', parts.Take(3));
            string? driveId = null;
            string? route = siteRoute + "/drives?$select=id,webUrl";
            while (route != null && driveId == null)
            {
                var drives = await Read(route);
                foreach (var drive in drives.GetProperty("value").EnumerateArray())
                {
                    var web = new Uri(drive.GetProperty("webUrl").GetString()!);
                    if (web.Host == link.Host && Uri.UnescapeDataString(web.AbsolutePath).TrimEnd('/').Equals(libraryPath, StringComparison.OrdinalIgnoreCase))
                        driveId = drive.GetProperty("id").GetString();
                }
                route = null;
                if (driveId == null && drives.TryGetProperty("@odata.nextLink", out var continuation))
                {
                    const string prefix = "https://graph.microsoft.com/v1.0/";
                    var next = continuation.GetString()!;
                    if (!next.StartsWith(prefix, StringComparison.Ordinal)) throw new InvalidDataException("Unexpected drive inventory continuation.");
                    route = next[prefix.Length..];
                }
            }
            driveRoute = "drives/" + Uri.EscapeDataString(driveId ?? throw new InvalidDataException("The SharePoint library was not found."));
        }
        var item = await Read(driveRoute + "/root:/" +
            string.Join('/', parts.Skip(3).Select(Uri.EscapeDataString)) + "?$select=id,folder,parentReference");
        if (!item.TryGetProperty("folder", out _)) throw new InvalidDataException("The configured source must be a folder.");
        return new(item.GetProperty("parentReference").GetProperty("driveId").GetString()!, item.GetProperty("id").GetString()!);
    }
    private string DrivePath => "/v1.0/drives/" + Uri.EscapeDataString(_source.DriveId) + "/items/";
    private string Item(string id) => "https://graph.microsoft.com" + DrivePath + Uri.EscapeDataString(id);

    // Reuse the mail identity for Graph reads and retain managed identity for hosts without an app secret.
    internal static TokenCredential Credential(GraphMailOptions options) =>
        string.IsNullOrWhiteSpace(options.SecretValue)
            ? new ManagedIdentityCredential(ManagedIdentityId.SystemAssigned)
            : new ClientSecretCredential(options.DirectoryTenantId, options.ApplicationClientId, options.SecretValue);

    private async Task<HttpResponseMessage> Get(string url, CancellationToken token)
    {
        // Guard every continuation before attaching the Microsoft Graph bearer token.
        var uri = new Uri(url);
        if (uri.Scheme != "https" || uri.Host != "graph.microsoft.com" || !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
            !uri.AbsolutePath.StartsWith(DrivePath, StringComparison.Ordinal))
            throw new InvalidDataException("Unexpected Microsoft Graph continuation.");
        var access = await _credential.GetTokenAsync(new TokenRequestContext(["https://graph.microsoft.com/.default"]), token);
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access.Token);
        return await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
    }

    public async Task<List<GuideFile>> List(CancellationToken token)
    {
        var result = new List<GuideFile>();
        var folders = new Queue<(string Id, string Path)>();
        folders.Enqueue((_source.FolderId, ""));
        var visited = new HashSet<string>();
        while (folders.TryDequeue(out var folder))
        {
            if (!visited.Add(folder.Id)) throw new InvalidDataException("Repeated folder in guide inventory.");
            string? url = Item(folder.Id) + "/children?$select=id,name,size,cTag,eTag,file,folder,remoteItem&$top=200";
            do
            {
                using var response = await Get(url, token);
                response.EnsureSuccessStatusCode();
                using var page = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(token), cancellationToken: token);
                foreach (var item in page.RootElement.GetProperty("value").EnumerateArray())
                {
                    if (item.TryGetProperty("remoteItem", out _)) continue;
                    var id = item.GetProperty("id").GetString()!;
                    var name = item.GetProperty("name").GetString()!;
                    if (item.TryGetProperty("folder", out _)) folders.Enqueue((id, (folder.Path + "/" + name).TrimStart('/')));
                    else if (item.TryGetProperty("file", out _) && name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
                        result.Add(new(id, name, folder.Path, item.GetProperty("size").GetInt64(),
                            (item.TryGetProperty("cTag", out var tag) ? tag : item.GetProperty("eTag")).GetString()!));
                }
                url = page.RootElement.TryGetProperty("@odata.nextLink", out var next) ? next.GetString() : null;
            } while (url is not null);
        }
        return result;
    }

    public async Task Download(GuideFile file, Stream destination, CancellationToken token)
    {
        using var response = await Get(Item(file.Id) + "/content", token);
        // Graph normally redirects to a short-lived download URL. Send it no application credentials.
        if ((int)response.StatusCode == 302 && response.Headers.Location is { IsAbsoluteUri: true, Scheme: "https" } location)
        {
            using var download = await _http.GetAsync(location, HttpCompletionOption.ResponseHeadersRead, token);
            download.EnsureSuccessStatusCode();
            await download.Content.CopyToAsync(destination, token);
            return;
        }
        response.EnsureSuccessStatusCode();
        await response.Content.CopyToAsync(destination, token);
    }
}
