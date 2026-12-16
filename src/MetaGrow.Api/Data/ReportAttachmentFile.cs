namespace MetaGrow.Api.Data;

/// <summary>Immutable bytes shared by revisions. Access is granted by a report's saved attachment list.</summary>
public sealed class ReportAttachmentFile
{
    public Guid Id { get; set; }
    public required byte[] Content { get; set; }
    public required string UploadedBy { get; set; }
    public DateTime UploadedUtc { get; set; }
}
