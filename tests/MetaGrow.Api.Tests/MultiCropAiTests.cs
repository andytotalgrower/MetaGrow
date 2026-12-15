using System.Reflection;
using System.Text.Json;
using ApiModels;
using Metagen.Shared.Services;
using MetaGrow.Api.Models;
using MetaGrow.Api.Services;
using MetaGrow.Api.Services.MultiCrop;
using MetaGrow.Shared.Models;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;

namespace MetaGrow.Api.Tests;

/// <summary>Synthetic Core and model calls only. No startup, live credentials, database or customer content.</summary>
public sealed class MultiCropAiTests
{
    private static readonly DateTime _version = new(2026, 12, 14, 8, 0, 0, 123);
    private readonly Core _core;
    private readonly Model _model = new();
    private readonly MultiCropAiService _service;

    public MultiCropAiTests()
    {
        var api = DispatchProxy.Create<ITgsApiService, Core>();
        _core = (Core)api;
        _service = new(api, _model, new EphemeralDataProtectionProvider(), NullLogger<MultiCropAiService>.Instance);
    }

    // Request all five multi-crop sections, including those protected by existing comments.
    private Task<MultiCropAiBatch> Generate() => _service.Generate(42, new(_version,
        Enum.GetValues<MultiCropSection>().Except([MultiCropSection.Observations]).ToArray(),
        "North Row, Example Estate. Contact grower@example.test."), "reviewer", "token", default);

    [Theory]
    [InlineData(0)]
    [InlineData(20)]
    [InlineData(30)]
    [InlineData(100)]
    [InlineData(99)]
    public async Task Disallowed_status_prevents_even_a_direct_provider_request(int status)
    {
        _core.Editor.Survey.StatusId = status;
        await Assert.ThrowsAsync<InvalidOperationException>(Generate);
        Assert.Equal(0, _model.Calls);
        Assert.Equal(0, _core.Writes);
    }

    [Fact]
    public async Task No_model_call_for_existing_text_or_empty_evidence()
    {
        var survey = _core.Editor.Survey;
        survey.KeyFindings2 = survey.PlantHealthComments = survey.BeneficialPestComments =
            survey.DiseaseComments = survey.SoilMoistureComments = "Written";
        Assert.Empty((await Generate()).Proposals);
        survey.DiseaseComments = null;
        _core.Sheet.Readings.Clear();
        Assert.Empty((await Generate()).Proposals);
        Assert.Equal(0, _model.Calls);
        Assert.Equal(0, _core.Writes);
    }

    [Fact]
    public async Task Evidence_is_private_and_reviewed_save_is_the_only_write()
    {
        var batch = await Generate();
        Assert.Equal(0, _core.Writes);
        Assert.Equal(1, _model.Calls);
        Assert.DoesNotContain("North Row", _model.Input);
        Assert.DoesNotContain("Excluded", _model.Input);
        Assert.DoesNotContain("Estate", _model.Input);
        Assert.DoesNotContain("example.test", _model.Input);
        Assert.DoesNotContain("Private", _model.Input);
        Assert.DoesNotContain("KeyFindings", _model.Input);
        Assert.Contains("report score 12", _model.Input);
        Assert.Contains("previous score 21", _model.Input);
        Assert.DoesNotContain("report score 0", _model.Input);
        Assert.Contains("North Row", Assert.Single(batch.Proposals).Text);
        Assert.Contains("Plant note 2", batch.Proposals.Single().Evidence.Single());
        Assert.NotEmpty(batch.Receipt);
        var review = new MultiCropAiReview([new(batch.Receipt, [MultiCropSection.PlantHealth])]);
        await _service.Validate(42, review, "reviewer", "token");
        Assert.Equal(0, _core.Writes);
        var request = new MultiCropSurveyEditorUpdateRequest
        {
            ActiveBlockIds = [1], ExpectedModificationDate = _version, SurveyDate = _version.Date,
            // A malformed client update must not replace a field outside the accepted section.
            KeyFindings2 = "Unrequested replacement", PlantHealthComments = "Human revision", AgronomistId = 7
        };
        await _service.Save(42, new(review, request), "reviewer", "staff@example.test", "token", default);
        Assert.Equal(1, _model.Calls);
        Assert.Equal(1, _core.Writes);
        Assert.Equal("staff@example.test", _core.Saved!.ModifiedBy);
        Assert.Equal("Private second finding", _core.Saved.KeyFindings2);
        Assert.Equal("Human revision", _core.Saved.PlantHealthComments);
        Assert.Equal("PlantHealth", Assert.Single(_core.Saved.RequiredBlankSections!));
    }

