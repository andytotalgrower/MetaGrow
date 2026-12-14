using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Claims;
using ApiModels.MetaGrow;
using DevExpress.Blazor;
using MetaGrow.Shared.Models;
using MetaGrow.Web.Components.Pages;
using MetaGrow.Web.Components.Public;
using MetaGrow.Web.Components.Shared;
using MetaGrow.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace MetaGrow.Web.Tests;

public sealed class PageAccessTests
{
    [Fact]
    public void All_routed_work_pages_have_labels_and_account_and_public_links_are_excluded()
    {
        // Renaming a routed component must not silently stop recording a whole feature.
        var routes = typeof(Banana).Assembly.GetTypes().Where(type => type.GetCustomAttributes<RouteAttribute>().Any());
        foreach (var page in routes)
        {
            var route = new RouteData(page, new Dictionary<string, object?>());
            var expected = page.Namespace == typeof(Banana).Namespace &&
                page.Name is not ("Error" or "NotFound" or "AccountSettings" or "AccountSettingsPreview");
            Assert.True(expected == (PageAccessTracker.GetVisit(route) != null), page.FullName);
        }
        Assert.Contains(typeof(UserActivity).GetCustomAttributes<AuthorizeAttribute>(), rule => rule.Roles == MetaGrowRoles.Admin);
        Assert.Equal("/admin/user-activity", typeof(UserActivity).GetCustomAttribute<RouteAttribute>()!.Template);
    }

    [Fact]
    public async Task Admin_grid_shows_Brisbane_time_primary_and_linked_addresses_and_survey_number()
    {
        // Render the real grid with no API or server connection.
        var collection = new ServiceCollection().AddLogging();
        collection.AddDevExpressBlazor();
        collection.AddSingleton<NavigationManager, Navigation>();
        collection.AddSingleton<IJSRuntime, StaticJs>();
        collection.AddSingleton(new PageAccessApiClient(null!, null!, null!));
        await using var services = collection.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<ActivityWithVisits>()).ToHtmlString());
        Assert.Contains("main@example.test", html);
        Assert.Contains("linked@example.test", html);
        Assert.Contains("(unconfirmed)", html);
        Assert.Contains("14 Dec 2026 00:15:30", html);
        Assert.Contains("Banana surveys", html);
        Assert.Contains("7625", html);
        Assert.Contains("Clear filters", html);
        Assert.DoesNotContain(">Search<", html);
    }

    [Fact]
    public async Task Automatic_filters_coalesce_typing_reset_paging_and_wait_for_valid_dates()
    {
        var handler = new CaptureRequests();
        await using var services = await CreateServices(handler);
        using var page = CreatePage(services);
        Set(page, "_user", "a");
        var typing = Call(page, "TypedFilterChanged");
        Set(page, "_user", "  alias  ");
        await Task.WhenAll(typing, Call(page, "TypedFilterChanged"));
        Assert.Equal(new PageAccessSearch(User: "alias"), Assert.Single(handler.Searches));

        await Call(page, "Older");
        Assert.NotNull(handler.Searches.Last().Before);
        Set(page, "_area", "Banana surveys");
        await Call(page, "Search");
        Assert.Equal(new PageAccessSearch("alias", "Banana surveys"), handler.Searches.Last());
        await Call(page, "Newer");
        Assert.Equal(3, handler.Searches.Count);

        // Complete dates work before blur. Partial dates, impossible dates and reversed ranges
        // must not submit the previous valid value while the editor is being corrected.
        await Call(page, "DateInput", new ChangeEventArgs { Value = "14/12/2026" }, true);
        await Call(page, "DateChanged", true);
        Assert.Equal(new DateOnly(2026, 12, 14), handler.Searches.Last().From);
        foreach (var input in new[] { "15/12/202", "31/11/2026", "13/12/2026" })
            await Call(page, "DateInput", new ChangeEventArgs { Value = input }, false);
        Assert.Equal(4, handler.Searches.Count);
        Set(page, "_to", new DateTime(2026, 12, 14));
        await Call(page, "DateChanged", false);
        Assert.Equal(new DateOnly(2026, 12, 14), handler.Searches.Last().To);
        await Call(page, "Clear");
        Assert.Equal(new PageAccessSearch(), handler.Searches.Last());
    }

    [Fact]
    public async Task Superseded_requests_are_cancelled_and_leaving_the_page_stops_pending_typing()
    {
        var handler = new CaptureRequests { HoldNextSearch = true };
        await using var services = await CreateServices(handler);
        using var page = CreatePage(services);
        var slow = Call(page, "Search");
        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Set(page, "_area", "Multi-crop surveys");
        await Call(page, "Search");
        await slow.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(handler.FirstToken.IsCancellationRequested);
        Assert.Equal("Multi-crop surveys", handler.Searches.Last().Area);
        Set(page, "_user", "draft");
        var typing = Call(page, "TypedFilterChanged");
        page.Dispose();
        await typing;
        Assert.Equal(2, handler.Searches.Count);
    }

    // Exercise the page's bound change callbacks with the real client and a local HTTP handler.
    private const BindingFlags _hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private static UserActivity CreatePage(IServiceProvider services)
    {
        var page = new UserActivity();
        typeof(UserActivity).GetProperty("_api", _hidden)!.SetValue(page, services.GetRequiredService<PageAccessApiClient>());
        return page;
    }
    private static void Set(UserActivity page, string name, object value) =>
        typeof(UserActivity).GetField(name, _hidden)!.SetValue(page, value);
    private static Task Call(UserActivity page, string name, params object[] args) =>
        (Task)typeof(UserActivity).GetMethod(name, _hidden)!.Invoke(page, args)!;

    [Fact]
    public async Task Interactive_navigation_counts_return_visits_and_skips_repaints_denied_routes_and_public_shares()
    {
        var handler = new CaptureRequests();
        await using var services = await CreateServices(handler);
        await using var renderer = new TrackerRenderer(services, services.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            await renderer.Visit<Banana>();
            await renderer.Visit<Banana>();
            await renderer.Visit<BananaReport>(12);
            await renderer.Visit<BananaReport>(13);
            await renderer.Visit<UserActivity>(); // Admin only.
            await renderer.Visit<SharedMultiCropReport>();
            await renderer.Visit<MultiCrop>();
            await renderer.Visit<MultiCropReports>(view: "history");
            await renderer.Visit<MultiCropReports>(view: "private@example.test");
            await renderer.Visit<Banana>();
        });

        Assert.Equal(["Banana", "BananaReport", "BananaReport", "MultiCrop", "MultiCropHistory", "MultiCropReports", "Banana"],
            handler.Visits.Select(visit => visit.PageKey));
        Assert.Equal([12, 13], handler.Visits.Where(visit => visit.SurveyId.HasValue).Select(visit => visit.SurveyId!.Value));
        Assert.All(handler.Bodies, body => Assert.DoesNotContain("@", body));
    }

    // Static rendering skips the interactive request. Start with the state after a successful search.
    public sealed class ActivityWithVisits : UserActivity
    {
        protected override void OnInitialized()
        {
            var sample = new PageAccessRow(1, new DateTime(2026, 12, 13, 14, 15, 30, DateTimeKind.Utc), "account",
                [new() { Email = "main@example.test", IsPrimary = true, IsConfirmed = true }, new() { Email = "linked@example.test" }],
                "Banana surveys", "Survey report", 7625);
            const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
            typeof(UserActivity).GetField("_busy", fields)!.SetValue(this, false);
            typeof(UserActivity).GetField("_results", fields)!.SetValue(this, new PageAccessResults([sample], null));
        }
    }

    private sealed class Navigation : NavigationManager
    {
        public Navigation() => Initialize("https://localhost/", "https://localhost/admin/user-activity");
    }

    private sealed class StaticJs : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) => ValueTask.FromResult(default(T)!);
        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken token, object?[]? args) => InvokeAsync<T>(identifier, args);
    }

    // Run the real post-render hook in one circuit without starting the app or reaching a server.
