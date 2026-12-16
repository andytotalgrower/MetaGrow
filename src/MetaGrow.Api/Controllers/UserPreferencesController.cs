using System.Security.Claims;
using MetaGrow.Api.Data;
using MetaGrow.Api.Services;
using MetaGrow.Shared.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace MetaGrow.Api.Controllers;

[ApiController]
[Authorize]
[Route("preferences")]
public sealed class UserPreferencesController(ApplicationDbContext _database, UserPreferenceStore _preferences) : ControllerBase
{
    // Only the authenticated account may read or change its own preferences.
    private async Task<string?> CurrentUserIdAsync()
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        return userId is not null && await _database.Users.AnyAsync(user => user.Id == userId) ? userId : null;
    }

    [HttpGet("preview-features")]
    public async Task<ActionResult<bool>> GetPreviewFeatures()
    {
        var userId = await CurrentUserIdAsync();
        if (userId is null) return Unauthorized();
        return Ok(await _preferences.GetPreviewFeaturesAsync(userId));
    }

    [HttpPut("preview-features")]
    public async Task<IActionResult> SavePreviewFeatures([FromBody] bool enabled)
    {
        var userId = await CurrentUserIdAsync();
        if (userId is null) return Unauthorized();
        await _preferences.SavePreviewFeaturesAsync(userId, enabled);
        return NoContent();
    }

    // Keep the existing branding endpoint and payload for report clients.
    [HttpGet("~/report-preferences")]
    public async Task<ActionResult<ReportBrandPreference>> Get()
    {
        var userId = await CurrentUserIdAsync();
        if (userId is null) return Unauthorized();
        return Ok(new ReportBrandPreference { BrandKey = await _preferences.GetReportBrandAsync(userId) });
    }

    [HttpPut("~/report-preferences")]
    public async Task<IActionResult> Save(ReportBrandPreference preference)
    {
        if (!ReportBrandPreference.IsSupported(preference.BrandKey)) return BadRequest("Unsupported report brand.");
        var userId = await CurrentUserIdAsync();
        if (userId is null) return Unauthorized();
        await _preferences.SaveReportBrandAsync(userId, preference.BrandKey);
        return NoContent();
    }
}
