using System.Reflection;
using Microsoft.AspNetCore.Components.Routing;
using ApiModels;
using MetaGrow.Web.Models;
using MetaGrow.Web.Components.Shared;
using Microsoft.AspNetCore.Components;
using MetaGrow.Web.Components.Pages;

namespace MetaGrow.Web.Tests;

public class MultiCropFieldEditorTests
{
    private static readonly MultiCropFieldBlock _block = new(7,"North",4,true);
    private static readonly MultiCropFieldDefinition _growth = new(10,"Flush","Growth","GRO","int",0,4,null,null,true);
    private static readonly MultiCropFieldDefinition _pest = new(11,"Aphids","Pests","PST","int",0,5,null,null,true);
    private static MultiCropFieldReading Reading(int id, int plant, int field, double number) =>
        new(id,7,plant,field,null,number,new string('A',64));

    [Fact]
    public async Task Recreated_reading_editor_only_writes_back_after_interaction()
    {
        // A template minimum can coerce an empty control when the save response repopulates the form.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var values = new List<string>();
        var editor = new MultiCropReadingInput();
        ParameterView.FromDictionary(new Dictionary<string,object?> {
            [nameof(editor.ValueChanged)] = EventCallback.Factory.Create<string>(values, values.Add)
        }).SetParameterProperties(editor);
        var update = typeof(MultiCropReadingInput).GetMethod("UpdateValue",hidden)!;
        await (Task)update.Invoke(editor,["1"])!;
        Assert.Empty(values);
        typeof(MultiCropReadingInput).GetMethod("StartEditing",hidden)!.Invoke(editor,null);
        await (Task)update.Invoke(editor,["2"])!;
        Assert.Equal(new[]{"2"},values);
    }

    [Fact]
    public async Task Returning_to_survey_editor_after_save_only_prompts_for_a_new_reading_change()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var page = new MultiCropFields();
        var type = page.GetType();
        var popup = new TestConfirmationDialog();
        type.GetField("_confirmation", hidden)!.SetValue(page, popup);
        var sheet = new MultiCropFieldSheet { SurveyId=58109, Blocks=[_block],
            Fields=[_pest, _growth with { Kind="date" }], Readings=[Reading(1,1,11,1),
                new(2,7,4,10,"2026-12-09T00:00:00",null,"version")] };
        void LoadSheet() => type.GetMethod("SetSheet", hidden)!.Invoke(page,[sheet]);
        MultiCropPlantDraft Draft() => (MultiCropPlantDraft)type.GetField("_plant",hidden)!.GetValue(page)!;
        Task Leave() => (Task)type.GetMethod("BeforeNavigation",hidden)!.Invoke(page,[new LocationChangingContext
            { TargetLocation="https://localhost/surveys/multicrop/58109/edit", IsNavigationIntercepted=false, CancellationToken=default }])!;
        LoadSheet();
        var original = Draft();
        original.Rows[0].Value="2";
        original.Reason="Checked in field";
        await Leave();
        Assert.Equal(1,popup.Calls);
        Assert.True(original.CanSave);

