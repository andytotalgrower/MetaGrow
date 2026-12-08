using ApiModels;
using MetaGrow.Shared;

namespace MetaGrow.Web.Tests;

public sealed class SampleSurveyFilterTests
{
    private static readonly SampleSurveySummaryDto[] Surveys =
    [
        new()
        {
            SurveyId = 1,
            SurveyDate = new DateTime(2026, 8, 10),
            PropertyName = "River Farm",
            CropNames = "Sugarcane",
            AgronomistId = 10,
            MetagenSampleCount = 2,
            MetagenWorkflowName = "At lab",
            Laboratories = [new() { Id = 6, Name = "Metagen" }],
            TestTypes = [new() { Id = 101, Name = "DNA" }]
        },
        new()
        {
            SurveyId = 2,
            SurveyDate = new DateTime(2026, 8, 11),
            PropertyName = "Hill Farm",
            CropNames = "Fallow, Sweet Corn",
            AgronomistId = 20,
            MetagenSampleCount = 1,
            NutritionSampleCount = 3,
            MetagenWorkflowName = "Complete, Sent to Client",
            NutritionWorkflowName = "Ready for agronomist",
            Laboratories = [new() { Id = 2, Name = "Nutrient Advantage" }, new() { Id = 6, Name = "Metagen" }],
            TestTypes = [new() { Id = 202, Name = "Soil" }]
        }
    ];

    [Fact]
    public void Apply_FiltersOneSurveyRowByCropWorkflowLabAndExactTemplate()
    {
        Assert.Equal([2], SampleSurveyFilter.Apply(Surveys, null, null, "  CoR  ", null, null, null).Select(item => item.SurveyId));
        Assert.Empty(SampleSurveyFilter.Apply(Surveys, "river", null, "corn", null, null, null));
        var names = new Dictionary<int, string> { [1] = "Horticulture", [2] = "Intensive Horticulture" };
        Assert.Equal([1], SampleSurveyFilter.Apply(Surveys, "river", 10, "cane", "At lab", 6, "Horticulture", names).Select(item => item.SurveyId));
        Assert.Equal([2], SampleSurveyFilter.Apply(Surveys, null, null, null, null, null, "Intensive Horticulture", names).Select(item => item.SurveyId));
        Assert.Equal([1], SampleSurveyFilter.Apply(Surveys, null, null, null, null, null, "Horticulture", names).Select(item => item.SurveyId));
        Assert.Empty(SampleSurveyFilter.Apply(Surveys, null, null, null, null, 2, "Horticulture", names));
    }

    [Fact]
    public void FinderVisibility_HidesMetagenOnlyAndKeepsMixedSurveys()
    {
        Assert.False(SampleSurveyFilter.IsVisibleOnFinder(Surveys[0]));
        Assert.True(SampleSurveyFilter.IsVisibleOnFinder(Surveys[1]));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void CanImportLabData_HidesImportAfterResultsAreLoaded(bool hasImportedLabData, bool expected)
    {
        var survey = new SampleSurveySummaryDto { HasImportedLabData = hasImportedLabData };

        Assert.Equal(expected, SampleSurveyFilter.CanImportLabData(survey));
    }

    [Fact]
    public void Old_category_cookie_keeps_the_property_and_leaves_the_crop_blank()
    {
        var preferences = System.Text.Json.JsonSerializer.Deserialize<SampleSurveyFilterPreferences>(
            """{"StartDate":"2026-09-01","EndDate":"2026-12-01","PropertySearch":"River","Category":"Chemistry"}""")!;
        Assert.True(preferences.HasValidDateRange);
        Assert.Equal("River", preferences.PropertySearch);
        Assert.Null(preferences.CropSearch);
    }

    [Fact]
    public void Preferences_DefaultToPreviousThreeMonths()
    {
        var preferences = SampleSurveyFilterPreferences.CreateDefault(new DateTime(2026, 8, 13, 9, 0, 0));
        Assert.Equal(new DateTime(2026, 5, 13), preferences.StartDate);
        Assert.Equal(new DateTime(2026, 8, 13), preferences.EndDate);
        Assert.True(preferences.HasValidDateRange);
    }

    [Theory]
    [InlineData("In transit", "status-in-transit")]
    [InlineData("At lab", "status-at-lab")]
    [InlineData("Ready for agronomist", "status-ready")]
    [InlineData("Complete, Sent to Client", "status-completed")]
    public void StatusBadgeClass_MapsOperationalStates(string status, string expected) =>
        Assert.Equal(expected, SampleSurveyFilter.StatusBadgeClass(status));
}
