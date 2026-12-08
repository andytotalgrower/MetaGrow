using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using DevExpress.Blazor;
using MetaGrow.Shared.Models;
using MetaGrow.Web.Components.Pages;
using MetaGrow.Web.Services;
using Metagen.Shared.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.JSInterop;

namespace MetaGrow.Web.Tests;

public sealed class SoilReportRateGroupingEffectTests
{
    private const BindingFlags _hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    [Theory]
    [InlineData("row", 40, 20, 40, 60)]
    [InlineData("column", 40, 40, 60, 60)]
    [InlineData("all", 40, 40, 40, 40)]
    [InlineData("preview only", 20, 20, 60, 60)]
    public async Task Applying_a_row_column_or_all_refreshes_effects_from_the_saved_workspace_without_reopening_the_report(
        string scope, double potassium1, double boron1, double potassium3, double boron3)
    {
        var before = Workspace(20, 20, 60, 60, 1);
        var after = Workspace(potassium1, boron1, potassium3, boron3, 2);
        var selection = scope switch
        {
            "row" => new SoilReportRateGroupingSelection("Potassium Elemental"),
            "column" => new SoilReportRateGroupingSelection(LabSoilId: 1),
            _ => new SoilReportRateGroupingSelection()
        };
        var preview = Batch(before);
        var remaining = scope == "all" ? null : Batch(after);
        if (remaining is not null)
            remaining.Changes.RemoveAll(change => scope == "row" ? change.Product == selection.Product : change.LabSoilId == 1);
        await VerifyApply(before, after, preview, remaining, selection, potassium1, boron1, potassium3, boron3, scope == "preview only");
    }

    [Fact]
    public async Task A_newly_applied_nutrient_replaces_its_blank_cell_when_the_saved_workspace_returns()
    {
        var before = Workspace(0, 20, 60, 60, 1);
        var after = Workspace(40, 20, 60, 60, 2);
        // This tests the client's authoritative-response contract, independently of the server's
        // current grouping eligibility rules for zero rates. A returned applied rate must not
        // leave a cached NoApplication cell behind.
        await VerifyApply(before, after, Batch(before), null, new("Potassium Elemental"), 40, 20, 60, 60);
    }

