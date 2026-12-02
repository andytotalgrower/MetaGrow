using MetaGrow.Shared.Models;
using MetaGrow.Shared.Services;
using MetaGrow.Web.Services;

namespace MetaGrow.Web.Tests;

public sealed class SoilReportAiReviewSessionTests
{
    [Theory]
    [InlineData("Editing", true)]
    [InlineData("Ready for QA", true)]
    [InlineData("Awaiting QA", true)]
    [InlineData("Approved", false)]
    public void Automatic_filling_covers_all_incomplete_states_but_preserves_existing_advice(string status, bool expected)
    {
        var document = new SoilReportDocument { Id = Guid.NewGuid(), Status = status };
        Assert.Equal(expected, SoilReportAiDraftRules.CanAutoFill(document));
        if (expected)
        {
            var edit = SoilReportRecommendationSession.CreateEdit(document, 4);
            var batch = Batch(edit); batch.Actions[0].Title = "Summary";
            var draft = SoilReportAiReviewSession.Prefill(document, 4, batch);
            Assert.Equal("Summary", Assert.Single(draft.Actions).Title);
            Assert.Empty(document.Actions); Assert.Single(draft.AiSuggestionReceipts);
            draft.Actions[0].Text = "Reviewed draft";
            Assert.Equal("Suggested", batch.Actions[0].Text);
        }
        document.Actions.Add(new() { Title = "Agronomist", Text = "Keep this advice" });
        Assert.False(SoilReportAiDraftRules.CanAutoFill(document));
    }

    [Fact]
    public void Accepted_summary_is_first_and_never_overwrites_an_existing_summary()
    {
        var draft = Draft(); var batch = Batch(draft); batch.Actions[0].Title = "Summary";
        new SoilReportAiReviewSession(batch, draft).Accept(batch.Actions[0]);
        Assert.Equal("Summary", draft.Actions[0].Title); Assert.Equal("Manual", draft.Actions[1].Title);
        var second = Batch(draft); second.Actions[0].Title = "Summary";
        Assert.Throws<InvalidOperationException>(() => new SoilReportAiReviewSession(second, draft).Accept(second.Actions[0]));
    }

    [Fact]
    public void Accepting_a_detail_also_includes_the_required_summary_before_existing_manual_advice()
    {
        var draft = Draft(); var batch = Batch(draft);
        batch.Actions.Insert(0, new() { Title = "Summary", Text = "Constructive overview", AiSource = new() { SuggestionId = Guid.NewGuid() } });
        new SoilReportAiReviewSession(batch, draft).Accept(batch.Actions[1]);
        Assert.Equal(new[] { "Summary", "Manual", "AI suggestion" }, draft.Actions.Select(action => action.Title));
        Assert.Single(draft.AiSuggestionReceipts);
    }

    [Fact]
    public void Acceptance_appends_a_detached_action_once_and_preserves_manual_advice()
    {
        var draft = Draft(); var batch = Batch(draft); var session = new SoilReportAiReviewSession(batch, draft);
        session.Accept(batch.Actions[0]); session.Accept(batch.Actions[0]);
        Assert.Equal(2, draft.Actions.Count); Assert.Equal("Manual", draft.Actions[0].Title);
        Assert.Single(draft.AiSuggestionReceipts); Assert.True(session.IsAccepted(batch.Actions[0]));
        draft.Actions[1].Text = "Agronomist edited";
        Assert.Equal("Suggested", batch.Actions[0].Text); Assert.True(session.IsCurrent);
    }

    [Fact]
    public void Changed_inputs_block_acceptance_and_discard_removes_only_this_batch()
    {
        var draft = Draft(); var batch = Batch(draft); var session = new SoilReportAiReviewSession(batch, draft);
        session.Accept(batch.Actions[0]); draft.ExcludedLabSoilIds.Add(2);
        Assert.False(session.IsCurrent); Assert.Throws<InvalidOperationException>(() => session.Accept(batch.Actions[0]));
        session.DiscardAccepted();
        Assert.Equal("Manual", Assert.Single(draft.Actions).Title); Assert.Empty(draft.AiSuggestionReceipts);
    }

    [Fact]
    public void Rate_material_and_revision_changes_invalidate_proposals_but_presentation_and_review_notes_do_not()
    {
        var draft = Draft(); var session = new SoilReportAiReviewSession(Batch(draft), draft);
        draft.Reason = "Reviewed"; draft.Options.ShowHistory = false; Assert.True(session.IsCurrent);
        draft.Overrides.Add(new() { LabSoilId = 1, Product = "Sulphur", Rate = 7, Reason = "Review" }); Assert.False(session.IsCurrent);
        draft.Overrides.Clear(); draft.Options.IncludeTissue = false; Assert.False(session.IsCurrent);
        draft.Options.IncludeTissue = true; draft.ExpectedVersion++; Assert.False(session.IsCurrent);
    }

