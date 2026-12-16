using MetaGrow.Shared.Models;

namespace MetaGrow.Web.Models;

/// <summary>Temporary popup state. Only new or replacement files need an in-memory upload.</summary>
public sealed class ReportAttachmentDraft
{
    public ReportAttachmentEdit Edit { get; init; } = new();
    public string Name { get; set; } = "";
    public byte[]? Bytes { get; set; }
    public long Size { get; set; }
}
