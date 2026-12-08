using ApiModels.MetaGrow;
using Azure.Core;
using MetaGrow.Api.Models;
using MetaGrow.Api.Services.ProductReferences;
using MetaGrow.Shared.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace MetaGrow.Api.Controllers;

[ApiController, Route("product-references")]
[Authorize(Roles = MetaGrowRoles.Admin + "," + MetaGrowRoles.AgricultureManager + "," + MetaGrowRoles.Agronomist)]
public sealed class ProductReferencesController(ProductLibraryStore _store, ProductLibraryOptions _options, IHttpClientFactory _clients, TokenCredential _credential) : ControllerBase
{
    [HttpGet("status")]
    public ProductLibraryStatus Status()
    {
        var state = _store.State();
        var edition = _store.Edition(state.Edition);
        var source = state.Connection is null && _options.LocalSourcePath.Length > 0 ? "Synced folder" : "SharePoint";
        return new(state.Edition, edition?.Guides.Count ?? 0, edition?.Products.Count ?? 0, state.LastGood, state.LastAttempt,
            state.Problem, state.Notices.Count > 0, source, state.PendingInventory, state.MissingGuides, state.Progress);
    }

    // Editions and PDF hashes make citations stable after a guide changes or disappears.
    [HttpGet("search")]
    public ActionResult<ProductLibraryResults> Search([FromQuery] string? q, [FromQuery] Guid? edition)
    {
        if (q?.Length > 250) return BadRequest("Search terms must fit within 250 characters.");
        if (edition.HasValue && _store.Edition(edition.Value.ToString("N")) is null) return NotFound();
        return _store.Search(q, edition?.ToString("N"));
    }

    [HttpGet("editions/{edition:guid}/guides/{hash}")]
    public IActionResult Guide(Guid edition, string hash)
    {
        var guide = _store.Edition(edition.ToString("N"))?.Guides.FirstOrDefault(g => g.Hash == hash);
        return guide is null ? NotFound() : PhysicalFile(_store.PdfFile(guide.Hash), "application/pdf", enableRangeProcessing: true);
    }

    // Reading the library is shared with agronomists. Only administrators may publish new wording.
    [HttpPost("directions"), Authorize(Roles = MetaGrowRoles.Admin)]
    public IActionResult SaveDirection(SaveProductDirection request, [FromServices] TimeProvider clock)
    {
        try
        {
            ProductLibraryDirections.Save(_store, request, clock.GetUtcNow());
            return NoContent();
        }
        catch (ArgumentException ex) { return BadRequest(ex.Message); }
        catch (InvalidOperationException ex) { return Conflict(ex.Message); }
        catch (IOException ex) when ((ex.HResult & 0xffff) is 11 or 32 or 33)
        {
            return Conflict("The library is busy. Keep the editor open and try saving again shortly.");
        }
    }

    [HttpPost("sync"), Authorize(Roles = MetaGrowRoles.Admin)]
    public async Task<IActionResult> Queue(ProductLibrarySyncRequest request, CancellationToken token)
    {
        ProductLibraryReconnect? connection = null;
        if (!string.IsNullOrWhiteSpace(request.FolderUrl))
        {
            try
            {
                using var client = _clients.CreateClient("CropGuideGraph");
                // Folder reconnection uses the same Graph identity as the nightly sync.
                connection = await GraphGuideSource.Resolve(client, _credential, request.FolderUrl, token);
            }
            catch (Exception) when (!token.IsCancellationRequested)
            {
                return BadRequest("Could not open that SharePoint folder. Check the link and the API identity's Sales site access.");
            }
        }
        // Let a running sync finish. Never replace a state file read before another writer completed.
        try
        {
            using var lease = _store.Lock();
            var state = _store.State();
            // A duplicate click must not erase an inventory approval attached to an already queued run.
            if (request.FolderUrl is null && request.AcceptedInventory is null && state.Progress is not null)
                return Accepted();
            if (request.AcceptedInventory != null && (connection != null || request.AcceptedInventory != state.PendingInventory))
                return Conflict("The inventory has changed. Refresh and review the missing guides.");
            state.AcceptedInventory = request.AcceptedInventory;
            if (connection != null) state.Connection = connection;
            state.NextAttempt = DateTimeOffset.MinValue;
            state.Progress = ProductLibrarySyncProgress.Queued;
            _store.Save(state);
            return Accepted();
        }
        catch (IOException ex) when ((ex.HResult & 0xffff) is 11 or 32 or 33)
        {
            // A second plain request can follow the active run. Reconnection/removal requests must still be applied explicitly.
            if (request.FolderUrl is null && request.AcceptedInventory is null && _store.State().Progress is not null)
                return Accepted();
            return Conflict("The library is busy. Try again after the current operation finishes.");
        }
    }
}
