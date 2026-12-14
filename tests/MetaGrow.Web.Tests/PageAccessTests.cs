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
    }

    [Fact]
    public async Task Interactive_navigation_counts_return_visits_and_skips_repaints_denied_routes_and_public_shares()
    {
        var handler = new CaptureRequests();
        var collection = new ServiceCollection().AddLogging().AddAuthorizationCore().AddDistributedMemoryCache();
        collection.AddDataProtection().UseEphemeralDataProtectionProvider();
        collection.AddSingleton<AuthenticationStateProvider, Agronomist>();
        collection.AddSingleton<IHttpClientFactory>(handler);
        collection.AddSingleton<ServerTokenStore>().AddSingleton<AuthApiClient>().AddSingleton<ApiTokenService>()
            .AddSingleton<PageAccessApiClient>();
        await using var services = collection.BuildServiceProvider();
        await services.GetRequiredService<ServerTokenStore>().SetAsync("session", new("test", DateTime.UtcNow.AddMinutes(10), "unused"));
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

    private sealed class CaptureRequests : HttpMessageHandler, IHttpClientFactory
    {
        public List<PageVisit> Visits { get; } = [];
        public List<string> Bodies { get; } = [];
        public HttpClient CreateClient(string name) => new(this, false) { BaseAddress = new("https://metagrow.test/") };
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Bodies.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
            Visits.Add((await request.Content.ReadFromJsonAsync<PageVisit>(cancellationToken))!);
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }
    }
}