#pragma warning disable BL0006
    private sealed class TrackerRenderer(IServiceProvider _services, ILoggerFactory _logs) : Renderer(_services, _logs)
    {
        private int? _root;
        public override Dispatcher Dispatcher { get; } = Dispatcher.CreateDefault();
        public Task Visit<T>(int? survey = null, string? view = null)
        {
            _root ??= AssignRootComponentId(InstantiateComponent(typeof(PageAccessTracker)));
            var route = new RouteData(typeof(T), new Dictionary<string, object?> { ["SurveyId"] = survey, ["View"] = view });
            return RenderRootComponentAsync(_root.Value, ParameterView.FromDictionary(
                new Dictionary<string, object?> { [nameof(PageAccessTracker.Route)] = route }));
        }
        protected override void HandleException(Exception exception) => throw exception;
        protected override Task UpdateDisplayAsync(in RenderBatch renderBatch) => Task.CompletedTask;
    }
#pragma warning restore BL0006

    private sealed class Agronomist : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(new AuthenticationState(
            new ClaimsPrincipal(new ClaimsIdentity([new Claim(AuthConstants.SessionClaim, "session"),
                new Claim(ClaimTypes.Email, "test@example.test"), new Claim(ClaimTypes.Role, MetaGrowRoles.Agronomist)], "Test"))));
    }

    // Reuse a synthetic session for both the navigation observer and the admin filter tests.
    private static async Task<ServiceProvider> CreateServices(CaptureRequests handler)
    {
        var collection = new ServiceCollection().AddLogging().AddAuthorizationCore().AddDistributedMemoryCache();
        collection.AddDataProtection().UseEphemeralDataProtectionProvider();
        collection.AddSingleton<AuthenticationStateProvider, Agronomist>();
        collection.AddSingleton<IHttpClientFactory>(handler);
        collection.AddSingleton<ServerTokenStore>().AddSingleton<AuthApiClient>().AddSingleton<ApiTokenService>()
            .AddSingleton<PageAccessApiClient>();
        var services = collection.BuildServiceProvider();
        await services.GetRequiredService<ServerTokenStore>().SetAsync("session", new("test", DateTime.UtcNow.AddMinutes(10), "unused"));
        return services;
    }

    private sealed class CaptureRequests : HttpMessageHandler, IHttpClientFactory
    {
        public List<PageVisit> Visits { get; } = [];
        public List<PageAccessSearch> Searches { get; } = [];
        public bool HoldNextSearch { get; set; }
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationToken FirstToken { get; private set; }
        public List<string> Bodies { get; } = [];
        public HttpClient CreateClient(string name) => new(this, false) { BaseAddress = new("https://metagrow.test/") };
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Bodies.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
            if (request.RequestUri!.AbsolutePath == "/page-access/search")
            {
                Searches.Add((await request.Content.ReadFromJsonAsync<PageAccessSearch>(cancellationToken))!);
                if (HoldNextSearch)
                {
                    HoldNextSearch = false;
                    FirstToken = cancellationToken;
                    Started.SetResult();
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                }
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new PageAccessResults([], new VisitCursor(DateTime.UtcNow, 8)))
                };
            }
            Visits.Add((await request.Content.ReadFromJsonAsync<PageVisit>(cancellationToken))!);
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }
    }
}
