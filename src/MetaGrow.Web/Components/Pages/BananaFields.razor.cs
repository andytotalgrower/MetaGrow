using System.Globalization;
using ApiModels;
using DevExpress.Blazor;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.JSInterop;

namespace MetaGrow.Web.Components.Pages;

public partial class BananaFields
{
    [Parameter] public int SurveyId { get; set; }
    private BananaFieldSheet? _sheet;
    private BananaFieldPlant? _plant;
    private Dictionary<string,string?> _draft = [];
    private int _blockId;
    private decimal? _previousLer;
    private bool _loading, _busy, _discard, _summaryOpen;
    private string? _spray, _deleaf;
    private decimal _oil;
    private string _error = "", _reason = "";
    private sealed record Choice(string Code, string Label);

    private BananaFieldBlock? Block => _sheet?.Blocks.Find(b => b.Id == _blockId);
    private bool Editable => _sheet?.StatusId == MultiCropSurveyStatus.InProgress;
    private BananaLeafResult Preview
    {
        get
        {
            var plant = _plant!;
            var result = BananaField.Calculate(_draft, plant.PreviousCount);
            if (plant.LeafId == 0) return result;
            // Match the save procedure when a historical upload has a different stored result.
            bool Differs(string key) => _draft.GetValueOrDefault(key) != plant.Values.GetValueOrDefault(key);
            var lesions = Enumerable.Range(3,5).Any(i => Differs($"LesionLeaf{i}"));
            var count = Differs("ToDaysLeafCount");
            return new(lesions ? result.GrossSum : plant.Calculated.GrossSum,
                lesions || count ? result.CVxDL : plant.Calculated.CVxDL,
                count || Differs("OldNewPlant") ? result.Difference : plant.Calculated.Difference);
        }
    }
    private bool Dirty => (_plant is not null && (BananaField.All.Any(Changed) || _previousLer.HasValue || _reason.Length > 0))
        || (_summaryOpen && (SummaryChanged || _reason.Length > 0));
    private bool CanSave => !string.IsNullOrWhiteSpace(_reason) && (_plant?.LeafId == 0 || BananaField.All.Any(Changed) || _previousLer.HasValue);
    private IReadOnlyList<FieldRow> _rows = [];
    internal sealed record FieldRow(BananaFieldBlock Block, BananaFieldPlant? Plant, bool ShowBlockSummary, int RecordedCount)
    {
        // Plant numbers repeat across blocks. Keep the same grid key when a missing plant is recorded.
        public string RowKey => $"{Block.Id}/{Plant?.PlantNo}";
    }

    private decimal SavedOil => decimal.TryParse(Block?.Summary.GetValueOrDefault("Oil"), NumberStyles.Float,
        CultureInfo.InvariantCulture, out var n) ? n : 0;
    private bool SummaryChanged => _oil != SavedOil || _spray != Block?.Summary.GetValueOrDefault("Spray") ||
        _deleaf != Block?.Summary.GetValueOrDefault("Deleaf");
    private static string FormatSummary(string? value) => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
        ? n.ToString("0.##") : value ?? "—";
    private static string SummaryLabel(string key) => key switch
    {
        "ToDayMPrev" => "Leaf count difference", "NoOld" => "Old plants", "NoToDayLeafs" => "Plants with leaf counts",
        "YSLpc" => "YSL spotted (%)", "BPLpc" => "BPL spotted (%)", "NoDays" => "Days since previous visit",
        "RTS" => "Rust thrips", "RTSpc" => "Rust thrips (%)", "LERAv" => "Average LER", "Prod" => "Production",
        "PreviousLER" => "Previous LER", "PreviousSE" => "Previous SE", "GrossSum" => "Gross sum", "Oil" => "Oil rate", _ => key
    };

    private void OpenSummary(BananaFieldBlock block)
    {
        _blockId = block.Id;
        _spray = block.Summary.GetValueOrDefault("Spray"); _deleaf = block.Summary.GetValueOrDefault("Deleaf");
        _oil = SavedOil; _error = ""; _reason = ""; _summaryOpen = true;
    }

