using ApiModels;
using MetaGrow.Shared.Models;
using MetaGrow.Shared.Services;
using MetaGrow.Web.Services;

namespace MetaGrow.Web.Tests;

public sealed class MultiCropAiReviewTests
{
    private static MultiCropSurveyEditorDto Editor() => new()
    {
        Survey = new() { SurveyId = 31, StatusId = MultiCropSurveyStatus.InProgress, CreationDate = new(2026, 12, 1) },
        ActiveBlockIds = [1, 2]
    };

    // Use one proposal per section to exercise the same blank-field checks on individual and bulk acceptance.
    private static MultiCropAiBatch Batch(string receipt = "first") => new(receipt, "test",
        Enum.GetValues<MultiCropSection>().Select(s => new MultiCropAiProposal(s, $"Draft {s}", ["Source"], s == MultiCropSection.Disease)).ToList(), []);

    [Theory]
    [InlineData(0)]
    [InlineData(20)]
    [InlineData(30)]
    [InlineData(100)]
    [InlineData(11)]
    public void Never_requests_or_applies_outside_in_progress(int status)
    {
        var editor = Editor();
        var review = new MultiCropAiReviewSession(editor, true);
        review.Show(Batch(), review.Request());
        var selection = review.Select(null)!;
        editor.Survey.StatusId = status;
        Assert.False(review.Automatic);
        Assert.Empty(review.Request().Sections);
        Assert.Null(review.Select(null));
        Assert.Equal(0, review.Apply(selection));
        Assert.Null(editor.Survey.PlantHealthComments);
    }

    [Theory]
    [InlineData("First", null)]
    [InlineData(null, "Legacy second")]
    [InlineData("First", "Legacy second")]
    public void Either_saved_finding_protects_both_boxes_and_other_saved_fields_stay_untouched(string? first, string? second)
    {
        var editor = Editor();
        editor.Survey.KeyFindings1 = first;
        editor.Survey.KeyFindings2 = second;
        editor.Survey.DiseaseComments = "Manual diagnosis";
        var review = new MultiCropAiReviewSession(editor, true);
        Assert.DoesNotContain(MultiCropSection.KeyFindings, review.Available);
        var request = review.Request();
        Assert.Equal(editor.Survey.CreationDate, request.Version);
        review.Show(Batch(), request);
        Assert.Equal(3, review.Apply(review.Select(null)!));
        Assert.Equal(first, editor.Survey.KeyFindings1);
        Assert.Equal(second, editor.Survey.KeyFindings2);
        Assert.Equal("Manual diagnosis", editor.Survey.DiseaseComments);
        Assert.Equal("Draft SoilMoisture", editor.Survey.SoilMoistureComments);
        Assert.Empty(review.ReviewForSave()!.ManualFields!);
        editor.Survey.DiseaseComments = "Edited manually";
        Assert.Equal(nameof(editor.Survey.DiseaseComments), Assert.Single(review.ReviewForSave()!.ManualFields!));
    }

    [Fact]
    public void Changes_during_generation_and_validation_win_over_edited_drafts()
    {
        var editor = Editor();
        var review = new MultiCropAiReviewSession(editor, true);
        var request = review.Request();
        editor.Survey.SoilMoistureComments = "Manual while waiting";
        review.Show(Batch(), request);
        Assert.Null(review.ReviewForSave());
        Assert.Null(editor.Survey.PlantHealthComments);
        var selection = review.Select(null)!;
        Assert.Equal(new[] { MultiCropSection.PlantHealth, MultiCropSection.Pests }, selection.Sections);
        editor.Survey.PlantHealthComments = "Manual before acceptance";
        review.Edits[MultiCropSection.Pests] = "Reviewed pest wording";
        Assert.Equal(1, review.Apply(selection));
        Assert.Equal(0, review.Apply(selection));
        Assert.Equal("Manual while waiting", editor.Survey.SoilMoistureComments);
        Assert.Equal("Manual before acceptance", editor.Survey.PlantHealthComments);
        Assert.Equal("Reviewed pest wording", editor.Survey.BeneficialPestComments);
        Assert.Null(editor.Survey.KeyFindings1);
        Assert.Null(editor.Survey.DiseaseComments);
        Assert.Equal(MultiCropSection.Pests, Assert.Single(Assert.Single(review.ReviewForSave()!.Selections).Sections));
    }

