using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using DevExpress.Blazor;
using MetaGrow.Shared.Models;
using MetaGrow.Web.Components.Pages;
using MetaGrow.Web.Services;
using Metagen.Shared.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Web.HtmlRendering;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.JSInterop;

namespace MetaGrow.Web.Tests;

public sealed class SoilReportInlineActionReviewTests
{
    private const BindingFlags _hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Inline_save_preserves_the_selected_actions_and_receipt_without_opening_the_popup(bool deleteDetail)
    {
        var before = Workspace();
        var draft = Draft(before);
        // The action component owns the delete interaction. Exercise the page's persistence boundary
        // with both the complete batch and the remaining signed summary after a detail is dismissed.
        if (deleteDetail) draft.Actions.RemoveAt(1);
        var after = Workspace(2);
        after.Document!.Actions = JsonSerializer.Deserialize<List<SoilReportAction>>(JsonSerializer.Serialize(draft.Actions))!;
        var original = JsonSerializer.Serialize(before);
        using var transport = new SaveResponse(after);
        await using var harness = await Render(before, draft, transport);

        Assert.Equal(0, transport.Calls);
        Assert.False(Get<bool>(harness.Page, "_editing"));
        Assert.NotNull(harness.InlineReview);
        await harness.Accept(draft.Actions);

        Assert.Equal(1, transport.Calls);
        Assert.NotNull(transport.Request);
        Assert.Equal(before.Document!.Id, transport.Request.ExpectedRevisionId);
        Assert.Equal(before.Settings.Version, transport.Request.ExpectedVersion);
        Assert.Equal(new[] { "signed-inline-review" }, transport.Request.AiSuggestionReceipts);
        Assert.Equal(draft.Actions.Select(action => action.Title), transport.Request.Actions.Select(action => action.Title));
        Assert.Equal(draft.Actions.Select(action => action.AiSource!.SuggestionId),
            transport.Request.Actions.Select(action => action.AiSource!.SuggestionId));
        Assert.Null(Get<SoilReportEdit?>(harness.Page, "_automaticActionDraft"));
        Assert.False(Get<bool>(harness.Page, "_editing"));
        Assert.False(Get<bool>(harness.Page, "_previewConfirmed"));
        Assert.Equal(after.Document.Id, Get<SoilReportWorkspace>(harness.Page, "_workspace").Document!.Id);
        Assert.Equal("", Get<string>(harness.Page, "_error"));
        Assert.Equal(original, JsonSerializer.Serialize(before));
        var html = await harness.Html();
        Assert.DoesNotContain("AI-generated draft actions", html);
        Assert.Contains("The current soils have a sound foundation.", html);
    }

    [Fact]
    public async Task Individual_accept_saves_summary_and_keeps_remaining_advice_out_of_print()
    {
        var before = Workspace();
        var draft = Draft(before);
        var after = Workspace(2);
        after.Document!.Actions.Add(draft.Actions[0]);
        after.RemainingKeyActionSuggestions = new() { RevisionId = after.Document.Id, Version = after.Settings.Version,
            Receipt = "renewed", Actions = [draft.Actions[1]] };
        using var transport = new SaveResponse(after);
        await using var harness = await Render(before, draft, transport);
        await harness.Accept([draft.Actions[0]]);
        Assert.Equal("Summary", Assert.Single(transport.Request!.Actions).Title);
        Assert.Equal(draft.Actions[1].AiSource!.SuggestionId, Assert.Single(transport.Request.RemainingAiSuggestionIds));
        var remaining = Get<SoilReportEdit>(harness.Page, "_automaticActionDraft");
        Assert.Equal("renewed", Assert.Single(remaining.AiSuggestionReceipts));
        var html = await harness.Html();
        Assert.Contains("Accept action: Lime", html);
        Assert.DoesNotContain("Review the recommended lime application.", html[html.IndexOf("class=\"printed-report\"", StringComparison.Ordinal)..]);
    }

    [Fact]
    public async Task Failed_inline_save_retains_the_review_draft_and_does_not_generate_another_batch()
    {
        var before = Workspace();
        var draft = Draft(before);
        using var transport = new SaveResponse(null);
        await using var harness = await Render(before, draft, transport);

        await harness.Accept(draft.Actions);

        Assert.Equal(1, transport.Calls);
        Assert.Same(draft, Get<SoilReportEdit?>(harness.Page, "_automaticActionDraft"));
        Assert.Same(before, Get<SoilReportWorkspace>(harness.Page, "_workspace"));
        Assert.Equal(2, draft.Actions.Count);
        Assert.Equal(new[] { "signed-inline-review" }, draft.AiSuggestionReceipts);
        Assert.Contains("Another agronomist changed this report", Get<string>(harness.Page, "_error"));
        Assert.False(Get<bool>(harness.Page, "_busy"));
        Assert.False(Get<bool>(harness.Page, "_editing"));
        Assert.Contains("AI-generated draft actions", await harness.Html());
    }

