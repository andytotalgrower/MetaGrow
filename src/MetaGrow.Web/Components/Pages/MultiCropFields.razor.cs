using ApiModels;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.JSInterop;

namespace MetaGrow.Web.Components.Pages;

public partial class MultiCropFields
{
    [Parameter] public int SurveyId { get; set; }
    private MultiCropFieldSheet? _sheet;
    private List<FieldLine> _lines = [];
    private List<FieldLine> _visibleLines = [];
    private int? _filterBlock, _blockId, _fieldId, _plantNo;
    private string _search = "", _loadError = "";
    private bool _loading, _busy, _open;
    internal sealed record FieldLine(MultiCropFieldBlock Block, MultiCropFieldDefinition? Field, List<MultiCropFieldReading> Readings)
    {
        public string Key => $"{Block.Id}/{Field?.Id}";
        public string BlockName => Block.Name;
        public string GroupName => Field?.GroupName ?? "";
        public string FieldName => Field?.Name ?? "";
        public bool CanAdd => Block.Included && Block.PlantCount > 0 && (Field is null ||
            Field.Available && !Field.BlockWide && Readings.Where(r => r.PlantNo >= 1 && r.PlantNo <= Block.PlantCount)
                .Select(r => r.PlantNo).Distinct().Count() < Block.PlantCount);

        // The report uses the last recorded plant for growth. Distinguish earlier legacy entries in the grid.
        public string PositionLabel(MultiCropFieldReading reading) => Field?.BlockWide != true ? $"Plant {reading.PlantNo}" :
            reading.PlantNo == Readings[^1].PlantNo ? "Whole block" : $"Earlier · plant {reading.PlantNo}";

        public string ReadingLabel(MultiCropFieldReading reading)
        {
            var text = Field!.Display(reading.Value);
            // A long field note stays readable in its popup without making the whole grid row tall.
            return $"{PositionLabel(reading)} · {(text.Length > 54 ? text[..53] + "…" : text)}";
        }
    }

    // Only an actual observation creates a measurement row. Empty blocks retain their Add entry point.
    internal static List<FieldLine> BuildLines(MultiCropFieldSheet sheet)
    {
        var readings = sheet.Readings.ToLookup(r => r.BlockId);
        var definitions = sheet.Fields.ToDictionary(f => f.Id);
        var lines = new List<FieldLine>();
        foreach (var block in sheet.Blocks)
        {
            var groups = readings[block.Id].GroupBy(r => r.FieldId)
                .Select(group => new FieldLine(block, definitions[group.Key], group.OrderBy(r => r.PlantNo).ThenBy(r => r.Id).ToList()))
                .OrderBy(line => line.GroupName).ThenBy(line => line.FieldName).ToList();
            if (groups.Count == 0) lines.Add(new(block, null, []));
            else lines.AddRange(groups);
        }
        return lines;
    }

    private void Filter() => _visibleLines = _lines.Where(line =>
        (!_filterBlock.HasValue || line.Block.Id == _filterBlock) &&
        (Matches(line.BlockName) || Matches(line.FieldName) || Matches(line.GroupName))).ToList();
    private bool Matches(string text) => text.Contains(_search?.Trim() ?? "", StringComparison.OrdinalIgnoreCase);
    private bool Editable => _sheet?.StatusId == MultiCropSurveyStatus.InProgress;
    private MultiCropFieldBlock? Block => _sheet?.Blocks.Find(b => b.Id == _blockId);
    private MultiCropFieldDefinition? Field => _sheet?.Fields.Find(f => f.Id == _fieldId);
    private List<MultiCropFieldBlock> AddBlocks => _sheet!.Blocks.Where(b => b.Included && b.PlantCount > 0).ToList();
    private List<MultiCropFieldDefinition> AddFields => _sheet!.Fields.Where(f => f.Available).ToList();
    private List<int> PlantOptions => AvailablePlants(Block, Field, _sheet!.Readings);

    internal static List<int> AvailablePlants(MultiCropFieldBlock? block, MultiCropFieldDefinition? field, List<MultiCropFieldReading> saved)
    {
        if (block is null || field is null || !block.Included || block.PlantCount < 1) return [];
        var taken = saved.Where(r => r.BlockId == block.Id && r.FieldId == field.Id).Select(r => r.PlantNo).ToHashSet();
        // A historical growth value can sit at a former last plant number. Edit that reading in place.
        if (field.BlockWide) return taken.Count == 0 ? [block.PlantCount] : [];
        return Enumerable.Range(1, block.PlantCount).Where(p => !taken.Contains(p)).ToList();
    }

    // The overview picker only selects a destination. All edits share the selected plant's draft.
    private bool Dirty => _plantView && _plant?.Dirty == true;

    protected override Task OnParametersSetAsync() => _sheet?.SurveyId == SurveyId ? Task.CompletedTask : Load();
    private async Task<string> Token() => await Tokens.GetAccessTokenAsync((await Authentication.GetAuthenticationStateAsync()).User)
        ?? throw new InvalidOperationException("Sign in again to view field data.");
    private async Task Load()
    {
        var id = SurveyId;
        if (_sheet?.SurveyId != id) { _search = ""; _filterBlock = null; _plant = null; _plantView = true; }
        _loading = true; _loadError = ""; Close();
        try
        {
            var sheet = await Api.GetMultiCropFields(id, await Token()) ?? throw new InvalidOperationException(Api.ErrorMessage ?? "Could not load field data.");
            if (id == SurveyId) SetSheet(sheet);
        }
        catch (Exception ex) { if (id == SurveyId) { _sheet = null; _loadError = ex.Message; } }
        finally { if (id == SurveyId) _loading = false; }
    }

    private void SetSheet(MultiCropFieldSheet sheet)
    {
        _sheet = sheet;
        _lines = BuildLines(sheet);
        SetPlantPositions(sheet);
        if (!sheet.Blocks.Any(b => b.Id == _filterBlock)) _filterBlock = null;
        Filter();
    }

    private void Add(int? blockId = null, int? fieldId = null)
    {
        Close();
        _blockId = blockId ?? _filterBlock;
        var blocks = AddBlocks;
        if (blocks.All(b => b.Id != _blockId)) _blockId = blocks.Count == 1 ? blocks[0].Id : null;
        SelectField(fieldId);
        _open = true;
    }

    private void SelectBlock(int? id) { _blockId = id; SelectPlant(); }
    private void SelectField(int? id) { _fieldId = id; SelectPlant(); }
    private void SelectPlant() => _plantNo = PlantOptions.Select(p => (int?)p).FirstOrDefault();
    private void Close() => _open = false;

    private async Task BeforeNavigation(LocationChangingContext context)
    {
        if (_busy || (Dirty && !await ConfirmDiscard())) context.PreventNavigation();
    }
}
