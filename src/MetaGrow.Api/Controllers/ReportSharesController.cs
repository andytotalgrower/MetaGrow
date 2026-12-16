using MetaGrow.Shared.Models;
using MetaGrow.Shared.Services;
using System.Security.Claims;
using ApiModels.MetaGrow;
using MetaGrow.Api.Data;
using MetaGrow.Api.Services;
using MetaGrow.Api.Services.SoilReports;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace MetaGrow.Api.Controllers;

[ApiController]
[Route("report-shares")]
public sealed class ReportSharesController(
    ApplicationDbContext _database,
    IReportShareTokenService _tokens, SoilReportPhotos? _photos = null) : ControllerBase
{
    // Existing base64url tokens cannot contain a dot. Bind the new sharing scope to the hashed
    // token itself so old recipients cannot opt into previously unpublished photos or comments.
    private const string _soilPhotoScope = "soil2.";
    // Freeze the creator's document inclusion choice in the hashed token, independent of later preferences.
    private const string _soilDocumentScope = "soil2.docs.";
    private const string _staffRoles = MetaGrowRoles.Admin + "," + MetaGrowRoles.AgricultureManager + "," + MetaGrowRoles.Agronomist;

    [Authorize(Roles = _staffRoles)]
    [HttpGet("survey/{surveyId:int}")]
    public async Task<ActionResult<MetaGrowReportShareDto[]>> GetForSurvey(
        int surveyId,
        [FromQuery] string reportArea = MetaGrowReportAreas.MultiCrop)
    {
        if (!MetaGrowReportAreas.IsSupported(reportArea)) return BadRequest("Unsupported report area.");

        var shares = await _database.ReportShares.AsNoTracking()
            .Where(share => share.SurveyId == surveyId && share.ReportArea == reportArea.ToLowerInvariant())
            .OrderByDescending(share => share.CreatedUtc)
            .ToListAsync();

        return Ok(shares.Select(share => ToDto(share)).ToArray());
    }

    [Authorize(Roles = _staffRoles)]
    [HttpPost]
    public async Task<ActionResult<MetaGrowReportShareDto>> Create(MetaGrowReportShareCreateRequest request,
        [FromQuery] bool? includeDocuments = null)
    {
        if (!MetaGrowReportAreas.IsSupported(request.ReportArea)) return BadRequest("Unsupported report area.");

        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var email = User.FindFirstValue(ClaimTypes.Email) ?? User.Identity?.Name;
        if (string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(email)) return Forbid();

        var scope = "";
        if (request.ReportArea.Equals(MetaGrowReportAreas.Soil, StringComparison.OrdinalIgnoreCase))
        {
            var soil = await _database.SoilReportStates.AsNoTracking().SingleOrDefaultAsync(item => item.SurveyId == request.SurveyId);
            // Every workflow status can be shared, but the link must still identify the saved
            // revision currently loaded for this survey, rather than a stale or unrelated report.
            if (soil is null || !request.SoilRevisionId.HasValue || request.SoilRevisionId == Guid.Empty
                || soil.CurrentRevisionId != request.SoilRevisionId
                || !await _database.SoilReportRevisions.AnyAsync(item => item.Id == request.SoilRevisionId && item.SurveyId == request.SurveyId))
                return BadRequest("Only the current saved soil report revision can be shared. Refresh the report first.");
            // The saved revision remains immutable even if another user starts a later edit while this link is created.
            // Sharing therefore does not invalidate the report editor's optimistic-concurrency version.
            var sections = soil.TemplateId > 0 ? await new SoilReportSectionPreferenceStore(_database).GetAsync(userId, soil.TemplateId)
                : new SoilReportSectionPreference();
            // A concurrent preference change must never publish files missing from the creator's preview.
            var visible = sections.Includes(SoilReportSection.SupportingDocuments);
            if (includeDocuments == true && !visible)
                return Conflict("Your document settings changed. Refresh the report and check the documents before sharing.");
            scope = visible && includeDocuments != false ? _soilDocumentScope : _soilPhotoScope;
        }
        var token = scope + _tokens.CreateToken();
        var share = new ReportShare
        {
            Id = Guid.NewGuid(),
            SurveyId = request.SurveyId,
            SoilRevisionId = request.ReportArea.Equals(MetaGrowReportAreas.Soil, StringComparison.OrdinalIgnoreCase) ? request.SoilRevisionId : null,
            ReportArea = request.ReportArea.ToLowerInvariant(),
            Name = string.IsNullOrWhiteSpace(request.Name) ? $"Survey {request.SurveyId}" : request.Name.Trim(),
            TokenHash = _tokens.HashToken(token),
            ProtectedToken = _tokens.ProtectToken(token),
            CreatedByUserId = userId,
            CreatedByEmail = email,
            CreatedUtc = DateTime.UtcNow
        };

        _database.ReportShares.Add(share);
        try { await _database.SaveChangesAsync(); }
        catch (DbUpdateConcurrencyException) { return Conflict("The report changed while creating the link. Refresh before sharing."); }
        return Ok(ToDto(share, token));
    }

    [Authorize(Roles = _staffRoles)]
    [HttpPost("{id:guid}/revoke")]
    public async Task<IActionResult> Revoke(Guid id)
    {
        var share = await _database.ReportShares.SingleOrDefaultAsync(item => item.Id == id);
        if (share is null) return NotFound();
        if (share.RevokedUtc is not null) return NoContent();

        share.RevokedUtc = DateTime.UtcNow;
        share.RevokedByUserId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        share.RevokedByEmail = User.FindFirstValue(ClaimTypes.Email) ?? User.Identity?.Name;
        await _database.SaveChangesAsync();
        return NoContent();
    }

    [AllowAnonymous]
    [EnableRateLimiting("report-share")]
    [HttpPost("{id:guid}/resolve")]
    public async Task<ActionResult<SharedReportAccess>> Resolve(
        Guid id,
        MetaGrowReportShareResolveRequest request)
    {
        var share = await _database.ReportShares.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == id && item.RevokedUtc == null);
        if (share is null || !_tokens.TokenMatches(request.Token, share.TokenHash)) return NotFound();

        SoilReportDocument? soilDocument = null;
        SoilReportSectionPreference? soilSections = null;
        if (share.ReportArea == MetaGrowReportAreas.Soil)
        {
            var revision = await _database.SoilReportRevisions.AsNoTracking().SingleOrDefaultAsync(item => item.Id == share.SoilRevisionId && item.SurveyId == share.SurveyId);
            if (revision is null) return NotFound();
            soilDocument = System.Text.Json.JsonSerializer.Deserialize<SoilReportDocument>(revision.DocumentJson)!;
            // Match the creator's current visibility/order, using the linked revision's original template rather than a later edit's template.
            var source = string.IsNullOrWhiteSpace(revision.SourceJson) ? null
                : System.Text.Json.JsonSerializer.Deserialize<SoilReportSource>(revision.SourceJson);
            var templateId = source?.Template.Settings.TemplateId ?? 0;
            soilSections = templateId > 0
                ? await new SoilReportSectionPreferenceStore(_database).GetAsync(share.CreatedByUserId, templateId)
                : new SoilReportSectionPreference();
            // Match saved-revision previews: workflow status belongs to this revision's audit,
            // while its readings, advice and Soil/Tissue choices always come from the frozen snapshot.
            soilDocument.Status = await _database.SoilReportAudits.Where(item => item.SurveyId == share.SurveyId && item.RevisionId == revision.Id)
                .OrderByDescending(item => item.Id).Select(item => item.Status).FirstOrDefaultAsync() ?? soilDocument.Status;
            // Public reports contain the result and application notes; internal calculation operands remain staff-only.
            soilDocument.Trace = []; soilDocument.DefinitionSnapshot = [];
            // Resolve photos before removing the staff-only sample matches. Never send hidden or excluded photos.
            if (request.Token.StartsWith(_soilPhotoScope, StringComparison.Ordinal) && soilSections.Includes(SoilReportSection.Photos))
            {
                if (_photos is not null && source is not null) await _photos.PopulateAsync(soilDocument, source);
                soilDocument.Photos = soilDocument.ReportedPhotos;
            }
            else soilDocument.Photos = [];
            // Remove internal metadata before serialising the public response, including filenames.
            soilDocument.Attachments = SharedAttachments(soilDocument, request.Token);
            if (soilDocument.Attachments.Count > 0) soilSections.SetIncluded(SoilReportSection.SupportingDocuments, true);
            // Matching evidence and staff attribution are internal QA/audit information.
            soilDocument.SampleMatches = [];
            // Tissue matching reasons and confirmer identities are internal audit evidence too.
            soilDocument.Tissue.Matches = [];
            // Apply the section preference to the shared payload as well as its screen and print layouts.
            soilDocument.BiologicalProducts = soilDocument.Options.IncludeSoil && soilSections.Includes(SoilReportSection.BiologicalProducts)
                ? soilDocument.BiologicalProducts.Where(item => item.Accepted).Select(item => item with { Evidence = null }).ToList() : [];
            // Public recipients receive reviewed advice, without internal model or generation evidence.
            soilDocument.ShowProductTableActionNote = SoilReportActionNotes.Applies(soilDocument, soilDocument.Actions);
            foreach (var action in soilDocument.Actions)
            {
                action.Text = SoilReportActionNotes.DisplayText(action);
                action.AiSource = null;
            }
        }

        var now = DateTime.UtcNow;
        var updated = await _database.ReportShares
            .Where(item => item.Id == id && item.RevokedUtc == null)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.LastViewedUtc, now)
                .SetProperty(item => item.ViewCount, item => item.ViewCount + 1));
        if (updated == 0) return NotFound();

        return Ok(new SharedReportAccess
        {
            SurveyId = share.SurveyId,
            ReportArea = share.ReportArea,
            SoilReport = soilDocument,
            SoilSections = soilSections,
            // Use the creator's current preference only after validating this share token.
            // Shared links inherit branding only. Preview features are private to the signed-in app.
            BrandKey = await new UserPreferenceStore(_database).GetReportBrandAsync(share.CreatedByUserId)
        });
    }

    private static List<ReportAttachment> SharedAttachments(SoilReportDocument document, string token) =>
        token.StartsWith(_soilDocumentScope, StringComparison.Ordinal)
            ? document.Attachments.Where(item => item.Share).ToList() : [];

    // Revalidate every download, even if a grower left the report open before revocation.
    [AllowAnonymous, EnableRateLimiting("report-share")]
    [HttpPost("{id:guid}/attachments/{fileId:guid?}")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> DownloadAttachments(Guid id, MetaGrowReportShareResolveRequest request, Guid? fileId)
    {
        var share = await _database.ReportShares.AsNoTracking().SingleOrDefaultAsync(row =>
            row.Id == id && row.RevokedUtc == null && row.ReportArea == MetaGrowReportAreas.Soil);
        if (share is null || !_tokens.TokenMatches(request.Token, share.TokenHash)) return NotFound();
        var revision = await _database.SoilReportRevisions.AsNoTracking().SingleOrDefaultAsync(row =>
            row.Id == share.SoilRevisionId && row.SurveyId == share.SurveyId);
        if (revision is null) return NotFound();
        var document = System.Text.Json.JsonSerializer.Deserialize<SoilReportDocument>(revision.DocumentJson)!;
        return await new ReportAttachmentStore(_database).DownloadAsync(SharedAttachments(document, request.Token), fileId,
            $"Soil-{share.SurveyId}-Rev{revision.Number}.zip");
    }

    private MetaGrowReportShareDto ToDto(ReportShare share, string? token = null) => new()
    {
        Id = share.Id,
        SurveyId = share.SurveyId,
        ReportArea = share.ReportArea,
        Name = share.Name,
        Token = share.RevokedUtc is null
            ? token ?? _tokens.TryUnprotectToken(share.ProtectedToken)
            : null,
        CreatedUtc = share.CreatedUtc,
        CreatedByEmail = share.CreatedByEmail,
        RevokedUtc = share.RevokedUtc,
        RevokedByEmail = share.RevokedByEmail,
        LastViewedUtc = share.LastViewedUtc,
        ViewCount = share.ViewCount
    };
}