    private static async Task VerifyApply(SoilReportWorkspace before, SoilReportWorkspace after,
        SoilReportAiRateGroupingBatch preview, SoilReportAiRateGroupingBatch? remaining,
        SoilReportRateGroupingSelection selection, double potassium1, double boron1, double potassium3, double boron3, bool previewOnly = false)
    {
        // A manual override must retain its reason when undoing grouping. The other rates start at their calculations.
        foreach (var item in before.Document!.Blocks.SelectMany(block => block.Recommendations))
            item.CalculatedRate = item.Rate;
        var manual = before.Document.Blocks[0].Recommendations[1];
        manual.CalculatedRate = 50; manual.Overridden = true; manual.Reason = "Reviewed application limit";
        var original = JsonSerializer.Serialize(before);
        var restored = JsonSerializer.Deserialize<SoilReportWorkspace>(original)!;
        restored.Document!.Id = Guid.NewGuid(); restored.Document.Revision = 3; restored.Settings.Version = 9;
        using var transport = new ApplyResponse(new(after, remaining), restored);
        var tokens = new ServerTokenStore(new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())), new EphemeralDataProtectionProvider());
        await tokens.SetAsync("group-effect-test", new("test-access", DateTime.UtcNow.AddMinutes(15), "test-refresh"));
        var factory = new ClientFactory(transport);
        var authentication = new UserState();
        var tokenService = new ApiTokenService(tokens, null!);
        var api = new SoilReportApiClient(factory, authentication, tokenService);
        var activator = new PageActivator(before, preview);
        var collection = new ServiceCollection().AddLogging();
        collection.AddDevExpressBlazor();
        // The staff report also renders role-aware controls alongside the rates table.
        collection.AddAuthorizationCore();
        collection.AddCascadingAuthenticationState();
        collection.AddSingleton<AuthenticationStateProvider>(authentication);
        collection.AddSingleton<IComponentActivator>(activator);
        collection.AddSingleton(api);
        collection.AddSingleton(new SoilReportSectionPreferenceApiClient(factory, authentication, tokenService));
        collection.AddSingleton<IReportPreferenceApiClient, LocalPreferences>();
        collection.AddSingleton(new ReportShareApiClient(null!, null!, null!, NullLogger<ReportShareApiClient>.Instance));
        collection.AddSingleton<NavigationManager, TestNavigation>();
        collection.AddSingleton<IJSRuntime, NoJavaScript>();
        collection.AddSingleton(DispatchProxy.Create<ITgsApiService, MultiCropSetupTests.UnusedApi>());
        await using var services = collection.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var root = await renderer.Dispatcher.InvokeAsync(() => renderer.RenderComponentAsync<SoilReport>(ParameterView.FromDictionary(new Dictionary<string, object?> { ["SurveyId"] = 10 })));
        var initialHtml = await renderer.Dispatcher.InvokeAsync(root.ToHtmlString);
        AssertCell(initialHtml, "Potassium", 0, before.Document!.Blocks[0].Recommendations[0].Rate == 0 ? null : 20);
        AssertCell(initialHtml, "Boron", 0, 20);
        Assert.Equal(0, transport.Calls);

        var page = activator.Page!;
        Task Cancel() => renderer.Dispatcher.InvokeAsync(() => activator.CancelButton.Click.InvokeAsync(new MouseEventArgs()));
        Assert.Contains("aria-label=\"Cancel rate grouping\"", initialHtml);
        if (previewOnly)
        {
            await Cancel();
            Assert.Equal(0, transport.Calls);
            Assert.Null(transport.RestoreRequest);
            var cancelled = await renderer.Dispatcher.InvokeAsync(root.ToHtmlString);
            Assert.DoesNotContain("aria-label=\"Cancel rate grouping\"", cancelled);
            Assert.DoesNotContain("Potassium Elemental proposed AI rates", cancelled);
            Assert.Equal(original, JsonSerializer.Serialize(before));
            return;
        }
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            // Dispatch through Blazor's event path so the real Apply handler's asynchronous
            // completion rerenders the same page, just as clicking a row/column/Apply All does.
            var callback = EventCallback.Factory.Create<SoilReportRateGroupingSelection>(page,
                value => (Task)typeof(SoilReport).GetMethod("ApplyGroupedRates", _hidden)!.Invoke(page, [value])!);
            await callback.InvokeAsync(selection);
        });
        var updatedHtml = await renderer.Dispatcher.InvokeAsync(root.ToHtmlString);

        Assert.Equal("", (string)typeof(SoilReport).GetField("_error", _hidden)!.GetValue(page)!);
        Assert.Equal(1, transport.Calls);
        Assert.Equal(preview.RevisionId, transport.Request!.ExpectedRevisionId);
        Assert.Equal(preview.Version, transport.Request.ExpectedVersion);
        Assert.Equal(preview.Receipt, transport.Request.Receipt);
        Assert.Equal(selection, transport.Request.Selection);
        var current = (SoilReportWorkspace)typeof(SoilReport).GetField("_workspace", _hidden)!.GetValue(page)!;
        Assert.Equal(after.Document!.Id, current.Document!.Id);
        Assert.Equal(2, current.Document.Revision);
        Assert.Equal(after.Settings.Version, current.Settings.Version);
        AssertCell(updatedHtml, "Potassium", 0, potassium1);
        AssertCell(updatedHtml, "Boron", 0, boron1);
        AssertCell(updatedHtml, "Potassium", 2, potassium3);
        AssertCell(updatedHtml, "Boron", 2, boron3);
        Assert.Equal(remaining?.RevisionId, (typeof(SoilReport).GetField("_rateGroupingBatch", _hidden)!.GetValue(page) as SoilReportAiRateGroupingBatch)?.RevisionId);
        Assert.Equal(original, JsonSerializer.Serialize(before));
        Assert.Contains("aria-label=\"Cancel rate grouping\"", updatedHtml);
        if (selection.Product is not null && remaining is not null)
        {
            // Applying the rest of a partial run must retain the first revision's overrides for Cancel.
            after = Workspace(40, 40, 40, 40, 3);
            transport.ApplyResult = new(after, null);
            await renderer.Dispatcher.InvokeAsync(() => EventCallback.Factory.Create<SoilReportRateGroupingSelection>(page,
                value => (Task)typeof(SoilReport).GetMethod("ApplyGroupedRates", _hidden)!.Invoke(page, [value])!).InvokeAsync(new()));
        }
        await Cancel();
        Assert.NotNull(transport.RestoreRequest);
        Assert.Equal(after.Document!.Id, transport.RestoreRequest.ExpectedRevisionId);
        Assert.Equal(after.Settings.Version, transport.RestoreRequest.ExpectedVersion);
        var originalOverride = Assert.Single(transport.RestoreRequest.Overrides);
        Assert.Equal(manual.Product, originalOverride.Product);
        Assert.Equal(manual.Rate, originalOverride.Rate);
        Assert.Equal(manual.Reason, originalOverride.Reason);
        var restoredHtml = await renderer.Dispatcher.InvokeAsync(root.ToHtmlString);
        Assert.DoesNotContain("aria-label=\"Cancel rate grouping\"", restoredHtml);
        Assert.DoesNotContain("Potassium Elemental proposed AI rates", restoredHtml);
        AssertCell(restoredHtml, "Boron", 0, 20);
        AssertCell(restoredHtml, "Boron", 2, 60);
    }

    private static void AssertCell(string html, string label, int index, double? percent)
    {
        var matrix = Regex.Matches(html, "<section class=\"planned-effects\".*?</section>", RegexOptions.Singleline)[0].Value;
        var row = Regex.Match(matrix, "<tr\\b[^>]*>\\s*<th[^>]*scope=\"row\"[^>]*>" + Regex.Escape(label) + "</th>(?<cells>.*?)</tr>", RegexOptions.Singleline);
        Assert.True(row.Success, $"The {label} effect row is missing.");
        var cell = Regex.Matches(row.Groups["cells"].Value, "<td\\b.*?</td>", RegexOptions.Singleline)[index].Value;
        if (percent is { } amount) Assert.Contains($">{amount:0}%</strong>", cell);
        else
        {
            Assert.Contains("effect-noapplication", cell);
            Assert.DoesNotContain(">0%</strong>", cell);
        }
    }

    private static SoilReportWorkspace Workspace(double potassium1, double boron1, double potassium3, double boron3, int revision) => new()
    {
        Settings = new() { SurveyId = 10, TemplateId = 1, Version = revision + 6 },
        Document = new()
        {
            Id = Guid.NewGuid(), SurveyId = 10, Revision = revision, Status = "Editing",
            Actions = [new() { Title = "Summary", Text = "Reviewed advice" }],
            Blocks = Enumerable.Range(1, 3).Select(id => new SoilReportBlock
            {
                LabSoilId = id, Name = "Block " + id, Crop = "Banana",
                Values = { ["PotassiumPpm"] = Reading(), ["BoronPpm"] = Reading() },
                Requirements = [new() { Key = "PotassiumPpm", Name = "Potassium", Amount = 100 }, new() { Key = "BoronPpm", Name = "Boron", Amount = 100 }],
                Recommendations = [new() { Product = "Potassium Elemental", Rate = id == 1 ? potassium1 : id == 3 ? potassium3 : 40, CalculatedRate = 40 },
                    new() { Product = "Boron Elemental", Rate = id == 1 ? boron1 : id == 3 ? boron3 : 40, CalculatedRate = 40 }]
            }).ToList()
        }
    };
    private static SoilReportValue Reading() => new() { Value = 10, Minimum = 15, Target = 20, Maximum = 25 };
    private static SoilReportAiRateGroupingBatch Batch(SoilReportWorkspace workspace) => new()
    {
        RevisionId = workspace.Document!.Id, Version = workspace.Settings.Version, Receipt = "protected-grouping-preview",
        Changes = workspace.Document.Blocks.Where(block => block.LabSoilId != 2).SelectMany(block => block.Recommendations.Select(item =>
            new SoilReportRateGroupingChange(block.LabSoilId, block.Name, block.Crop, item.Product, item.Rate, item.CalculatedRate, 40))).ToList()
    };

    private sealed class PageActivator(SoilReportWorkspace _initial, SoilReportAiRateGroupingBatch _preview) : IComponentActivator
    {
        public SoilReport? Page { get; private set; }
        private readonly List<DxButton> _buttons = [];
        public DxButton CancelButton => _buttons.Last(button => button.Attributes?.TryGetValue("aria-label", out var label) == true
            && Equals(label, "Cancel rate grouping"));
        public IComponent CreateInstance(Type type)
        {
            var component = (IComponent)Activator.CreateInstance(type)!;
            if (component is DxButton button) _buttons.Add(button);
            if (component is SoilReport page)
            {
                // HtmlRenderer does not run interactive OnAfterRender/Load. Seed a saved workspace
                // so all other behavior, including Apply and child parameter updates, stays real.
                Page = page;
                typeof(SoilReport).GetField("_workspace", _hidden)!.SetValue(page, _initial);
                typeof(SoilReport).GetField("_rateGroupingBatch", _hidden)!.SetValue(page, _preview);
                typeof(SoilReport).GetField("_busy", _hidden)!.SetValue(page, false);
                typeof(SoilReport).GetField("_sectionsLoaded", _hidden)!.SetValue(page, true);
                typeof(SoilReport).GetField("_sections", _hidden)!.SetValue(page, new SoilReportSectionPreference
                { HiddenSections = Enum.GetValues<SoilReportSection>().Except([SoilReportSection.BalanceRecommendations]).ToList() });
            }
            return component;
        }
    }
    private sealed class ApplyResponse(SoilReportAiRateGroupingResult _result, SoilReportWorkspace _restored) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public SoilReportAiRateGroupingApply? Request { get; private set; }
        public SoilReportEdit? RestoreRequest { get; private set; }
        public SoilReportAiRateGroupingResult ApplyResult { get; set; } = _result;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Put)
            {
                Assert.Equal("/soil-reports/10", request.RequestUri!.AbsolutePath);
                RestoreRequest = await request.Content!.ReadFromJsonAsync<SoilReportEdit>(cancellationToken);
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(_restored) };
            }
            Assert.Equal("/soil-reports/10/ai-rate-grouping/apply", request.RequestUri!.AbsolutePath);
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("test-access", request.Headers.Authorization?.Parameter);
            Calls++; Request = await request.Content!.ReadFromJsonAsync<SoilReportAiRateGroupingApply>(cancellationToken);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(ApplyResult) };
        }
    }
    private sealed class ClientFactory(HttpMessageHandler _handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(_handler, false) { BaseAddress = new("https://api.test/") };
    }
    private sealed class UserState : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(new AuthenticationState(new ClaimsPrincipal(
            new ClaimsIdentity([new Claim(AuthConstants.SessionClaim, "group-effect-test")], "Test"))));
    }
    private sealed class LocalPreferences : IReportPreferenceApiClient
    {
        public Task<string> GetAsync() => throw new InvalidOperationException("The preloaded page must not fetch preferences.");
        public Task SaveAsync(string brandKey) => throw new InvalidOperationException("This check must not save preferences.");
    }
    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("https://localhost/", "https://localhost/surveys/samples/10/soil-report");
    }
    private sealed class NoJavaScript : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => ValueTask.FromResult(default(TValue)!);
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) => InvokeAsync<TValue>(identifier, args);
    }
}
