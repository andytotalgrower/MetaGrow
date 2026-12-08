using System.Text.RegularExpressions;
using MetaGrow.Shared.Models;

namespace MetaGrow.Web.Models;

public sealed record BiologicalDirectionChoice(ProductDirection Direction)
{
    public string Label => $"{Direction.Crop} · {Direction.Timing}";
}

// The report recommends products, while the catalogue lists individual pack sizes.
public sealed record BiologicalProductChoice(string Name, List<BiologicalDirectionChoice> Directions)
{
    public static List<BiologicalProductChoice> FromLibrary(ProductLibraryResults library)
    {
        var comparer = StringComparer.OrdinalIgnoreCase;
        var directions = library.Directions.ToLookup(row => row.Product.Trim(), comparer);
        var names = new HashSet<string>(directions.Select(group => group.Key), comparer);
        var catalogueNames = library.Products.Select(p => p.Name.Trim()).Where(n => n.Length > 0).ToHashSet(comparer);
        foreach (var name in catalogueNames)
        {
            // Retain formulation names. A bare numeric suffix is a pack only if a matching litre SKU exists.
            var family = Regex.Replace(name, @"\s+(?:\d+(?:\.\d+)?\s*)?(?:L|litres?)$", "", RegexOptions.IgnoreCase);
            if (family == name)
            {
                var prefix = Regex.Replace(name, @"\s+\d+$", "");
                if (catalogueNames.Contains(prefix + " L") || catalogueNames.Contains(prefix + " Litres")) family = prefix;
            }
            // The cane direction is published as Evergrow and its catalogue packs are named Evergrow NP.
            // Prefer a formulation-specific direction whenever the agronomist has supplied one.
            if (comparer.Equals(family, "Evergrow NP") && !directions.Contains(family) && directions.Contains("Evergrow"))
                family = "Evergrow";
            names.Add(family);
        }
        return names.Order(comparer).Select(name => new BiologicalProductChoice(name,
            directions[name].OrderBy(d => d.Crop, comparer).ThenBy(d => d.Timing, comparer)
                .Select(d => new BiologicalDirectionChoice(d)).ToList())).ToList();
    }
}