    [Fact]
    public async Task Mixed_reviews_keep_captions_and_history_out_of_key_findings()
    {
        _core.Editor.Survey.KeyFindings2 = null;
        _core.Caption = "Fruit drop near North Row.";
        var batch = await Generate();
        Assert.Equal(2, _model.Calls);
        Assert.Contains("Photo caption", _model.Observations);
        Assert.DoesNotContain("North Row", _model.Observations);
        Assert.DoesNotContain("KeyFindings", _model.Observations);
        Assert.DoesNotContain("Photo caption", _model.Findings);
        Assert.DoesNotContain("History", _model.Findings);
        Assert.Contains("KeyFindings", _model.Findings);
        Assert.Equal(2, batch.Proposals.Count);
        _core.Caption = "Changed after generation";
        var review = new MultiCropAiReview([new(batch.Receipt, [MultiCropSection.PlantHealth])]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.Validate(42, review, "reviewer", "token"));
        Assert.Equal(0, _core.Writes);
    }

    [Theory]
    [InlineData("status")]
    [InlineData("note")]
    [InlineData("comment")]
    [InlineData("coverage")]
    [InlineData("prior")]
    public async Task Changes_while_the_model_is_running_discard_the_result(string change)
    {
        _model.During = () => Change(change);
        await Assert.ThrowsAsync<InvalidOperationException>(Generate);
        Assert.Equal(1, _model.Calls);
        Assert.Equal(0, _core.Writes);
    }

