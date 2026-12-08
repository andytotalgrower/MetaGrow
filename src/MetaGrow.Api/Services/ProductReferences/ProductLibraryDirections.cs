using MetaGrow.Shared.Models;

namespace MetaGrow.Api.Services.ProductReferences;

// Use separate fields so punctuation in crop, timing or product names cannot cause a key collision.
internal sealed record DirectionKey(string Product, string Crop, string Timing)
{
    internal static DirectionKey From(ProductDirection row) =>
        new(row.Product.Trim().ToUpperInvariant(), row.Crop.Trim().ToUpperInvariant(), row.Timing.Trim().ToUpperInvariant());
}

internal static class ProductLibraryDirections
{
    internal static void Save(ProductLibraryStore store, SaveProductDirection request, DateTimeOffset now)
    {
        var input = request.Direction;
        if (input is null || new[] { input.Product, input.Crop, input.Timing, input.Instruction, input.Source }.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("Enter the product, crop, timing, instruction and source.");
        var direction = new ProductDirection(input.Product.Trim(), input.Crop.Trim(), input.Timing.Trim(), input.Instruction.Trim(), input.Source.Trim());
        var key = DirectionKey.From(direction);

        // Hold the same lease as the nightly job through both immutable-manifest creation and atomic publication.
        using var lease = store.Lock();
        var state = store.State();
        if (state.Edition != request.ExpectedEdition)
            throw new InvalidOperationException("The library changed. Close the editor, refresh and review the current directions before saving.");
        var previous = store.Edition(state.Edition);
        if (state.Edition != null && previous == null)
            throw new InvalidOperationException("The current library edition is missing. Restore it from backup.");
        List<ProductDirection> rows = [.. previous?.Directions ?? []];
        var originalIndex = request.Original is null ? -1 : rows.IndexOf(request.Original);
        if (request.Original != null && originalIndex < 0)
            throw new InvalidOperationException("This direction has changed. Refresh the library and reopen it.");
        if (rows.Where((_, i) => i != originalIndex).Any(row => DirectionKey.From(row) == key))
            throw new ArgumentException("A direction already exists for this product, crop and timing. Use its edit pencil to update it.");
        if (direction == request.Original) return;
        if (originalIndex >= 0)
        {
            state.ManagedDirectionKeys.Add(DirectionKey.From(rows[originalIndex]));
            rows[originalIndex] = direction;
        }
        else rows.Add(direction);
        state.ManagedDirectionKeys.Add(key);
        // An editorial save can proceed during a source outage and must preserve its last-good time and removal approvals.
        state.GuideInventoryEdition ??= state.Edition;
        var edition = store.PublishCandidate(previous?.Origin ?? "", previous?.Guides ?? [], previous?.Products ?? [], rows, previous, now);
        state.Edition = edition.Id;
        store.Save(state);
    }

    internal static List<ProductDirection> Merge(List<ProductDirection> packaged, ProductLibraryEdition? previous, HashSet<DirectionKey> managed)
    {
        if (managed.Count == 0 || previous is null) return packaged;
        // Preserve the published order and all admin-owned rows. Other directions still receive packaged updates.
        var incoming = packaged.Where(row => !managed.Contains(DirectionKey.From(row))).ToDictionary(DirectionKey.From);
        var merged = new List<ProductDirection>();
        foreach (var row in previous.Directions)
        {
            var key = DirectionKey.From(row);
            if (managed.Contains(key)) merged.Add(row);
            else if (incoming.Remove(key, out var updated)) merged.Add(updated);
        }
        merged.AddRange(packaged.Where(row => incoming.ContainsKey(DirectionKey.From(row))));
        return merged;
    }
}
