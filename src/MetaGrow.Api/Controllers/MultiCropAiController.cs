using System.Security.Claims;
using ApiModels.MetaGrow;
using MetaGrow.Api.Data;
using MetaGrow.Api.Services;
using MetaGrow.Api.Services.MultiCrop;
using MetaGrow.Api.Services.Surveys;
using MetaGrow.Shared.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace MetaGrow.Api.Controllers;

/// <summary>Private staff reports and editors. Reviewing or saving a signed suggestion consumes no model quota.</summary>
[ApiController, Route("multi-crop/{surveyId:int:min(1)}/suggestions"), RequestSizeLimit(500_000)]
[Authorize(Roles = MetaGrowRoles.Admin + "," + MetaGrowRoles.AgricultureManager + "," + MetaGrowRoles.Agronomist)]
public sealed class MultiCropAiController(MultiCropAiService _suggestions, ApplicationDbContext _database,
    UserPreferenceStore _preferences) : ControllerBase
{
    [HttpPost, EnableRateLimiting("soil-report-ai")]
    public Task<IActionResult> Generate(int surveyId, MultiCropAiRequest request, CancellationToken cancellation) =>
        Run(async (actor, token) => await _suggestions.Generate(surveyId, request, actor, token, cancellation));

    [HttpPost("validate")]
    public Task<IActionResult> Validate(int surveyId, MultiCropAiReview review) => Run(async (actor, token) =>
    {
        await _suggestions.Validate(surveyId, review, actor, token);
        return true;
    });

    [HttpPut("editor")]
    public Task<IActionResult> Save(int surveyId, MultiCropAiSave request, CancellationToken cancellation) =>
        Run(async (actor, token) => await _suggestions.Save(surveyId, request, actor,
            User.FindFirstValue(ClaimTypes.Email) ?? User.Identity?.Name ?? "MetaGrow", token, cancellation), savingEditor: true);

    // Both editors use the same role, staff account, bearer token and provider quota checks.
    [HttpPost("~/banana/{surveyId:int:min(1)}/suggestions"), EnableRateLimiting("soil-report-ai")]
    public Task<IActionResult> GenerateBanana(int surveyId, MultiCropAiRequest request,
        [FromServices] BananaAiService service, CancellationToken cancellation) =>
        Run(async (actor, token) => await service.Generate(surveyId, request, actor, token, cancellation));

    [HttpPost("~/banana/{surveyId:int:min(1)}/suggestions/validate")]
    public Task<IActionResult> ValidateBanana(int surveyId, MultiCropAiReview review, [FromServices] BananaAiService service) =>
        Run(async (actor, token) =>
        {
            await service.Validate(surveyId, review, actor, token);
            return true;
        });

    [HttpPut("~/banana/{surveyId:int:min(1)}/suggestions/editor")]
    public Task<IActionResult> SaveBanana(int surveyId, BananaAiSave request,
        [FromServices] BananaAiService service, CancellationToken cancellation) =>
        Run(async (actor, token) => await service.Save(surveyId, request, actor,
            User.FindFirstValue(ClaimTypes.Email) ?? User.Identity?.Name ?? "MetaGrow", token, cancellation), savingEditor: true);

    // Report buttons save individual sections through the same staff and receipt checks as the editors.
    [HttpPut("report")]
    public Task<IActionResult> AcceptReport(int surveyId, SurveyReportAcceptance request, CancellationToken cancellation) =>
        Run(async (actor, token) => await _suggestions.AcceptReport(surveyId, request, actor,
            User.FindFirstValue(ClaimTypes.Email) ?? User.Identity?.Name ?? "MetaGrow", token, cancellation));

    [HttpPut("~/banana/{surveyId:int:min(1)}/suggestions/report")]
    public Task<IActionResult> AcceptBananaReport(int surveyId, SurveyReportAcceptance request,
        [FromServices] BananaAiService service, CancellationToken cancellation) =>
        Run(async (actor, token) => await service.AcceptReport(surveyId, request, actor,
            User.FindFirstValue(ClaimTypes.Email) ?? User.Identity?.Name ?? "MetaGrow", token, cancellation));

    private async Task<IActionResult> Run(Func<string, string, Task<object>> action, bool savingEditor = false)
    {
        var actor = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(actor) || !await _database.Users.AnyAsync(u => u.Id == actor)) return Unauthorized();
        // An older tab may still show previews after opt-out. Allow already accepted editor text
        // to pass through the normal signed-receipt checks without starting a new suggestion.
        if (!savingEditor && !await _preferences.GetPreviewFeaturesAsync(actor))
            return Conflict("Preview Features is off. Turn it on in the toolbar to review suggestions.");
        try { return Ok(await action(actor, Request.Headers.Authorization.ToString().Replace("Bearer ", "", StringComparison.OrdinalIgnoreCase))); }
        catch (ArgumentException error) { return BadRequest(error.Message); }
        catch (InvalidOperationException error) { return Conflict(error.Message); }
    }
}
