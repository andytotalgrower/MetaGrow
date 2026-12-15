using System.Reflection;
using System.Text.Json;
using ApiModels;
using Metagen.Shared.Services;
using MetaGrow.Api.Models;
using MetaGrow.Api.Services;
using MetaGrow.Api.Services.Surveys;
using MetaGrow.Shared.Models;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;

namespace MetaGrow.Api.Tests;

/// <summary>Exercise the real review service with in-memory survey and model doubles only.</summary>
public sealed class BananaAiTests
{
    private static readonly DateTime _version = new(2026, 12, 1, 10, 15, 0, 123);
    private readonly Core _core;
    private readonly Model _model = new();
    private readonly BananaAiService _service;

    public BananaAiTests()
    {
        var api = DispatchProxy.Create<ITgsApiService, Core>();
        _core = (Core)api;
        _service = new(api, _model, new EphemeralDataProtectionProvider(), NullLogger<BananaAiService>.Instance);
    }

    private Task<MultiCropAiBatch> Generate() =>
        _service.Generate(11, new(_version, [MultiCropSection.Observations], ""), "user", "token", default);
    private static MultiCropAiReview Review(MultiCropAiBatch batch) => new([new(batch.Receipt, [MultiCropSection.Observations])]);

    [Theory]
    [InlineData(0)]
    [InlineData(20)]
    [InlineData(30)]
    [InlineData(100)]
    [InlineData(99)]
    public async Task Requires_in_progress_on_the_server(int status)
    {
        _core.Editor.Survey.StatusId = status;
        await Assert.ThrowsAsync<InvalidOperationException>(Generate);
        Assert.Equal(0, _model.Calls);
        Assert.Null(_core.Saved);
    }

