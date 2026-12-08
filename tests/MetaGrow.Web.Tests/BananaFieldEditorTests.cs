using System.Reflection;
using ApiModels;
using MetaGrow.Web.Components.Pages;

namespace MetaGrow.Web.Tests;

public class BananaFieldEditorTests
{
    private const BindingFlags _instance = BindingFlags.NonPublic | BindingFlags.Instance;

    [Fact]
    public void A_notes_only_correction_preserves_stored_metrics_until_their_inputs_change()
    {
        var editor = new BananaFields();
        var plant = new BananaFieldPlant { LeafId = 17, PreviousCount = 4, Calculated = new(50, 2, 6),
            Values = new() { ["OldNewPlant"] = "O", ["ToDaysLeafCount"] = "5.5", ["LesionLeaf3"] = "1" } };
        typeof(BananaFields).GetMethod("Open", _instance)!.Invoke(editor, [plant]);
        var draft = (Dictionary<string,string?>)typeof(BananaFields).GetField("_draft", _instance)!.GetValue(editor)!;
        BananaLeafResult Preview() => (BananaLeafResult)typeof(BananaFields).GetProperty("Preview", _instance)!.GetValue(editor)!;
        draft["Notes"] = "Corrected spelling";
        Assert.Equal(plant.Calculated, Preview());
        draft["ToDaysLeafCount"] = "6.7";
        Assert.Equal(new BananaLeafResult(50, 0.7m, 2.7m), Preview());
        draft["LesionLeaf3"] = "2";
        Assert.Equal(new BananaLeafResult(1200, 0.7m, 2.7m), Preview());
    }

    [Theory]
    [InlineData(MultiCropSurveyStatus.InProgress, true)]
    [InlineData(MultiCropSurveyStatus.NotStarted, false)]
    [InlineData(MultiCropSurveyStatus.AwaitingQa, false)]
    [InlineData(MultiCropSurveyStatus.ReadyToSend, false)]
    [InlineData(MultiCropSurveyStatus.Complete, false)]
    public void Retired_blocks_retain_observations_and_missing_plant_baselines_at_every_workflow_stage(int status, bool editable)
    {
        var editor = new BananaFields();
        var sheet = new BananaFieldSheet { StatusId = status,
            Blocks = [new(12, "Old block", 2, false, null, null, null),
                new(4, "New block", 2, true, null, null, null), new(7, "Empty block", 0, true, null, null, null)],
            Plants = [new() { BlockId = 12, LeafId = 23, PlantNo = 3 }, new() { BlockId = 4, LeafId = 33, PlantNo = 1 }],
            PreviousPlants = [new(12, 2, 7.3m), new(4, 2, 5.5m)] };
        typeof(BananaFields).GetField("_sheet", _instance)!.SetValue(editor, sheet);
        var rows = BananaFields.BuildRows(sheet);
        Assert.Equal(new[] { "12/1", "12/2", "12/3", "4/1", "4/2", "7/" }, rows.Select(r => r.RowKey));
        Assert.Equal(new[] { 12, 4, 7 }, rows.Where(r => r.ShowBlockSummary).Select(r => r.Block.Id));
        Assert.Equal(7.3m, rows[1].Plant!.PreviousCount);
        Assert.Equal(23, rows[2].Plant!.LeafId);
        Assert.Equal(5.5m, rows[4].Plant!.PreviousCount);
        Assert.Null(rows[5].Plant);
        // Each popup must use the clicked row's block even after opening a different block's summary.
        typeof(BananaFields).GetMethod("OpenSummary", _instance)!.Invoke(editor, [rows[0].Block]);
        Assert.Equal(12, typeof(BananaFields).GetField("_blockId", _instance)!.GetValue(editor));
        typeof(BananaFields).GetMethod("Open", _instance)!.Invoke(editor, [rows[3].Plant]);
        Assert.Equal(4, typeof(BananaFields).GetField("_blockId", _instance)!.GetValue(editor));
        Assert.Equal(editable, (bool)typeof(BananaFields).GetProperty("Editable", _instance)!.GetValue(editor)!);
    }
}