    [Theory]
    [InlineData("status")]
    [InlineData("note")]
    [InlineData("comment")]
    [InlineData("coverage")]
    [InlineData("prior")]
    public async Task Stale_receipt_cannot_stage_or_save_after_changes(string change)
    {
        var batch = await Generate();
        var review = new MultiCropAiReview([new(batch.Receipt, [MultiCropSection.PlantHealth])]);
        Change(change);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.Validate(42, review, "reviewer", "token"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.AcceptReport(42,
            new(batch.Receipt, new() { [MultiCropSection.PlantHealth] = "New wording" }), "reviewer", "staff", "token", default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.Save(42, new(review, new()), "reviewer", "staff", "token", default));
        Assert.Equal(0, _core.Writes);
    }

    private void Change(string change)
    {
        switch (change)
        {
            case "status": _core.Editor.Survey.StatusId = MultiCropSurveyStatus.AwaitingQa; break;
            case "note": _core.Sheet.Readings[0] = _core.Sheet.Readings[0] with { Version = "another mobile edit" }; break;
            case "comment": _core.Editor.Survey.PlantHealthComments = "Already filled"; break;
            case "coverage": _core.Editor.ActiveBlockIds.Clear(); break;
            case "prior": _core.PriorScore = 31; break;
        }
    }

    [Fact]
    public async Task Reject_receipts_for_another_actor_survey_or_unoffered_section()
    {
        var receipt = (await Generate()).Receipt;
        MultiCropAiReview Selection(MultiCropSection section) => new([new(receipt, [section])]);
        var valid = Selection(MultiCropSection.PlantHealth);
        await Assert.ThrowsAsync<ArgumentException>(() => _service.Validate(42, valid, "other", "token"));
        await Assert.ThrowsAsync<ArgumentException>(() => _service.Validate(3, valid, "reviewer", "token"));
        await Assert.ThrowsAsync<ArgumentException>(() => _service.Validate(42, Selection(MultiCropSection.KeyFindings), "reviewer", "token"));
        await Assert.ThrowsAsync<ArgumentException>(() => _service.Validate(42, new([new("forged", [MultiCropSection.Pests])]), "reviewer", "token"));
        Assert.Equal(0, _core.Writes);
    }

    [Theory]
    [InlineData("PlantHealth", "Invented [B2]", "F1")]
    [InlineData("PlantHealth", "Invented 76", "F1")]
    [InlineData("PlantHealth", "Unknown evidence", "F99")]
    [InlineData("KeyFindings", "Would replace the legacy second finding", "F1")]
    public async Task Reject_bad_evidence_and_unrequested_sections(string section, string text, string fact)
    {
        _model.Output = JsonSerializer.Serialize(new { bullets = new[] { new { section, text, facts = new[] { fact }, confirm = false } } });
        await Assert.ThrowsAsync<InvalidOperationException>(Generate);
        Assert.Equal(0, _core.Writes);
    }

    [Fact]
    public async Task Unsupported_claims_are_withheld_and_eligible_observations_survive()
    {
        _model.Output = """
            {"bullets":[
              {"section":"Pests","text":"Live larvae found in [B1].","facts":["F2"],"confirm":false},
              {"section":"Pests","text":"Nutborer larvae recorded in [B1].","facts":["F2"],"confirm":false},
              {"section":"Disease","text":"No disease seen.","facts":["F1"],"confirm":false},
              {"section":"SoilMoisture","text":"Moisture was good.","facts":["F1"],"confirm":false},
              {"section":"PlantHealth","text":"Spray tomorrow.","facts":["F1"],"confirm":false},
              {"section":"PlantHealth","text":"Some fruit drop.","facts":["F1"],"confirm":true}]}
            """;
        var batch = await Generate();
        var only = Assert.Single(batch.Proposals);
        Assert.Equal("Some fruit drop.", only.Text);
        Assert.True(only.Confirm);
        Assert.Equal(3, batch.Checks.Count);
    }

    // Saving one observation should not regenerate the other cards or silently accept a key finding.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Report_acceptance_renews_only_outstanding_proposals_with_unchanged_evidence(bool captionChanged)
    {
        _core.Editor.Survey.KeyFindings2 = null;
        var batch = await Generate();
        Assert.Equal(2, batch.Proposals.Count);
        var calls = _model.Calls;
        Task<SurveyReportAcceptanceResult> Accept(string receipt, Dictionary<MultiCropSection, string> wording) =>
            _service.AcceptReport(42, new(receipt, wording), "reviewer", "actor", "token", default);
        await Assert.ThrowsAsync<ArgumentException>(() => Accept(batch.Receipt,
            new() { [MultiCropSection.KeyFindings] = "Key", [MultiCropSection.PlantHealth] = "Health" }));
        Assert.Equal(0, _core.Writes);
        if (captionChanged) _core.AfterSave = () => _core.Caption = "Corrected while saving";
        var saved = await Accept(batch.Receipt, new() { [MultiCropSection.PlantHealth] = "Edited" });
        Assert.True(_core.Saved!.ReportSuggestionsOnly);
        Assert.Equal("PlantHealth", Assert.Single(_core.Saved.RequiredBlankSections!));
        Assert.Equal("Edited", _core.Saved.PlantHealthComments);
        Assert.Null(_core.Saved.KeyFindings1);
        Assert.Equal(_version.AddMinutes(1), saved.Version);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Accept(batch.Receipt, new() { [MultiCropSection.KeyFindings] = "Key" }));
        Assert.Equal(1, _core.Writes);
        if (captionChanged) Assert.Null(saved.RemainingReceipt);
        else
        {
            Assert.NotNull(saved.RemainingReceipt);
            await Assert.ThrowsAsync<ArgumentException>(() => Accept(saved.RemainingReceipt, new() { [MultiCropSection.PlantHealth] = "Second" }));
            var last = await Accept(saved.RemainingReceipt, new() { [MultiCropSection.KeyFindings] = "Key" });
            Assert.Null(last.RemainingReceipt);
            Assert.Equal("Key", _core.Saved.KeyFindings1);
            Assert.Equal("Edited", _core.Editor.Survey.PlantHealthComments);
            Assert.Equal(2, _core.Writes);
        }
        Assert.Equal(calls, _model.Calls);
    }

    private sealed class Model : IOpenAiResponseService
    {
        public string Output { get; set; } = """{"bullets":[{"section":"PlantHealth","text":"Fruit drop in [B1].","facts":["F1"],"confirm":false}]}""";
        public string Input { get; private set; } = "";
        public string Findings { get; private set; } = "";
        public string Observations { get; private set; } = "";
        public int Calls { get; private set; }
        public Action? During { get; set; }
        public Task<OpenAiTextResult> GenerateAsync(string instructions, string input, string? schema, int maxOutputTokens,
            CancellationToken cancellationToken, string schemaName)
        {
            Assert.Equal("multi_crop_survey", schemaName);
            using var contract = JsonDocument.Parse(schema!);
            Input = input;
            Calls++;
            During?.Invoke();
            // Each isolated request may return only the sections allowed by its own contract.
            if (input.Contains("KeyFindings"))
            {
                Findings = input;
                return Task.FromResult(new OpenAiTextResult(Output.Replace("PlantHealth", "KeyFindings"), "test", 10, 5));
            }
            Observations = input;
            return Task.FromResult(new OpenAiTextResult(Output, "test", 10, 5));
        }
    }

