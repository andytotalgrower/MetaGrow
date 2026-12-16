using System.Text.Json;
using ApiModels;
using ApiModels.MetaGrow;
using MetaGrow.Api.Data;
using MetaGrow.Api.Services.SoilReports;
using MetaGrow.Shared.Models;
using Metagen.Shared.Services;
using Microsoft.EntityFrameworkCore;

namespace MetaGrow.Api.Services.QaEmail;

/// <summary>Resolves both sides of the handoff on the server using the survey and confirmed account addresses.</summary>
public sealed class QaEmailService(ApplicationDbContext _db, ITgsApiService _tgs, QaMailbox _mail, TimeProvider _clock)
{
    private sealed record Report(int Owner, string Property, long Version, bool Awaiting, List<Staff> Staff,
        string? Creator, SoilReportDocument? Soil, List<SoilReportService.Contributor> Contributors);
    private sealed record Recipient(string Id, string Name, string Email);

    private async Task<Report?> Load(string kind, int id)
    {
        if (kind == "soil")
        {
            var snapshot = await (from state in _db.SoilReportStates.AsNoTracking()
                join revision in _db.SoilReportRevisions on state.CurrentRevisionId equals revision.Id
                where state.SurveyId == id && (state.Status == "Awaiting QA" || state.Status == "Ready for QA")
                select new { state.Version, state.Status, revision.DocumentJson, revision.SourceJson }).SingleOrDefaultAsync();
            if (snapshot is null) return null;
            var soil = JsonSerializer.Deserialize<SoilReportDocument>(snapshot.DocumentJson)!;
            var source = JsonSerializer.Deserialize<SoilReportSource>(snapshot.SourceJson)!;
            return new(source.Survey.AgronomistId, soil.PropertyName, snapshot.Version, snapshot.Status == "Awaiting QA",
                (await _tgs.GetActiveTgsStaff() ?? []).ToList(), null, soil, await SoilReportService.Contributors(_db, soil.Id));
        }
        GenericSurvey? survey;
        List<Staff> staff;
        if (kind == "banana")
        {
            var editor = await _tgs.GetBananaSurveyEditor(id);
            survey = editor?.Survey;
            staff = editor?.Agronomists.ToList() ?? [];
        }
        else if (kind == "multicrop")
        {
            var editor = await _tgs.GetMultiCropSurveyEditor(id);
            survey = editor?.Survey;
            staff = editor?.Agronomists.ToList() ?? [];
        }
        else return null;
        if (survey?.StatusId is not (MultiCropSurveyStatus.InProgress or MultiCropSurveyStatus.ReadyToSend or MultiCropSurveyStatus.AwaitingQa)) return null;
        return new(survey.AgronomistId, survey.PropertyName ?? "", survey.ModificationDate.Ticks,
            survey.StatusId == MultiCropSurveyStatus.AwaitingQa, staff, survey.CreatedBy, null, []);
    }

