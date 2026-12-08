using System.Net;
using System.Text.Json;
using DevExpress.Blazor;
using MetaGrow.Shared.Models;
using MetaGrow.Web.Components.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Web.HtmlRendering;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace MetaGrow.Web.Tests;

public sealed class SoilReportKeyActionDraftTests
{
    [Fact]
    public async Task Rendering_preserves_the_unsaved_advice_and_receipt_and_exposes_compact_review_controls()
    {
        var draft = Draft(); var before = JsonSerializer.Serialize(draft);
        await using var fixture = await Fixture.Create(draft);
        var html = await fixture.Html();

        Assert.Contains("Constructive summary", html);
        Assert.Contains("Keep this lime wording", html);
        Assert.Contains("Accept action: Summary", html);
        Assert.Contains("Delete action: Lime", html);
        Assert.Contains("2 actions awaiting review", html);
        Assert.Contains("no-print", html);
        Assert.DoesNotContain("Save and preview", await fixture.Html());
        Assert.Equal(before, JsonSerializer.Serialize(draft));
        Assert.Equal(0, fixture.Changes); Assert.Equal(0, fixture.Saves);
    }

    [Fact]
    public async Task Tick_requests_an_immediate_save_for_only_the_selected_action()
    {
        var draft = Draft();
        await using var fixture = await Fixture.Create(draft);
        await fixture.Click(fixture.Button("Accept action: Summary"));
        Assert.Equal(1, fixture.Saves);
        Assert.Same(draft.Actions[0], Assert.Single(fixture.Selected));
    }

    [Fact]
    public async Task Accept_all_saves_remaining_actions_in_one_request()
    {
        var draft = Draft();
        draft.Actions.Add(new() { Title = "Boron", AiSource = new() { SuggestionId = Guid.NewGuid() } });
        await using var fixture = await Fixture.Create(draft);
        await fixture.AnswerDeletion("Lime", true);
        await fixture.Click(fixture.AcceptAllButton);

        Assert.Equal(new[] { "Summary", "Boron" }, fixture.Selected.Select(action => action.Title));
        Assert.Equal(1, fixture.Saves);
    }

