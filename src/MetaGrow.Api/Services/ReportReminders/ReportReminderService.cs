using ApiModels.MetaGrow;
using MetaGrow.Api.Data;
using Metagen.Shared.Services;
using Microsoft.EntityFrameworkCore;

namespace MetaGrow.Api.Services.ReportReminders;

/// <summary>Persists the fixed launch time, digest snapshots and each recipient's Graph acceptance.</summary>
public sealed class ReportReminderService(ApplicationDbContext _db, ReportReminderDigest _digest, IGraphMailService _mail,
    IConfiguration _config, TimeProvider _clock, ILogger<ReportReminderService> _logger)
{
    private static readonly TimeZoneInfo _brisbane = TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane");
    private static readonly string[] _roles = [MetaGrowRoles.Admin, MetaGrowRoles.Agronomist, MetaGrowRoles.AgricultureManager];

    public static DateTime LatestSlotUtc(DateTime utc)
    {
        var local = TimeZoneInfo.ConvertTimeFromUtc(utc, _brisbane);
        var afternoon = local.Date.AddHours(15.5);
        var morning = local.Date.AddHours(6.5);
        var slot = local >= afternoon ? afternoon : local >= morning ? morning : afternoon.AddDays(-1);
        return TimeZoneInfo.ConvertTimeToUtc(slot, _brisbane);
    }

    public async Task TickAsync(CancellationToken cancellation)
    {
        if (!_config.GetValue<bool>("ReportReminders:Enabled")) return;
        var previewEmail = _config["ReportReminders:PreviewRecipient"]?.Trim();
        var preview = !string.IsNullOrEmpty(previewEmail);
        var mode = preview ? "preview" : "live";
        var now = _clock.GetUtcNow().UtcDateTime;
        var schedule = await _db.ReportReminderSchedules.FindAsync([mode], cancellation);
        if (schedule is null)
        {
            // A unique mode key prevents a restart or a second API instance from moving the inception date.
            schedule = new() { Mode = mode, LaunchUtc = now };
            _db.Add(schedule);
            await _db.SaveChangesAsync(cancellation);
        }
        var slot = LatestSlotUtc(now);
        // A first poll during the scheduled minute belongs to that slot.
        if (slot.AddMinutes(1) <= schedule.LaunchUtc) return;
        var run = await _db.ReportReminderRuns.FindAsync([mode, slot], cancellation);
        if (run is null)
        {
            var (subject, html) = await _digest.BuildAsync(schedule.LaunchUtc.AddDays(-7), cancellation);
            run = new() { Mode = mode, SlotUtc = slot, Subject = subject, Html = html };
            _db.Add(run);
            if (preview) AddRecipient(run, "preview", previewEmail!);
            else
                foreach (var user in await EligibleUsers().Select(u => new { u.Id, u.Email }).ToListAsync(cancellation))
                    AddRecipient(run, user.Id, user.Email!);
            // An all-clear uses the same atomic recipient snapshot and retry rules as a report list.
            await _db.SaveChangesAsync(cancellation);
        }

        var pending = await _db.ReportReminderRecipients.AsNoTracking().Where(r => r.Mode == mode &&
            r.SlotUtc == slot && r.SentUtc == null && r.NextAttemptUtc <= now).ToListAsync(cancellation);
        foreach (var row in pending)
        {
            // Recheck the current address and role before retrying a private staff digest.
            if (preview ? row.Email != previewEmail :
                !await EligibleUsers().AnyAsync(u => u.Id == row.UserId && u.Email == row.Email, cancellation)) continue;
            var delivery = _db.ReportReminderRecipients.Where(r => r.Mode == mode && r.SlotUtc == slot &&
                r.UserId == row.UserId && r.SentUtc == null);
            var claimTime = _clock.GetUtcNow().UtcDateTime;
            if (await delivery.Where(r => r.NextAttemptUtc <= claimTime)
                .ExecuteUpdateAsync(set => set.SetProperty(r => r.NextAttemptUtc, claimTime.AddMinutes(10)), cancellation) != 1) continue;
            try
            {
                await _mail.SendMailAsync([row.Email], run.Subject, run.Html, cancellationToken: cancellation);
                await delivery.ExecuteUpdateAsync(set => set.SetProperty(r => r.SentUtc, _clock.GetUtcNow().UtcDateTime), cancellation);
            }
            catch (Exception ex) when (!cancellation.IsCancellationRequested)
            {
                _logger.LogError(ex, "Report reminder failed for user {UserId} at slot {SlotUtc}; delivery will retry.", row.UserId, slot);
            }
        }
    }

    private IQueryable<ApplicationUser> EligibleUsers() =>
        _db.Users.Where(u => u.EmailConfirmed && u.Email != null && u.Email != "" &&
            _db.UserRoles.Any(ur => ur.UserId == u.Id && _db.Roles.Any(r => r.Id == ur.RoleId && _roles.Contains(r.Name!))));

    private void AddRecipient(ReportReminderRun run, string id, string email) =>
        _db.Add(new ReportReminderRecipient { Mode = run.Mode, SlotUtc = run.SlotUtc, UserId = id, Email = email, NextAttemptUtc = run.SlotUtc });
}
