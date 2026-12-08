using System.Reflection;
using ApiModels;
using MetaGrow.Web.Components.Pages;

namespace MetaGrow.Web.Tests;

public class CropSelectionTests
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly CropType First = new() { CropTypeId = 1, CropTypeName = "Corn" };
    private static readonly CropType Second = new() { CropTypeId = 2, CropTypeName = "Banana" };

    [Fact]
    public async Task BrowsingSwitchesImmediatelyWithoutConfirmation()
    {
        var (page, dialog) = Setup();
        await Select(page, First);
        await Select(page, Second);
        Assert.Equal(2, Editor(page).CropTypeId);
        Assert.Equal(0, dialog.Calls);
        Assert.False((bool)typeof(CropTypes).GetProperty("HasUnsavedChanges", Hidden)!.GetValue(page)!);
    }

    [Theory]
    [InlineData(true, 2)]
    [InlineData(false, 1)]
    public async Task UnsavedChangesRequireDiscardDecision(bool discard, int expected)
    {
        var (page, dialog) = Setup();
        dialog.Answer = discard;
        await Select(page, First);
        Editor(page).CropTypeName = "Sweet Corn";
        await Select(page, Second);
        Assert.Equal(expected, Editor(page).CropTypeId);
        Assert.Equal(1, dialog.Calls);
        if (!discard) Assert.Equal("Sweet Corn", Editor(page).CropTypeName);
        Assert.Equal("Corn", First.CropTypeName);
    }

    [Fact]
    public async Task ClickingCurrentCropDoesNotResetDraft()
    {
        var (page, dialog) = Setup();
        await Select(page, First);
        Editor(page).ParentCropTypeId = 3;
        await Select(page, First);
        Assert.Equal(3, Editor(page).ParentCropTypeId);
        Assert.Equal(0, dialog.Calls);
    }

    private static (CropTypes, TestConfirmationDialog) Setup()
    {
        var page = new CropTypes();
        var dialog = new TestConfirmationDialog();
        typeof(CropTypes).GetField("_confirmation", Hidden)!.SetValue(page, dialog);
        return (page, dialog);
    }
    private static CropType Editor(CropTypes page) => (CropType)typeof(CropTypes).GetField("_editor", Hidden)!.GetValue(page)!;
    private static Task Select(CropTypes page, CropType crop) => (Task)typeof(CropTypes).GetMethod("RequestEditAsync", Hidden)!.Invoke(page, [crop])!;
}
