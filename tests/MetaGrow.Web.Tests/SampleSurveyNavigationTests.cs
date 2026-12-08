using System.Reflection;
using System.Text.Json;
using MetaGrow.Shared;
using MetaGrow.Web.Components.Pages;
using MetaGrow.Web.Services;
using Microsoft.JSInterop;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace MetaGrow.Web.Tests;

public sealed class SampleSurveyNavigationTests
{
    private const BindingFlags _hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    [Fact]
    public void Return_link_carries_the_survey_date_without_locale_dependent_formatting()
    {
        Assert.Equal("/surveys/samples?surveyId=6796&surveyDate=2025-06-17", SampleSurveyNavigation.FinderUrl(6796, new(2025, 6, 17)));
        Assert.Equal("/surveys/samples?surveyId=6796", SampleSurveyNavigation.FinderUrl(6796, null));
    }

    [Fact]
    public async Task Return_to_an_older_survey_restores_list_context_and_widens_dates_to_include_it()
    {
        using var page = new Samples { RequestedSurveyId = 6796, RequestedSurveyDate = new(2025, 6, 17) };
        var saved = new SampleSurveyFilterPreferences(new(2026, 9, 1), new(2026, 12, 1), "Example farm", null, null, null, null, null);
        var script = new SavedFiltersJs(JsonSerializer.Serialize(saved));
        typeof(Samples).GetProperty("JS", _hidden)!.SetValue(page, script);
        await (Task)typeof(Samples).GetMethod("RestoreFiltersAsync", _hidden)!.Invoke(page, null)!;
        typeof(Samples).GetMethod("ApplyReturnSurveyDates", _hidden)!.Invoke(page, null);
        Assert.Equal(new DateTime(2025, 6, 17), typeof(Samples).GetField("_appliedStartDate", _hidden)!.GetValue(page));
        Assert.Equal(saved.EndDate, typeof(Samples).GetField("_appliedEndDate", _hidden)!.GetValue(page));
        Assert.Equal("Example farm", typeof(Samples).GetField("_propertySearch", _hidden)!.GetValue(page));
        Assert.Equal(1, script.Reads);
    }

    [Fact]
    public async Task Ordinary_visits_restore_all_saved_search_and_filter_values()
    {
        using var page = new Samples();
        var saved = new SampleSurveyFilterPreferences(new(2025, 9, 1), new(2025, 9, 30), "Reinaudo", 12, "Potato", "At lab", 3, "Horticulture");
        var script = new SavedFiltersJs(JsonSerializer.Serialize(saved));
        typeof(Samples).GetProperty("JS", _hidden)!.SetValue(page, script);
        await (Task)typeof(Samples).GetMethod("RestoreFiltersAsync", _hidden)!.Invoke(page, null)!;
        Assert.Equal(1, script.Reads);
        // Saving again exercises the same complete cookie used by every control's change handler.
        await (Task)typeof(Samples).GetMethod("SaveFiltersAsync", _hidden)!.Invoke(page, null)!;
        Assert.Equal(saved, JsonSerializer.Deserialize<SampleSurveyFilterPreferences>(script.Saved!));
        Assert.Equal(1, script.Writes);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("invalid cookie")]
    [InlineData("{}")]
    [InlineData("{\"StartDate\":\"2026-12-01\",\"EndDate\":\"2025-09-01\"}")]
    public async Task Missing_or_invalid_cookie_uses_a_valid_default_range(string? saved)
    {
        using var page = new Samples();
        typeof(Samples).GetProperty("JS", _hidden)!.SetValue(page, new SavedFiltersJs(saved));
        await (Task)typeof(Samples).GetMethod("RestoreFiltersAsync", _hidden)!.Invoke(page, null)!;
        var today = (DateTime)typeof(Samples).GetField("_today", _hidden)!.GetValue(page)!;
        Assert.Equal(today, typeof(Samples).GetField("_appliedEndDate", _hidden)!.GetValue(page));
        Assert.Equal(today.AddMonths(-3), typeof(Samples).GetField("_appliedStartDate", _hidden)!.GetValue(page));
    }