    // Each test owns its simulated survey so no database state or real user identity is needed.
    public class Core : DispatchProxy
    {
        public Action? AfterSave { get; set; }
        public MultiCropSurveyEditorDto Editor { get; private set; } = new()
        {
            Survey = new() { SurveyId = 42, SurveyDate = _version.Date, ModificationDate = _version, StatusId = 10,
                PropertyName = "Example Estate", AgronomistName = "Private Agronomist", CropTypeName = "Macadamia",
                AgronomistId = 7, BillingComments = "Private billing", KeyFindings2 = "Private second finding" },
            ActiveBlockIds = [1], Blocks = [new() { BlockId = 1, IsActive = true, BlockName = "North Row", NoPlants = 10 }]
        };
        public MultiCropFieldSheet Sheet { get; } = new()
        {
            SurveyId = 42, Version = _version, StatusId = 10,
            Blocks = [new(1, "North Row", 10, true), new(2, "Excluded block", 10, false)],
            Fields = [new(8, "Nutborer larvae", "Pests", "PEST", "int", 0, 5, "%", null, true)],
            Readings = [new(1, 1, 2, 0, "Fruit drop in North Row at Example Estate.", null, "one"),
                new(2, 1, 2, 8, null, 1, "two"), new(3, 2, 1, 0, "Excluded details", null, "three")]
        };
        public int Writes { get; private set; }
        public int PriorScore { get; set; } = 21;
        public string? Caption { get; set; }
        public MultiCropSurveyEditorUpdateRequest? Saved { get; private set; }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method!.Name)
            {
                case nameof(ITgsApiService.GetMultiCropSurveyEditor): return Task.FromResult(Editor);
                case nameof(ITgsApiService.GetMultiCropFields): return Task.FromResult(Sheet);
                case nameof(ITgsApiService.GetMultiCropSurveySummaries):
                    return Task.FromResult(new List<MultiCropSurveySummaryDto> { new() { SurveyId = 41, SurveyDate = _version.Date.AddDays(-7), StatusId = 100 } });
                case nameof(ITgsApiService.GetMultiCropOnlineReport):
                    var id = (int)args![0]!;
                    // The completed comparison must have been available before the current visit.
                    return Task.FromResult(new MultiCropOnlineReportDto { SurveyId = id, ModificationDate = id == 42 ? Editor.Survey.ModificationDate : _version.AddDays(-7), StatusId = id == 42 ? 10 : 100,
                        SurveyDate = _version.Date.AddDays(id == 42 ? 0 : -7), KeyFindings = ["Private text"],
                        Photos = [new() { BlockId = 1, Comments = Caption, Url = "Private URL" }],
                        Blocks = [new() { BlockId = 1, NoPlants = 10, SummaryValues = [
                            new() { MetricLabel = "Nutborer larvae", MetricCode = "NBL", Value = id == 42 ? 12 : PriorScore },
                            new() { MetricLabel = "Disease", Value = 0 }] }] });
                case nameof(ITgsApiService.UpdateMultiCropSurveyEditor):
                    Writes++;
                    Saved = (MultiCropSurveyEditorUpdateRequest)args![1]!;
                    if (Saved.ReportSuggestionsOnly)
                    {
                        // Mimic the independent DTO returned over HTTP after a successful header-only save.
                        Editor = JsonSerializer.Deserialize<MultiCropSurveyEditorDto>(JsonSerializer.Serialize(Editor))!;
                        Editor.Survey.ModificationDate = Sheet.Version = Sheet.Version.AddMinutes(1);
                        Editor.Survey.PlantHealthComments ??= Saved.PlantHealthComments;
                        Editor.Survey.KeyFindings1 ??= Saved.KeyFindings1;
                        AfterSave?.Invoke();
                        return Task.FromResult(Editor);
                    }
                    Editor.Survey.PlantHealthComments = Saved.PlantHealthComments;
                    return Task.FromResult(Editor);
                default: throw new NotSupportedException(method.Name);
            }
        }
    }
}
