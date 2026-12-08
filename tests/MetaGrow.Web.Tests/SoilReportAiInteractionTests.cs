using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Claims;
using DevExpress.Blazor;
using MetaGrow.Shared.Models;
using MetaGrow.Web.Components.Pages;
using MetaGrow.Web.Components.Shared;
using MetaGrow.Web.Models;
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
    public void Edit_opens_a_detached_copy_of_the_existing_actions()
    {
        var page = new SoilReport();
        var saved = new SoilReportAction { Title = "Ca - Lime", Text = "Keep this advice" };
        var document = new SoilReportDocument { Actions = [saved], Blocks = [new() { LabSoilId = 1 }] };
        typeof(SoilReport).GetField("_workspace", _hidden)!.SetValue(page, new SoilReportWorkspace { Document = document });

        typeof(SoilReport).GetMethod("Edit", _hidden)!.Invoke(page, null);
        Assert.True((bool)typeof(SoilReport).GetField("_editing", _hidden)!.GetValue(page)!);
        var draft = (SoilReportEdit)typeof(SoilReport).GetField("_draft", _hidden)!.GetValue(page)!;
        Assert.Equal(saved.Text, Assert.Single(draft.Actions).Text); Assert.NotSame(saved, draft.Actions[0]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Popup_generates_only_when_its_suggestions_button_is_clicked(bool clickSuggestions)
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
        var saves = new List<SoilReportEdit>();
        var root = await renderer.Dispatcher.InvokeAsync(() => renderer.RenderComponentAsync<SoilReportAiActions>(ParameterView.FromDictionary(
            new Dictionary<string, object?> { ["SurveyId"] = 10, ["Draft"] = draft,
                ["SaveAccepted"] = EventCallback.Factory.Create<SoilReportEdit>(this, saves.Add) })));
        Assert.Equal(0, handler.Calls);
        var component = services.GetRequiredService<IComponentActivator>() as CaptureComponents;
        await renderer.Dispatcher.InvokeAsync(() => AfterRender(component!.Actions!, true));
        Assert.Equal(0, handler.Calls);
        if (clickSuggestions)
        {
            var request = renderer.Dispatcher.InvokeAsync(() => component!.Buttons.Single(button => button.Text == "Suggestions").Click.InvokeAsync(new MouseEventArgs()));
            await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Contains("Preparing suggestions", await renderer.Dispatcher.InvokeAsync(root.ToHtmlString));
            release.SetResult(new(HttpStatusCode.OK) { Content = JsonContent.Create(new SoilReportAiActionBatch
            {
                RevisionId = draft.ExpectedRevisionId, Version = 4, Receipt = "synthetic-receipt",
                HistoricalContextNote = "Used comparable historical recommendations alongside the current report.",
                Actions = [new() { Title = "Summary", Text = "Constructive summary", AiSource = new() { SuggestionId = Guid.NewGuid() } },
                    new() { Title = "Lime (Ca/pH)", Text = "Suggested lime wording", AiSource = new() { SuggestionId = Guid.NewGuid() } }]
            }) });
            await request;
        }
        await renderer.Dispatcher.InvokeAsync(() => AfterRender(component!.Actions!, false));
        Assert.Equal(clickSuggestions ? 1 : 0, handler.Calls);
        var html = await renderer.Dispatcher.InvokeAsync(root.ToHtmlString);
        if (clickSuggestions)
        {
            Assert.Contains("Accept all", html); Assert.Contains("Already covered", html);
            Assert.Contains("Existing wording kept", html); Assert.DoesNotContain("Preparing suggestions", html);
            Assert.Contains("Used comparable historical recommendations", html);
            // The callback records the requested save without returning a new revision, just as on failure.
            // Both controls must still send an independent, retryable selection and preserve the existing wording.
            var tick = component!.Buttons.Single(button => button.Attributes is not null && button.Attributes.TryGetValue("aria-label", out var label) && label?.ToString() == "Accept action: Summary");
            await renderer.Dispatcher.InvokeAsync(() => tick.Click.InvokeAsync(new MouseEventArgs()));
            await renderer.Dispatcher.InvokeAsync(() => component.Buttons.Single(button => button.Text == "Accept all").Click.InvokeAsync(new MouseEventArgs()));
            Assert.Equal(2, saves.Count);
            Assert.All(saves, edit =>
            {
                Assert.Equal(new[] { "Summary", "Ca - Lime" }, edit.Actions.Select(action => action.Title));
                Assert.Equal("synthetic-receipt", Assert.Single(edit.AiSuggestionReceipts));
                Assert.Empty(edit.RemainingAiSuggestionIds);
            });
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
        private readonly List<DxButton> _buttons = [];
        public IReadOnlyList<DxButton> Buttons => _buttons;
        public SoilReportAiActions? Actions { get; private set; }
        public DxCheckBox<bool>? LastBlockCheckBox { get; private set; }
        public DxMemo? Wording { get; private set; }
        public DxComboBox<BiologicalProductChoice, string>? Products { get; private set; }
        public DxComboBox<BiologicalDirectionChoice, BiologicalDirectionChoice>? Directions { get; private set; }
        public IComponent CreateInstance(Type componentType)
        {
            var component = (IComponent)Activator.CreateInstance(componentType)!;
            if (component is DxButton button) _buttons.Add(button);
            if (component is SoilReportAiActions actions) Actions = actions;
            if (component is DxCheckBox<bool> checkbox) LastBlockCheckBox = checkbox;
            if (component is DxMemo memo) Wording = memo;
            if (component is DxComboBox<BiologicalProductChoice, string> products) Products = products;
            if (component is DxComboBox<BiologicalDirectionChoice, BiologicalDirectionChoice> directions) Directions = directions;
            return component;
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Biological_review_saves_each_decision_and_keeps_the_other_edited_suggestion(bool accept)
    {
        var id = Guid.NewGuid();
        var evidence = new BiologicalEvidence("edition", new("Setbest", "Potato", "Flowering", "Wording", "Agronomist"), new(2026, 12, 8), [], "Region", "Window", "Rain");
        // A stage opening next month has a shorter eligible period than the report planning horizon.
        var period = new BiologicalPlanningPeriod(new(2026, 12, 8), new(2027, 6, 8));
        var candidate = new BiologicalSuggestion(Guid.NewGuid(), "Setbest", "Potato", "Flowering", [1], "Wording", evidence,
            ApplicablePeriod: new(new(2027, 1, 1), new(2027, 1, 8)));
        var other = candidate with { Id = Guid.NewGuid(), Timing = "Setting", LabSoilIds = [1, 2] };
        using var handler = new BiologicalHandler(new([candidate, other], "receipt", period));
        await using var services = await BiologicalServices(handler);
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var capture = (CaptureComponents)services.GetRequiredService<IComponentActivator>();
        var document = new SoilReportDocument { Id = id, SurveyId = 10, Blocks = [
            new() { LabSoilId = 1, Name = "Block One" }, new() { LabSoilId = 2, Name = "Block Two" }] };
        // With a saved product the same staff editor waits for a manual request.
        if (!accept) document.BiologicalProducts.Add(candidate with { Id = Guid.NewGuid(), Accepted = true });
        var root = await renderer.Dispatcher.InvokeAsync(() => renderer.RenderComponentAsync<SoilBiologicalReview>(ParameterView.FromDictionary(
            new Dictionary<string, object?> { ["Document"] = document, ["Version"] = 3L })));
        Assert.Equal(accept ? 1 : 0, handler.Requests);
        Task Click(string label) => renderer.Dispatcher.InvokeAsync(() => capture.Buttons.Last(b => b.Text == label).Click.InvokeAsync(new MouseEventArgs()));
        if (!accept) await Click("Refresh suggestions");
        Assert.Equal(1, handler.Requests);
        Assert.Equal(!accept, handler.LastSuggestionRequest!.IncludeDismissed);
        var markup = await renderer.Dispatcher.InvokeAsync(root.ToHtmlString);
        Assert.Contains("Evidence", markup);
        Assert.Contains("Planning period", markup);
        Assert.Contains("1 Jan 2027", markup);
        Assert.Contains("8 Jan 2027", markup);
        Assert.DoesNotContain("bio-date", markup);
        Assert.DoesNotContain("I confirm", markup);
        // The three icon controls share one heading row. Their accessible names identify the product and timing.
        var icons = capture.Buttons.Where(b => b.CssClass?.Contains("btn-icon-only") == true).ToArray();
        DxButton Icon(string action, string timing) => icons.Single(button =>
            button.Attributes?.TryGetValue("aria-label", out var value) == true && value?.ToString() == $"{action}: Setbest · {timing}");
        foreach (var timing in new[] { "Flowering", "Setting" })
        {
            Assert.Equal("oi oi-pencil", Icon("Edit wording", timing).IconCssClass);
            Assert.Equal("oi oi-check", Icon("Accept suggestion", timing).IconCssClass);
            Assert.Equal("oi oi-trash", Icon("Dismiss suggestion", timing).IconCssClass);
        }
        Assert.All(icons, b => Assert.True(string.IsNullOrEmpty(b.Text)));
        foreach (var label in new[] { "Edit wording", "Accept suggestion", "Dismiss suggestion" })
            Assert.Contains($"{label}: Setbest", markup);
        Assert.True(Icon("Accept suggestion", "Flowering").Enabled);
        Assert.DoesNotContain(capture.Buttons, button => button.Text is "Cancel" or "Save review");
        Assert.Contains("Applicable blocks (2 selected)", markup);
        Task ClickIcon(string action, string timing) => renderer.Dispatcher.InvokeAsync(() => Icon(action, timing).Click.InvokeAsync(new MouseEventArgs()));
        await ClickIcon("Edit wording", "Setting");
        await renderer.Dispatcher.InvokeAsync(() => capture.Wording!.TextChanged.InvokeAsync("Custom wording for the other card"));
        await renderer.Dispatcher.InvokeAsync(() => capture.LastBlockCheckBox!.CheckedChanged.InvokeAsync(false));
        if (accept)
        {
            await ClickIcon("Edit wording", "Flowering");
            await renderer.Dispatcher.InvokeAsync(() => capture.Wording!.TextChanged.InvokeAsync("Reviewed wording"));
        }
        await ClickIcon(accept ? "Accept suggestion" : "Dismiss suggestion", "Flowering");
        Assert.Equal(id, handler.Review!.RevisionId);
        var decision = Assert.Single(handler.Review.Decisions);
        Assert.Equal(accept, decision.Accept);
        Assert.Equal(accept ? "Reviewed wording" : "Wording", decision.Text);
        // The remaining suggestion can be saved immediately using the next revision's receipt.
        Assert.Contains("Applicable blocks (1 selected)", await renderer.Dispatcher.InvokeAsync(root.ToHtmlString));
        await ClickIcon("Accept suggestion", "Setting");
        Assert.Equal(4L, handler.Review.Version);
        Assert.NotEqual(id, handler.Review.RevisionId);
        Assert.Equal("remaining receipt", handler.Review.Receipt);
        var secondDecision = Assert.Single(handler.Review.Decisions);
        Assert.Equal(other.Id, secondDecision.Id);
        Assert.Equal("Custom wording for the other card", secondDecision.Text);
        Assert.Equal([1], secondDecision.LabSoilIds);
        Assert.Equal(3, handler.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Manual_product_defaults_to_all_reported_blocks_and_saves_the_agronomists_selection(bool deselectWest)
    {
        using var handler = new BiologicalHandler(new([], ""));
        await using var services = await BiologicalServices(handler);
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var capture = (CaptureComponents)services.GetRequiredService<IComponentActivator>();
        var document = new SoilReportDocument { Id = Guid.NewGuid(), SurveyId = 10, Blocks = [
            new() { LabSoilId = 1, Name = "East" }, new() { LabSoilId = 2, Name = "West" },
            new() { LabSoilId = 3, Name = "Excluded", Excluded = true }] };
        await renderer.Dispatcher.InvokeAsync(() => renderer.RenderComponentAsync<SoilBiologicalReview>(
            ParameterView.FromDictionary(new Dictionary<string, object?> { ["Document"] = document, ["Version"] = 3L })));
        Task Click(string label) => renderer.Dispatcher.InvokeAsync(() => capture.Buttons.Last(b => b.Text == label).Click.InvokeAsync(new MouseEventArgs()));
        await Click("Add product");
        DxButton AcceptProduct() => capture.Buttons.Last(b => b.IconCssClass == "oi oi-check");
        Assert.False(AcceptProduct().Enabled);
        var discard = capture.Buttons.Last(b => b.IconCssClass == "oi oi-trash");
        Assert.True(string.IsNullOrEmpty(discard.Text));
        Assert.True(string.IsNullOrEmpty(AcceptProduct().Text));
        // Discard closes the manual form locally, and opening it again starts a fresh entry.
        var beforeDiscard = handler.Requests;
        await renderer.Dispatcher.InvokeAsync(() => discard.Click.InvokeAsync(new MouseEventArgs()));
        Assert.Equal(beforeDiscard, handler.Requests);
        Assert.Null(handler.Review);
        await Click("Add product");
        // West is the last rendered block. Its selection must survive product, direction and wording changes.
        Assert.True(capture.LastBlockCheckBox!.Checked);
        if (deselectWest)
            await renderer.Dispatcher.InvokeAsync(() => capture.LastBlockCheckBox.CheckedChanged.InvokeAsync(false));
        var picker = capture.Products!;
        Assert.Equal(ListSearchFilterCondition.Contains, picker.SearchFilterCondition);
        Assert.Equal(new[] { "Evergrow", "Lipoguard", "Setbest" }, picker.Data.Select(p => p.Name));
        await renderer.Dispatcher.InvokeAsync(() => picker.ValueChanged.InvokeAsync("Setbest"));
        Assert.Equal("Use at flowering.", capture.Wording!.Text);
        await renderer.Dispatcher.InvokeAsync(() => picker.ValueChanged.InvokeAsync("Lipoguard"));
        Assert.True(string.IsNullOrEmpty(capture.Wording!.Text));
        await renderer.Dispatcher.InvokeAsync(() => picker.ValueChanged.InvokeAsync("Evergrow"));
        Assert.True(string.IsNullOrEmpty(capture.Wording!.Text));
        var planting = capture.Directions!.Data.Single(d => d.Direction.Timing == "Planting");
        await renderer.Dispatcher.InvokeAsync(() => capture.Directions.ValueChanged.InvokeAsync(planting));
        Assert.Equal("Apply at planting.", capture.Wording!.Text);
        await renderer.Dispatcher.InvokeAsync(() => capture.Wording!.TextChanged.InvokeAsync("Apply with irrigation."));
        Assert.True(AcceptProduct().Enabled);
        await renderer.Dispatcher.InvokeAsync(() => AcceptProduct().Click.InvokeAsync(new MouseEventArgs()));
        Assert.Empty(handler.Review!.Decisions);
        Assert.Equal("", handler.Review.Receipt);
        Assert.Equal("Evergrow", handler.Review.ManualProduct!.Product);
        Assert.Equal("Planting", handler.Review.ManualProduct.Timing);
        Assert.Equal("Apply with irrigation.", handler.Review.ManualProduct.Text);
        Assert.Equal(deselectWest ? new[] { 1 } : new[] { 1, 2 }, handler.Review.ManualProduct.LabSoilIds.Order());
    }

    private static async Task<ServiceProvider> BiologicalServices(BiologicalHandler handler)
    {
        var tokens = new ServerTokenStore(new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())), new EphemeralDataProtectionProvider());
        await tokens.SetAsync("test-session", new("test-access", DateTime.UtcNow.AddMinutes(15), "refresh"));
        var collection = new ServiceCollection().AddLogging();
        // Draft evidence uses the same role check as saved recommendations.
        collection.AddAuthorizationCore();
        collection.AddCascadingAuthenticationState();
        collection.AddSingleton<AuthenticationStateProvider>(new UserState());
        collection.AddDevExpressBlazor();
        collection.AddSingleton(new SoilReportApiClient(new ClientFactory(handler), new UserState(), new ApiTokenService(tokens, null!)));
        collection.AddSingleton(new ProductLibraryApiClient(new ClientFactory(handler), new UserState(), new ApiTokenService(tokens, null!)));
        collection.AddSingleton<NavigationManager, TestNavigation>(); collection.AddSingleton<IJSRuntime, NoJavaScript>();
        collection.AddSingleton<IComponentActivator, CaptureComponents>();
        return collection.BuildServiceProvider();
    }

    // Use the actual web client and DevExpress callbacks without contacting SILO, OpenAI or a real report.
    private sealed class BiologicalHandler(BiologicalBatch _batch) : HttpMessageHandler
    {
        public int Requests { get; private set; }
        public BiologicalReview? Review { get; private set; }
        private readonly HashSet<Guid> _reviewed = [];
        public BiologicalRequest? LastSuggestionRequest { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests++;
            if (request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath == "/product-references/search")
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new ProductLibraryResults("edition", [],
                    [new("Setbest","Potato","Flowering","Use at flowering.","Agronomist"),
                     new("Evergrow","Cane","Planting","Apply at planting.","Agronomist"),
                     new("Evergrow","Cane","Side-dressing","Optional repeat.","Agronomist")],
                    [new("1","SB5","Setbest 5L"),new("2","SB20","Setbest 20L"),new("3","EVL","Evergrow NP Litres"),new("4","LG5","Lipoguard 5L")])) };
            if (request.Method == HttpMethod.Post)
            {
                LastSuggestionRequest = await request.Content!.ReadFromJsonAsync<BiologicalRequest>(token);
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(_batch) };
            }
            Assert.Equal("/soil-reports/10/biological-review", request.RequestUri!.AbsolutePath);
            Review = await request.Content!.ReadFromJsonAsync<BiologicalReview>(token);
            _reviewed.UnionWith(Review!.Decisions.Select(d => d.Id));
            var remaining = _batch.Suggestions.Where(s => !_reviewed.Contains(s.Id)).ToList();
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new SoilReportWorkspace {
                Document = new() { Id = Guid.NewGuid(), SurveyId = 10 }, Settings = new() { Version = Review.Version + 1 },
                RemainingBiologicalSuggestions = remaining.Count == 0 ? null : new(remaining, "remaining receipt", _batch.PlanningPeriod)
            }) };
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
            new ClaimsPrincipal(new ClaimsIdentity([new Claim(AuthConstants.SessionClaim, "test-session"),
                new Claim(ClaimTypes.Role, ApiModels.MetaGrow.MetaGrowRoles.Agronomist)], "Cookies"))));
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
