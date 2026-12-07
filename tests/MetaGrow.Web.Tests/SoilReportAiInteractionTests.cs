using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Claims;
using DevExpress.Blazor;
using MetaGrow.Shared.Models;
using MetaGrow.Web.Components.Pages;
using MetaGrow.Web.Components.Shared;
using MetaGrow.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.JSInterop;

namespace MetaGrow.Web.Tests;

public sealed class SoilReportAiInteractionTests
{
    private const BindingFlags _hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    [Fact]
    public void Report_suggestion_shortcut_opts_into_generation_but_normal_review_does_not()
    {
        var page = new SoilReport();
        var saved = new SoilReportAction { Title = "Ca - Lime", Text = "Keep this advice" };
        var document = new SoilReportDocument { Actions = [saved], Blocks = [new() { LabSoilId = 1 }] };
        typeof(SoilReport).GetField("_workspace", _hidden)!.SetValue(page, new SoilReportWorkspace { Document = document });

        typeof(SoilReport).GetMethod("EditAndSuggest", _hidden)!.Invoke(page, null);
        Assert.True((bool)typeof(SoilReport).GetField("_editing", _hidden)!.GetValue(page)!);
        Assert.True((bool)typeof(SoilReport).GetField("_generateSuggestionsOnOpen", _hidden)!.GetValue(page)!);
        var draft = (SoilReportEdit)typeof(SoilReport).GetField("_draft", _hidden)!.GetValue(page)!;
        Assert.Equal(saved.Text, Assert.Single(draft.Actions).Text); Assert.NotSame(saved, draft.Actions[0]);
        typeof(SoilReport).GetMethod("Edit", _hidden)!.Invoke(page, null);
        Assert.False((bool)typeof(SoilReport).GetField("_generateSuggestionsOnOpen", _hidden)!.GetValue(page)!);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Popup_generates_once_only_after_interactive_render_when_requested(bool generateOnOpen)
    {
        // A synthetic in-memory transport exercises the real authenticated client without model calls or application databases.
        var release = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new SuggestionHandler(release.Task);
        var store = new ServerTokenStore(new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())), new EphemeralDataProtectionProvider());
        await store.SetAsync("test-session", new("test-access", DateTime.UtcNow.AddMinutes(15), "test-refresh"));
        var api = new SoilReportApiClient(new ClientFactory(handler), new UserState(), new ApiTokenService(store, null!));
        var collection = new ServiceCollection().AddLogging(); collection.AddDevExpressBlazor();
        collection.AddSingleton(api); collection.AddSingleton<NavigationManager, TestNavigation>();
        collection.AddSingleton<IJSRuntime, NoJavaScript>(); collection.AddSingleton<IComponentActivator, CaptureComponents>();
        await using var services = collection.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var draft = new SoilReportEdit { ExpectedRevisionId = Guid.NewGuid(), ExpectedVersion = 4,
            Actions = [new() { Title = "Ca - Lime", Text = "Keep the agronomist's wording" }] };
        var root = await renderer.Dispatcher.InvokeAsync(() => renderer.RenderComponentAsync<SoilReportAiActions>(ParameterView.FromDictionary(
            new Dictionary<string, object?> { ["SurveyId"] = 10, ["Draft"] = draft, ["GenerateOnOpen"] = generateOnOpen })));
        Assert.Equal(0, handler.Calls);
        var component = services.GetRequiredService<IComponentActivator>() as CaptureComponents;
        var rendering = renderer.Dispatcher.InvokeAsync(() => AfterRender(component!.Actions!, true));
        if (generateOnOpen)
        {
            await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Contains("Preparing suggestions", await renderer.Dispatcher.InvokeAsync(root.ToHtmlString));
            release.SetResult(new(HttpStatusCode.OK) { Content = JsonContent.Create(new SoilReportAiActionBatch
            {
                RevisionId = draft.ExpectedRevisionId, Version = 4, Receipt = "synthetic-receipt",
                HistoricalContextNote = "Used comparable historical recommendations alongside the current report.",
                Actions = [new() { Title = "Summary", Text = "Constructive summary", AiSource = new() { SuggestionId = Guid.NewGuid() } },
                    new() { Title = "Lime (Ca/pH)", Text = "Suggested lime wording", AiSource = new() { SuggestionId = Guid.NewGuid() } }]
            }) });
        }
        await rendering;
        await renderer.Dispatcher.InvokeAsync(() => AfterRender(component!.Actions!, false));
        Assert.Equal(generateOnOpen ? 1 : 0, handler.Calls);
        var html = await renderer.Dispatcher.InvokeAsync(root.ToHtmlString);
        if (generateOnOpen)
        {
            Assert.Contains("Accept all", html); Assert.Contains("Already covered", html);
            Assert.Contains("Existing wording kept", html); Assert.DoesNotContain("Preparing suggestions", html);
            Assert.Contains("Used comparable historical recommendations", html);
        }
        Assert.Equal("Keep the agronomist's wording", Assert.Single(draft.Actions).Text);
    }

    [Fact]
    public void Reordering_keeps_summary_first_and_preserves_the_action_objects_and_wording()
    {
        var page = new SoilReport();
        var summary = new SoilReportAction { Title = "Summary", Text = "Existing overall assessment" };
        var lime = new SoilReportAction { Title = "Lime", Text = "Keep reviewed lime advice" };
        var boron = new SoilReportAction { Title = "Boron", Text = "Keep reviewed boron advice" };
        var draft = new SoilReportEdit { Actions = [summary, lime, boron] };
        typeof(SoilReport).GetField("_draft", _hidden)!.SetValue(page, draft);
        typeof(SoilReport).GetField("_busy", _hidden)!.SetValue(page, false);
        void Move(SoilReportAction action, int offset) => typeof(SoilReport).GetMethod("MoveAction", _hidden)!.Invoke(page, [action, offset]);

        // Neither arrow can move an action across the required opening Summary or past the list boundary.
        Move(summary, 1); Move(lime, -1); Move(boron, 1);
        Assert.Equal(new[] { summary, lime, boron }, draft.Actions);
        Move(boron, -1); Assert.Equal(new[] { summary, boron, lime }, draft.Actions);
        Assert.Equal("Keep reviewed boron advice", draft.Actions[1].Text);
        Move(boron, 1); Assert.Equal(new[] { summary, lime, boron }, draft.Actions);
        Assert.Same(summary, draft.Actions[0]); Assert.Same(lime, draft.Actions[1]);
    }

    [Fact]
    public async Task Adding_a_group_preserves_existing_advice_and_reveals_the_inputs_after_render()
    {
        var page = new SoilReport(); var existing = new SoilReportAction { Title = "Summary", Text = "Keep this summary" };
        var draft = new SoilReportEdit { Actions = [existing] };
        typeof(SoilReport).GetField("_draft", _hidden)!.SetValue(page, draft);
        var add = typeof(SoilReport).GetMethod("AddActionGroup", _hidden)!;
        add.Invoke(page, null);
        Assert.Equal(2, draft.Actions.Count); Assert.Same(existing, draft.Actions[0]);
        Assert.Empty(draft.Actions[1].Title);
        Assert.True((bool)typeof(SoilReport).GetField("_scrollToNewAction", _hidden)!.GetValue(page)!);
        // Exercise the actual after-render interop, not just the flag set by the Add button.
        var javascript = new RevealJavaScript();
        typeof(SoilReport).GetProperty("_javascript", _hidden)!.SetValue(page, javascript);
        typeof(SoilReport).GetField("_editing", _hidden)!.SetValue(page, true);
        // Attach without rendering the application page: Assets needs a renderer, but report loading must not run here.
        await using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        await using var renderer = new AttachmentRenderer(services, services.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(() => renderer.Attach(page));
        await renderer.Dispatcher.InvokeAsync(() => (Task)typeof(SoilReport).GetMethod("OnAfterRenderAsync", _hidden)!.Invoke(page, [false])!);
        Assert.True(javascript.Revealed); Assert.True(javascript.Disposed);
        Assert.False((bool)typeof(SoilReport).GetField("_scrollToNewAction", _hidden)!.GetValue(page)!);
        while (draft.Actions.Count < 50) draft.Actions.Add(new());
        typeof(SoilReport).GetField("_scrollToNewAction", _hidden)!.SetValue(page, false);
        add.Invoke(page, null); Assert.Equal(50, draft.Actions.Count);
        Assert.False((bool)typeof(SoilReport).GetField("_scrollToNewAction", _hidden)!.GetValue(page)!);
    }

    private static Task AfterRender(SoilReportAiActions component, bool firstRender) =>
        (Task)typeof(SoilReportAiActions).GetMethod("OnAfterRenderAsync", _hidden)!.Invoke(component, [firstRender])!;

    private sealed class CaptureComponents : IComponentActivator
    {
        public SoilReportAiActions? Actions { get; private set; }
        public IComponent CreateInstance(Type componentType)
        {
            var component = (IComponent)Activator.CreateInstance(componentType)!;
            if (component is SoilReportAiActions actions) Actions = actions;
            return component;
        }
    }
    private sealed class SuggestionHandler(Task<HttpResponseMessage> _response) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("/soil-reports/10/ai-actions", request.RequestUri!.AbsolutePath);
            Assert.Equal("test-access", request.Headers.Authorization?.Parameter);
            Calls++; Started.TrySetResult(); return _response;
        }
    }
    private sealed class ClientFactory(HttpMessageHandler _handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false) { BaseAddress = new("https://metagrow.test/") };
    }
    private sealed class UserState : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(new AuthenticationState(
            new ClaimsPrincipal(new ClaimsIdentity([new Claim(AuthConstants.SessionClaim, "test-session")], "Cookies"))));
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
    private sealed class RevealJavaScript : IJSRuntime, IJSObjectReference
    {
        public bool Revealed { get; private set; }
        public bool Disposed { get; private set; }
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
        {
            if (identifier == "import")
            {
                Assert.Contains("scripts/sample-import-guide", Assert.IsType<string>(args![0]));
                return ValueTask.FromResult((TValue)(object)this);
            }
            Assert.Equal("reveal", identifier); Assert.IsType<ElementReference>(args![0]); Assert.Equal(false, args[1]);
            Revealed = true; return ValueTask.FromResult(default(TValue)!);
        }
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) => InvokeAsync<TValue>(identifier, args);
        public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
    }
    // Test-only attachment resolves fingerprinted assets without rendering or loading the real report page.
#pragma warning disable BL0006
    private sealed class AttachmentRenderer(IServiceProvider _services, ILoggerFactory _loggerFactory) : Renderer(_services, _loggerFactory)
    {
        public override Dispatcher Dispatcher { get; } = Dispatcher.CreateDefault();
        public void Attach(IComponent component) => AssignRootComponentId(component);
        protected override void HandleException(Exception exception) => throw exception;
        protected override Task UpdateDisplayAsync(in RenderBatch renderBatch) => Task.CompletedTask;
    }
#pragma warning restore BL0006
}
