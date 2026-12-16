using ApiModels.MetaGrow;
using MetaGrow.Api.Data;
using MetaGrow.Shared.Models;
using Microsoft.EntityFrameworkCore;

namespace MetaGrow.Api.Services.SoilReports;

public sealed partial class SoilReportService
{
    private async Task<(SoilReportState State, SoilReportRevision Current, SoilReportDocument Document)> BiologicalContext(int survey, Guid id, long version, bool changeSaved = false)
    {
        var state = await State(survey);
        CheckExpected(state, id, version);
        if (!SoilReportActionChange.CanChange(state.Status) || state.Status == "Awaiting QA" && !changeSaved)
            throw new ArgumentException("Return the report to editing before reviewing biological products.");
        var current = await Current(state) ?? throw new ArgumentException("Open the calculated soil report first.");
        var document = Deserialize<SoilReportDocument>(current.DocumentJson);
        if (!document.Options.IncludeSoil) throw new ArgumentException("Biological product suggestions require the soil report.");
        return (state, current, document);
    }

    public async Task<BiologicalBatch> SuggestBiological(int survey, BiologicalRequest request, SoilReportActor actor, SoilBiologicalSuggestions generator, CancellationToken token)
    {
        var (_, current, document) = await BiologicalContext(survey, request.RevisionId, request.Version);
        var batch = await generator.Generate(document, Deserialize<SoilReportSource>(current.SourceJson), token, request.IncludeDismissed);
        // Generation is read-only. Only the subsequent review can advance the report revision.
        return batch.Suggestions.Count == 0 ? batch : batch with { Receipt = _aiReceipts!.IssueBiological(survey, actor.Id, request, batch.Suggestions) };
    }

    public async Task<SoilReportWorkspace> ReviewBiological(int survey, BiologicalReview request, SoilReportActor actor)
    {
        var (state, current, document) = await BiologicalContext(survey, request.RevisionId, request.Version);
        // A receipt authenticates AI candidates. Manual recommendations use the signed-in
        // agronomist and current report blocks, and can be saved even when generation is unavailable.
        List<BiologicalSuggestion> decisions = [];
        if (request.Decisions is null || request.Decisions.Count == 0 && request.ManualProduct is null)
            throw new ArgumentException("Add a product or review a suggestion before saving.");
        List<BiologicalSuggestion> candidates = [];
        if (request.Decisions.Count > 0 || !string.IsNullOrEmpty(request.Receipt))
        {
            try { candidates = _aiReceipts!.ReadBiological(survey, actor.Id, request); }
            catch (ArgumentException) when (request.Decisions.Count == 0 && request.ManualProduct != null)
            {
                // An expired batch cannot carry forward, but a manual product needs no AI receipt.
            }
        }
        if (request.Decisions.Count > 0) decisions = ReviewedProducts(candidates, request.Decisions);
        if (request.ManualProduct is { } entry) decisions.Add(ManualProduct(document, entry));
        // Replace only superseded dismissals in the new revision. Other blocks keep their review history.
        for (var i = document.BiologicalProducts.Count - 1; i >= 0; i--)
        {
            var old = document.BiologicalProducts[i];
            if (old.Accepted) continue;
            var reviewedBlocks = decisions.Where(d => old.MatchesDirection(d.Product, d.Timing)).SelectMany(d => d.LabSoilIds);
            var remaining = old.LabSoilIds.Except(reviewedBlocks).ToList();
            if (remaining.Count == 0) document.BiologicalProducts.RemoveAt(i);
            else if (remaining.Count != old.LabSoilIds.Count) document.BiologicalProducts[i] = old with { LabSoilIds = remaining };
        }
        document.BiologicalProducts.AddRange(decisions);
        var reason = $"Biological product review: {decisions.Count(s => s.Accepted)} accepted, {decisions.Count(s => !s.Accepted)} dismissed.";
        if (request.ManualProduct != null) reason += $" Agronomist added {decisions[^1].Product}.";
        var updated = await SaveBiologicalRevision(state, current, document, actor, reason);
        // Carry only authenticated, unreviewed cards forward. A manual entry can cover some of their blocks.
        var pending = new List<BiologicalSuggestion>();
        foreach (var item in candidates.Where(item => decisions.All(d => d.Id != item.Id)))
        {
            var covered = decisions.Where(d => item.MatchesDirection(d.Product, d.Timing)).SelectMany(d => d.LabSoilIds);
            var blocks = item.LabSoilIds.Except(covered).ToList();
            if (blocks.Count > 0) pending.Add(item with { LabSoilIds = blocks });
        }
        if (pending.Count > 0)
        {
            var next = new BiologicalRequest(updated.Document!.Id, updated.Settings.Version);
            var receipt = _aiReceipts!.IssueBiological(survey, actor.Id, next, pending);
            updated.RemainingBiologicalSuggestions = new(pending, receipt, pending[0].Evidence?.PlanningPeriod);
        }
        return updated;
    }

