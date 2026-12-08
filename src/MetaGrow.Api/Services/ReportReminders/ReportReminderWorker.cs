using MetaGrow.Api.Auth;
using MetaGrow.Api.Data;
using MetaGrow.Api.Services.SoilReports;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using ApiModels.MetaGrow;

namespace MetaGrow.Api.Services.ReportReminders;

/// <summary>Runs without a browser session. Delivery reconciliation also runs when email is disabled.</summary>
public sealed class ReportReminderWorker(IServiceScopeFactory _scopes, ILogger<ReportReminderWorker> _logger) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(PollAsync(SendReminders, stoppingToken), PollAsync(RetrySurveyUpdates, stoppingToken));

    private async Task PollAsync(Func<CancellationToken, Task> work, CancellationToken cancellation)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try { await work(cancellation); }
            catch (Exception ex) when (!cancellation.IsCancellationRequested)
            {
                _logger.LogError(ex, "Report background operation {Operation} will retry.", work.Method.Name);
            }
        } while (await timer.WaitForNextTickAsync(cancellation));
    }

    private async Task SendReminders(CancellationToken cancellation)
    {
        await using var scope = _scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ReportReminderService>().TickAsync(cancellation);
    }

    private async Task RetrySurveyUpdates(CancellationToken cancellation)
    {
        await using var listScope = _scopes.CreateAsyncScope();
        var db = listScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var due = await db.SoilReportDeliveries.AsNoTracking().Where(d => d.SyncPending && d.RetryUtc <= DateTime.UtcNow)
            .OrderBy(d => d.RetryUtc).Take(40).Select(d => new { d.RevisionId, d.ActorId, d.ChangedUtc }).ToListAsync(cancellation);
        foreach (var item in due)
        {
            cancellation.ThrowIfCancellationRequested();
            var retryAt = DateTime.UtcNow.AddMinutes(5);
            try
            {
                await using var scope = _scopes.CreateAsyncScope();
                var services = scope.ServiceProvider;
                var users = services.GetRequiredService<UserManager<ApplicationUser>>();
                var user = await users.FindByIdAsync(item.ActorId);
                // Retry as the original staff member subject to their current roles, without storing a bearer token.
                if (user?.EmailConfirmed == true && !await users.IsLockedOutAsync(user) &&
                    (await users.GetRolesAsync(user)).Any(r => r is MetaGrowRoles.Admin or MetaGrowRoles.Agronomist or MetaGrowRoles.AgricultureManager))
                {
                    var token = await services.GetRequiredService<ITokenService>().CreateAccessTokenAsync(user);
                    await services.GetRequiredService<SoilReportService>().SyncDelivery(item.RevisionId, token.AccessToken, item.ActorId, item.ChangedUtc);
                    continue;
                }
                retryAt = DateTime.UtcNow.AddHours(1);
            }
            catch (Exception ex) when (!cancellation.IsCancellationRequested)
            {
                _logger.LogError(ex, "Could not reconcile delivery for revision {RevisionId}.", item.RevisionId);
            }
            // One failed lookup or revoked account must not hold up other due survey updates.
            await db.SoilReportDeliveries.Where(d => d.SyncPending && d.RevisionId == item.RevisionId && d.ChangedUtc == item.ChangedUtc)
                .ExecuteUpdateAsync(s => s.SetProperty(d => d.RetryUtc, retryAt), cancellation);
        }
    }
}
