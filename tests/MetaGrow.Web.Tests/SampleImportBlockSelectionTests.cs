using System.Collections;
using System.Reflection;
using MetaGrow.Web.Components.Pages;
using MetaGrow.Web.Models;
using MetaGrow.Web.Services;

namespace MetaGrow.Web.Tests;

public sealed class SampleImportBlockSelectionTests
{
    [Fact]
    public void New_property_supplies_the_hidden_district()
    {
        var page = new Farms();
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(Farms).GetMethod("NewProperty", hidden)!.Invoke(page, null);
        var property = Assert.IsType<ApiModels.Property>(typeof(Farms).GetField("_property", hidden)!.GetValue(page));
        Assert.Equal(1, property.DistrictId);
    }

    [Fact]
    public void Bulk_creation_preserves_saved_blocks_and_individual_overrides()
    {
        var entry = new SampleGenerationQueueEntry();
        entry.Mappings.AddRange([
            new() { RawBlockName = "North", BlockKey = "mcs:7" },
            new() { RawBlockName = " South " },
            new() { RawBlockName = "East" }
        ]);
        ImportBlockRow.ProposeMissing(entry.Mappings, "mcs", 11);
        var east = entry.Mappings[2];
        east.NewType = "banana";
        east.NewBlock!.Name = "East 1";
        ImportBlockRow.ProposeMissing(entry.Mappings, "mcs", 42);
        var rows = entry.ToRequest().Mappings;
        Assert.Equal(7, rows[0].BlockId);
        Assert.Null(rows[0].NewBlock);
        Assert.Equal("South", rows[1].NewBlock?.Name);
        Assert.Equal(11, rows[1].NewBlock?.CropTypeId);
        Assert.Equal("banana", rows[2].BlockType);
        Assert.Equal("East 1", rows[2].NewBlock?.Name);
        Assert.Equal(0, rows[2].BlockId);
        Assert.False(entry.HasDuplicateBlocks);
        east.NewBlock.Name = "south";
        Assert.True(entry.HasDuplicateBlocks);
    }

    [Fact]
    public void Queued_files_only_share_proposals_with_matching_name_type_and_crop()
    {
        var first = new ImportBlockRow { RawBlockName = "East" };
        var next = new ImportBlockRow { RawBlockName = " east " };
        first.Propose("mcs", 3);
        next.Propose("mcs", 3);
        Assert.True(first.MatchesDraft(next));
        next.NewBlock!.CropTypeId = 4;
        Assert.False(first.MatchesDraft(next));
        next.NewType = "banana";
        Assert.False(first.MatchesDraft(next));
        next.NewBlock.Name = "";
        Assert.False(next.Ready);
    }

    [Theory]
    [InlineData(typeof(SampleImportPlaceholder), "mcs:1", "mcs:1", true)]
    [InlineData(typeof(SampleImportPlaceholder), "mcs:1", "banana:1", true)]
    [InlineData(typeof(SampleImportPlaceholder), "mcs:1", "mcs:2", false)]
    [InlineData(typeof(SampleImportPlaceholder), "", "", false)]
    [InlineData(typeof(SampleSoilSurveyGenerator), "mcs:1", "mcs:1", true)]
    [InlineData(typeof(SampleSoilSurveyGenerator), "mcs:1", "banana:1", true)]
    [InlineData(typeof(SampleSoilSurveyGenerator), "mcs:1", "mcs:2", false)]
    [InlineData(typeof(SampleSoilSurveyGenerator), "", "", false)]
    public void Duplicate_block_validation_matches_production(Type pageType, string first, string second, bool expected)
    {
        var page = Activator.CreateInstance(pageType)!;
        var field = pageType.GetField("_mappingRows", BindingFlags.NonPublic | BindingFlags.Instance);
        var mappings = pageType.GetProperty("_mappingRows", BindingFlags.NonPublic | BindingFlags.Instance);
        var rows = (IList)(field?.GetValue(page) ?? mappings!.GetValue(page))!;
        var rowType = (field?.FieldType ?? mappings!.PropertyType).GetGenericArguments()[0];
        foreach (var key in new[] { first, second })
        {
            var row = Activator.CreateInstance(rowType)!;
            rowType.GetProperty("BlockKey")!.SetValue(row, key);
            rows.Add(row);
        }
        var property = pageType.GetProperty("HasDuplicateBlocks", BindingFlags.NonPublic | BindingFlags.Instance)!;
        Assert.Equal(expected, property.GetValue(page));
    }
}