    public async Task<SoilReportWorkspace> ChangeBiological(int survey, SavedBiologicalChange change, SoilReportActor actor)
    {
        var (state, current, document) = await BiologicalContext(survey, change.RevisionId, change.Version, changeSaved: true);
        var index = document.BiologicalProducts.FindIndex(p => p.Id == change.ProductId && p.Accepted);
        if (index < 0) throw new ArgumentException("This saved product is no longer on the report.");
        var item = document.BiologicalProducts[index];
        // Keep a dismissal so automatic suggestions cannot immediately re-add the removed product on those blocks.
        if (change.Delete) document.BiologicalProducts[index] = item with { Accepted = false };
        else
        {
            var text = change.Text?.Trim();
            if (string.IsNullOrEmpty(text) || text.Length > 2000)
                throw new ArgumentException("Enter grower instructions of up to 2000 characters.");
            var blocks = SelectedProductBlocks(document, change.LabSoilIds);
            var ids = blocks.Select(b => b.LabSoilId).Distinct().ToList();
            var sameBlocks = ids.ToHashSet().SetEquals(item.LabSoilIds);
            if (sameBlocks && text == item.Text) throw new ArgumentException("Change the wording or blocks before saving.");
            document.BiologicalProducts[index] = item with { Text = text, LabSoilIds = ids, Crop = sameBlocks ? item.Crop : ProductCrops(blocks) };
        }
        return await SaveBiologicalRevision(state, current, document, actor,
            $"{(change.Delete ? "Removed" : "Edited")} saved biological product: {item.Product}.");
    }

    private async Task<SoilReportWorkspace> SaveBiologicalRevision(SoilReportState state, SoilReportRevision current,
        SoilReportDocument document, SoilReportActor actor, string reason)
    {
        // A biological review does not sign off the balancing recommendations. Preserve the existing workflow
        // and retain the authorship of preceding work for the normal independent peer-QA check.
        var source = Deserialize<SoilReportSource>(current.SourceJson);
        var revision = await AddRevision(state, source, document, actor);
        if (state.Status == "Awaiting QA")
        {
            // A changed revision needs a fresh preview and submission before a peer can approve it.
            state.Status = "Ready for QA";
            AddAudit(state, actor, "return", "Saved biological products changed. Review and resubmit for peer QA.", "Awaiting QA");
        }
        AddAudit(state, actor, "edit", reason);
        if (state.Status == "Ready for QA")
        {
            var contributors = await _database.SoilReportAudits.AsNoTracking().Where(a => a.RevisionId == current.Id &&
                (a.Action == "edit" || a.Action == "submit" || a.Action == "carry-review") && a.ActorId != actor.Id).ToListAsync();
            foreach (var contributor in contributors.DistinctBy(a => a.ActorId))
                AddAudit(state, new(contributor.ActorId, contributor.Actor, false), "carry-review", $"Existing review carried forward from revision {current.Number}.");
        }
        await _database.SaveChangesAsync();
        return await Workspace(state, revision, actor);
    }

    private static BiologicalSuggestion ManualProduct(SoilReportDocument document, ManualBiologicalProduct entry)
    {
        var product = entry.Product?.Trim();
        var timing = entry.Timing?.Trim() ?? "";
        var text = entry.Text?.Trim();
        if (string.IsNullOrEmpty(product) || product.Length > 120 || timing.Length > 160 || string.IsNullOrEmpty(text) || text.Length > 2000)
            throw new ArgumentException("Enter a product (up to 120 characters), grower instructions (up to 2000) and optional timing (up to 160).");
        var blocks = SelectedProductBlocks(document, entry.LabSoilIds);
        return new(Guid.NewGuid(), product, ProductCrops(blocks), timing, blocks.Select(b => b.LabSoilId).Distinct().ToList(), text, null, Accepted: true);
    }

    private static string ProductCrops(List<SoilReportBlock> blocks) => string.Join(", ", blocks.Select(b => b.Crop)
        .Where(c => !string.IsNullOrWhiteSpace(c)).Distinct(StringComparer.OrdinalIgnoreCase));

    // Use the displayed block order for both manual and amended recommendations.
    private static List<SoilReportBlock> SelectedProductBlocks(SoilReportDocument document, List<int>? ids)
    {
        var selected = ids?.ToHashSet();
        if (selected is not { Count: > 0 } || selected.Except(document.ReportedBlocks.Select(b => b.LabSoilId)).Any())
            throw new ArgumentException("Select at least one block from this report.");
        return document.ReportedBlocks.Where(b => selected.Contains(b.LabSoilId)).ToList();
    }

    internal static List<BiologicalSuggestion> ReviewedProducts(List<BiologicalSuggestion> batch, List<BiologicalDecision> decisions)
    {
        if (decisions is not { Count: > 0 } || decisions.Any(d => d is null) || decisions.Select(d => d.Id).Distinct().Count() != decisions.Count)
            throw new ArgumentException("Choose a decision once for each reviewed suggestion.");
        return decisions.Select(decision =>
        {
            var item = batch.SingleOrDefault(s => s.Id == decision.Id) ?? throw new ArgumentException("Unknown biological suggestion.");
            if (decision.LabSoilIds is not { Count: > 0 } || decision.LabSoilIds.Except(item.LabSoilIds).Any())
                throw new ArgumentException("Select at least one of the suggested blocks.");
            if (decision.Accept && (string.IsNullOrWhiteSpace(decision.Text) || decision.Text.Length > 2000))
                throw new ArgumentException("Enter grower instructions of up to 2000 characters.");
            return item with { Accepted = decision.Accept, Text = decision.Accept ? decision.Text.Trim() : item.Text,
                LabSoilIds = item.LabSoilIds.Intersect(decision.LabSoilIds).ToList() };
        }).ToList();
    }
}
