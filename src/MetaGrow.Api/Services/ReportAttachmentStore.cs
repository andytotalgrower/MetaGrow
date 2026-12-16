using System.IO.Compression;
using MetaGrow.Api.Data;
using MetaGrow.Shared.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace MetaGrow.Api.Services;

/// <summary>Report types supply their own authorised revision list. No file can be fetched by ID alone.</summary>
public sealed class ReportAttachmentStore(ApplicationDbContext _database)
{
    // Stage immutable files in the caller's unit of work so a stale revision leaves no orphan uploads.
    public async Task<List<ReportAttachment>> StageAsync(IReadOnlyList<ReportAttachment> current,
        List<ReportAttachmentEdit> items, IReadOnlyList<IFormFile> uploads, string actorId)
    {
        if (items is null || items.Count > ReportAttachment._maxFiles || items.Any(item => item is null))
            throw new ArgumentException("A report can have up to 20 documents.");
        if (uploads.Sum(file => file.Length) > ReportAttachment._maxBatchBytes)
            throw new ArgumentException("Save up to 25 MB of new files at a time.");
        var result = new List<ReportAttachment>();
        var used = new HashSet<int>();
        foreach (var item in items)
        {
            var title = item.Title?.Trim();
            var description = item.Description?.Trim() ?? "";
            if (string.IsNullOrEmpty(title) || title.Length > 120 || description.Length > 1000)
                throw new ArgumentException("Enter a title up to 120 characters and a description up to 1,000 characters.");
            if (item.UploadIndex is int index)
            {
                if (item.ExistingId.HasValue || index < 0 || index >= uploads.Count || !used.Add(index))
                    throw new ArgumentException("Select the new files again.");
                var upload = uploads[index];
                var name = upload.FileName;
                if (string.IsNullOrWhiteSpace(name) || name.Length > 200 || name.Any(char.IsControl)
                    || name.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|']) >= 0
                    || !ReportAttachment._extensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase))
                    throw new ArgumentException("Choose a PDF, DOCX or XLSX with a valid filename of up to 200 characters.");
                if (upload.Length is <= 0 or > ReportAttachment._maxFileBytes)
                    throw new ArgumentException("Choose a non-empty file up to 20 MB.");
                var bytes = new byte[checked((int)upload.Length)];
                await using var stream = upload.OpenReadStream();
                await stream.ReadExactlyAsync(bytes);
                ValidateFormat(name, bytes);
                var file = new ReportAttachmentFile { Id = Guid.NewGuid(), Content = bytes,
                    UploadedBy = actorId, UploadedUtc = DateTime.UtcNow };
                _database.ReportAttachmentFiles.Add(file);
                result.Add(new(file.Id, name, bytes.Length, title, description, item.Share));
            }
            else
            {
                var saved = current.SingleOrDefault(file => file.Id == item.ExistingId);
                if (saved is null || result.Any(file => file.Id == saved.Id))
                    throw new ArgumentException("One of the selected documents is no longer available.");
                result.Add(saved with { Title = title, Description = description, Share = item.Share });
            }
        }
        if (used.Count != uploads.Count) throw new ArgumentException("The upload list changed. Select the files again.");
        if (result.Sum(item => item.Size) > ReportAttachment._maxTotalBytes)
            throw new ArgumentException("Supporting documents must total 100 MB or less.");
        if (result.SequenceEqual(current)) throw new ArgumentException("No supporting documents have changed.");
        return result;
    }

    // Check the actual file format. Office documents are packages, not arbitrary renamed ZIPs.
    private static void ValidateFormat(string name, byte[] bytes)
    {
        var extension = Path.GetExtension(name).ToLowerInvariant();
        if (extension == ".pdf")
        {
            if (bytes.AsSpan().StartsWith("%PDF-"u8) && bytes.AsSpan().LastIndexOf("%%EOF"u8) > 0) return;
        }
        else
        {
            try
            {
                using var package = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
                var part = extension == ".docx" ? "word/document.xml" : "xl/workbook.xml";
                if (package.GetEntry("[Content_Types].xml") is { Length: > 0 } && package.GetEntry(part) is { Length: > 0 }
                    && !package.Entries.Any(entry => entry.Name.Equals("vbaProject.bin", StringComparison.OrdinalIgnoreCase))) return;
            }
            catch (InvalidDataException) { /* Return the same user-facing error for malformed packages. */ }
        }
        throw new ArgumentException("The file does not match its extension or contains macros. Choose a PDF, DOCX or XLSX.");
    }

    public async Task<IActionResult> DownloadAsync(IReadOnlyList<ReportAttachment> allowed, Guid? fileId, string archiveName)
    {
        if (allowed.Count == 0) return new NotFoundResult();
        if (fileId.HasValue)
        {
            var item = allowed.SingleOrDefault(file => file.Id == fileId);
            if (item is null || await Read(item.Id) is not { } content) return new NotFoundResult();
            return new FileContentResult(content, ReportAttachment.MediaType(item.FileName)) { FileDownloadName = item.FileName };
        }

        // Number entries in displayed order so duplicate original filenames survive extraction.
        var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            var number = 0;
            foreach (var item in allowed)
            {
                if (await Read(item.Id) is not { } bytes) return new NotFoundResult();
                var entry = zip.CreateEntry($"{++number:D2} - {item.FileName}", CompressionLevel.NoCompression);
                await using var stream = entry.Open();
                await stream.WriteAsync(bytes);
            }
        }
        buffer.Position = 0;
        return new FileStreamResult(buffer, "application/zip") { FileDownloadName = archiveName };
    }

    private Task<byte[]?> Read(Guid id) => _database.ReportAttachmentFiles.AsNoTracking()
        .Where(file => file.Id == id).Select(file => file.Content).SingleOrDefaultAsync();
}
