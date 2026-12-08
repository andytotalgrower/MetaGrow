using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using DevExpress.Blazor;
using MetaGrow.Shared.Models;
using MetaGrow.Web.Components.Shared;
using MetaGrow.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.JSInterop;

namespace MetaGrow.Web.Tests;

public sealed class SoilReportRateGroupingTests
{
    [Fact]
    public async Task Preview_highlights_both_directions_shows_below_calculated_warning_and_keeps_saved_rates_unchanged()
    {
        await using var services = Services();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var batch = Batch(); var document = Document(); var before = JsonSerializer.Serialize(document);
        var html = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<SoilReportView>(
            ParameterView.FromDictionary(new Dictionary<string, object?> { ["Document"] = document, ["RateGroupingBatch"] = batch,
                ["CancelRateGrouping"] = EventCallback.Factory.Create(this, () => { }) }))).ToHtmlString());
        Assert.Contains("2 highlighted rate changes", html); Assert.Contains("Apply All", html);
        Assert.Single(Regex.Matches(html, "aria-label=\"Cancel rate grouping\""));
        Assert.Contains("rate-up", html); Assert.Contains("rate-down", html); Assert.Contains("Below calculated rate", html);
        var online = html[..html.IndexOf("class=\"printed-report\"", StringComparison.Ordinal)];
        var tables = Regex.Matches(online, "<table class=\"block-amounts balancing-table\".*?</table>", RegexOptions.Singleline);
        var table = Assert.Single(tables).Value;
        Assert.DoesNotContain("Lime (AI)", table); Assert.Contains("Apply AI rates for Lime", table);
        Assert.Contains("Apply AI rates for Block 1", table); Assert.DoesNotContain("Apply AI rates for Block 2", table);
        Assert.Contains("+1,000", WebUtility.HtmlDecode(table)); Assert.Contains("-1,000", table);
        var rows = Regex.Matches(table, "<tr[^>]*>.*?</tr>", RegexOptions.Singleline).Select(match => match.Value).ToList();
        var limeIndex = rows.FindIndex(row => row.Contains(">Lime</th>"));
        Assert.True(limeIndex >= 0); Assert.Contains("1,000", rows[limeIndex]);
        Assert.Contains("Lime proposed AI rates", rows[limeIndex + 1]); Assert.Contains("class=\"icon icon-ai\"", rows[limeIndex + 1]);
        Assert.Contains(">Lime</span>", rows[limeIndex + 1]); Assert.Contains("2,000", rows[limeIndex + 1]);
        Assert.Contains("rate-difference", rows[limeIndex + 1]);
        Assert.DoesNotContain("%", table);
        Assert.Contains("below-calculated oi oi-warning", table);
        Assert.Contains("title=\"Below calculated rate:", table);
        Assert.DoesNotContain(">Below calculated rate<", table);
        Assert.Contains("Boron", table); Assert.DoesNotContain("Boron proposed AI rates", table);
        Assert.Contains("existing key actions are kept", html);
        Assert.Equal(before, JsonSerializer.Serialize(document));
    }

    [Fact]
    public async Task Button_and_inline_preview_are_shown_once_online_and_never_in_printed_report()
    {
        await using var services = Services();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var document = new SoilReportDocument { Blocks = [new() { LabSoilId = 1, Name = "Block 1", Crop = "Banana",
            Recommendations = [new() { Product = "Lime", Rate = 1000, CalculatedRate = 1000 }] }] };
        var html = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<SoilReportView>(
            ParameterView.FromDictionary(new Dictionary<string, object?> { ["Document"] = document, ["CanEditRecommendations"] = true,
                ["CanGroupRecommendations"] = true, ["RateGroupingBatch"] = Batch() }))).ToHtmlString());
        Assert.Contains("Group Rates", html); Assert.Contains(">Edit<", html);
        Assert.Contains("icon-ai", html);
        Assert.Contains("Lime proposed AI rates", html);
        var printed = html[html.IndexOf("class=\"printed-report\"", StringComparison.Ordinal)..];
        Assert.DoesNotContain("Group Rates", printed); Assert.DoesNotContain("Lime proposed AI rates", printed); Assert.DoesNotContain("Apply AI rates", printed);
        Assert.Equal(1000, document.Blocks[0].Recommendations[0].Rate);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("Lime", null)]
    [InlineData(null, 1)]
    public async Task Apply_sends_selected_identities_and_protected_receipt_not_browser_changed_rates(string? product, int? block)
    {
        // A private in-memory HTTP transport verifies the request boundary without calling the API or saving data.
        using var handler = new CaptureRequest();
        var store = new ServerTokenStore(new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())), new EphemeralDataProtectionProvider());
        await store.SetAsync("rate-test", new("access-test", DateTime.UtcNow.AddMinutes(15), "refresh-test"));
        var api = new SoilReportApiClient(new ClientFactory(handler), new UserState(), new ApiTokenService(store, null!));
        var batch = Batch(); batch.Changes[0] = batch.Changes[0] with { GroupedRate = 99999 };
        await api.ApplyRateGrouping(10, batch, new(product, block));
        Assert.EndsWith("/soil-reports/10/ai-rate-grouping/apply", handler.Path);
        using var body = JsonDocument.Parse(handler.Body);
        Assert.Equal(4, body.RootElement.EnumerateObject().Count());
        Assert.Equal(batch.RevisionId, body.RootElement.GetProperty("expectedRevisionId").GetGuid());
        Assert.Equal(batch.Version, body.RootElement.GetProperty("expectedVersion").GetInt64());
        Assert.Equal("protected-preview", body.RootElement.GetProperty("receipt").GetString());
        Assert.Equal(product, body.RootElement.GetProperty("selection").GetProperty("product").GetString());
        Assert.Equal(block, body.RootElement.GetProperty("selection").GetProperty("labSoilId").ValueKind == JsonValueKind.Null
            ? (int?)null : body.RootElement.GetProperty("selection").GetProperty("labSoilId").GetInt32());
        Assert.DoesNotContain("99999", handler.Body);
    }

    private static SoilReportAiRateGroupingBatch Batch() => new()
    {
        RevisionId = Guid.NewGuid(), Version = 4, Receipt = "protected-preview",
        Changes = [new(1, "Block 1", "Banana", "Lime", 1000, 1000, 2000), new(3, "Block 3", "Banana", "Lime", 3000, 3000, 2000)],
        Products = [new("Lime", "Banana", 3, 1, "Consolidate the nearby rate bands for review.")]
    };
    private static SoilReportDocument Document() => new()
    {
        Blocks = Enumerable.Range(1, 3).Select(index => new SoilReportBlock { LabSoilId = index, Name = $"Block {index}", Crop = "Banana",
            Recommendations = [new() { Product = "Lime", Rate = index * 1000, CalculatedRate = index * 1000 }, new() { Product = "Boron", Rate = 5, CalculatedRate = 5 }] }).ToList()
    };
    private static ServiceProvider Services()
    {
        var collection = new ServiceCollection().AddLogging(); collection.AddDevExpressBlazor();
        collection.AddSingleton<NavigationManager, TestNavigation>(); collection.AddSingleton<IJSRuntime, NoJavaScript>();
        return collection.BuildServiceProvider();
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
    private sealed class UserState : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(new AuthenticationState(new ClaimsPrincipal(
            new ClaimsIdentity([new Claim(AuthConstants.SessionClaim, "rate-test")], "test"))));
    }
    private sealed class ClientFactory(HttpMessageHandler _handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(_handler, false) { BaseAddress = new("https://api.test/") };
    }
    private sealed class CaptureRequest : HttpMessageHandler
    {
        public string Body { get; private set; } = "";
        public string Path { get; private set; } = "";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Path = request.RequestUri!.AbsolutePath; Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new SoilReportAiRateGroupingResult(new(), null)) };
        }
    }
}
