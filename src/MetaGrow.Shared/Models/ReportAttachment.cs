namespace MetaGrow.Shared.Models;

/// <summary>Ordered revision metadata. The original file stays private in the API.</summary>
public sealed record ReportAttachment(Guid Id, string FileName, long Size, string Title, string Description, bool Share)
{
    public const int _maxFileBytes = 20 * 1024 * 1024;
    // Leave space for multipart headers below the standard IIS request limit.
    public const int _maxBatchBytes = 25 * 1024 * 1024;
    public const int _maxTotalBytes = 100 * 1024 * 1024;
    public const int _maxFiles = 20;
    public static readonly string[] _extensions = [".pdf", ".docx", ".xlsx"];

    public static string MediaType(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".pdf" => "application/pdf",
        ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        _ => "application/octet-stream"
    };
}

// Clients may reference a current file or submit a new upload, never attach an arbitrary stored ID.
public sealed class ReportAttachmentEdit
{
    public Guid? ExistingId { get; set; }
    public int? UploadIndex { get; set; }
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public bool Share { get; set; }
}

public sealed record ReportAttachmentChange(Guid RevisionId, long Version, List<ReportAttachmentEdit> Items);

// A survey can have documents while waiting for the lab, before a report revision exists.
public sealed record SurveyReportDocuments(Guid RevisionId, long Version, string Status, List<ReportAttachment> Items);