    [Fact]
    public async Task ID_only_return_links_preserve_the_saved_search_dates()
    {
        using var page = new Samples { RequestedSurveyId = 6736 };
        var saved = new SampleSurveyFilterPreferences(new(2025, 9, 1), new(2025, 9, 30), null, null, null, null, null, null);
        typeof(Samples).GetProperty("JS", _hidden)!.SetValue(page, new SavedFiltersJs(JsonSerializer.Serialize(saved)));
        await (Task)typeof(Samples).GetMethod("RestoreFiltersAsync", _hidden)!.Invoke(page, null)!;
        typeof(Samples).GetMethod("ApplyReturnSurveyDates", _hidden)!.Invoke(page, null);
        Assert.Equal(saved.StartDate, typeof(Samples).GetField("_appliedStartDate", _hidden)!.GetValue(page));
        Assert.Equal(saved.EndDate, typeof(Samples).GetField("_appliedEndDate", _hidden)!.GetValue(page));
    }

    [Theory]
    [InlineData(-1, true)]
    [InlineData(0, false)]
    [InlineData(1, false)]
    public void End_date_warning_appears_only_for_dates_before_today(int days, bool expected)
    {
        using var page = new Samples();
        var today = (DateTime)typeof(Samples).GetField("_today", _hidden)!.GetValue(page)!;
        typeof(Samples).GetField("_endDate", _hidden)!.SetValue(page, today.AddDays(days));
        Assert.Equal(expected, typeof(Samples).GetProperty("EndDateIsPast", _hidden)!.GetValue(page));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Old_typed_text_cannot_keep_the_warning_after_the_current_date_moves_to_today_or_later(int days)
    {
        using var page = new Samples();
        var today = (DateTime)typeof(Samples).GetField("_today", _hidden)!.GetValue(page)!;
        typeof(Samples).GetField("_endDate", _hidden)!.SetValue(page, today.AddDays(-1));
        typeof(Samples).GetField("_endDateInput", _hidden)!.SetValue(page, today.AddDays(-1).ToString("d/M/yyyy", System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(true, typeof(Samples).GetProperty("EndDateIsPast", _hidden)!.GetValue(page));
        // A calendar/mask change can update the bound date before its old text-buffer callback completes.
        typeof(Samples).GetField("_endDate", _hidden)!.SetValue(page, today.AddDays(days));
        Assert.Equal(false, typeof(Samples).GetProperty("EndDateIsPast", _hidden)!.GetValue(page));
        typeof(Samples).GetField("_endDateInput", _hidden)!.SetValue(page, "16/09/202");
        Assert.Equal(false, typeof(Samples).GetProperty("EndDateIsPast", _hidden)!.GetValue(page));
    }

    [Fact]
    public async Task Return_highlight_clears_on_interaction_and_does_not_reappear_from_the_same_URL()
    {
        using var page = new Samples { RequestedSurveyId = 6736 };
        await (Task)typeof(Samples).GetMethod("OnParametersSetAsync", _hidden)!.Invoke(page, null)!;
        Assert.Equal(6736, typeof(Samples).GetField("_highlightedSurveyId", _hidden)!.GetValue(page));
        Assert.True(((EventCallback<PointerEventArgs>)typeof(Samples).GetProperty("ReturnHighlightPointerEvent", _hidden)!.GetValue(page)!).HasDelegate);
        typeof(Samples).GetMethod("ClearReturnHighlight", _hidden)!.Invoke(page, null);
        await (Task)typeof(Samples).GetMethod("OnParametersSetAsync", _hidden)!.Invoke(page, null)!;
        Assert.Null(typeof(Samples).GetField("_highlightedSurveyId", _hidden)!.GetValue(page));
        Assert.False(((EventCallback<PointerEventArgs>)typeof(Samples).GetProperty("ReturnHighlightPointerEvent", _hidden)!.GetValue(page)!).HasDelegate);
        Assert.Equal(6736, page.RequestedSurveyId);
    }

    private sealed class SavedFiltersJs(string? _saved) : IJSRuntime
    {
        public int Reads { get; private set; }
        public int Writes { get; private set; }
        public string? Saved => _saved;
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
        {
            if (identifier == "metaGrowFilterPreferences.set")
            {
                _saved = (string)args![1]!;
                Writes++;
                return ValueTask.FromResult(default(TValue)!);
            }
            Reads++;
            return ValueTask.FromResult((TValue)(object?)_saved!);
        }
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) => InvokeAsync<TValue>(identifier, args);
    }
}
