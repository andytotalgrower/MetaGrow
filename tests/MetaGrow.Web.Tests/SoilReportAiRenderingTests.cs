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
    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, true, true)]
    public async Task Product_table_direction_is_a_single_numbered_note_only_for_relevant_ai_advice(
        bool hasAi, bool tableVisible, bool positiveRate)
    {
        var collection = new ServiceCollection().AddLogging();
        collection.AddDevExpressBlazor();
        collection.AddSingleton<NavigationManager, TestNavigation>();
        collection.AddSingleton<IJSRuntime, NoJavaScript>();
        await using var services = collection.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var document = new SoilReportDocument
        {
            Blocks = [new() { LabSoilId = 1, Name = "North", Recommendations = [new() { Product = "Lime", Rate = positiveRate ? 25 : 0 }] }],
            Actions = [new() { Title = "Lime", Text = "Apply after harvest. See the product recommendations table.", AiSource = hasAi ? new() : null },
                new() { Title = "Timing", Text = "Retain the moisture qualification. Refer to the product recommendations table for the applicable blocks and rates.", AiSource = hasAi ? new() : null }]
        };
        var sections = new SoilReportSectionPreference();
        sections.SetIncluded(SoilReportSection.BalanceRecommendations, tableVisible);
        foreach (var print in new[] { false, true })
        {
            var html = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<SoilReportContent>(
                ParameterView.FromDictionary(new Dictionary<string, object?> { ["Document"] = document, ["Sections"] = sections, ["PrintLayout"] = print }))).ToHtmlString());
            Assert.Equal(hasAi && tableVisible && positiveRate ? 1 : 0, Regex.Matches(html, "<li[^>]*>Refer to the product recommendations table").Count);
            Assert.Contains("Retain the moisture qualification.", html);
            Assert.Equal(!hasAi, html.Contains("See the product recommendations table."));
            Assert.Contains("Recommendations are expressed in kg/ha.", html);
        }
        // Rendering must not edit the saved action or its audit trail.
        Assert.EndsWith("See the product recommendations table.", document.Actions[0].Text);
    }

    [Fact]
    public async Task Automatic_advice_is_online_only_and_never_changes_the_saved_or_printed_content()
    {
        var collection = new ServiceCollection().AddLogging(); collection.AddDevExpressBlazor();
        collection.AddSingleton<NavigationManager, TestNavigation>(); collection.AddSingleton<IJSRuntime, NoJavaScript>();
        await using var services = collection.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var document = new SoilReportDocument { Status = "Awaiting QA" };
        var draft = new SoilReportEdit { Actions = [new() { Title = "Summary", Text = "Constructive unsaved summary", AiSource = new() { SuggestionId = Guid.NewGuid() } }] };
        var html = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<SoilReportView>(
            ParameterView.FromDictionary(new Dictionary<string, object?> { ["Document"] = document, ["KeyActionDraft"] = draft,
                ["CanEditKeyActions"] = true,
                ["SaveKeyActionDraft"] = EventCallback.Factory.Create<List<SoilReportAction>>(new object(), _ => { }) }))).ToHtmlString());
        Assert.Single(Regex.Matches(html, "Constructive unsaved summary"));
        Assert.Contains("AI-generated draft actions", html); Assert.Contains("aria-label=\"Edit key actions\"", html);
        Assert.Contains(">Edit<", html);
        Assert.Contains("Accept action: Summary", html); Assert.Contains("Delete action: Summary", html);
        var printed = html[html.IndexOf("class=\"printed-report\"", StringComparison.Ordinal)..];
        Assert.DoesNotContain("Constructive unsaved summary", printed); Assert.DoesNotContain("aria-label=\"Edit key actions\"", printed);
        Assert.DoesNotContain("Edit action:", printed);
        Assert.DoesNotContain("Accept action:", printed); Assert.DoesNotContain("Delete action:", printed);
        Assert.Empty(document.Actions);
    }

    [Theory]
    [InlineData("Approved", false)]
    [InlineData("Editing", true)]
    public async Task Draft_controls_never_replace_approved_or_previously_saved_advice(string status, bool savedAction)
    {
        var collection = new ServiceCollection().AddLogging(); collection.AddDevExpressBlazor();
        collection.AddSingleton<NavigationManager, TestNavigation>(); collection.AddSingleton<IJSRuntime, NoJavaScript>();
        await using var services = collection.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var document = new SoilReportDocument { Status = status };
        if (savedAction) document.Actions.Add(new() { Title = "Summary", Text = "Previously saved advice", AiSource = new() { SuggestionId = Guid.NewGuid() } });
        var draft = new SoilReportEdit { Actions = [new() { Title = "Summary", Text = "Unreviewed replacement" }] };
        // Even accidental draft parameters must not expose editing on frozen revisions or reopen accepted AI advice.
        var html = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<SoilReportView>(
            ParameterView.FromDictionary(new Dictionary<string, object?> { ["Document"] = document, ["KeyActionDraft"] = draft,
                ["SaveKeyActionDraft"] = EventCallback.Factory.Create<List<SoilReportAction>>(new object(), _ => { }) }))).ToHtmlString());
        Assert.DoesNotContain("Unreviewed replacement", html);
        Assert.DoesNotContain("Accept action:", html); Assert.DoesNotContain("Delete action:", html);
        if (savedAction) Assert.Contains("Previously saved advice", html);
    }

    [Theory]
    [InlineData("Editing", true)]
    [InlineData("Ready for QA", true)]
    [InlineData("Awaiting QA", true)]
    [InlineData("Approved", false)]
    public async Task Saved_action_icons_appear_only_on_the_working_report_before_approval(string status, bool editable)
    {
        var collection = new ServiceCollection().AddLogging(); collection.AddDevExpressBlazor();
        collection.AddSingleton<NavigationManager, TestNavigation>(); collection.AddSingleton<IJSRuntime, NoJavaScript>();
        await using var services = collection.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var document = new SoilReportDocument { Status = status, Actions = [new() { Title = "Lime", Text = "Reviewed advice." }] };
        var callback = EventCallback.Factory.Create<SoilReportActionChange>(this, _ => { });
        var html = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<SoilReportView>(
            ParameterView.FromDictionary(new Dictionary<string, object?> { ["Document"] = document, ["ChangeSavedAction"] = callback }))).ToHtmlString());
        // The screen and print copies both contain the saved text. Only the staff screen can offer controls.
        Assert.Equal(2, Regex.Matches(html, "Reviewed advice.").Count);
        Assert.Equal(editable ? 1 : 0, Regex.Matches(html, "aria-label=\"Edit action: Lime\"").Count);
        Assert.Equal(editable ? 1 : 0, Regex.Matches(html, "aria-label=\"Delete action: Lime\"").Count);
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
        Assert.Contains(">Suggestions<", html);
        // The review toolbar offers suggestions directly, including on localhost.
        Assert.DoesNotContain("Test OpenAI connection", html);
        Assert.Single(Regex.Matches(html, "icon-ai"));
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