    [Fact]
    public void Review_is_scoped_to_saved_coverage_and_each_accepted_generation()
    {
        var editor = Editor();
        var review = new MultiCropAiReviewSession(editor, true);
        review.Show(Batch(), review.Request());
        var finding = review.Pending.Single(p => p.Section == MultiCropSection.KeyFindings);
        var selection = review.Select(finding)!;
        editor.ActiveBlockIds.Remove(2);
        Assert.Equal(0, review.Apply(selection));
        editor.ActiveBlockIds.Add(2);
        Assert.Equal(1, review.Apply(selection));
        Assert.Equal("Draft KeyFindings", editor.Survey.KeyFindings1);
        review.Guidance = "New details";
        Assert.Null(review.Select(null));
        review.Show(Batch("second"), review.Request());
        Assert.Equal(0, review.Apply(selection));
        var moisture = review.Pending.Single(p => p.Section == MultiCropSection.SoilMoisture);
        review.Dismiss(moisture);
        Assert.Null(review.Select(moisture));
        Assert.Equal(2, review.Apply(review.Select(null)!));
        Assert.Equal(2, review.ReviewForSave()!.Selections.Length);
        editor.Survey.KeyFindings1 = "";
        Assert.Equal("second", Assert.Single(review.ReviewForSave()!.Selections).Receipt);
        editor.Survey.ModificationDate = DateTime.Today.AddDays(1);
        Assert.False(review.IsCurrent);
    }

    [Fact]
    public void Banana_review_is_optional_and_never_fills_a_saved_or_new_comment()
    {
        var editor = new BananaSurveyEditorDto
        {
            Survey = new() { SurveyId = 29, StatusId = 10, SurveyDate = DateTime.Today, Comments2 = "Original" },
            Blocks = [new() { BlockId = 1, IsActive = true }]
        };
        var protectedReview = new MultiCropAiReviewSession(editor, true);
        Assert.False(protectedReview.Automatic);
        editor.Survey.Comments2 = null;
        Assert.Empty(protectedReview.Available);

        // Only a newly loaded blank editor is eligible. Even an unflagged banana proposal requires review.
        var review = new MultiCropAiReviewSession(editor, true);
        Assert.True(review.Automatic);
        Assert.Equal(MultiCropSection.Observations, Assert.Single(review.Available));
        review.Show(Batch(), review.Request());
        Assert.Null(review.Select(null));
        var selection = review.Select(Assert.Single(review.Pending))!;
        editor.Survey.Comments1 = "Typing during validation";
        Assert.Equal(0, review.Apply(selection));
        Assert.Equal("Typing during validation", editor.Survey.Comments1);
        Assert.Null(review.ReviewForSave());
        editor.Survey.Comments1 = null;
        editor.Survey.StatusId = MultiCropSurveyStatus.Complete;
        Assert.Equal(0, review.Apply(selection));
        editor.Survey.StatusId = MultiCropSurveyStatus.InProgress;
        editor.FingerCountExcludedBlockIds.Add(1);
        Assert.Equal(0, review.Apply(selection));
        editor.FingerCountExcludedBlockIds.Clear();
        Assert.Equal(1, review.Apply(selection));
        Assert.Equal("Draft Observations", editor.Survey.Comments1);
        Assert.Null(editor.Survey.Comments2);
        Assert.NotNull(review.ReviewForSave());
        editor.Survey.Comments1 = "";
        Assert.Null(review.ReviewForSave());
        Assert.False(new MultiCropAiReviewSession(editor, false).Automatic);
    }

    [Fact]
    public void No_automatic_request_when_complete_or_after_an_ordinary_editor_save()
    {
        var editor = Editor();
        Assert.False(new MultiCropAiReviewSession(editor, false).Automatic);
        editor.Survey.KeyFindings2 = editor.Survey.SoilMoistureComments = editor.Survey.PlantHealthComments =
            editor.Survey.DiseaseComments = editor.Survey.BeneficialPestComments = "Existing";
        Assert.False(new MultiCropAiReviewSession(editor, true).Automatic);
        Assert.Empty(MultiCropAiRules.EmptySections(editor.Survey));
    }
}