    [Fact]
    public async Task Requires_empty_legacy_comments_and_current_evidence()
    {
        var survey = _core.Editor.Survey;
        survey.Comments1 = "First comment";
        Assert.Empty((await Generate()).Proposals);
        survey.Comments1 = "";
        survey.Comments2 = "Second comment";
        Assert.Empty((await Generate()).Proposals);
        survey.Comments2 = "";
        _core.Sheet.Plants.Clear();
        _core.Sheet.Blocks.Clear();
        Assert.Empty((await Generate()).Proposals);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            _service.Generate(11, new(_version, [MultiCropSection.KeyFindings], ""), "user", "token", default));
        Assert.Equal(0, _model.Calls);
        Assert.Null(_core.Saved);
    }

    [Fact]
    public async Task Private_evidence_with_personal_acceptance_and_only_one_explicit_guarded_save()
    {
        var batch = await Generate();
        var proposal = Assert.Single(batch.Proposals);
        Assert.True(proposal.Confirm);
        Assert.Equal("Rust thrips feeding marks in West Row.", proposal.Text);
        Assert.Contains("Photo caption", _model.Input);
        Assert.Contains("feeding marks only", _model.Input);
        Assert.Contains("previous 1", _model.Input);
        Assert.DoesNotContain("Private", _model.Input);
        Assert.DoesNotContain("West Row", _model.Input);
        Assert.DoesNotContain("example.test", _model.Input);
        Assert.DoesNotContain("Finger count", _model.Input);
        var review = Review(batch);
        await Assert.ThrowsAsync<ArgumentException>(() => _service.Validate(11, review, "other", "token"));
        await Assert.ThrowsAsync<ArgumentException>(() => _service.Validate(12, review, "user", "token"));
        await _service.Validate(11, review, "user", "token");
        Assert.Null(_core.Saved);
        var edit = new BananaSurveyEditorUpdateRequest
        {
            ExpectedModificationDate = _version, SurveyDate = _version.Date, AgronomistId = 3, FingerCountExcludedBlockIds = [1],
            KeyFindings = ["Unrequested replacement"], Comments1 = "Reviewed and edited", RequiredBlankSections = ["Pests"]
        };
        await _service.Save(11, new(review, edit), "user", "actor", "token", default);
        Assert.Equal("actor", _core.Saved!.ModifiedBy);
        Assert.Equal("Reviewed and edited", _core.Saved.Comments1);
        Assert.Equal("Observations", Assert.Single(_core.Saved.RequiredBlankSections!));
        Assert.Equal("Private decision", Assert.Single(_core.Saved.KeyFindings));
        Assert.Equal(1, _model.Calls);
    }

    [Fact]
    public async Task Inline_report_only_accepts_one_observation_and_preserves_manual_findings()
    {
        var batch = await Generate();
        Task<SurveyReportAcceptanceResult> Accept(MultiCropSection section, string text) =>
            _service.AcceptReport(11, new(batch.Receipt, new() { [section] = text }), "user", "actor", "token", default);
        await Assert.ThrowsAsync<ArgumentException>(() => Accept(MultiCropSection.KeyFindings, "New finding"));
        await Assert.ThrowsAsync<ArgumentException>(() => Accept(MultiCropSection.Observations, "  "));
        Assert.Null(_core.Saved);
        var result = await Accept(MultiCropSection.Observations, "Edited on report");
        Assert.True(_core.Saved!.ReportSuggestionsOnly);
        Assert.Equal("Observations", Assert.Single(_core.Saved.RequiredBlankSections!));
        Assert.Equal("Edited on report", _core.Saved.Comments1);
        Assert.Equal("actor", _core.Saved.ModifiedBy);
        Assert.Equal(_version, _core.Saved.ExpectedModificationDate);
        Assert.Empty(_core.Saved.KeyFindings);
        Assert.Null(result.RemainingReceipt);
        Assert.Equal(1, _model.Calls);
    }

    [Theory]
    [InlineData("completed")]
    [InlineData("qa")]
    [InlineData("comment")]
    [InlineData("caption")]
    [InlineData("plant")]
    [InlineData("prior")]
    public async Task Discard_late_generation_and_block_stale_acceptance_or_save(string change)
    {
        var review = Review(await Generate());
        _model.During = () =>
        {
            switch (change)
            {
                case "completed": _core.Editor.Survey.StatusId = 100; break;
                case "qa": _core.Sheet.StatusId = 20; break;
                case "comment": _core.Editor.Survey.Comments2 = "Late edit"; break;
                case "caption": _core.Report.Photos.Clear(); break;
                case "plant": _core.Sheet.Plants[0].Values["Notes"] = "Updated"; break;
                case "prior": _core.Earlier.StatusId = 10; break;
            }
        };
        await Assert.ThrowsAsync<InvalidOperationException>(Generate);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.Validate(11, review, "user", "token"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.AcceptReport(11,
            new(review.Selections.Single().Receipt, new() { [MultiCropSection.Observations] = "Edited" }), "user", "email", "token", default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.Save(11, new(review, new()), "user", "email", "token", default));
        Assert.Null(_core.Saved);
    }

    private sealed class Model : IOpenAiResponseService
    {
        public int Calls { get; private set; }
        public string Input { get; private set; } = "";
        public Action? During { get; set; }
        public Task<OpenAiTextResult> GenerateAsync(string instructions, string input, string? schema, int maxOutputTokens,
            CancellationToken cancellationToken, string schemaName)
        {
            using var contract = JsonDocument.Parse(schema!);
            Assert.DoesNotContain("KeyFindings", schema);
            Assert.Contains("Observations", schema);
            Input = input;
            Calls++;
            During?.Invoke();
            // A plausible historical topic and an unsupported pest sighting must both be withheld.
            return Task.FromResult(new OpenAiTextResult("""
                {"bullets":[
                    {"section":"Observations","text":"Aphids recorded in [B1].","facts":["F2"],"confirm":false},
                    {"section":"Observations","text":"Rust thrips feeding marks persist in [B1].","facts":["F2"],"confirm":false},
                    {"section":"Observations","text":"Rust thrips present in [B1].","facts":["F2"],"confirm":false},
                    {"section":"Observations","text":"Rust thrips feeding marks in [B1].","facts":["F2"],"confirm":false}]}
                """, "test", 1, 1));
        }
    }

    public class Core : DispatchProxy
    {
        public BananaSurveyEditorDto Editor { get; } = new()
        {
            Survey = new() { SurveyId = 11, SurveyDate = _version.Date, ModificationDate = _version, PropertyId = 9, StatusId = 10,
                AgronomistId = 3, PropertyName = "Private farm", KeyFindings = [new() { SequenceNo = 1, KeyFinding = "Private decision" }] },
            Blocks = [new() { BlockId = 1, BlockName = "West Row", IsActive = true }], FingerCountExcludedBlockIds = [1], PhotoCount = 2
        };
        public BananaFieldSheet Sheet { get; } = new()
        {
            SurveyId = 11, StatusId = 10, VisitDate = _version.Date, VisitVersion = _version,
            Blocks = [new(1, "West Row", 1, true, 2, null, null) { Summary = new() { ["Spray"] = "Private product" } }],
            Plants = [new() { PlantNo = 1, BlockId = 1, Values = new() { ["RustThrips"] = "M", ["ThirdTopHand"] = "18" } }]
        };
        public BananaFieldSheet Earlier { get; } = new()
        {
            SurveyId = 10, VisitVersion = _version.AddDays(-7), VisitDate = _version.Date.AddDays(-7), StatusId = 100,
            Blocks = [new(1, "West Row", 1, true, 1, null, null)], Plants = [new() { BlockId = 1, Values = new() { ["Notes"] = "Private history" } }]
        };
        public BananaOnlineReportDto Report { get; } = new()
        {
            SurveyId = 11, StatusId = 10, ModificationDate = _version, KeyFindings = ["Private report"],
            Photos = [new() { BlockId = 1, Comments = "Leaf colour in West Row at Private farm. staff@example.test", Url = "Private url" },
                new() { BlockId = 1, Comments = "Spray Private product" }]
        };
        public BananaSurveyEditorUpdateRequest? Saved { get; private set; }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method!.Name)
            {
                case nameof(ITgsApiService.GetBananaSurveyEditor): return Task.FromResult(Editor);
                case nameof(ITgsApiService.GetBananaFields): return Task.FromResult((int)args![0]! == 11 ? Sheet : Earlier);
                case nameof(ITgsApiService.GetBananaOnlineReport): return Task.FromResult(Report);
                case nameof(ITgsApiService.GetBananaSurveySummaries):
                    return Task.FromResult(new List<BananaSurveySummaryDto> { new()
                        { SurveyId = 10, SurveyDate = Earlier.VisitDate, LastModified = Earlier.VisitVersion, StatusId = 100, PropertyId = 9 } });
                case nameof(ITgsApiService.UpdateBananaSurveyEditor):
                    Saved = (BananaSurveyEditorUpdateRequest)args![1]!;
                    return Task.FromResult(Editor);
                default: throw new NotSupportedException(method.Name);
            }
        }
    }
}
