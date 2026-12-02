using System.Globalization;
using ApiModels.MetaGrow;
using MetaGrow.Shared.Models;
using MetaGrow.Shared.Services;
using MetaGrow.Web.Models;

namespace MetaGrow.Web.Services;

/// <summary>A cancellable grid draft that saves through the existing audited soil-report edit API.</summary>
public sealed class SoilReportRecommendationSession
{
    private readonly SoilReportDocument _document;
    private readonly long _version;
    private readonly Dictionary<string, SoilReportProduct> _catalog;
    public SoilReportBlock[] Blocks { get; }
    public List<SoilRecommendationGridRow> Rows { get; } = [];
    public IEnumerable<SoilRecommendationGridRow> Products => Rows.Where(row => !row.IsContribution);
    public int ChangeCount => Products.Sum(row => row.Cells.Values.Count(cell => cell.Changed));
    public bool HasChanges => ChangeCount > 0;

    public SoilReportRecommendationSession(SoilReportDocument document, long version, IEnumerable<SoilReportProduct> products)
    {
        if (document.Status is not ("Editing" or "Ready for QA") || !document.Options.IncludeSoil)
            throw new InvalidOperationException("Return the soil report to editing before changing recommendations.");
        _document = document; _version = version;
        _catalog = products.GroupBy(product => product.ProductName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        Blocks = document.ReportedBlocks.ToArray();
        foreach (var product in Blocks.SelectMany(block => block.Recommendations)
            .Where(item => item.Rate > 0 || item.Overridden).OrderBy(item => item.Order)
            .Select(item => item.Product).Distinct(StringComparer.OrdinalIgnoreCase))
            Rows.Add(CreateRow(product));
        // Contributions stay visible during editing, including zero values, so rows never jump as rates change.
        Rows.Add(new() { Product = "Calcium", IsContribution = true });
        Rows.Add(new() { Product = "Magnesium", IsContribution = true });
    }

    private SoilRecommendationGridRow CreateRow(string product)
    {
        var row = new SoilRecommendationGridRow { Product = product };
        foreach (var block in Blocks)
        {
            var item = block.Recommendations.FirstOrDefault(item => item.Product.Equals(product, StringComparison.OrdinalIgnoreCase));
            row.Cells.Add(block.LabSoilId, new() { LabSoilId = block.LabSoilId, Product = product,
                Rate = item?.Rate ?? 0, OriginalRate = item?.Rate ?? 0, CalculatedRate = item?.CalculatedRate ?? 0,
                OriginallyOverridden = item?.Overridden == true });
        }
        return row;
    }

    public SoilRecommendationGridRow AddProduct(string product)
    {
        if (!_catalog.TryGetValue(product, out var catalogueProduct)) throw new ArgumentException("Choose an existing recommendation product.");
        var existing = Products.FirstOrDefault(row => row.Product.Equals(catalogueProduct.ProductName, StringComparison.OrdinalIgnoreCase));
        if (existing is not null) return existing;
        var added = CreateRow(catalogueProduct.ProductName);
        Rows.Insert(Rows.Count - 2, added);
        return added;
    }

    public void SetRate(SoilRecommendationGridCell cell, double? rate)
    {
        var value = rate ?? 0;
        ValidateRate(value);
        cell.Rate = value;
        cell.RestoreCalculated = false;
    }

    public void Undo(SoilRecommendationGridCell cell) { cell.Rate = cell.OriginalRate; cell.RestoreCalculated = false; cell.Reason = ""; }
    public void Restore(SoilRecommendationGridCell cell) { cell.Rate = cell.CalculatedRate; cell.RestoreCalculated = true; cell.Reason = ""; }

    public void RemoveProduct(SoilRecommendationGridRow row)
    {
        if (row.IsContribution) return;
        // Unsaved additions can disappear; existing products remain as zero drafts until saved with a reason.
        if (!Blocks.Any(block => block.Recommendations.Any(item => item.Product.Equals(row.Product, StringComparison.OrdinalIgnoreCase))))
            Rows.Remove(row);
        else foreach (var cell in row.Cells.Values)
        {
            SetRate(cell, 0);
            // A rate-increase explanation must not silently become the reason for removing that product.
            cell.Reason = "";
        }
    }

    public void Fill(string product, IEnumerable<int> blockIds, double? rate)
    {
        ValidateRate(rate ?? 0);
        var row = Products.Single(item => item.Product == product);
        var cells = blockIds.Select(id => row.Cells.TryGetValue(id, out var cell) ? cell
            : throw new ArgumentException("Choose blocks from this report.")).ToArray();
        foreach (var cell in cells) SetRate(cell, rate);
    }

    public void Paste(int rowIndex, int columnIndex, string text)
    {
        // Validate the complete rectangular range before applying anything: a bad cell must not leave a partial paste.
        var rows = Products.ToArray();
        var values = text.TrimEnd('\r', '\n').Split('\n').Select(line => line.TrimEnd('\r').Split('\t')).ToArray();
        if (values.Length == 0 || rowIndex < 0 || columnIndex < 0 || rowIndex + values.Length > rows.Length
            || columnIndex + values[0].Length > Blocks.Length || values.Any(row => row.Length != values[0].Length))
            throw new ArgumentException("The pasted range does not fit. Add product rows first, or paste a smaller rectangular range.");
        var parsed = values.Select(row => row.Select(value =>
        {
            var number = string.IsNullOrWhiteSpace(value) ? 0 : double.TryParse(value.Trim(), NumberStyles.Number,
                CultureInfo.InvariantCulture, out var amount) ? amount : throw new ArgumentException("Paste rates only, without product names or block headings.");
            ValidateRate(number); return number;
        }).ToArray()).ToArray();
        for (var row = 0; row < parsed.Length; row++)
            for (var column = 0; column < parsed[row].Length; column++)
                SetRate(rows[rowIndex + row].Cells[Blocks[columnIndex + column].LabSoilId], parsed[row][column]);
    }

    public double Contribution(int blockId, string element)
    {
        double Rate(string product) => Products.FirstOrDefault(row => row.Product.Equals(product, StringComparison.OrdinalIgnoreCase))?.Cells[blockId].Rate ?? 0;
        return SoilReportPrintLayout.Contribution(Rate("Lime"), Rate("Dolomite"), element);
    }

    public SoilReportEdit BuildEdit(string batchReason)
    {
        if (!HasChanges) throw new ArgumentException("Change a recommendation before saving.");
        if (string.IsNullOrWhiteSpace(batchReason) || batchReason.Trim().Length > 1000)
            throw new ArgumentException("Enter an audit reason of 1–1000 characters for these changes.");
        var edit = CreateEdit(_document, _version);
        edit.Reason = batchReason.Trim();
        foreach (var cell in Products.SelectMany(row => row.Cells.Values).Where(cell => cell.Changed))
        {
            ValidateRate(cell.Rate);
            edit.Overrides.RemoveAll(item => item.LabSoilId == cell.LabSoilId && item.Product.Equals(cell.Product, StringComparison.OrdinalIgnoreCase));
            if (cell.RestoreCalculated) continue;
            // The batch review note is audit-only. Client-facing adjustment text must never copy it.
            var reason = string.IsNullOrWhiteSpace(cell.Reason) ? "Adjusted during agronomist review." : cell.Reason.Trim();
            if (reason.Length > 1000) throw new ArgumentException("Individual adjustment reasons must be at most 1000 characters.");
            edit.Overrides.Add(new() { LabSoilId = cell.LabSoilId, Product = cell.Product, Rate = cell.Rate, Reason = reason });
        }
        return edit;
    }

    // Both review entry points preserve actions, exclusions, options and existing overrides, including hidden blocks.
    public static SoilReportEdit CreateEdit(SoilReportDocument document, long version) => SoilReportDraftFactory.Create(document, version);

    private static void ValidateRate(double rate)
    {
        if (!double.IsFinite(rate) || rate < 0 || rate > 100000) throw new ArgumentException("Rates must be between 0 and 100,000 kg/ha.");
    }
}