    [Theory]
    [InlineData("Editing")]
    [InlineData("Awaiting QA")]
    public async Task Dismissing_every_suggestion_stays_local_and_does_not_refill_the_same_revision(string status)
    {
        var before = Workspace();
        before.Document!.Status = status;
        var draft = Draft(before);
        using var transport = new SaveResponse(null);
        await using var harness = await Render(before, draft, transport);

        // Deleting the last item is a dismissal, not a save of an empty generated batch.
        // The component tests cover its receipt cleanup; the page must retain the empty cache entry.
        draft.Actions.Clear();
        draft.AiSuggestionReceipts.Clear();
        await harness.InvokeInline("Changed");
        Assert.Null(Get<SoilReportEdit?>(harness.Page, "_automaticActionDraft"));

        await harness.InvokePage("FillMissingKeyActions");

        Assert.Equal(0, transport.Calls);
        Assert.Null(Get<SoilReportEdit?>(harness.Page, "_automaticActionDraft"));
        var cache = Get<Dictionary<(Guid RevisionId, long Version), SoilReportEdit>>(harness.Page, "_automaticActionDrafts");
        Assert.Same(draft, cache[(before.Document.Id, before.Settings.Version)]);
        Assert.Empty(cache[(before.Document.Id, before.Settings.Version)].Actions);
        Assert.Empty(before.Document.Actions);
        Assert.DoesNotContain("AI-generated draft actions", await harness.Html());
    }

    [Fact]
    public async Task Existing_saved_advice_is_preserved_when_an_old_automatic_draft_is_rechecked()
    {
        var before = Workspace();
        var draft = Draft(before);
        var saved = new SoilReportAction { Title = "Summary", Text = "Keep the agronomist's final wording." };
        before.Document!.Actions.Add(saved);
        using var transport = new SaveResponse(null);
        await using var harness = await Render(before, draft, transport);

        await harness.InvokePage("FillMissingKeyActions");

        Assert.Equal(0, transport.Calls);
        Assert.Null(Get<SoilReportEdit?>(harness.Page, "_automaticActionDraft"));
        Assert.Same(saved, Assert.Single(before.Document.Actions));
        Assert.Contains(saved.Text, await harness.Html());
    }

    private static SoilReportWorkspace Workspace(int revision = 1) => new()
    {
        Settings = new() { SurveyId = 10, TemplateId = 1, Version = revision + 6 },
        Document = new()
        {
            Id = Guid.NewGuid(), SurveyId = 10, Revision = revision, Status = "Editing",
            Blocks = [new() { LabSoilId = 1, Name = "Block 1", Crop = "Banana" }]
        }
    };

    private static SoilReportEdit Draft(SoilReportWorkspace workspace) => SoilReportAiReviewSession.Prefill(workspace.Document!,
        workspace.Settings.Version, new()
        {
            RevisionId = workspace.Document!.Id, Version = workspace.Settings.Version, Receipt = "signed-inline-review",
            Actions = [new() { Title = "Summary", Text = "The current soils have a sound foundation.",
                    AiSource = new() { SuggestionId = Guid.NewGuid(), PromptVersion = "soil-key-actions-v5" } },
                new() { Title = "Lime", Text = "Review the recommended lime application.",
                    AiSource = new() { SuggestionId = Guid.NewGuid(), PromptVersion = "soil-key-actions-v5" } }]
        });

