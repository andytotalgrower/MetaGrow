using System.Security.Cryptography;
using System.Text.Json;
using MetaGrow.Shared.Models;

namespace MetaGrow.Api.Services.ProductReferences;

internal static class ProductLibrarySync
{
    internal static List<ProductDirection> Directions(string path)
    {
        using var stream = OpenDirections(path);
        var rules = JsonSerializer.Deserialize<List<ProductDirection>>(stream);
        if (rules is null || rules.Count == 0 || rules.Any(r => string.IsNullOrWhiteSpace(r.Product) ||
            string.IsNullOrWhiteSpace(r.Crop) || string.IsNullOrWhiteSpace(r.Timing) || string.IsNullOrWhiteSpace(r.Instruction) ||
            string.IsNullOrWhiteSpace(r.Source)) || rules.GroupBy(DirectionKey.From).Any(g => g.Count() > 1))
            throw new InvalidDataException("Product directions are incomplete or conflict for the same crop and timing.");
        return rules;
    }

    private static Stream OpenDirections(string path)
    {
        // Keep supporting a deployed directions file. Only its absence selects the built-in copy,
        // so malformed or inaccessible local directions still produce a failed sync for review.
        try { return File.OpenRead(path); }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return typeof(ProductLibrarySync).Assembly.GetManifestResourceStream("MetaGrow.ProductReferences.agronomist-directions.json")
                ?? throw new InvalidDataException("The API package is missing its starter agronomist directions.");
        }
    }

    internal static async Task Publish(ProductLibraryStore store, LibraryState state, IProductGuideSource source, string origin,
        List<ReferenceProduct> products, List<ProductDirection> directions, DateTimeOffset now, CancellationToken token,
        Action<ProductLibrarySyncProgress>? reportProgress = null)
    {
        var previous = store.Edition(state.Edition);
        if (state.Edition != null && previous is null) throw new InvalidDataException("The published library manifest is missing. Restore it from backup.");
        if (source is LocalGuideSource)
        {
            // Guard against silently indexing our own archive when the operator selects a parent folder.
            var relative = Path.GetRelativePath(origin, store.Root);
            if (!Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new InvalidDataException("The library storage must be outside the synced source folder.");
        }
        reportProgress?.Invoke(new("Finding crop guides in the source folder…"));
        var inventory = (await source.List(token)).OrderBy(f => f.Id, StringComparer.Ordinal).ToList();
        if (inventory.Count == 0) throw new InvalidDataException("No PDF guides were found in the source folder.");
        var old = previous?.Guides.ToDictionary(f => f.SourceId) ?? [];
        var guides = new List<ProductGuide>();
        const string indexMessage = "Checking and indexing crop guides…";
        reportProgress?.Invoke(new(indexMessage, 0, inventory.Count));
        foreach (var file in inventory)
        {
            old.TryGetValue(file.Id, out var cached);
            guides.Add(await store.Import(source, file, previous?.Origin == origin ? cached : null, token));
            reportProgress?.Invoke(new(indexMessage, guides.Count, inventory.Count));
        }
        // A file move or edit mid-scan must never publish a mixture of two inventories.
        reportProgress?.Invoke(new("Checking the source folder for changes…", guides.Count, inventory.Count));
        if (!inventory.SequenceEqual((await source.List(token)).OrderBy(f => f.Id, StringComparer.Ordinal)))
            throw new InvalidDataException("The source folder changed during synchronisation.");
        var hashes = guides.Select(g => g.Hash).ToHashSet();
        var ids = guides.Select(g => g.SourceId).ToHashSet();
        var missing = old.Values.Where(g => !hashes.Contains(g.Hash) && (previous!.Origin != origin || !ids.Contains(g.SourceId))).ToList();
        // Match both IDs and hashes so moving the same guides into a replacement library does not count as mass removal.
        if (missing.Count > 0 && missing.Count * 2 >= old.Count)
        {
            var fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { Edition = state.GuideInventoryEdition ?? state.Edition, origin, guides })));
            if (state.AcceptedInventory != fingerprint)
            {
                state.PendingInventory = fingerprint;
                state.MissingGuides = missing.Select(g => $"{g.Folder}/{g.Name}").Order().ToList();
                throw new InvalidDataException($"The source no longer contains {missing.Count} of {old.Count} previous guides. Review the inventory.");
            }
        }
        reportProgress?.Invoke(new("Publishing the reference library…", guides.Count, inventory.Count));
        var effectiveDirections = ProductLibraryDirections.Merge(directions, previous, state.ManagedDirectionKeys);
        var edition = store.PublishCandidate(origin, guides, products.OrderBy(p => p.Id, StringComparer.Ordinal).ToList(), effectiveDirections, previous, now);
        state.GuideInventoryEdition = edition.Id;
        state.Edition = edition.Id;
        state.LastGood = now;
        state.AcceptedInventory = null;
        state.PendingInventory = null;
        state.MissingGuides.Clear();
    }
}
