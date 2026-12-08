using ApiModels.MetaGrow;
using MetaGrow.Api.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace MetaGrow.Api.Controllers;

// The finder roles may see template names. The full soil report retains its own access rules.
[ApiController, Route("soil-reports/survey-templates")]
[Authorize(Roles = MetaGrowRoles.Admin + "," + MetaGrowRoles.AgricultureManager + "," + MetaGrowRoles.Agronomist + "," + MetaGrowRoles.Accountant)]
public sealed class SampleSurveyTemplatesController(ApplicationDbContext _database) : ControllerBase
{
    private sealed record TemplateRow(int SurveyId, string? TemplateName);

    [HttpPost]
    public async Task<IActionResult> Lookup([FromBody] int[] surveyIds, CancellationToken token)
    {
        if (surveyIds.Length > 500 || surveyIds.Any(id => id <= 0))
            return BadRequest("Supply up to 500 positive survey IDs.");

        // Project only the name from the current saved revision, without opening or recalculating a report.
        var rows = await _database.Database.SqlQuery<TemplateRow>($"""
            SELECT s.SurveyId, JSON_VALUE(r.DocumentJson, '$.TemplateName') AS TemplateName
            FROM SoilReportStates s
            INNER JOIN SoilReportRevisions r ON r.Id = s.CurrentRevisionId AND r.SurveyId = s.SurveyId
            """).Where(row => surveyIds.Contains(row.SurveyId)).ToListAsync(token);
        return Ok(rows.Where(row => !string.IsNullOrWhiteSpace(row.TemplateName))
            .ToDictionary(row => row.SurveyId, row => row.TemplateName!.Trim()));
    }
}
