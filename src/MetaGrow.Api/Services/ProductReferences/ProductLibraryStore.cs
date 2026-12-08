using System.Security.Cryptography;
using System.Text.Json;
using MetaGrow.Shared.Models;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace MetaGrow.Api.Services.ProductReferences;

internal sealed record LibraryNotice(bool Recovered, DateTimeOffset When, DateTimeOffset? LastGood, string Message);
internal sealed class LibraryState
{
    public string? Edition { get; set; }
    // Values live in the immutable edition. Retain ownership of renamed keys so a sync cannot resurrect an old rule.
    public HashSet<DirectionKey> ManagedDirectionKeys { get; set; } = [];
    public string? GuideInventoryEdition { get; set; }
    public DateTimeOffset? LastGood { get; set; }
    public DateTimeOffset? LastAttempt { get; set; }
    public DateTimeOffset NextAttempt { get; set; }
    public ProductLibrarySyncProgress? Progress { get; set; }
    public int Failures { get; set; }
    public string? Problem { get; set; }
    public string? PendingInventory { get; set; }
    public List<string> MissingGuides { get; set; } = [];
    public string? AcceptedInventory { get; set; }
    public ProductLibraryReconnect? Connection { get; set; }
    public List<LibraryNotice> Notices { get; set; } = [];
}

/// <summary>Immutable source PDFs, page text and editions. One atomic state replacement publishes an entire scan.</summary>
public sealed class ProductLibraryStore(string _root)
{
    internal string Root => Path.GetFullPath(_root);
    private string StateFile => Path.Combine(Root, "state.json");
    private string EditionFile(string id) => Path.Combine(Root, "editions", Guid.ParseExact(id, "N").ToString("N") + ".json");
    internal string PdfFile(string hash) => Path.Combine(Root, "objects", hash + ".pdf");
    private string PagesFile(string hash) => Path.ChangeExtension(PdfFile(hash), ".json");
    private static T Read<T>(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        return JsonSerializer.Deserialize<T>(stream) ?? throw new InvalidDataException("Empty library metadata.");
    }
    internal LibraryState State() => File.Exists(StateFile) ? Read<LibraryState>(StateFile) : new();
    internal ProductLibraryEdition? Edition(string? id)
    {
        if (id is null) return null;
        try { return Read<ProductLibraryEdition>(EditionFile(id)); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }
    internal void Save(LibraryState state) => Write(StateFile, state);

    internal FileStream Lock()
    {
        Directory.CreateDirectory(Root);
        // FileShare.None serialises nightly jobs, manual runs and alert dispatch across API processes using this store.
        return new(Path.Combine(Root, "sync.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    private static void Write<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(output, value);
                output.Flush(true);
            }
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }

    internal async Task<ProductGuide> Import(IProductGuideSource source, GuideFile file, ProductGuide? cached, CancellationToken token)
    {
        if (file.Size <= 0) throw new InvalidDataException("A guide is empty: " + file.Name);
        if (source is GraphGuideSource && cached?.SourceTag == file.Tag &&
            new FileInfo(PdfFile(cached.Hash)) is { Exists: true } copy && copy.Length == file.Size && File.Exists(PagesFile(cached.Hash)))
            return cached with { Name = file.Name, Folder = file.Folder };

        var objects = Directory.CreateDirectory(Path.Combine(Root, "objects")).FullName;
        var temp = Path.Combine(objects, Guid.NewGuid().ToString("N") + ".part");
        try
        {
            string hash;
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                await source.Download(file, output, token);
                if (output.Length != file.Size) throw new InvalidDataException("Incomplete guide: " + file.Name);
                output.Position = 0;
                hash = Convert.ToHexString(await SHA256.HashDataAsync(output, token)).ToLowerInvariant();
                output.Flush(true);
            }
            var pagesPath = PagesFile(hash);
            if (!File.Exists(pagesPath))
            {
                using var pdf = PdfDocument.Open(temp);
                var pages = new List<string>();
                foreach (var page in pdf.GetPages())
                {
                    token.ThrowIfCancellationRequested();
                    pages.Add(ContentOrderTextExtractor.GetText(page));
                }
                if (pages.Count == 0) throw new InvalidDataException("Guide has no pages: " + file.Name);
                Write(pagesPath, pages);
            }
            var archive = new FileInfo(PdfFile(hash));
            if (!archive.Exists || archive.Length != file.Size) File.Move(temp, archive.FullName, overwrite: true);
            var text = Read<List<string>>(pagesPath);
            return new(file.Id, file.Name, file.Folder, hash, text.Count, text.Any(p => !string.IsNullOrWhiteSpace(p)), file.Tag);
        }
        finally { File.Delete(temp); }
    }

    internal ProductLibraryEdition PublishCandidate(string origin, List<ProductGuide> guides, List<ReferenceProduct> products,
        List<ProductDirection> directions, ProductLibraryEdition? previous, DateTimeOffset now)
    {
        if (previous?.Origin == origin && guides.SequenceEqual(previous.Guides) && products.SequenceEqual(previous.Products)
            && directions.SequenceEqual(previous.Directions)) return previous;
        var edition = new ProductLibraryEdition(Guid.NewGuid().ToString("N"), now, origin, guides, products, directions);
        Write(EditionFile(edition.Id), edition);
        return edition;
    }

    internal ProductLibraryResults Search(string? query, string? editionId)
    {
        var edition = Edition(editionId ?? State().Edition);
        if (edition is null) return new(null, [], [], []);
        var terms = (query ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        bool Matches(string text) => terms.All(t => text.Contains(t, StringComparison.OrdinalIgnoreCase));
        var hits = new List<ProductGuideHit>();
        foreach (var guide in edition.Guides)
        {
            var location = guide.Folder + "/" + guide.Name;
            if (terms.Length == 0) hits.Add(new(guide, 1, ""));
            else
            {
                var pages = Read<List<string>>(PagesFile(guide.Hash));
                for (var i = 0; i < pages.Count; i++)
                {
                    var text = pages[i];
                    if (!Matches(location + " " + text)) continue;
                    var hit = terms.Select(t => text.IndexOf(t, StringComparison.OrdinalIgnoreCase)).Where(n => n >= 0).DefaultIfEmpty(0).Min();
                    var start = Math.Max(0, hit - 65);
                    hits.Add(new(guide, i + 1, text.Substring(start, Math.Min(300, text.Length - start))));
                }
            }
        }
        return new(edition.Id, hits, edition.Directions.Where(d => Matches($"{d.Product} {d.Crop} {d.Timing} {d.Instruction}")).ToList(),
            edition.Products.Where(p => Matches($"{p.Code} {p.Name}")).ToList());
    }
}
