namespace MetaGrow.Api.Models;

/// <summary>The API identity needs read access only to the configured SharePoint library.</summary>
public sealed class ProductLibraryOptions
{
    public string StoragePath { get; set; } = "";
    public string LocalSourcePath { get; set; } = "";
    public string DriveId { get; set; } = "";
    public string FolderId { get; set; } = "";
    public string SharePointFolderUrl { get; set; } = "";
    public string TenantId { get; set; } = "";
    public string ClientId { get; set; } = "";
    public string ClientSecret { get; set; } = "";
    public int BrisbaneHour { get; set; } = 2;
}
