using System.Text.Json;
using ApiModels;

namespace MetaGrow.Web.Tests;

public sealed class SampleSurveyCountTests
{
    [Theory]
    [InlineData(8, 8, 8)]
    [InlineData(3, 21, 21)]
    [InlineData(21, 10, 21)]
    [InlineData(3, null, 3)]
    [InlineData(0, 0, 0)]
    public void Finder_displays_one_total_independent_of_block_matching(int collected, int? imported, int expected)
    {
        // Missing matching information must not affect the single number shown by either finder layout.
        const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
        var survey = new SampleSurveySummaryDto { SurveyId = 7313, SampleCount = collected, ImportedSampleCount = imported };
        Assert.Equal(expected, typeof(MetaGrow.Web.Components.Pages.Samples).GetMethod("SampleCount", hidden)!.Invoke(null, [survey]));
    }

    [Theory]
    [InlineData(3, 3, 21, 21)]
    [InlineData(21, 3, 0, 21)]
    [InlineData(21, 20, 10, 21)]
    [InlineData(21, 21, 21, 21)]
    [InlineData(0, 0, 21, 21)]
    public void Total_includes_imports_and_pending_collected_samples_without_adding_returned_samples_twice(int collected, int mapped, int imported, int total)
    {
        var summary = new SampleSurveySummaryDto { SampleCount = collected, MappedSampleCount = mapped, ImportedSampleCount = imported };
        // Exercise the actual API contract round trip used by both finder presentations.
        var returned = JsonSerializer.Deserialize<SampleSurveySummaryDto>(JsonSerializer.Serialize(summary))!;
        Assert.Equal(mapped, returned.MappedSampleCount);
        Assert.Equal(total, returned.TotalSampleCount);
        Assert.Equal(collected, returned.SampleCount);
    }

    [Fact]
    public void Older_API_payloads_have_an_unknown_total_instead_of_claiming_every_sample_is_mapped()
    {
        var summary = JsonSerializer.Deserialize<SampleSurveySummaryDto>("{\"SampleCount\":3}")!;
        Assert.Null(summary.MappedSampleCount);
        Assert.Null(summary.TotalSampleCount);
    }
}
