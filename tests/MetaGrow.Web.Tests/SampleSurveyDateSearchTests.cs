using System.Reflection;
using ApiModels;
using System.Text.Json;
using MetaGrow.Shared;
using MetaGrow.Web.Components.Pages;
using MetaGrow.Web.Services;
using Microsoft.AspNetCore.Components.Authorization;
using Metagen.Shared.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace MetaGrow.Web.Tests;

public sealed class SampleSurveyDateSearchTests
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    [Fact]
    public async Task Rapid_typing_searches_only_the_last_complete_range_and_blur_does_not_repeat_it()
    {
        var (page, api) = CreatePage();
        using (page)
        {
            var first = Input(page, "01/09/2026");
            Assert.Empty(api.Calls);
            var second = Input(page, "02/09/2026");
            await Task.WhenAll(first, second);
            Assert.Equal((new DateTime(2026, 9, 2), new DateTime(2026, 10, 7)), Assert.Single(api.Calls));
            Set(page, "_startDate", new DateTime(2026, 9, 2));
            await Call(page, "DateChangedAsync", true);
            Assert.Single(api.Calls);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("01/09/202")]
    [InlineData("31/09/2026")]
    [InlineData("10/08/2026", "09/08/2026")]
    public async Task Incomplete_invalid_or_reversed_dates_cancel_pending_search(string start, string end = "07/10/2026")
    {
        var (page, api) = CreatePage();
        using (page)
        {
            var pending = Input(page, "01/09/2026");
            Set(page, "_endDateInput", end);
            await Input(page, start);
            await pending;
            Assert.Empty(api.Calls);
            Assert.NotNull(Get(page, "_dateValidationMessage"));
        }
    }

    [Fact]
    public async Task Calendar_selection_searches_and_disposal_cancels_pending_search()
    {
        var (page, api) = CreatePage();
        Set(page, "_startDate", new DateTime(2026, 9, 5));
        await Call(page, "DateChangedAsync", true);
        Assert.Equal(new DateTime(2026, 9, 5), Assert.Single(api.Calls).Start);
        var pending = Input(page, "06/09/2026");
        page.Dispose();
        await pending;
        Assert.Single(api.Calls);
    }

    [Fact]
    public async Task Returning_to_loaded_dates_restores_applied_range_without_another_query()
    {
        var (page, api) = CreatePage();
        using (page)
        {
            await Input(page, "01/09/2026");
            // A superseded request may have applied a different range before it completed.
            Set(page, "_appliedStartDate", new DateTime(2026, 9, 2));
            await Input(page, "01/09/2026");
            Assert.Single(api.Calls);
            Assert.Equal(new DateTime(2026, 9, 1), Get(page, "_appliedStartDate"));
        }
    }

    [Fact]
    public async Task Superseded_response_cannot_replace_results_even_when_the_new_date_is_incomplete()
    {
        var (page, api) = CreatePage();
        using (page)
        {
            var oldResults = new List<SampleSurveySummaryDto>();
            Set(page, "_surveys", oldResults);
            api.Response = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var pending = Input(page, "01/09/2026");
            await api.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Input(page, "02/09/202");
            api.Response.SetResult([new() { SurveyId = 123, NutritionSampleCount = 1 }]);
            await pending;
            Assert.Same(oldResults, Get(page, "_surveys"));
        }
    }

    [Fact]
    public async Task Further_searches_keep_new_filters_instead_of_forcing_the_old_return_survey_into_view()
    {
        var (page, api) = CreatePage();
        using (page)
        {
            page.RequestedSurveyId = 6736;
            Set(page, "_revealedSurveyId", 6736);
            Set(page, "_propertySearch", "Other farm");
            api.Response = new(TaskCreationOptions.RunContinuationsAsynchronously);
            api.Response.SetResult([
                new() { SurveyId = 6736, PropertyName = "Reinaudo", NutritionSampleCount = 1 },
                new() { SurveyId = 7000, PropertyName = "Other farm", NutritionSampleCount = 1 }]);
            await Input(page, "01/09/2026");
            Assert.Equal("Other farm", Get(page, "_propertySearch"));
            var visible = (IReadOnlyList<SampleSurveySummaryDto>)typeof(Samples).GetProperty("FilteredSurveys", Hidden)!.GetValue(page)!;
            Assert.Equal(7000, Assert.Single(visible).SurveyId);
            Assert.Equal(true, Get(page, "_templatesUnavailable"));
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Complete_typed_To_dates_clear_the_warning_before_blur(int days)
    {
        var (page, api) = CreatePage();
        using (page)
        {
            var today = DateTime.Today;
            Set(page, "_startDate", today.AddMonths(-1));
            Set(page, "_endDate", today.AddDays(-1));
            Assert.Equal(true, typeof(Samples).GetProperty("EndDateIsPast", Hidden)!.GetValue(page));
            var changed = Call(page, "DateInputAsync", new ChangeEventArgs
                { Value = today.AddDays(days).ToString("d/M/yyyy", System.Globalization.CultureInfo.InvariantCulture) }, false);
            // Check synchronously while the debounced request is still pending: no blur event is needed.
            Assert.Equal(false, typeof(Samples).GetProperty("EndDateIsPast", Hidden)!.GetValue(page));
            await changed;
            Assert.Equal(today.AddDays(days), Assert.Single(api.Calls).End);
        }
    }

    [Fact]
    public async Task Clear_filters_resets_dates_and_every_filter_saves_cookies_and_refreshes_results()
    {
        var (page, api) = CreatePage();
        using (page)
        {
            page.RequestedSurveyId = 6736;
            page.RequestedSurveyDate = new(2025, 9, 16);
            Set(page, "_highlightedSurveyId", 6736);
            Set(page, "_startDateInput", "16/09/202");
            Set(page, "_endDateInput", "16/09/2025");
            Set(page, "_propertySearch", "Reinaudo");
            Set(page, "_agronomistId", 12);
            Set(page, "_cropSearch", "Banana");
            Set(page, "_workflow", "At lab");
            Set(page, "_labId", 3);
            Set(page, "_soilReportTemplate", "Horticulture");
            var expected = SampleSurveyFilterPreferences.CreateDefault(DateTime.Today);
            await Call(page, "ClearResultFiltersAsync");
            var cookies = (NoopJs)typeof(Samples).GetProperty("JS", Hidden)!.GetValue(page)!;
            Assert.Equal(expected, JsonSerializer.Deserialize<SampleSurveyFilterPreferences>(cookies.Saved!));
            Assert.Equal((expected.StartDate, expected.EndDate), Assert.Single(api.Calls));
            Assert.Equal(expected.StartDate, Get(page, "_startDate"));
            Assert.Equal(expected.EndDate, Get(page, "_endDate"));
            Assert.Null(Get(page, "_startDateInput")); Assert.Null(Get(page, "_endDateInput"));
            Assert.Null(Get(page, "_highlightedSurveyId"));
            Assert.Equal(false, typeof(Samples).GetProperty("EndDateIsPast", Hidden)!.GetValue(page));
            // Reopening restores the actual reset values rather than the earlier historical search.
            using var reopened = new Samples();
            typeof(Samples).GetProperty("JS", Hidden)!.SetValue(reopened, cookies);
            await Call(reopened, "RestoreFiltersAsync");
            Assert.Equal(expected.StartDate, Get(reopened, "_startDate"));
            Assert.Equal(expected.EndDate, Get(reopened, "_endDate"));
            Assert.Null(Get(reopened, "_propertySearch"));
        }
    }

    [Fact]
    public async Task Clear_filters_cancels_a_pending_historical_date_search()
    {
        var (page, api) = CreatePage();
        using (page)
        {
            var pending = Input(page, "01/09/2025");
            await Call(page, "ClearResultFiltersAsync");
            await pending;
            var expected = SampleSurveyFilterPreferences.CreateDefault(DateTime.Today);
            Assert.Equal((expected.StartDate, expected.EndDate), Assert.Single(api.Calls));
        }
    }

    private static (Samples Page, SearchApi Api) CreatePage()
    {
        var page = new Samples();
        var api = DispatchProxy.Create<ITgsApiService, SearchApi>();
        typeof(Samples).GetProperty("TgsApi", Hidden)!.SetValue(page, api);
        typeof(Samples).GetProperty("_soilReports", Hidden)!.SetValue(page, new SoilReportApiClient(null!, new UnavailableReportIdentity(), null!));
        typeof(Samples).GetProperty("JS", Hidden)!.SetValue(page, new NoopJs());
        Set(page, "_startDate", new DateTime(2026, 7, 7));
        Set(page, "_endDate", new DateTime(2026, 10, 7));
        return (page, (SearchApi)api);
    }

    private static Task Input(Samples page, string value) => Call(page, "DateInputAsync", new ChangeEventArgs { Value = value }, true);
    private static Task Call(Samples page, string method, params object[] args) => (Task)typeof(Samples).GetMethod(method, Hidden)!.Invoke(page, args)!;
    private static void Set(Samples page, string field, object value) => typeof(Samples).GetField(field, Hidden)!.SetValue(page, value);
    private static object? Get(Samples page, string field) => typeof(Samples).GetField(field, Hidden)!.GetValue(page);

    public class SearchApi : DispatchProxy
    {
        public List<(DateTime Start, DateTime End)> Calls { get; } = [];
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<List<SampleSurveySummaryDto>?>? Response { get; set; }
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name != "GetSampleSurveySummaries") throw new NotSupportedException(method.Name);
            Calls.Add(((DateTime)args![0]!, (DateTime)args[1]!));
            Started.TrySetResult();
            return Response?.Task ?? Task.FromResult<List<SampleSurveySummaryDto>?>([]);
        }
    }

    // A temporary report lookup failure must leave the finder, property search and return navigation usable.
    private sealed class UnavailableReportIdentity : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() => throw new InvalidOperationException("Session unavailable");
    }

    private sealed class NoopJs : IJSRuntime
    {
        public string? Saved { get; private set; }
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
        {
            if (identifier == "metaGrowFilterPreferences.set") Saved = (string)args![1]!;
            if (identifier == "metaGrowFilterPreferences.get") return ValueTask.FromResult((TValue)(object?)Saved!);
            return ValueTask.FromResult(default(TValue)!);
        }
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) => InvokeAsync<TValue>(identifier, args);
    }
}