    private async Task SaveSummary()
    {
        if (_busy || !Editable || Block is null || !SummaryChanged || string.IsNullOrWhiteSpace(_reason)) return;
        _busy = true;
        try
        {
            var change = new BananaBlockFieldChange(_blockId, _sheet!.VisitVersion, Block.SummaryVersion, _reason, _spray, _oil, _deleaf);
            var sheet = await Api.SaveBananaBlockFields(SurveyId, change, await Token());
            if (sheet is null) { _error = Api.ErrorMessage ?? "Save could not be confirmed. Reload to check this block."; return; }
            SetSheet(sheet);
            Close();
            Toasts.ShowToast(new ToastOptions { ProviderName = "BananaFieldMessages", Title = "Block recommendations saved", RenderStyle = ToastRenderStyle.Success });
        }
        catch (Exception ex) { _error = ex.Message; }
        finally { _busy = false; }
    }

    protected override Task OnParametersSetAsync() => Load();
    private async Task<string> Token() => await Tokens.GetAccessTokenAsync((await Authentication.GetAuthenticationStateAsync()).User)
        ?? throw new InvalidOperationException("Sign in again to open banana field data.");

    private async Task Load()
    {
        var id = SurveyId;
        _loading = true;
        Close();
        _sheet = null;
        try
        {
            var sheet = await Api.GetBananaFields(id, await Token()) ?? throw new InvalidOperationException(Api.ErrorMessage ?? "Field data could not be loaded.");
            if (id != SurveyId) return;
            SetSheet(sheet);
        }
        catch (Exception ex) { if (id == SurveyId) _error = ex.Message; }
        finally { if (id == SurveyId) _loading = false; }
    }

    private void SetSheet(BananaFieldSheet sheet)
    {
        _sheet = sheet;
        _rows = BuildRows(sheet);
    }

    internal static List<FieldRow> BuildRows(BananaFieldSheet sheet)
    {
        var rows = new List<FieldRow>();
        var byBlock = sheet.Plants.ToLookup(p => p.BlockId);
        var previous = sheet.PreviousPlants.ToLookup(p => (p.BlockId, p.PlantNo));
        foreach (var block in sheet.Blocks)
        {
            // Keep historical observations beyond today's configured count and add slots for unrecorded plants.
            var plants = byBlock[block.Id].ToList();
            var recordedCount = plants.Count;
            var recordedNumbers = plants.Select(p => p.PlantNo).ToHashSet();
            for (var number = 1; number <= block.PlantCount; number++)
                if (!recordedNumbers.Contains(number))
                    plants.Add(new() { BlockId = block.Id, PlantNo = number,
                        PreviousCount = previous[(block.Id, number)].FirstOrDefault()?.LeafCount ?? 0 });

            // An empty block still has a summary, but no plant action.
            if (plants.Count == 0) rows.Add(new(block, null, true, 0));
            else rows.AddRange(plants.OrderBy(p => p.PlantNo)
                .Select((plant, index) => new FieldRow(block, plant, index == 0, recordedCount)));
        }
        return rows;
    }

    private static void ToggleSummary(IGrid grid, int visibleIndex)
    {
        if (grid.IsDetailRowExpanded(visibleIndex)) grid.CollapseDetailRow(visibleIndex);
        else grid.ExpandDetailRow(visibleIndex);
    }

    private static string Number(double? value) => value?.ToString("0.##") ?? "—";
    private string CompareMetric(decimal saved, decimal proposed) => _plant!.LeafId > 0 && saved != proposed
        ? $"{saved:0.##} → {proposed:0.##}" : proposed.ToString("0.##");
    private static string PlantType(BananaFieldPlant p) => p.LeafId == 0 ? "Missing" : p.Values.GetValueOrDefault("OldNewPlant") switch
        { "N" => "New", "O" => "Old", _ => "—" };
    private static string Value(BananaFieldPlant p, string key) => p.Values.GetValueOrDefault(key) ?? "—";
    private static Choice[] Options(BananaField f) => f.Kind switch
    {
        "Plant" => [new("N","New"),new("O","Old")],
        "Thrips" => [new("","Not recorded"),new("0","0"),new("P","P"),new("M","M")],
        _ => [new("0","No"),new("1","Yes")]
    };
    private static string Display(BananaField f, string? value) =>
        string.IsNullOrWhiteSpace(value) || (f.Optional && value == "-1") ? "Not assessed" :
        f.Kind is "Flag" or "Plant" or "Thrips" ? Options(f).FirstOrDefault(o => o.Code == value)?.Label ?? value : value;

