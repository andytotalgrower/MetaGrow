using ApiModels;
using ApiModels.MetaGrow;
using MetaGrow.Web.Models;

namespace MetaGrow.Web.Services;

public sealed class SampleGenerationQueueEntry
{
    public Guid Id { get; } = Guid.NewGuid();
    public string FileName { get; set; } = string.Empty;
    public SampleSoilSurveyGenerationPreviewDto? Preview { get; private set; }
    public SampleSoilSurveyGenerationReceiptDto? Receipt { get; set; }
    public List<SampleGenerationMappingRow> Mappings { get; private set; } = [];
    public Dictionary<int, int> ColumnSelections { get; } = [];
    public bool PropertyOverrideAccepted { get; set; }
    public bool Reading { get; set; }
    public bool Importing { get; set; }
    public bool OutcomeUnknown { get; set; }
    public string? Error { get; set; }
    public bool HasDuplicateBlocks => ImportBlockRow.HasDuplicates(Mappings);
    public bool IsReady => Receipt is null && !Reading && !Importing && !OutcomeUnknown && Preview?.CanGenerate == true &&
        (!Preview.PropertyNameOverrideRequired || PropertyOverrideAccepted) && !HasDuplicateBlocks && Mappings.Count > 0 &&
        Mappings.All(row => row.Ready && Preview.LabTestTypes.Any(test => test.LabTestTypeId == row.LabTestTypeId));
    public string Status => Reading ? "Reading" : Importing ? "Importing" : Receipt is not null ? "Imported" :
        OutcomeUnknown ? "Outcome unknown" : Error is not null ? "Failed" : IsReady ? "Ready" : "Needs review";

    private static int MatchCrop(string? name, IReadOnlyList<CropType>? crops)
    {
        if (crops is null || string.IsNullOrWhiteSpace(name)) return 0;

        // Prefer the lab spelling if both Sugar and Sugarcane appear in the catalogue.
        // A duplicate match still needs review. Never use partial matches such as Sugar Snap Peas.
        var matches = crops.Where(crop => RecordNameMatching.SameName(name, crop.CropTypeName)).Take(2).ToList();
        if (matches.Count == 0)
        {
            var alias = name.Trim().ToUpperInvariant() switch
            {
                "SUGARCANE" => "Sugar",
                "SUGAR" => "Sugarcane",
                _ => null
            };
            if (alias is null) return 0;
            matches = crops.Where(crop => RecordNameMatching.SameName(alias, crop.CropTypeName)).Take(2).ToList();
        }
        return matches.Count == 1 ? matches[0].CropTypeId : 0;
    }

    public void ApplyPreview(SampleSoilSurveyGenerationPreviewDto preview, IReadOnlyList<CropType>? crops = null)
    {
        var previous = Mappings.ToDictionary(row => row.MappingKey);
        Preview = preview;
        FileName = preview.FileName;
        Error = null;
        ColumnSelections.Clear();
        PropertyOverrideAccepted = false;
        Mappings = preview.Mappings.Select((mapping, index) =>
        {
            var result = preview.Rows.FirstOrDefault(row => row.MappingKey == mapping.MappingKey);
            previous.TryGetValue(mapping.MappingKey, out var old);
            var preserve = old is not null && old.RawBlockName == mapping.RawBlockName && old.SampleReference == result?.OrderNo;
            var row = new SampleGenerationMappingRow
            {
                MappingKey = mapping.MappingKey, RawBlockName = mapping.RawBlockName, ResultCount = mapping.ResultCount,
                SampleReference = result?.OrderNo ?? string.Empty, RowLabel = $"CSV row {result?.RowNumber}",
                BlockControlId = $"generation-{Id:N}-block-{index}", TestControlId = $"generation-{Id:N}-test-{index}",
                // Column review can reparse the CSV. Preserve drafts only for unchanged samples.
                NewBlock = preserve ? old!.NewBlock : null,
                NewType = preserve ? old!.NewType : string.Empty,
                SuggestedCropId = MatchCrop(result?.RawCropName, crops),
                SuggestedKey = mapping.SuggestedBlockId > 0 && mapping.SuggestedBlockType == "mcs"
                    ? $"mcs:{mapping.SuggestedBlockId}" : string.Empty,
                LabTestTypeId = preserve && preview.LabTestTypes.Any(test => test.LabTestTypeId == old!.LabTestTypeId)
                    ? old!.LabTestTypeId : mapping.SuggestedLabTestTypeId
            };
            row.BlockKey = preserve ? old!.BlockKey : row.SuggestedKey;
            if (!preserve && row.Missing) row.CreateBlock = true;
            return row;
        }).ToList();
    }

    // The bulk choice affects only drafts in this file. Individual crops remain editable.
    public int CommonCrop
    {
        get
        {
            var ids = Mappings.Where(row => row.CreateBlock).Select(row => row.NewBlock!.CropTypeId).Distinct().Take(2).ToList();
            return ids.Count == 1 ? ids[0] : 0;
        }
        set
        {
            foreach (var row in Mappings.Where(row => row.CreateBlock)) row.NewBlock!.CropTypeId = value;
        }
    }

    public SampleSoilSurveyGenerationCommitRequest ToRequest() => new()
    {
        PreviewToken = Preview?.PreviewToken ?? string.Empty, ConfirmPropertyNameMismatch = PropertyOverrideAccepted,
        Mappings = Mappings.Select(row => new SampleSoilSurveyGenerationMappingSelectionDto
        {
            MappingKey = row.MappingKey, NewBlock = row.NewBlock,
            BlockType = row.NewBlock is null ? row.BlockKey.Split(':')[0] : row.NewType,
            BlockId = row.NewBlock is null ? int.Parse(row.BlockKey.Split(':')[1]) : 0,
            LabTestTypeId = row.LabTestTypeId
        }).ToList()
    };
}

public sealed class SampleGenerationMappingRow : ImportBlockRow
{
    public string RowLabel { get; init; } = string.Empty;
    public string SampleReference { get; init; } = string.Empty;
    public string BlockControlId { get; init; } = string.Empty;
    public string TestControlId { get; init; } = string.Empty;
    public string MappingKey { get; init; } = string.Empty;
    public int ResultCount { get; init; }
    public string SuggestedKey { get; init; } = string.Empty;
    public int SuggestedCropId { get; init; }
    private string? _previousKey;
    private SampleImportNewBlock? _previousDraft;

    // Switching between a draft and a saved block should not discard edits on either side.
    public bool CreateBlock
    {
        get => NewBlock is not null;
        set
        {
            if (value == CreateBlock) return;
            if (value)
            {
                _previousKey = BlockKey;
                Propose("mcs", SuggestedCropId);
                if (_previousDraft is not null) NewBlock = _previousDraft;
            }
            else
            {
                _previousDraft = NewBlock;
                NewBlock = null;
                BlockKey = _previousKey ?? SuggestedKey;
            }
        }
    }
    public int LabTestTypeId { get; set; }
}
