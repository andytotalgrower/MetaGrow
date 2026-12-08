using ApiModels;
using DevExpress.Blazor;
using MetaGrow.Web.Models;
using Microsoft.JSInterop;

namespace MetaGrow.Web.Components.Pages;

public partial class MultiCropFields
{
    private sealed record PlantPosition(MultiCropFieldBlock Block, int Number);
    private List<PlantPosition> _positions = [];
    private List<MultiCropFieldBlock> _plantBlocks = [];
    private MultiCropPlantDraft? _plant;
    private bool _plantView = true;
    private string _plantError = "";
    private string? _focusInput;

    // Include recorded positions outside today's configured range, including retired survey blocks.
    private void SetPlantPositions(MultiCropFieldSheet sheet)
    {
        var observed = sheet.Readings.ToLookup(r => r.BlockId, r => r.PlantNo);
        _positions = sheet.Blocks.SelectMany(block => Enumerable.Range(1, block.Included ? Math.Max(block.PlantCount, 0) : 0)
            .Union(observed[block.Id]).Order().Select(number => new PlantPosition(block, number))).ToList();
        _plantBlocks = _positions.Select(p => p.Block).Distinct().ToList();
        SelectPosition(_positions.Find(p => p.Block.Id == _plant?.Block.Id && p.Number == _plant.PlantNo) ?? _positions.FirstOrDefault());
    }

    private void SelectPosition(PlantPosition? position)
    {
        _plant = position is null ? null : new(_sheet!, position.Block, position.Number);
        _plantError = "";
    }

    private int CurrentPosition => _positions.FindIndex(p => p.Block.Id == _plant?.Block.Id && p.Number == _plant.PlantNo);
    private Task GoTo(PlantPosition? position) => GuardPlant(() => SelectPosition(position));
    private Task GuardPlant(Action action) => GuardPlant(() => { action(); return Task.CompletedTask; });

    private async Task GuardPlant(Func<Task> action)
    {
        if (_busy) return;
        if (Dirty)
        {
            if (!await ConfirmDiscard()) return;
            SelectPosition(_positions.ElementAtOrDefault(CurrentPosition));
        }
        await action();
    }

    private Task<bool> ConfirmDiscard() => _confirmation.ShowAsync(
        "Discard the unsaved readings and correction reason for this plant?", "Unsaved plant changes", "Discard", true);

    // Add from the overview goes into the same plant draft as the surrounding readings.
    private void OpenNewPlantReading()
    {
        if (Field is not { } field || _plantNo is not int number || _blockId is not int block) return;
        SelectPosition(_positions.First(p => p.Block.Id == block && p.Number == number));
        var row = _plant!.Rows.First(r => r.Field.Id == field.Id && r.Saved is null);
        row.Visible = true;
        _focusInput = row.InputId;
        _plantView = true;
        Close();
    }

    private void ShowReading(FieldLine line, MultiCropFieldReading reading)
    {
        SelectPosition(_positions.First(p => p.Block.Id == line.Block.Id && p.Number == reading.PlantNo));
        _plantView = true;
        _focusInput = _plant!.Rows.First(r => r.Saved == reading).InputId;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_focusInput is not { } id) return;
        _focusInput = null;
        await using var input = await JS.InvokeAsync<IJSObjectReference?>("document.getElementById", id);
        if (input is not null) await input.InvokeVoidAsync("focus");
    }

    private async Task SavePlant()
    {
        if (_busy || !Editable || _plant?.CanSave != true) return;
        var changes = _plant.ToChange();
        _busy = true;
        _plantError = "";
        try
        {
            var sheet = await Api.SaveMultiCropPlant(SurveyId, changes, await Token());
            if (sheet is null)
            {
                _plantError = Api.ErrorMessage ?? "Could not confirm the save. Refresh to check the readings.";
                return;
            }
            SetSheet(sheet);
            Toasts.ShowToast(new ToastOptions { ProviderName = "MultiCropFieldMessages", Title = $"Plant {changes.PlantNo} changes saved",
                RenderStyle = ToastRenderStyle.Success });
        }
        catch (Exception ex) { _plantError = ex.Message; }
        finally
        {
            _busy = false;
            if (_plantError.Length > 0)
                Toasts.ShowToast(new ToastOptions { ProviderName = "MultiCropFieldMessages", Title = "Plant save could not be confirmed",
                    Text = _plantError, RenderStyle = ToastRenderStyle.Danger });
        }
    }
}
