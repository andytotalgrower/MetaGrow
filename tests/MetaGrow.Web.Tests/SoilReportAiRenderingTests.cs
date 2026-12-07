using DevExpress.Blazor;
using MetaGrow.Shared.Models;
using MetaGrow.Web.Components.Shared;
using MetaGrow.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using System.Text.RegularExpressions;

namespace MetaGrow.Web.Tests;

public sealed class SoilReportAiRenderingTests
{
    [Fact]
    public async Task Automatic_advice_is_online_only_and_never_changes_the_saved_or_printed_content()
    {
        var collection = new ServiceCollection().AddLogging(); collection.AddDevExpressBlazor();
        collection.AddSingleton<NavigationManager, TestNavigation>(); collection.AddSingleton<IJSRuntime, NoJavaScript>();
        await using var services = collection.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var document = new SoilReportDocument { Status = "Awaiting QA" };
        var draft = new List<SoilReportAction> { new() { Title = "Summary", Text = "Constructive unsaved summary" } };
        var html = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<SoilReportView>(
            ParameterView.FromDictionary(new Dictionary<string, object?> { ["Document"] = document, ["KeyActionDraft"] = draft,
                ["CanSuggestKeyActions"] = true }))).ToHtmlString());
        Assert.Single(Regex.Matches(html, "Constructive unsaved summary"));
        Assert.Contains("AI-generated draft actions", html); Assert.Contains(">Suggestions<", html);
        Assert.Contains("icon-ai", html);
        var printed = html[html.IndexOf("class=\"printed-report\"", StringComparison.Ordinal)..];
        Assert.DoesNotContain("Constructive unsaved summary", printed); Assert.DoesNotContain(">Suggestions<", printed);
        Assert.Empty(document.Actions);
    }

    [Fact]
    public async Task Rendering_suggestion_controls_does_not_contact_the_api_or_mutate_advice()
    {
        var collection = new ServiceCollection().AddLogging();
        collection.AddDevExpressBlazor(); collection.AddSingleton<NavigationManager, TestNavigation>();
        collection.AddSingleton<IJSRuntime, NoJavaScript>();
        // Missing transports deliberately make any accidental automatic API call fail this render.
        collection.AddSingleton(new SoilReportApiClient(null!, null!, null!));
        await using var services = collection.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var draft = new SoilReportEdit { Actions = [new() { Title = "Manual", Text = "Keep existing advice" }] };
        var html = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<SoilReportAiActions>(
            ParameterView.FromDictionary(new Dictionary<string, object?> { ["SurveyId"] = 10, ["Draft"] = draft }))).ToHtmlString());
        Assert.Contains(">Suggestions<", html); Assert.Contains("Test OpenAI connection", html);
        // Both the generator and development-only connection check share the same AI identity.
        Assert.Equal(2, Regex.Matches(html, "icon-ai").Count);
        Assert.Contains("Review the supporting facts", html); Assert.Equal("Manual", Assert.Single(draft.Actions).Title);
    }

    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("https://localhost/", "https://localhost/soil-report/10");
        protected override void NavigateToCore(string uri, bool forceLoad) { }
    }
    private sealed class NoJavaScript : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => ValueTask.FromResult(default(TValue)!);
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) => ValueTask.FromResult(default(TValue)!);
    }
}