    private static async Task<PageHarness> Render(SoilReportWorkspace workspace, SoilReportEdit draft, SaveResponse transport)
    {
        // A synthetic authenticated HTTP transport runs the real client and page handlers without
        // starting MetaGrow, connecting to application databases, or requesting paid AI suggestions.
        var tokens = new ServerTokenStore(new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())), new EphemeralDataProtectionProvider());
        await tokens.SetAsync("inline-review-test", new("test-access", DateTime.UtcNow.AddMinutes(15), "test-refresh"));
        var factory = new ClientFactory(transport);
        var authentication = new UserState();
        var tokenService = new ApiTokenService(tokens, null!);
        var activator = new PageActivator(workspace, draft);
        var collection = new ServiceCollection().AddLogging();
        collection.AddDevExpressBlazor();
        collection.AddSingleton<IComponentActivator>(activator);
        collection.AddSingleton(new SoilReportApiClient(factory, authentication, tokenService));
        collection.AddSingleton(new SoilReportSectionPreferenceApiClient(factory, authentication, tokenService));
        collection.AddSingleton<IReportPreferenceApiClient, LocalPreferences>();
        collection.AddSingleton(new ReportShareApiClient(null!, null!, null!, NullLogger<ReportShareApiClient>.Instance));
        collection.AddSingleton<NavigationManager, TestNavigation>();
        collection.AddSingleton<IJSRuntime, NoJavaScript>();
        collection.AddSingleton(DispatchProxy.Create<ITgsApiService, MultiCropSetupTests.UnusedApi>());
        var services = collection.BuildServiceProvider();
        var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var root = await renderer.Dispatcher.InvokeAsync(() => renderer.RenderComponentAsync<SoilReport>(ParameterView.FromDictionary(
            new Dictionary<string, object?> { ["SurveyId"] = 10 })));
        return new(services, renderer, root, activator);
    }

    private static T Get<T>(SoilReport page, string name) => (T)typeof(SoilReport).GetField(name, _hidden)!.GetValue(page)!;

    private sealed class PageHarness(ServiceProvider _services, HtmlRenderer _renderer, HtmlRootComponent _root, PageActivator _activator) : IAsyncDisposable
    {
        public SoilReport Page => _activator.Page!;
        public IComponent? InlineReview => _activator.InlineReview;
        public Task<string> Html() => _renderer.Dispatcher.InvokeAsync(() => WebUtility.HtmlDecode(_root.ToHtmlString()));
        public Task Accept(List<SoilReportAction> selected) => _renderer.Dispatcher.InvokeAsync(() =>
            ((MetaGrow.Web.Components.Shared.SoilReportKeyActionDraft)InlineReview!).SaveRequested.InvokeAsync(selected));
        public Task InvokeInline(string callbackName) => _renderer.Dispatcher.InvokeAsync(async () =>
        {
            var component = InlineReview ?? throw new InvalidOperationException("The inline draft reviewer was not rendered.");
            // Use the callback actually supplied by the page, matching the child-to-parent event path.
            var callback = (EventCallback)component.GetType().GetProperty(callbackName)!.GetValue(component)!;
            Assert.True(callback.HasDelegate);
            await callback.InvokeAsync();
        });
        public Task InvokePage(string methodName) => _renderer.Dispatcher.InvokeAsync(async () =>
        {
            var callback = EventCallback.Factory.Create(Page,
                () => (Task)typeof(SoilReport).GetMethod(methodName, _hidden)!.Invoke(Page, null)!);
            await callback.InvokeAsync();
        });
        public async ValueTask DisposeAsync()
        {
            await _renderer.DisposeAsync();
            await _services.DisposeAsync();
        }
    }

    private sealed class PageActivator(SoilReportWorkspace _workspace, SoilReportEdit _draft) : IComponentActivator
    {
        public SoilReport? Page { get; private set; }
        public IComponent? InlineReview { get; private set; }
        public IComponent CreateInstance(Type type)
        {
            var component = (IComponent)Activator.CreateInstance(type)!;
            if (component is SoilReport page)
            {
                Page = page;
                typeof(SoilReport).GetField("_workspace", _hidden)!.SetValue(page, _workspace);
                typeof(SoilReport).GetField("_automaticActionDraft", _hidden)!.SetValue(page, _draft);
                Get<Dictionary<(Guid RevisionId, long Version), SoilReportEdit>>(page, "_automaticActionDrafts")
                    [(_workspace.Document!.Id, _workspace.Settings.Version)] = _draft;
                Get<HashSet<(Guid RevisionId, long Version)>>(page, "_automaticActionAttempts")
                    .Add((_workspace.Document.Id, _workspace.Settings.Version));
                typeof(SoilReport).GetField("_busy", _hidden)!.SetValue(page, false);
                typeof(SoilReport).GetField("_previewConfirmed", _hidden)!.SetValue(page, true);
                typeof(SoilReport).GetField("_sectionsLoaded", _hidden)!.SetValue(page, true);
                typeof(SoilReport).GetField("_sections", _hidden)!.SetValue(page, new SoilReportSectionPreference
                { HiddenSections = Enum.GetValues<SoilReportSection>().Except([SoilReportSection.Summary]).ToList() });
            }
            else if (type.Name == "SoilReportKeyActionDraft") InlineReview = component;
            return component;
        }
    }

    private sealed class SaveResponse(SoilReportWorkspace? _result) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public SoilReportEdit? Request { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            // Every other endpoint is forbidden here, including accidental automatic generation.
            Assert.Equal("/soil-reports/10", request.RequestUri!.AbsolutePath);
            Assert.Equal(HttpMethod.Put, request.Method);
            Assert.Equal("test-access", request.Headers.Authorization?.Parameter);
            Calls++;
            Request = await request.Content!.ReadFromJsonAsync<SoilReportEdit>(cancellationToken);
            return _result is null
                ? new(HttpStatusCode.Conflict) { Content = new StringContent("Another agronomist changed this report. Reopen it before saving.") }
                : new(HttpStatusCode.OK) { Content = JsonContent.Create(_result) };
        }
    }

    private sealed class ClientFactory(HttpMessageHandler _handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(_handler, false) { BaseAddress = new("https://api.test/") };
    }
    private sealed class UserState : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(new AuthenticationState(new ClaimsPrincipal(
            new ClaimsIdentity([new Claim(AuthConstants.SessionClaim, "inline-review-test")], "Test"))));
    }
    private sealed class LocalPreferences : IReportPreferenceApiClient
    {
        public Task<string> GetAsync() => throw new InvalidOperationException("The preloaded page must not fetch preferences.");
        public Task SaveAsync(string brandKey) => throw new InvalidOperationException("This test must not save preferences.");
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
