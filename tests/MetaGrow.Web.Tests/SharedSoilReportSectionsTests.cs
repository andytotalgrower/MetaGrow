using System.Reflection;
using System.Text.RegularExpressions;
using DevExpress.Blazor;
using MetaGrow.Shared.Models;
using MetaGrow.Web.Components.Public;
using MetaGrow.Web.Components.Shared;
using MetaGrow.Web.Services;
using Metagen.Shared.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;

namespace MetaGrow.Web.Tests;

public sealed class SharedSoilReportSectionsTests
{
    [Fact]
    public async Task Shared_page_renders_the_same_sections_and_order_as_the_staff_view_for_the_resolved_preference()
    {
        var document = new SoilReportDocument { Id = Guid.NewGuid(), SurveyId = 44, Status = "Approved",
            Actions = [new() { Title = "Summary", Text = "Reviewed advice" }],
            Blocks = [new() { LabSoilId = 1, Name = "North" }],
            Notes = [new() { RuleId = "manual", Title = "Application guidance", Text = "Presentation parity note", LabSoilIds = [1] }] };
        var sections = new SoilReportSectionPreference { HiddenSections = [SoilReportSection.StatusOverview, SoilReportSection.History],
            SectionOrder = [SoilReportSection.Cover, SoilReportSection.Notes, SoilReportSection.Summary] };
        var collection = new ServiceCollection().AddLogging(); collection.AddDevExpressBlazor();
        collection.AddSingleton<NavigationManager, TestNavigation>(); collection.AddSingleton<IJSRuntime, NoJavaScript>();
        collection.AddSingleton(new ReportShareApiClient(null!, null!, null!, NullLogger<ReportShareApiClient>.Instance));
        collection.AddSingleton(DispatchProxy.Create<ITgsApiService, NoTgsCalls>());
        collection.AddSingleton<IComponentActivator>(new SharedPageActivator(document, sections));
        await using var services = collection.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var expected = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<SoilReportView>(
            ParameterView.FromDictionary(new Dictionary<string, object?> { ["Document"] = document, ["Sections"] = sections }))).ToHtmlString());
        var shared = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<SharedMultiCropReport>()).ToHtmlString());
        // CSS scopes and per-instance block-anchor GUIDs differ between renders; section contents and order must still match exactly.
        static string Normalise(string html) => Regex.Replace(Regex.Replace(html, @"\s+b-[a-z0-9]+(?:="""")?", ""), @"soil-block-[a-f0-9]{32}", "soil-block-instance");
        Assert.Contains(Normalise(expected), Normalise(shared)); Assert.DoesNotContain(">Status Overview</h2>", shared);
        Assert.DoesNotContain("AI Suggestions", shared);
    }

    private sealed class SharedPageActivator(SoilReportDocument _document, SoilReportSectionPreference _sections) : IComponentActivator
    {
        private const BindingFlags _hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        public IComponent CreateInstance(Type type)
        {
            var component = (IComponent)Activator.CreateInstance(type)!;
            if (component is SharedMultiCropReport page)
            {
                // Supply the validated access result in memory; rendering must not resolve a live link or contact totalgs.
                type.GetField("_loading", _hidden)!.SetValue(page, false);
                type.GetField("_soilReport", _hidden)!.SetValue(page, _document);
                type.GetField("_soilSections", _hidden)!.SetValue(page, _sections);
            }
            return component;
        }
    }
    public class NoTgsCalls : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args) => throw new InvalidOperationException("Unexpected totalgs call during rendering.");
    }
    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("https://localhost/", "https://localhost/r/preview");
    }
    private sealed class NoJavaScript : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => throw new InvalidOperationException("Unexpected JavaScript during static rendering.");
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) => InvokeAsync<TValue>(identifier, args);
    }
}
