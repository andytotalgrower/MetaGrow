using System.Reflection;
using System.Security.Claims;
using ApiModels.MetaGrow;
using DevExpress.Blazor;
using MetaGrow.Shared.Models;
using MetaGrow.Web.Components.Pages;
using MetaGrow.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace MetaGrow.Web.Tests;

public sealed class ProductLibraryDirectionRenderingTests
{
    [Theory]
    [InlineData(MetaGrowRoles.Admin, true)]
    [InlineData(MetaGrowRoles.Admin, false)]
    [InlineData(MetaGrowRoles.Agronomist, true)]
    [InlineData(MetaGrowRoles.AgricultureManager, true)]
    public async Task Add_and_per_timing_edit_controls_follow_the_admin_role(string role, bool matches)
    {
        var html = await RenderLibrary(role, matches);
        Assert.Equal(role == MetaGrowRoles.Admin, html.Contains("Add direction"));
        Assert.Equal(role == MetaGrowRoles.Admin && matches, html.Contains("Edit Example, Cane, Planting"));
        Assert.Equal(matches, html.Contains("Saved instruction"));
    }

    [Theory]
    [InlineData("queued", "Library sync queued")]
    [InlineData("indexing", "Library sync in progress")]
    [InlineData("failed", "Source unavailable")]
    [InlineData("success", "Sync complete")]
    public async Task Opening_the_library_shows_the_current_run_and_keeps_the_last_edition_readable(string phase, string expected)
    {
        var progress = phase switch
        {
            "queued" => ProductLibrarySyncProgress.Queued,
            "indexing" => new ProductLibrarySyncProgress("Checking and indexing crop guides…", 4, 10),
            _ => null
        };
        var status = new ProductLibraryStatus("edition", 10, 3, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow,
            phase == "success" ? null : "Source unavailable", false, "SharePoint", null, [], progress);
        var html = await RenderLibrary(MetaGrowRoles.Admin, true, status);
        Assert.Contains(expected, html);
        Assert.Contains("Saved instruction", html);
        Assert.Equal(phase == "failed", html.Contains("Source unavailable"));
        Assert.Equal(phase == "indexing", html.Contains("4 of 10 guides processed"));
        Assert.Equal(phase == "indexing", html.Contains("<progress"));
    }

    private static async Task<string> RenderLibrary(string role, bool matches, ProductLibraryStatus? status = null)
    {
        var collection = new ServiceCollection().AddLogging();
        collection.AddAuthorizationCore();
        collection.AddDevExpressBlazor();
        collection.AddSingleton<NavigationManager, Navigation>();
        collection.AddSingleton<IJSRuntime, StaticJs>();
        collection.AddSingleton(new ProductLibraryApiClient(null!, null!, null!));
        await using var services = collection.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, role)], "Test"));
        RenderFragment content = builder =>
        {
            builder.OpenComponent<LibraryWithResults>(0);
            builder.AddAttribute(1, nameof(LibraryWithResults.Matches), matches);
            builder.AddAttribute(2, nameof(LibraryWithResults.Status), status);
            builder.CloseComponent();
        };
        return await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<CascadingValue<Task<AuthenticationState>>>(ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                ["Value"] = Task.FromResult(new AuthenticationState(user)), ["ChildContent"] = content
            }))).ToHtmlString());
    }

    // Exercise the real page's role gates with populated and empty results, without writing to the working library.
    public sealed class LibraryWithResults : ProductLibrary
    {
        [Parameter] public bool Matches { get; set; }
        [Parameter] public ProductLibraryStatus? Status { get; set; }
        protected override Task OnInitializedAsync()
        {
            var result = new ProductLibraryResults("edition", [], Matches ? [new("Example", "Cane", "Planting", "Saved instruction", "Reference")] : [], []);
            typeof(ProductLibrary).GetField("_results", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(this, result);
            typeof(ProductLibrary).GetField("_status", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(this, Status);
            return Task.CompletedTask;
        }
    }
    private sealed class Navigation : NavigationManager
    {
        public Navigation() => Initialize("https://localhost/", "https://localhost/admin/product-library");
    }
    private sealed class StaticJs : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) => ValueTask.FromResult(default(T)!);
        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken token, object?[]? args) => InvokeAsync<T>(identifier, args);
    }
}
