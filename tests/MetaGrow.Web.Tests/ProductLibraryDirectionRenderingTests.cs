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
            builder.CloseComponent();
        };
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<CascadingValue<Task<AuthenticationState>>>(ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                ["Value"] = Task.FromResult(new AuthenticationState(user)), ["ChildContent"] = content
            }))).ToHtmlString());
        Assert.Equal(role == MetaGrowRoles.Admin, html.Contains("Add direction"));
        Assert.Equal(role == MetaGrowRoles.Admin && matches, html.Contains("Edit Example, Cane, Planting"));
        Assert.Equal(matches, html.Contains("Saved instruction"));
    }

    // Exercise the real page's role gates with populated and empty results, without writing to the working library.
    public sealed class LibraryWithResults : ProductLibrary
    {
        [Parameter] public bool Matches { get; set; }
        protected override Task OnInitializedAsync()
        {
            var result = new ProductLibraryResults("edition", [], Matches ? [new("Example", "Cane", "Planting", "Saved instruction", "Reference")] : [], []);
            typeof(ProductLibrary).GetField("_results", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(this, result);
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