    private void Open(BananaFieldPlant plant)
    {
        _blockId = plant.BlockId;
        _plant = plant;
        _draft = plant.LeafId == 0 ? BananaField.All.ToDictionary(f => f.Key, f => f.Initial) : new(plant.Values);
        _previousLer = null; _error = ""; _reason = "";
    }

    private string? Current(BananaField field) => _draft.GetValueOrDefault(field.Key);
    private decimal? DecimalValue(BananaField f) => decimal.TryParse(Current(f), NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
        && !(n == -1 && f.Optional) ? n : null;
    private void Set(BananaField f, string? value) => _draft[f.Key] = string.IsNullOrEmpty(value) ? null : value;
    private bool Changed(BananaField f) => _plant is not null &&
        Current(f) != (_plant.LeafId == 0 ? f.Initial : _plant.Values.GetValueOrDefault(f.Key));

    private async Task Save()
    {
        if (_busy || !Editable || _plant is null || _sheet is null || !CanSave) return;
        _error = "";
        var fields = BananaField.All.Where(f => _plant.LeafId == 0 || Changed(f)).ToList();
        foreach (var f in fields)
            if (f.Validate(Current(f)) is { } error) { _error = error; return; }
        if (_previousLer <= 0) { _error = "Enter a positive initial LER, or leave it blank."; return; }
        if ((_plant.LeafId == 0 || fields.Any(f => f.Key is "OldNewPlant" or "ToDaysLeafCount")) &&
            _draft.GetValueOrDefault("OldNewPlant") == "O" && Preview.Difference < 0)
        { _error = "An old plant cannot have fewer leaves than its previous count."; return; }
        _busy = true;
        try
        {
            var change = new BananaFieldChange(_plant.BlockId, _plant.PlantNo, _plant.LeafId, _plant.Version, _sheet.VisitVersion,
                _reason, fields.ToDictionary(f => f.Key, Current), _previousLer, _plant.PreviousCount);
            var result = await Api.SaveBananaFields(SurveyId, change, await Token());
            if (result is null) { _error = Api.ErrorMessage ?? "Save could not be confirmed. Reload to check this plant."; return; }
            SetSheet(result);
            Close();
            Toasts.ShowToast(new ToastOptions { ProviderName = "BananaFieldMessages", Title = "Field correction saved",
                Text = "The block summary has been recalculated.", RenderStyle = ToastRenderStyle.Success });
        }
        catch (Exception ex) { _error = ex.Message; }
        finally { _busy = false; }
    }

    private static string HistoryText(Dictionary<string,BananaFieldDifference> changes)
    {
        return string.Join(" · ", changes.Select(p =>
        {
            var field = BananaField.All.FirstOrDefault(f => f.Key == p.Key);
            var label = field?.Label ?? (p.Key == "InitialPreviousLer" ? "Initial LER" : SummaryLabel(p.Key));
            string Format(string? value) => field is null ? FormatSummary(value) : Display(field, value);
            return $"{label}: {Format(p.Value.Before)} → {Format(p.Value.After)}";
        }));
    }

    private void RequestClose() { if (Dirty) _discard = true; else Close(); }
    private void PopupChanged(bool visible) { if (!visible && !_busy) RequestClose(); }
    private void Close() { _plant = null; _summaryOpen = false; _discard = false; _reason = ""; _error = ""; }
    private void Back() => Navigation.NavigateTo($"/surveys/banana/{SurveyId}/edit");
    private void Report() => Navigation.NavigateTo($"/surveys/banana/{SurveyId}/report");
    private async Task BeforeNavigation(LocationChangingContext context)
    {
        if (_busy || (Dirty && !await _confirmation.ShowAsync("Discard the unsaved field correction?", "Unsaved changes", "Discard", true)))
            context.PreventNavigation();
    }
}
