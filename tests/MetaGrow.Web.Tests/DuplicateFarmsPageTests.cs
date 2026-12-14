using System.Reflection;
using System.Security.Claims;
using ApiModels;
using DevExpress.Blazor;
using Metagen.Shared.Services;
using MetaGrow.Web.Components.Pages;
using MetaGrow.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace MetaGrow.Web.Tests;

public class DuplicateFarmsPageTests
{
    private const BindingFlags _hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    [Fact]
    public async Task ExactPairShowsRelatedNamesWithoutScoringThem()
    {
        var html = await RenderAsync();
        Assert.Contains("1 pair", html);
        Assert.Contains("TW Morrow PTY LTD", html);
        Assert.Contains("John Morrow, Michael Morrow", html);
        Assert.Contains("Show all with Morrow", html);
        Assert.DoesNotContain("Other farms matching your search", html);
    }

    [Fact]
    public async Task NameSearchShowsFourRecordsWithOnlyOneMergeSuggestion()
    {
        var html = await RenderAsync(" morROW ");
        Assert.Contains("1 pair", html);
        Assert.Contains("TW Morrow PTY LTD", html);
        var names = html[html.IndexOf("Other farms matching your search", StringComparison.Ordinal)..];
        Assert.Contains("John Morrow", names);
        Assert.Contains("Michael Morrow", names);
        Assert.DoesNotContain("TW Morrow", names);
        Assert.DoesNotContain("Delete property", names);
        Assert.DoesNotContain("Safety check unavailable", names);
    }

    [Fact]
    public async Task SearchCanFindAnUnpairedFarmAndRespectsFilters()
    {
        var single = await RenderAsync("John");
        Assert.Contains("John Morrow", single);
        Assert.DoesNotContain("No candidates match", single);
        Assert.DoesNotContain("Michael Morrow", single);

        var filtered = await RenderAsync("Morrow", confidence: "Very high");
        Assert.Contains("TW Morrow PTY LTD", filtered);
        Assert.DoesNotContain("John Morrow", filtered);
        Assert.DoesNotContain("Other farms matching your search", filtered);
    }

    [Theory]
    [InlineData(null, "/farms/duplicates")]
    [InlineData(" Morrow ", "/farms/duplicates?name=Morrow")]
    [InlineData("A & B", "/farms/duplicates?name=A%20%26%20B")]
    public void FarmSetupCarriesTheCurrentSearch(string? search, string expected)
    {
        var page = new Farms();
        var navigation = new TestNavigation();
        typeof(Farms).GetProperty("Navigation", _hidden)!.SetValue(page, navigation);
        typeof(Farms).GetField("_propertyFilter", _hidden)!.SetValue(page, search);
        typeof(Farms).GetMethod("OpenDuplicateFarms", _hidden)!.Invoke(page, null);
        Assert.Equal(expected, navigation.Destination);
    }

    private static async Task<string> RenderAsync(string? search = null, string confidence = "All")
    {
        var collection = new ServiceCollection().AddLogging();
        collection.AddDevExpressBlazor();
        collection.AddSingleton<NavigationManager, TestNavigation>();
        collection.AddSingleton<AuthenticationStateProvider, TestIdentity>();
        collection.AddSingleton(DispatchProxy.Create<IJSRuntime, MultiCropSetupTests.UnusedApi>());
        collection.AddSingleton(DispatchProxy.Create<ITgsApiService, MultiCropSetupTests.UnusedApi>());
        collection.AddSingleton<IStringSimilarityService, StringSimilarityService>();
        collection.AddSingleton(new PropertyDeletionApiClient(null!, null!, null!, null!));
        collection.AddSingleton(new PropertyMergeApiClient(null!, null!, null!, null!));
        await using var services = collection.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var page = await renderer.RenderComponentAsync<LoadedReview>(ParameterView.FromDictionary(
                new Dictionary<string, object?> { ["Search"] = search, ["Confidence"] = confidence }));
            return page.ToHtmlString();
        });
    }

    // Render the real page and matcher with in-memory records, without starting either API.
    public class LoadedReview : DuplicateFarms
    {
        [Parameter] public string? Search { get; set; }
        [Parameter] public string Confidence { get; set; } = "All";

        protected override Task OnInitializedAsync()
        {
            var farms = new[] { "John Morrow", "Michael Morrow", "TW Morrow", "TW Morrow PTY LTD", "Other Farm" }
                .Select((name, index) => new Property { PropertyId = index + 1, PropertyName = name, IsActive = true })
                .ToList();
            Set("_properties", farms);
            Set("_candidates", new StringSimilarityService().FindPotentialDuplicateProperties(farms));
            Set("_nameFilter", Search);
            Set("_confidenceFilter", Confidence);
            Set("_isReviewer", true);
            Set("_loading", false);
            return Task.CompletedTask;
        }

        private void Set(string field, object? value) =>
            typeof(DuplicateFarms).GetField(field, _hidden)!.SetValue(this, value);
    }

    private sealed class TestIdentity : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() =>
            Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity())));
    }

    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("https://localhost/", "https://localhost/farms/duplicates");
        public string? Destination { get; private set; }
        protected override void NavigateToCore(string uri, bool forceLoad) => Destination = uri;
    }
}
