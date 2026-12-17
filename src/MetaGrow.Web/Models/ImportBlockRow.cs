using ApiModels.MetaGrow;

namespace MetaGrow.Web.Models;

// A row targets either a saved block or a proposed block, never both.
public class ImportBlockRow
{
    public string RawBlockName { get; init; } = string.Empty;
    public string BlockKey { get; set; } = string.Empty;
    public SampleImportNewBlock? NewBlock { get; set; }
    public string NewType { get; set; } = string.Empty;
    public bool Missing => NewBlock is null && string.IsNullOrWhiteSpace(BlockKey);
    public bool Ready => NewBlock is null ? !Missing :
        !string.IsNullOrWhiteSpace(NewBlock.Name) && NewBlock.Name.Trim().Length <= 50 &&
        (NewType == "banana" || NewType == "mcs" && NewBlock.CropTypeId > 0);

    public void Propose(string type, int crop)
    {
        BlockKey = string.Empty;
        NewType = type;
        NewBlock = new() { Name = RawBlockName.Trim(), CropTypeId = crop };
    }

    // Apply defaults only to unresolved rows. Each proposal can be edited independently.
    public static void ProposeMissing(IEnumerable<ImportBlockRow> rows, string type, int crop)
    {
        foreach (var row in rows.Where(row => row.Missing)) row.Propose(type, crop);
    }

    // A previous file in this queue may have just created the very same block.
    public bool MatchesDraft(ImportBlockRow other) =>
        NewBlock is not null && other.NewBlock is not null && NewType == other.NewType &&
        string.Equals(NewBlock.Name.Trim(), other.NewBlock.Name.Trim(), StringComparison.OrdinalIgnoreCase) &&
        (NewType == "banana" || NewBlock.CropTypeId == other.NewBlock.CropTypeId);

    public static bool HasDuplicates(IEnumerable<ImportBlockRow> rows) =>
        rows.Where(row => !string.IsNullOrWhiteSpace(row.BlockKey))
            .GroupBy(row => row.BlockKey.Split(':').Last()).Any(group => group.Count() > 1) ||
        rows.Where(row => !string.IsNullOrWhiteSpace(row.NewBlock?.Name))
            .GroupBy(row => row.NewBlock!.Name.Trim(), StringComparer.OrdinalIgnoreCase).Any(group => group.Count() > 1);
}
