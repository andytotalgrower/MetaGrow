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
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Shared_page_renders_the_same_sections_and_order_as_the_staff_view_for_the_resolved_preference(bool showPlannedEffect)
    {
        var document = new SoilReportDocument { Id = Guid.NewGuid(), SurveyId = 44, Status = "Approved",
            Actions = [new() { Title = "Summary", Text = "Reviewed advice" }],
            Blocks = [new() { LabSoilId = 1, Name = "North", Values = { ["BoronPpm"] = new() { Value = 1, Target = 2 } },
                Requirements = [new() { Key = "BoronPpm", Name = "Boron", Amount = 10 }],
                Recommendations = [new() { Product = "Boron Elemental", Rate = 5, CalculatedRate = 5 }] }],
            Notes = [new() { RuleId = "manual", Title = "Application guidance", Text = "Presentation parity note", LabSoilIds = [1] }] };
        var sections = new SoilReportSectionPreference { ShowPlannedEffect = showPlannedEffect, HiddenSections = [SoilReportSection.StatusOverview, SoilReportSection.History],
            SectionOrder = [SoilReportSection.Cover, SoilReportSection.Notes, SoilReportSection.Summary] };
        // The biological section has its own switch even while the balancing table is visible.
        document.BiologicalProducts = [new(Guid.NewGuid(), "Setbest", "Apple", "Flowering", [1], "Reviewed product", null, true)];
        sections.SetIncluded(SoilReportSection.BiologicalProducts, !showPlannedEffect);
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
        static string Normalise(string html)
        {
            html = Regex.Replace(html, @"\s+b-[a-z0-9]+(?:="""")?", "");
            html = Regex.Replace(html, @"soil-block-[a-f0-9]{32}|\bid[a-f0-9-]{36}\b", "instance-id");
            // The first DevExpress button injects the startup script, which can be in the share toolbar.
            html = Regex.Replace(html, @"<script\b[^>]*>.*?</script>", "", RegexOptions.Singleline);
            return Regex.Replace(html, @">\s+<", "><");
        }
        Assert.Contains(Normalise(expected), Normalise(shared));
        Assert.DoesNotContain(">Status Overview</h2>", shared);
        Assert.DoesNotContain("aria-label=\"Edit key actions\"", shared);
        // Both the online report and its print copy retain the balancing table when the projection is hidden.
        Assert.Equal(2, Regex.Matches(shared, "class=\"block-amounts balancing-table\"").Count);
        Assert.Equal(showPlannedEffect ? 2 : 0, Regex.Matches(shared, "class=\"planned-effects\"").Count);
        Assert.Equal(showPlannedEffect ? 0 : 2, Regex.Matches(shared, ">Biological Products</h2>").Count);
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
