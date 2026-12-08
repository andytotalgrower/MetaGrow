using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using ApiModels;
using MetaGrow.Api.Data;
using MetaGrow.Shared;
using Metagen.Shared.Services;
using Microsoft.EntityFrameworkCore;

namespace MetaGrow.Api.Services.ReportReminders;

/// <summary>Builds the staff digest from the same outstanding surveys and current soil revisions as the application.</summary>
public sealed class ReportReminderDigest(ApplicationDbContext _database, ITgsApiService _tgs, IConfiguration _configuration)
{
    private sealed record Item(bool AwaitingQa, string Type, int Id, DateTime Date, string Property, string Agronomist, string Path);
    private sealed record SoilHeader(DateTime SurveyDate, string PropertyName, string Agronomist);

    public async Task<(string Subject, string Html)> BuildAsync(DateTime soilCutoffUtc, CancellationToken cancellation)
    {
        var surveys = await _tgs.GetIncompleteSurveySummaries()
            ?? throw new InvalidOperationException(_tgs.ErrorMessage ?? "Could not load outstanding surveys.");
        if (!string.IsNullOrWhiteSpace(_tgs.ErrorMessage)) throw new InvalidOperationException(_tgs.ErrorMessage);
        var items = surveys.Where(s => s.StatusId is MultiCropSurveyStatus.AwaitingQa or MultiCropSurveyStatus.ReadyToSend)
            .Select(s => new Item(s.StatusId == MultiCropSurveyStatus.AwaitingQa, s.AreaName, s.SurveyId, s.SurveyDate,
                s.PropertyName, s.AgronomistName, IncompleteSurveyNavigation.OnlineReportUrl(s))).ToList();

        // Only entry into the current stage counts. Current-revision joins exclude historical approvals,
        // and a reopening after launch brings a previously delivered revision back into the digest.
        var soils = from state in _database.SoilReportStates.AsNoTracking()
                    join rev in _database.SoilReportRevisions on state.CurrentRevisionId equals rev.Id
                    where (state.Status == "Awaiting QA" || state.Status == "Approved") &&
                        !_database.SoilReportDeliveries.Any(d => d.RevisionId == rev.Id && d.Sent) &&
                        _database.SoilReportAudits.Any(a => a.SurveyId == state.SurveyId && a.OccurredUtc >= soilCutoffUtc && a.RevisionId == rev.Id &&
                            ((state.Status == "Awaiting QA" && a.Action == "submit") ||
                             (state.Status == "Approved" && (a.Action == "approve" || a.Action == "reopen-delivery"))))
                    select new { state.SurveyId, state.Status, rev.DocumentJson };
        await foreach (var soil in soils.AsAsyncEnumerable().WithCancellation(cancellation))
        {
            var header = JsonSerializer.Deserialize<SoilHeader>(soil.DocumentJson) ?? throw new JsonException("Missing soil report header.");
            items.Add(new(soil.Status == "Awaiting QA", "Soil", soil.SurveyId, header.SurveyDate, header.PropertyName,
                header.Agronomist, $"/surveys/samples/{soil.SurveyId}/soil-report"));
        }
        // Send the all-clear only after both the survey and soil queues were read successfully.
        if (items.Count == 0)
            return ("MetaGrow reminders — Nothing awaiting action", "<p>There is nothing awaiting action.</p>");

        var baseUrl = new Uri(_configuration["WebBaseUrl"] ?? throw new InvalidOperationException("WebBaseUrl is required."));
        var subjectCounts = new List<string>();
        var html = new StringBuilder("<h1>MetaGrow report reminders</h1>");
        // Build the subject and sections from the same occupied stages, with QA first.
        foreach (var stage in items.GroupBy(i => i.AwaitingQa).OrderByDescending(g => g.Key))
        {
            var count = stage.Count();
            subjectCounts.Add($"{count} {(stage.Key ? "awaiting QA" : "ready to send")}");
            html.Append($"<h2>{(stage.Key ? "Awaiting QA" : "Ready to send to client")} ({count})</h2>");
            foreach (var group in stage.GroupBy(i => i.Type).OrderBy(g => g.Key))
            {
                html.Append($"<h3>{WebUtility.HtmlEncode(group.Key)} {(group.Key == "Soil" ? "reports" : "surveys")} ({group.Count()})</h3><ul>");
                foreach (var item in group.OrderBy(i => i.Date).ThenBy(i => i.Property).ThenBy(i => i.Id))
                {
                    var url = WebUtility.HtmlEncode(new Uri(baseUrl, item.Path).AbsoluteUri);
                    html.Append($"<li>{item.Date.ToString("dd MMM yyyy", CultureInfo.InvariantCulture)} · <a href=\"{url}\">{WebUtility.HtmlEncode(item.Property)} (#{item.Id})</a> · {WebUtility.HtmlEncode(item.Agronomist)}</li>");
                }
                html.Append("</ul>");
            }
        }
        return ("MetaGrow reminders — " + string.Join(", ", subjectCounts), html.ToString());
    }
}
