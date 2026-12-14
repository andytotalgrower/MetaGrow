using System.Reflection;
using System.Security.Claims;
using ApiModels;
using ApiModels.MetaGrow;
using DevExpress.Blazor;
using Metagen.Shared.Services;
using MetaGrow.Web.Components.Pages;
using MetaGrow.Web.Components.Pages.Index;
using MetaGrow.Web.Components.Shared;
using MetaGrow.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace MetaGrow.Web.Tests;

public class DashboardDeletionQueueTests
{
    [Fact]
    public async Task Dashboard_shows_submitted_request_and_removes_only_the_completed_survey_from_the_work_queue()
    {
        var identity = new TestIdentity();
        var capture = new ComponentCapture();
        var collection = new ServiceCollection().AddLogging();
        collection.AddAuthorizationCore();
        collection.AddDevExpressBlazor();
        collection.AddSingleton<IComponentActivator>(capture);
        collection.AddSingleton<AuthenticationStateProvider>(identity);
        collection.AddSingleton<NavigationManager, TestNavigation>();
        collection.AddSingleton(DispatchProxy.Create<IJSRuntime, MultiCropSetupTests.UnusedApi>());
        collection.AddSingleton(DispatchProxy.Create<ITgsApiService, QueueApi>());
        collection.AddSingleton<IRealtimeChangeNotifier, RealtimeChangeNotifier>();
        collection.AddSingleton(new PropertyDeletionApiClient(null!, identity, null!, null!));
        collection.AddSingleton(new PropertyMergeApiClient(null!, identity, null!, null!));
        collection.AddSingleton(new SampleSurveyDeletionApiClient(null!, identity, null!, null!));
        await using var services = collection.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            RenderFragment dashboard = builder => { builder.OpenComponent<Home>(0); builder.CloseComponent(); };
            var page = await renderer.RenderComponentAsync<CascadingValue<Task<AuthenticationState>>>(ParameterView.FromDictionary(
                new Dictionary<string,object?> { ["Value"] = identity.GetAuthenticationStateAsync(), ["ChildContent"] = dashboard }));
            Assert.Contains("No approvals waiting", page.ToHtmlString());
            var request = new MetaGrowSampleSurveyDeletionDto { Id = Guid.NewGuid(), SurveyType = MetaGrowSurveyType.Banana,
                SurveyId = 123, PropertyName = "Test farm", Status = MetaGrowSampleSurveyDeletionStatus.Pending };
            // Use the actual callback wired into the dashboard popup, without issuing a deletion request.
            Assert.True(capture.Popup!.Requested.HasDelegate);
            await capture.Popup.Requested.InvokeAsync(request);
            await capture.Popup.Requested.InvokeAsync(request);
            var html = page.ToHtmlString();
            Assert.Contains("1 waiting", html);
            Assert.Contains("Banana deletion", html);
            Assert.Contains("/surveys/banana/123/edit", html);
            Assert.Contains("Cancel request", html);
            Assert.Contains("2 incomplete surveys", html);
            Assert.Contains("Banana queue farm", html);

            // Only a completed deletion removes the matching area/ID, even if both domains reuse that ID.
            var deleted = capture.Approvals!.SurveyDeleted;
            Assert.True(deleted.HasDelegate);
            await deleted.InvokeAsync(request);
            Assert.Contains("2 incomplete surveys", page.ToHtmlString());
            request.Status = MetaGrowSampleSurveyDeletionStatus.Completed;
            await deleted.InvokeAsync(request);
            Assert.DoesNotContain("Banana queue farm", page.ToHtmlString());
            Assert.Contains("1 incomplete survey", page.ToHtmlString());
            Assert.Contains("Multi-crop queue farm", page.ToHtmlString());

            // Simulate a stale queue response arriving after approval, then delete the final row.
            var load = typeof(Home).GetMethod("LoadSurveysAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            await (Task)load.Invoke(capture.Dashboard, [false, CancellationToken.None])!;
            Assert.DoesNotContain("Banana queue farm", page.ToHtmlString());
            request.SurveyType = MetaGrowSurveyType.MultiCrop;
            await deleted.InvokeAsync(request);
            Assert.Contains("Everything is up to date", page.ToHtmlString());
        });
    }

    public class QueueApi : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args) =>
            method?.Name == nameof(ITgsApiService.GetIncompleteSurveySummaries)
                ? Task.FromResult<List<IncompleteSurveySummaryDto>?>([
                    new() { Area = IncompleteSurveyArea.Banana, SurveyId = 123, PropertyName = "Banana queue farm" },
                    new() { Area = IncompleteSurveyArea.MultiCrop, SurveyId = 123, PropertyName = "Multi-crop queue farm" }])
                : throw new NotSupportedException(method?.Name);
    }

    private sealed class ComponentCapture : IComponentActivator
    {
        public SurveyDeletionRequestPopup? Popup { get; private set; }
        public DashboardApprovals? Approvals { get; private set; }
        public Home? Dashboard { get; private set; }
        public IComponent CreateInstance(Type type)
        {
            var component = (IComponent)Activator.CreateInstance(type)!;
            if (component is SurveyDeletionRequestPopup popup) Popup = popup;
            // Static rendering skips the interactive initial queue fetch. Start with an empty, loaded inbox.
            if (component is Home dashboard) Dashboard = dashboard;
            if (component is DashboardApprovals approvals)
            {
                Approvals = approvals;
                type.GetField("_loading", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(component, false);
            }
            return component;
        }
    }

    private sealed class TestIdentity : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(new AuthenticationState(
            new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, MetaGrowRoles.Admin)], "Test"))));
    }
    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("http://localhost/", "http://localhost/");
    }
}