    [Fact]
    public async Task Cancelling_an_edit_keeps_the_previous_wording()
    {
        var draft = Draft();
        await using var fixture = await Fixture.Create(draft);
        await fixture.Click(fixture.Button("Edit action: Summary"));
        await fixture.TypeAdvice("Tentative wording");
        await fixture.Click(fixture.Button("Cancel edit: Summary"));
        Assert.Equal("Constructive summary", draft.Actions[0].Text);
        Assert.True(fixture.Button("Accept action: Summary").Enabled);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Accepting_inline_edits_keeps_the_signed_source(bool bulk)
    {
        var draft = Draft();
        var signedSource = draft.Actions[1].AiSource;
        await using var fixture = await Fixture.Create(draft);
        await fixture.Click(fixture.Button("Edit action: Lime"));
        await fixture.TypeAdvice("  ");
        Assert.False(fixture.AcceptAllButton.Enabled);
        await fixture.TypeAdvice("Apply after harvest.");
        await fixture.Click(bulk ? fixture.AcceptAllButton : fixture.Button("Accept action: Lime"));
        Assert.Equal("Apply after harvest.", draft.Actions[1].Text);
        Assert.Same(signedSource, draft.Actions[1].AiSource);
        Assert.Contains(draft.Actions[1], fixture.Selected);
        Assert.Equal(1, fixture.Saves);
    }

    [Fact]
    public async Task Delete_keeps_summary_and_provenance_until_the_last_action_is_explicitly_removed()
    {
        var draft = Draft();
        await using var fixture = await Fixture.Create(draft);
        var summaryDelete = fixture.Button("Delete action: Summary");
        Assert.False(summaryDelete.Enabled);
        Assert.Contains("Keep the opening Summary", await fixture.Html());
        // Calling a disabled callback directly also exercises the handler's stale-event guard.
        await fixture.Click(summaryDelete);
        Assert.Equal(2, draft.Actions.Count); Assert.Equal(0, fixture.Changes);

        await fixture.AnswerDeletion("Lime", false);
        Assert.Equal(2, draft.Actions.Count); Assert.Equal(0, fixture.Changes);
        await fixture.AnswerDeletion("Lime", true);
        Assert.Equal("Summary", Assert.Single(draft.Actions).Title);
        Assert.Equal("signed-receipt", Assert.Single(draft.AiSuggestionReceipts));
        Assert.True(fixture.Button("Delete action: Summary").Enabled);
        await fixture.AnswerDeletion("Summary", true);
        Assert.Empty(draft.Actions); Assert.Empty(draft.AiSuggestionReceipts);
        Assert.DoesNotContain("Save and preview", await fixture.Html());
        Assert.Contains("No draft actions remain", await fixture.Html());
        Assert.Equal(2, fixture.Changes); Assert.Equal(0, fixture.Saves);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task Busy_or_read_only_review_blocks_stale_accept_delete_and_save_callbacks(bool busy, bool canReview)
    {
        var draft = Draft(); var before = JsonSerializer.Serialize(draft);
        await using var fixture = await Fixture.Create(draft);
        var accept = fixture.Button("Accept action: Lime");
        var delete = fixture.Button("Delete action: Lime");
        var acceptAll = fixture.AcceptAllButton;
        await fixture.Update(draft, busy, canReview);
        await fixture.Click(accept); await fixture.Click(delete); await fixture.Click(acceptAll);

        Assert.Equal(before, JsonSerializer.Serialize(draft));
        Assert.Equal(0, fixture.Changes); Assert.Equal(0, fixture.Saves);
        var html = await fixture.Html();
        if (!canReview)
        {
            Assert.DoesNotContain("Accept action:", html);
            Assert.DoesNotContain("Delete action:", html);
            Assert.DoesNotContain("Save and preview", html);
            Assert.Contains("Keep this lime wording", html);
        }
        else Assert.False(fixture.Button("Accept action: Lime").Enabled);
    }

    [Fact]
    public async Task Saved_advice_changes_only_after_saving_edits_or_confirming_the_named_deletion()
    {
        var document = new SoilReportDocument { Id = Guid.NewGuid(), Status = "Awaiting QA", Actions = Draft().Actions };
        var changes = new List<SoilReportActionChange>();
        await using var fixture = await Fixture.CreateSaved(document, changes);
        await fixture.AnswerDeletion("Lime", false);
        Assert.Empty(changes);
        await fixture.Click(fixture.Button("Edit action: Lime"));
        await fixture.TypeAdvice("Apply according to the reviewed table.");
        await fixture.Click(fixture.TextButton("Cancel"));
        Assert.Empty(changes);
        Assert.Equal("Keep this lime wording", document.Actions[1].Text);
        await fixture.Click(fixture.Button("Edit action: Lime"));
        await fixture.TypeAdvice("Final advice.");
        await fixture.Click(fixture.TextButton("Save"));
        Assert.Equal(new SoilReportActionChange(document.Id, 7, 1, false, "Lime", "Final advice."), Assert.Single(changes));
        // This fixture records requests without replacing the document, as on a failed save.
        await fixture.Click(fixture.TextButton("Cancel"));
        await fixture.AnswerDeletion("Lime", true);
        Assert.Equal(new SoilReportActionChange(document.Id, 7, 1, true), changes[1]);
    }

    [Fact]
    public async Task Saved_action_arrows_allow_only_adjacent_moves_below_summary()
    {
        var document = new SoilReportDocument { Id = Guid.NewGuid(), Status = "Ready for QA", Actions = Draft().Actions };
        document.Actions.Add(new() { Title = "Boron", Text = "Reviewed advice." });
        var changes = new List<SoilReportActionChange>();
        await using var fixture = await Fixture.CreateSaved(document, changes);
        foreach (var label in new[] { "Move action up: Summary", "Move action down: Summary", "Move action up: Lime", "Move action down: Boron" })
        {
            var button = fixture.Button(label);
            Assert.False(button.Enabled);
            await fixture.Click(button);
        }
        Assert.Empty(changes);
        // The rendered controls send only the row, direction and concurrency guard to the staff page.
        var up = fixture.Button("Move action up: Boron");
        var down = fixture.Button("Move action down: Lime");
        Assert.True(up.Enabled); Assert.True(down.Enabled);
        await fixture.Click(up); await fixture.Click(down);
        Assert.Equal(new SoilReportActionChange(document.Id, 7, 2, false, MoveOffset: -1), changes[0]);
        Assert.Equal(new SoilReportActionChange(document.Id, 7, 1, false, MoveOffset: 1), changes[1]);
    }

    private static SoilReportEdit Draft() => new()
    {
        Actions =
        [
            new() { Title = "Summary", Text = "Constructive summary", AiSource = new() { SuggestionId = Guid.NewGuid() } },
            new() { Title = "Lime", Text = "Keep this lime wording", AiSource = new() { SuggestionId = Guid.NewGuid() } }
        ],
        AiSuggestionReceipts = ["signed-receipt"]
    };

    // Invoke the real rendered DevExpress callbacks; no HTTP transport, model call or database is configured.
    private sealed class Fixture : IAsyncDisposable
    {
        private readonly ServiceProvider _services;
        private readonly HtmlRenderer _renderer;
        private readonly CaptureComponents _capture = new();
        private HtmlRootComponent _root;
        private int _changes;
        private int _saves;
        public int Changes => _changes;
        public int Saves => _saves;
        public List<SoilReportAction> Selected { get; private set; } = [];
        public DxButton AcceptAllButton => _capture.Buttons.Last(button => button.Text == "Accept all");

        private Fixture()
        {
            var collection = new ServiceCollection().AddLogging(); collection.AddDevExpressBlazor();
            collection.AddSingleton<NavigationManager, TestNavigation>(); collection.AddSingleton<IJSRuntime, NoJavaScript>();
            collection.AddSingleton<IComponentActivator>(_capture);
            _services = collection.BuildServiceProvider();
            _renderer = new(_services, _services.GetRequiredService<ILoggerFactory>());
        }

        public static async Task<Fixture> Create(SoilReportEdit draft)
        {
            var fixture = new Fixture();
            fixture._root = await fixture._renderer.Dispatcher.InvokeAsync(() => fixture._renderer.RenderComponentAsync<SoilReportKeyActionDraft>(fixture.Parameters(draft)));
            return fixture;
        }

        public static async Task<Fixture> CreateSaved(SoilReportDocument document, List<SoilReportActionChange> changes)
        {
            var fixture = new Fixture();
            fixture._root = await fixture._renderer.Dispatcher.InvokeAsync(() => fixture._renderer.RenderComponentAsync<SoilReportSavedActions>(
                ParameterView.FromDictionary(new Dictionary<string, object?> { ["Document"] = document, ["Version"] = 7L,
                    ["Changed"] = EventCallback.Factory.Create<SoilReportActionChange>(fixture, changes.Add) })));
            return fixture;
        }

        public DxButton TextButton(string label) => _capture.Buttons.Last(button => button.Text == label);
        public DxButton Button(string label) => _capture.Buttons.Last(button => button.Attributes is not null
            && button.Attributes.TryGetValue("aria-label", out var value) && value?.ToString() == label);
        public Task Click(DxButton button) => _renderer.Dispatcher.InvokeAsync(() => button.Click.InvokeAsync(new MouseEventArgs()));
        public async Task AnswerDeletion(string title, bool confirm)
        {
            var pending = Click(Button("Delete action: " + title));
            await _renderer.Dispatcher.InvokeAsync(() =>
            {
                // The server renderer has no popup portal. Resolve the same dialog callback as its footer buttons.
                Assert.True(_capture.Popup!.Visible);
                Assert.Equal("Delete key action", _capture.Popup.HeaderText);
                Assert.False(pending.IsCompleted);
                typeof(ConfirmDialog).GetMethod("Close", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(_capture.Dialog, [confirm]);
            });
            await pending;
        }
        public Task TypeAdvice(string text) => _renderer.Dispatcher.InvokeAsync(() => _capture.Memo!.TextChanged.InvokeAsync(text));
        public Task<string> Html() => _renderer.Dispatcher.InvokeAsync(() => WebUtility.HtmlDecode(_root.ToHtmlString()));
        public Task Update(SoilReportEdit draft, bool busy = false, bool canReview = true) =>
            _renderer.Dispatcher.InvokeAsync(() => _capture.Component!.SetParametersAsync(Parameters(draft, busy, canReview)));
        private ParameterView Parameters(SoilReportEdit draft, bool busy = false, bool canReview = true) => ParameterView.FromDictionary(new Dictionary<string, object?>
        {
            ["Draft"] = draft, ["Busy"] = busy, ["CanReview"] = canReview,
            ["Changed"] = EventCallback.Factory.Create(this, () => _changes++),
            ["SaveRequested"] = EventCallback.Factory.Create<List<SoilReportAction>>(this, selected => { Selected = selected; _saves++; })
        });
        public async ValueTask DisposeAsync() { await _renderer.DisposeAsync(); await _services.DisposeAsync(); }
    }

    private sealed class CaptureComponents : IComponentActivator
    {
        private SoilReportKeyActionDraft? _component;
        private readonly List<DxButton> _buttons = [];
        public DxMemo? Memo { get; private set; }
        public ConfirmDialog? Dialog { get; private set; }
        public DxPopup? Popup { get; private set; }
        public SoilReportKeyActionDraft? Component => _component;
        public IReadOnlyList<DxButton> Buttons => _buttons;
        public IComponent CreateInstance(Type componentType)
        {
            var component = (IComponent)Activator.CreateInstance(componentType)!;
            if (component is SoilReportKeyActionDraft draft) _component = draft;
            if (component is DxButton button) _buttons.Add(button);
            if (component is DxMemo memo) Memo = memo;
            if (component is ConfirmDialog dialog) Dialog = dialog;
            if (component is DxPopup popup) Popup = popup;
            return component;
        }
    }

    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("https://localhost/", "https://localhost/soil-report/10");
    }
    private sealed class NoJavaScript : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => ValueTask.FromResult(default(TValue)!);
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) => InvokeAsync<TValue>(identifier, args);
    }
}
