using System.Security.Claims;
using ApiModels.MetaGrow;
using MetaGrow.Api.Data;
using MetaGrow.Api.Services.SoilReports;
using MetaGrow.Shared.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace MetaGrow.Api.Controllers;

/// <summary>Staff-only model requests with the same report roles, snapshot checks and workflow boundaries as editing.</summary>
[ApiController, Route("soil-reports"), EnableRateLimiting("soil-report-ai"), RequestSizeLimit(1_000_000)]
[Authorize(Roles = MetaGrowRoles.Admin + "," + MetaGrowRoles.AgricultureManager + "," + MetaGrowRoles.Agronomist)]
public sealed class SoilReportAiController(SoilReportService _reports, SoilReportAiActions _suggestions,
    SoilReportAiReceipts _receipts, ApplicationDbContext _database, SoilReportAiRateGrouping _rateGrouping) : ControllerBase
{
    [HttpPost("{surveyId:int:min(1)}/ai-rate-grouping")]
    public Task<IActionResult> GroupRates(int surveyId, SoilReportAiRateGroupingRequest request, CancellationToken cancellationToken) => Run(async () =>
    {
        var token = Request.Headers.Authorization.ToString().Replace("Bearer ", "", StringComparison.OrdinalIgnoreCase);
        var document = await _reports.PrepareAiRateGrouping(surveyId, request.ExpectedRevisionId, request.ExpectedVersion, token, cancellationToken);
        var batch = await _rateGrouping.Generate(document, request.ExpectedVersion, cancellationToken);
        await _reports.PrepareAiRateGrouping(surveyId, request.ExpectedRevisionId, request.ExpectedVersion, token, cancellationToken);
        var actorId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        if (batch.Changes.Count > 0) batch.Receipt = _receipts.IssueRateGrouping(batch, surveyId, actorId);
        _database.SoilReportAudits.Add(new() { SurveyId = surveyId, RevisionId = document.Id, OccurredUtc = DateTime.UtcNow,
            ActorId = actorId, Actor = User.FindFirstValue(ClaimTypes.Email) ?? "", Action = "ai-rate-group-suggest",
            PreviousStatus = document.Status, Status = document.Status,
            Reason = $"Proposed {batch.Changes.Count} rate-grouping changes; model {batch.Model}; prompt {batch.PromptVersion}; context {batch.ContextHash}. Separate Apply is required." });
        await _database.SaveChangesAsync(cancellationToken);
        return batch;
    });

    // Applying a signed preview makes no provider call, so it must not consume the paid-request limiter's remaining slot.
    [HttpPost("{surveyId:int:min(1)}/ai-rate-grouping/apply"), DisableRateLimiting]
    public Task<IActionResult> ApplyRateGrouping(int surveyId, SoilReportAiRateGroupingApply request, CancellationToken cancellationToken) => Run(async () =>
        await _reports.ApplyAiRateGrouping(surveyId, request, new(User.FindFirstValue(ClaimTypes.NameIdentifier)!,
            User.FindFirstValue(ClaimTypes.Email) ?? User.Identity?.Name ?? "", User.IsInRole(MetaGrowRoles.Admin)),
            Request.Headers.Authorization.ToString().Replace("Bearer ", "", StringComparison.OrdinalIgnoreCase), cancellationToken));

    [HttpPost("ai/connection-test")]
    public Task<IActionResult> ConnectionTest(CancellationToken cancellationToken) => Run(async () => await _suggestions.CheckConnection(cancellationToken));

    [HttpPost("{surveyId:int:min(1)}/ai-actions")]
    public Task<IActionResult> Generate(int surveyId, SoilReportEdit edit, CancellationToken cancellationToken) => Run(async () =>
    {
        var token = Request.Headers.Authorization.ToString().Replace("Bearer ", "", StringComparison.OrdinalIgnoreCase);
        var document = await _reports.PrepareAiDraft(surveyId, edit, token, cancellationToken);
        var batch = await _suggestions.Generate(document, edit.ExpectedVersion, token, cancellationToken);
        // A second editor, workflow transition or fresh lab import can arrive while the provider is responding.
        await _reports.PrepareAiDraft(surveyId, edit, token, cancellationToken);
        var actorId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        batch.Receipt = _receipts.Issue(batch, surveyId, actorId);
        _database.SoilReportAudits.Add(new()
        {
            SurveyId = surveyId, RevisionId = document.Id, OccurredUtc = DateTime.UtcNow,
            ActorId = actorId, Actor = User.FindFirstValue(ClaimTypes.Email) ?? "",
            Action = "ai-suggest", PreviousStatus = document.Status, Status = document.Status,
            Reason = $"Generated {batch.Actions.Count} suggestions; model {batch.Model}; prompt {batch.PromptVersion}; context {batch.ContextHash}. Agronomist acceptance and a separate save are required."
        });
        await _database.SaveChangesAsync(cancellationToken);
        return batch;
    });

    private async Task<IActionResult> Run(Func<Task<object>> operation)
    {
        var actorId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(actorId) || !await _database.Users.AnyAsync(user => user.Id == actorId)) return Unauthorized();
        try { return Ok(await operation()); }
        catch (DbUpdateConcurrencyException) { return Conflict("Another person changed this report. Reload before requesting or accepting AI suggestions."); }
        catch (ArgumentException error) { return BadRequest(error.Message); }
        catch (InvalidOperationException error) { return BadRequest(error.Message); }
    }
}