    [Fact]
    public void Accept_all_skips_existing_summary_and_similar_topics_without_changing_their_wording()
    {
        var summary = new SoilReportAction { Title = "Summary", Text = "Agronomist's introduction" };
        var lime = new SoilReportAction { Title = "Ca - Lime", Text = "Keep the agronomist's lime advice" };
        var draft = Draft(); draft.Actions = [summary, lime];
        var batch = Batch(draft); batch.Actions = [Proposal("Summary"), Proposal("Lime (Ca/pH)"), Proposal("Boron Elemental (B)")];
        var review = new SoilReportAiReviewSession(batch, draft);

        Assert.Equal(1, review.AcceptAll());
        Assert.Same(summary, draft.Actions[0]); Assert.Equal("Agronomist's introduction", summary.Text);
        Assert.Same(lime, draft.Actions[1]); Assert.Equal("Keep the agronomist's lime advice", lime.Text);
        Assert.Equal("Boron Elemental (B)", draft.Actions[2].Title); Assert.Single(draft.AiSuggestionReceipts);
        draft.Actions[2].Text = "Reviewed boron wording";
        Assert.Equal(0, review.AcceptAll()); Assert.Equal("Reviewed boron wording", draft.Actions[2].Text);
        Assert.Same(lime, review.FindSimilarAction(batch.Actions[1]));
        Assert.Throws<InvalidOperationException>(() => review.Accept(batch.Actions[1]));
    }

    [Fact]
    public void Accept_all_adds_summary_first_and_finishes_a_partly_accepted_batch_once()
    {
        var draft = Draft(); var manual = draft.Actions[0]; var batch = Batch(draft);
        batch.Actions = [Proposal("Summary"), Proposal("Lime (Ca/pH)"), Proposal("Dolomite (Ca/Mg/pH)")];
        var review = new SoilReportAiReviewSession(batch, draft);
        review.Accept(batch.Actions[1]); draft.Actions[2].Text = "Edited lime advice";

        Assert.Equal(1, review.AcceptAll());
        Assert.Equal(new[] { "Summary", "Manual", "Lime (Ca/pH)", "Dolomite (Ca/Mg/pH)" }, draft.Actions.Select(action => action.Title));
        Assert.Same(manual, draft.Actions[1]); Assert.Equal("Edited lime advice", draft.Actions[2].Text);
        Assert.Equal(0, review.AcceptAll()); Assert.Single(draft.AiSuggestionReceipts);
        review.DiscardAccepted(); Assert.Same(manual, Assert.Single(draft.Actions));
    }

    [Theory]
    [InlineData("Ca - Lime", "Lime (Ca/pH)", true)]
    [InlineData("Boron", "Boron Elemental (B)", true)]
    [InlineData("Potassium chloride", "Potassium Chloride (K/Cl)", true)]
    [InlineData("Lime (Ca/pH)", "Dolomite (Ca/Mg/pH)", false)]
    [InlineData("Sodium chloride", "Potassium chloride", false)]
    public void Topic_comparison_handles_heading_variations_without_merging_different_products(string existing, string proposed, bool similar)
    {
        var draft = Draft(); draft.Actions[0].Title = existing;
        var batch = Batch(draft); batch.Actions[0].Title = proposed;
        Assert.Equal(similar, new SoilReportAiReviewSession(batch, draft).FindSimilarAction(batch.Actions[0]) is not null);
    }

    [Fact]
    public void Bulk_acceptance_validates_the_limit_and_stale_inputs_before_changing_any_advice()
    {
        var draft = Draft(); draft.Actions = Enumerable.Range(1, 49).Select(index => new SoilReportAction { Title = $"Manual {index}", Text = $"Keep {index}" }).ToList();
        var batch = Batch(draft); batch.Actions = [Proposal("Summary"), Proposal("Lime")];
        var review = new SoilReportAiReviewSession(batch, draft);
        Assert.Throws<InvalidOperationException>(() => review.AcceptAll());
        Assert.Equal(49, draft.Actions.Count); Assert.Empty(draft.AiSuggestionReceipts);
        draft.ExcludedLabSoilIds.Add(1);
        Assert.Throws<InvalidOperationException>(() => review.AcceptAll()); Assert.Equal(49, draft.Actions.Count);
    }

    private static SoilReportAction Proposal(string title) => new()
    { Title = title, Text = $"Suggested {title}", AiSource = new() { SuggestionId = Guid.NewGuid() } };

    private static SoilReportEdit Draft() => new()
    { ExpectedRevisionId = Guid.NewGuid(), ExpectedVersion = 4, Actions = [new() { Title = "Manual", Text = "Keep this advice" }] };
    private static SoilReportAiActionBatch Batch(SoilReportEdit draft) => new()
    {
        RevisionId = draft.ExpectedRevisionId, Version = draft.ExpectedVersion, Receipt = "signed-receipt",
        Actions = [new() { Title = "AI suggestion", Text = "Suggested", AiSource = new() { SuggestionId = Guid.NewGuid() } }]
    };
}
