namespace MetaGrow.Shared.Models;

// Public library identifiers refer to immutable editions and document content, never to local file paths or Graph tokens.
public sealed record ProductGuide(string SourceId, string Name, string Folder, string Hash, int PageCount, bool HasText, string SourceTag);
public sealed record ReferenceProduct(string Id, string Code, string Name);
public sealed record ProductDirection(string Product, string Crop, string Timing, string Instruction, string Source);
// A null original adds a direction. Edits carry the row and edition that the admin opened.
public sealed record SaveProductDirection(string? ExpectedEdition, ProductDirection? Original, ProductDirection Direction);
public sealed record ProductGuideHit(ProductGuide Guide, int Page, string Excerpt);
public sealed record ProductLibraryEdition(string Id, DateTimeOffset PublishedUtc, string Origin, List<ProductGuide> Guides,
    List<ReferenceProduct> Products, List<ProductDirection> Directions);
public sealed record ProductLibraryStatus(string? Edition, int Guides, int Products, DateTimeOffset? LastGoodUtc,
    DateTimeOffset? LastAttemptUtc, string? Problem, bool AlertPending, string Source, string? PendingInventory, List<string> MissingGuides,
    ProductLibrarySyncProgress? Progress = null);
// An active scan reports real stages and inventory counts. The previous edition stays readable until publication.
public sealed record ProductLibrarySyncProgress(string Message, int Processed = 0, int Total = 0, bool IsQueued = false)
{
    public static ProductLibrarySyncProgress Queued => new("Waiting for the sync worker. It checks for requests every minute.", IsQueued: true);
}
public sealed record ProductLibraryResults(string? Edition, List<ProductGuideHit> Matches, List<ProductDirection> Directions,
    List<ReferenceProduct> Products);
public sealed record ProductLibraryReconnect(string DriveId, string FolderId);
// An administrator may acknowledge only the exact inventory previously displayed for review.
public sealed record ProductLibrarySyncRequest(string? AcceptedInventory = null, string? FolderUrl = null);
