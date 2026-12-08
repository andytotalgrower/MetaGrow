using System.Security.Claims;
using MetaGrow.Api.Services.QaEmail;
using MetaGrow.Shared.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ApiModels.MetaGrow;

namespace MetaGrow.Api.Controllers;

[ApiController, Route("soil-reports/qa-email/{kind}/{id:int:min(1)}")]
[Authorize(Roles = MetaGrowRoles.Admin + "," + MetaGrowRoles.AgricultureManager + "," + MetaGrowRoles.Agronomist)]
public sealed class QaEmailController(QaEmailService _service) : ControllerBase
{
    [HttpGet]
    public Task<IActionResult> Options(string kind, int id) => Handle(kind, id, null);

    [HttpPost]
    public Task<IActionResult> Send(string kind, int id, QaEmailRequest request) => Handle(kind, id, request);

    // Identity comes from the authenticated API session. The request cannot supply a sender or email address.
    private async Task<IActionResult> Handle(string kind, int id, QaEmailRequest? request)
    {
        try { return Ok(await _service.Handle(kind, id, User.FindFirstValue(ClaimTypes.NameIdentifier)!, request)); }
        catch (ArgumentException error) { return BadRequest(error.Message); }
        catch (UnauthorizedAccessException) { return Forbid(); }
    }
}
