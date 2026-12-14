using System.Security.Claims;
using ApiModels.MetaGrow;
using MetaGrow.Api.Data;
using MetaGrow.Shared.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace MetaGrow.Api.Controllers;

[ApiController, Route("page-access"), Authorize]
public sealed class PageAccessController(ApplicationDbContext _database, TimeProvider _clock) : ControllerBase
{
    private const int _pageSize = 50;

    [HttpPost]
    public async Task<IActionResult> Record(PageVisit visit, CancellationToken cancellationToken)
    {
        // The token identifies the account, even when several email addresses are linked to it.
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userId)) return Unauthorized();
        if (string.IsNullOrEmpty(visit.PageKey) || !AccessPage.All.ContainsKey(visit.PageKey) || visit.SurveyId is <= 0)
            return BadRequest("Invalid page visit.");

        _database.PageAccessLogs.Add(new PageAccessLog
        {
            UserId = userId, AccessedUtc = _clock.GetUtcNow().UtcDateTime,
            PageKey = visit.PageKey, SurveyId = visit.SurveyId
        });
        await _database.SaveChangesAsync(cancellationToken);
        return NoContent();
    }

    // Email filters belong in the body, away from URLs and HTTP request logs.
    [HttpPost("search"), Authorize(Roles = MetaGrowRoles.Admin)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<ActionResult<PageAccessResults>> Search(PageAccessSearch filter, CancellationToken cancellationToken)
    {
        if (filter.From > filter.To || filter.User?.Length > 450) return BadRequest("Invalid activity filters.");
        var visits = _database.PageAccessLogs.AsNoTracking();
        if (filter.From is { } from)
        {
            var start = StartUtc(from);
            visits = visits.Where(visit => visit.AccessedUtc >= start);
        }
        if (filter.To is { } to && to < DateOnly.MaxValue)
        {
            // Include every instant of the requested final Brisbane day.
            var end = StartUtc(to.AddDays(1));
            visits = visits.Where(visit => visit.AccessedUtc < end);
        }
        if (!string.IsNullOrWhiteSpace(filter.Area))
        {
            var keys = AccessPage.All.Where(pair => pair.Value.Area == filter.Area).Select(pair => pair.Key).ToArray();
            if (keys.Length == 0) return BadRequest("Unknown activity area.");
            visits = visits.Where(visit => keys.Contains(visit.PageKey));
        }
        if (!string.IsNullOrWhiteSpace(filter.User))
        {
            var term = filter.User.Trim();
            var email = term.ToUpperInvariant();
            // Match any address without duplicating visits when multiple aliases match.
            var accounts = _database.Users.Where(user => user.NormalizedEmail!.Contains(email) ||
                user.EmailAddresses.Any(address => address.NormalizedEmail.Contains(email))).Select(user => user.Id);
            visits = visits.Where(visit => visit.UserId == term || accounts.Contains(visit.UserId));
        }
        if (filter.Before is { } cursor)
            visits = visits.Where(visit => visit.AccessedUtc < cursor.AccessedUtc ||
                (visit.AccessedUtc == cursor.AccessedUtc && visit.Id < cursor.Id));

        var batch = await visits.OrderByDescending(visit => visit.AccessedUtc).ThenByDescending(visit => visit.Id)
            .Take(_pageSize + 1).ToListAsync(cancellationToken);
        if (batch.Count == 0) return Ok(new PageAccessResults([], null));
        var hasMore = batch.Count > _pageSize;
        if (hasMore) batch.RemoveAt(_pageSize);

        // Fetch current addresses once per account for this page only. Removed accounts keep their ID.
        var ids = batch.Select(visit => visit.UserId).Distinct().ToArray();
        var accountsOnPage = await _database.Users.AsNoTracking().Where(user => ids.Contains(user.Id))
            .Select(user => new
            {
                user.Id, user.Email, user.EmailConfirmed,
                Addresses = user.EmailAddresses.OrderByDescending(address => address.IsPrimary).ThenBy(address => address.Email)
                    .Select(address => new MetaGrowUserEmailDto
                    {
                        Id = address.Id, Email = address.Email, IsPrimary = address.IsPrimary, IsConfirmed = address.IsConfirmed
                    }).ToList()
            }).ToListAsync(cancellationToken);
        var emails = accountsOnPage.ToDictionary(user => user.Id, user =>
        {
            // Older accounts can have a sign-in email without a corresponding address row.
            if (user.Email is not null && !user.Addresses.Any(address => address.Email.Equals(user.Email, StringComparison.OrdinalIgnoreCase)))
                user.Addresses.Insert(0, new() { Email = user.Email, IsPrimary = true, IsConfirmed = user.EmailConfirmed });
            return user.Addresses.ToArray();
        });
        var rows = batch.Select(visit =>
        {
            var page = AccessPage.All.GetValueOrDefault(visit.PageKey) ?? new AccessPage("Other", visit.PageKey);
            return new PageAccessRow(visit.Id, DateTime.SpecifyKind(visit.AccessedUtc, DateTimeKind.Utc),
                visit.UserId, emails.GetValueOrDefault(visit.UserId) ?? [], page.Area, page.Title, visit.SurveyId);
        }).ToArray();
        return Ok(new PageAccessResults(rows, hasMore ? new VisitCursor(rows[^1].AccessedUtc, rows[^1].Id) : null));
    }

    private static DateTime StartUtc(DateOnly date) =>
        TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(TimeOnly.MinValue), AccessPage.Brisbane);
}