    public async Task<QaEmailOptions> Handle(string kind, int id, string actor, QaEmailRequest? request)
    {
        var report = await Load(kind, id) ?? throw new ArgumentException("Refresh the report to see its current QA status.");
        if (request is not null && (!report.Awaiting || request.Version != report.Version))
            throw new ArgumentException("The report has changed. Refresh before requesting QA.");
        var roles = await (from membership in _db.UserRoles join role in _db.Roles on membership.RoleId equals role.Id
            where role.Name == MetaGrowRoles.Admin || role.Name == MetaGrowRoles.AgricultureManager || role.Name == MetaGrowRoles.Agronomist
            select new { membership.UserId, role.Name }).ToListAsync();
        var ids = roles.Select(r => r.UserId).Distinct().ToList();
        var users = await _db.Users.AsNoTracking().Include(u => u.EmailAddresses).Where(u => ids.Contains(u.Id)).ToListAsync();
        Staff? sender = null;
        var recipients = new List<Recipient>();
        foreach (var user in users)
        {
            if (user.LockoutEnabled && user.LockoutEnd > _clock.GetUtcNow()) continue;
            var addresses = user.EmailAddresses.Where(a => a.IsConfirmed).Select(a => a.Email.Trim()).ToList();
            if (user.EmailConfirmed && !string.IsNullOrWhiteSpace(user.Email)) addresses.Insert(0, user.Email.Trim());
            if (addresses.Count == 0) continue;
            bool Matches(string? value) => addresses.Contains(value?.Trim() ?? "", StringComparer.OrdinalIgnoreCase);
            var staff = report.Staff.Where(s => Matches(s.Email)).ToList();
            if (user.Id == actor)
            {
                if (staff.Count == 1 && staff[0].StaffId == report.Owner) sender = staff[0];
                continue;
            }
            if (staff.Count > 1 || staff.Any(s => s.StaffId == report.Owner)) continue;
            var adminCreator = Matches(report.Creator) && roles.Any(r => r.UserId == user.Id && r.Name == MetaGrowRoles.Admin);
            var eligible = report.Soil is not null
                ? SoilReportService.PeerQaMessage(report.Owner, report.Soil, user.Id, addresses, staff, report.Contributors).Length == 0
                : MultiCropSurveyWorkflow.CanCompleteQa(report.Owner, staff.FirstOrDefault()?.StaffId ?? (adminCreator ? report.Owner : 0), adminCreator);
            if (eligible) recipients.Add(new(user.Id, staff.FirstOrDefault()?.StaffName ?? addresses[0], addresses[0]));
        }
        if (sender is null || string.IsNullOrWhiteSpace(sender.Email))
        {
            if (request is not null) throw new UnauthorizedAccessException();
            return new([], null, null, "The survey agronomist can request a reviewer using their verified account.");
        }
        var options = recipients.OrderBy(r => r.Name).Select(r => new QaEmailRecipient(r.Id,
            r.Name == r.Email ? r.Email : $"{r.Name} ({r.Email})")).ToList();
        var receipt = await _db.QaEmailReceipts.FindAsync(kind, id, report.Version);
        if (request is null) return Describe(options, receipt);
        if (receipt is not null && receipt.Outcome != "Failed") return Describe(options, receipt);
        var selected = recipients.SingleOrDefault(r => r.Id == request.RecipientId)
            ?? throw new ArgumentException("Choose an eligible registered reviewer.");
        if (receipt is null)
        {
            receipt = new() { Kind = kind, SurveyId = id, Version = report.Version, SenderId = actor,
                RecipientId = selected.Id, RecipientEmail = selected.Email };
            _db.QaEmailReceipts.Add(receipt);
        }
        else if (receipt.SenderId != actor || receipt.RecipientId != selected.Id)
            throw new ArgumentException("Retry the QA email for the original reviewer.");
        // Claim before contacting Graph. The unique key and concurrency token also protect concurrent retries.
        receipt.Outcome = "Sending";
        receipt.UpdatedUtc = _clock.GetUtcNow().UtcDateTime;
        receipt.RecipientEmail = selected.Email;
        try { await _db.SaveChangesAsync(); }
        catch (DbUpdateException)
        {
            var winner = await _db.QaEmailReceipts.AsNoTracking().SingleOrDefaultAsync(r => r.Kind == kind && r.SurveyId == id && r.Version == report.Version);
            if (winner is null) throw;
            return Describe(options, winner);
        }
        var path = kind == "soil" ? $"/surveys/samples/{id}/soil-report" : $"/surveys/{kind}/{id}/report";
        var label = kind switch { "soil" => "Soil report", "banana" => "Banana report", _ => "Multi-crop report" };
        var requester = string.IsNullOrWhiteSpace(sender.StaffName) ? sender.Email.Trim() : sender.StaffName.Trim();
        // The receipt always identifies the nominated reviewer, including during temporary monitoring.
        receipt.Outcome = await _mail.Send(kind, sender.Email.Trim(), selected.Email, requester, selected.Name,
            $"{label} #{id}", report.Property, path);
        receipt.UpdatedUtc = _clock.GetUtcNow().UtcDateTime;
        await _db.SaveChangesAsync();
        return Describe(options, receipt);
    }

    // An interrupted process can leave a claimed message with an unknown delivery result.
    private QaEmailOptions Describe(List<QaEmailRecipient> options, QaEmailReceipt? receipt)
    {
        var outcome = receipt?.Outcome;
        if (outcome == "Sending" && receipt!.UpdatedUtc < _clock.GetUtcNow().UtcDateTime.AddMinutes(-2)) outcome = "Unconfirmed";
        var message = outcome switch
        {
            "Accepted" => $"Microsoft accepted the QA email for {receipt!.RecipientEmail}.",
            "Failed" => "The report is awaiting QA. The email could not be sent. Check mailbox access and retry.",
            "Unconfirmed" => "The report is awaiting QA. Ask an admin to check the donotreply@metagen.com.au mailbox before sending another request.",
            "Sending" => "The QA email is being submitted. Reopen this window to check its status.",
            _ => options.Count == 0 ? "No eligible peer reviewer with a confirmed email is available." : null
        };
        return new(options, receipt?.RecipientId, outcome, message);
    }
}