        // Use the same replacement path as the confirmed API response, including delayed editor callbacks.
        sheet.Readings[0] = Reading(1,1,11,2);
        LoadSheet();
        var saved = Draft();
        original.Reason="Late input from previous editor";
        Assert.Empty(saved.Reason);
        saved.Rows[0].Value="2.00";
        saved.Rows[1].Value="2026-12-09";
        await Leave();
        Assert.False(saved.Dirty);
        Assert.Equal(1,popup.Calls);
        saved.Reason="Reason only";
        await Leave();
        Assert.Equal(1,popup.Calls);
        saved.Rows[0].Value="0";
        await Leave();
        Assert.Equal(2,popup.Calls);
        Assert.True(saved.CanSave);
    }

    [Fact]
    public void Overview_preserves_zeroes_historical_growth_and_empty_blocks()
    {
        var sheet = new MultiCropFieldSheet
        {
            Blocks = [_block, new(9,"South",2,true)], Fields = [_pest,_growth],
            Readings = [Reading(1,2,10,1), Reading(2,4,10,3), Reading(3,1,11,0)]
        };
        var rows = MultiCropFields.BuildLines(sheet);
        Assert.Equal(3, rows.Count);
        var growth = rows.Single(r => r.Field == _growth);
        Assert.Equal("Earlier · plant 2", growth.PositionLabel(growth.Readings[0]));
        Assert.Equal("Whole block · 3", growth.ReadingLabel(growth.Readings[1]));
        var pest = rows.Single(r => r.Field == _pest);
        Assert.Equal("Plant 1 · 0", pest.ReadingLabel(pest.Readings[0]));
        Assert.True(pest.CanAdd);
        Assert.True(rows.Single(r => r.Block.Id == 9).CanAdd);
        Assert.False(growth.CanAdd);
    }

    [Fact]
    public void Add_targets_surveyed_plants_and_keeps_growth_unique_across_plant_count_changes()
    {
        Assert.Equal(new[] { 4 }, MultiCropFields.AvailablePlants(_block,_growth,[]));
        Assert.Empty(MultiCropFields.AvailablePlants(_block,_growth,[Reading(1,2,10,0)]));
        Assert.Equal(new[] { 1,3,4 }, MultiCropFields.AvailablePlants(_block,_pest,[Reading(1,2,11,0)]));
        Assert.Empty(MultiCropFields.AvailablePlants(_block with { Included=false },_pest,[]));
    }

    [Fact]
    public void Plant_uses_template_order_and_only_sends_changed_readings_with_one_reason()
    {
        var optional = _pest with { Id=12, Standard=false };
        var note = new MultiCropFieldDefinition(0,"Plant note","Field notes","","note",null,null,null,null,true);
        var sheet = new MultiCropFieldSheet { Version=new(2026,12,9), Blocks=[_block], Fields=[optional,_growth,_pest,note],
            Readings=[Reading(1,1,10,2),Reading(2,3,10,3),Reading(3,2,11,0),Reading(4,1,12,1)] };
        var draft = new MultiCropPlantDraft(sheet,_block,2);
        Assert.Equal(new[]{12,10,11,0},draft.Rows.Select(r => r.Field.Id));
        Assert.False(draft.Rows[0].Visible);
        Assert.False(draft.Dirty);
        Assert.Equal("0",draft.Rows[2].Value);
        draft.Rows[1].Value="4";
        draft.Rows[3].Value=" Leaf checked ";
        Assert.False(draft.CanSave);
        draft.Reason=" Verified in field ";
        Assert.True(draft.CanSave);
        var change=draft.ToChange();
        Assert.Equal((7,2,sheet.Version,"Verified in field"),(change.BlockId,change.PlantNo,change.SurveyVersion,change.Reason));
        Assert.Collection(change.Changes,
            r => Assert.Equal((3,10,2,"4",sheet.Readings[1].Version),(r.StoragePlantNo,r.FieldId,r.ReadingId,r.Value,r.RowVersion)),
            r => Assert.Equal((2,0,0,"Leaf checked",""),(r.StoragePlantNo,r.FieldId,r.ReadingId,r.Value,r.RowVersion)));
    }

    [Fact]
    public void Historical_growth_is_distinct_from_current_growth_and_saved_with_plant_changes()
    {
        var sheet=new MultiCropFieldSheet { Fields=[_growth,_pest],
            Readings=[Reading(1,1,10,1),Reading(2,3,10,2),Reading(3,1,11,4)] };
        var draft=new MultiCropPlantDraft(sheet,_block,1) { Reason="Checked paper sheet" };
        var historical=Assert.Single(draft.Rows,r => r.EarlierGrowth);
        historical.Value="2";
        draft.Rows.Single(r => r.Field==_pest).Value="0";
        Assert.Collection(draft.ToChange().Changes,
            r => Assert.Equal((1,1,true),(r.StoragePlantNo,r.ReadingId,r.EarlierGrowth)),
            r => Assert.Equal((1,3,false),(r.StoragePlantNo,r.ReadingId,r.EarlierGrowth)));
        Assert.DoesNotContain(new MultiCropPlantDraft(sheet,_block,2).Rows,r => r.EarlierGrowth);
    }

    [Fact]
    public void Existing_optional_and_duplicate_readings_stay_editable_and_removal_is_explicit()
    {
        var sheet=new MultiCropFieldSheet { Fields=[_pest with { Standard=false },_growth],
            Readings=[Reading(1,2,11,0),Reading(2,2,11,3)] };
        var draft=new MultiCropPlantDraft(sheet,_block,2) { Reason="Verified" };
        Assert.All(draft.Rows,r => Assert.True(r.Visible));
        Assert.Equal(4,draft.Rows[2].StoragePlantNo);
        draft.Rows[0].Value="";
        Assert.False(draft.CanSave);
        draft.Rows[0].Remove=true;
        var change=Assert.Single(draft.ToChange().Changes);
        Assert.True(draft.CanSave);
        Assert.True(change.Remove);
        Assert.Equal(1,change.ReadingId);
        Assert.Null(change.Value);
        var historical=new MultiCropPlantDraft(sheet,_block with { Included=false },2);
        Assert.All(historical.Rows,r => Assert.NotNull(r.Saved));
    }

    [Fact]
    public void Choice_codes_dates_and_absence_display_distinctly()
    {
        var choice = _pest with { Kind="dr",ValueList="LIST:0|None,1|Present" };
        Assert.Equal("None",choice.Display("0"));
        Assert.Equal("Not recorded",choice.Display(null));
        Assert.Equal("historical",choice.Display("historical"));
        Assert.Equal("09 Dec 2026",(_pest with {Kind="date"}).Display("2026-12-09T00:00:00"));
    }
}
