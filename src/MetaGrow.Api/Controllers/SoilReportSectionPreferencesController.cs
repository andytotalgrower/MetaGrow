using System.Security.Claims;
using ApiModels.MetaGrow;
using MetaGrow.Api.Data;
using MetaGrow.Api.Services;
using MetaGrow.Shared.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace MetaGrow.Api.Controllers;

/// <summary>Personal presentation settings are separate from agronomic review and report approval.</summary>
[ApiController, Route("report-preferences/soil-sections/{templateId:int}")]
[Authorize(Roles = MetaGrowRoles.Admin + "," + MetaGrowRoles.AgricultureManager + "," + MetaGrowRoles.Agronomist)]
public sealed class SoilReportSectionPreferencesController(ApplicationDbContext _database, SoilReportSectionPreferenceStore _preferences) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<SoilReportSectionPreference>> Get(int templateId)
    {
        if (templateId <= 0) return BadRequest("Choose a soil template.");
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId is null || !await _database.Users.AnyAsync(user => user.Id == userId)) return Unauthorized();
        return Ok(await _preferences.GetAsync(userId, templateId));
    }

    [HttpPut]
    public async Task<IActionResult> Save(int templateId, SoilReportSectionPreference preference)
    {
        if (templateId <= 0 || !preference.IsValid) return BadRequest("Choose a template and at least one report section.");
        // Always derive ownership from the signed-in user; the request cannot name someone else.
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId is null || !await _database.Users.AnyAsync(user => user.Id == userId)) return Unauthorized();
        await _preferences.SaveAsync(userId, templateId, preference);
        return NoContent();
    }

    [HttpDelete]
    public async Task<IActionResult> Reset(int templateId)
    {
        if (templateId <= 0) return BadRequest("Choose a soil template.");
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId is null || !await _database.Users.AnyAsync(user => user.Id == userId)) return Unauthorized();
        await _preferences.ResetAsync(userId, templateId);
        return NoContent();
    }

    [HttpGet("defaults")]
    public async Task<ActionResult<SoilReportSectionDefaults>> GetDefaults(int templateId)
    {
        if (templateId <= 0) return BadRequest("Choose a soil template.");
        return Ok(await _preferences.GetDefaultsAsync(templateId));
    }

    [HttpPut("defaults")]
    [Authorize(Roles = MetaGrowRoles.Admin + "," + MetaGrowRoles.AgricultureManager)]
    public async Task<IActionResult> SaveDefaults(int templateId, SoilReportSectionDefaults change)
    {
        if (templateId <= 0 || change.Preference is null || !change.Preference.IsValid || change.Version < 0)
            return BadRequest("Choose a template and at least one report section.");
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId is null || !await _database.Users.AnyAsync(user => user.Id == userId)) return Unauthorized();
        try { await _preferences.SaveDefaultsAsync(userId, templateId, change); }
        catch (DbUpdateConcurrencyException) { return Conflict("Template defaults changed. Reload before saving."); }
        // Two managers can create the first default concurrently. Only a duplicate-key error is a conflict;
        // connection or deployment failures must retain their actual server error.
        catch (DbUpdateException exception) when (exception.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 })
        { return Conflict("Template defaults changed. Reload before saving."); }
        return NoContent();
    }
}
