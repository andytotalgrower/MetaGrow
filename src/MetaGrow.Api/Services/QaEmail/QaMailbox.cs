using System.Net;
using System.Net.Http.Headers;
using Azure.Core;

namespace MetaGrow.Api.Services.QaEmail;

/// <summary>QA has one shared sender. Replies go directly to the requesting survey agronomist.</summary>
public sealed class QaMailbox(HttpClient _http, TokenCredential _credential, IConfiguration _config, ILogger<QaMailbox> _log, TimeProvider _clock)
{
    private const string _senderMailbox = "donotreply@metagen.com.au";

    internal async Task<string> Send(string kind, string replyTo, string to, string senderName, string recipientName,
        string reportNumber, string property, string path)
    {
        var link = new Uri(new Uri(_config["WebBaseUrl"]!), path).AbsoluteUri;
        static string Html(string text) => WebUtility.HtmlEncode(text);
        // Keep the original subject and soil message while giving survey reports a separate property heading.
        var report = $"{reportNumber} · {property}";
        var isSurvey = kind is "banana" or "multicrop";
        var content = isSurvey
            ? SurveyQaEmail.Render(senderName, recipientName, reportNumber, property, link)
            : $"<p>Hi {Html(recipientName)},</p><p>Can you please QA this report for me as soon as possible?</p>" +
              $"<p><a href=\"{Html(link)}\">Open {Html(report)} in MetaGrow</a></p><p>Thanks,<br>{Html(senderName)}</p>";
        using var request = new HttpRequestMessage(HttpMethod.Post,
            $"https://graph.microsoft.com/v1.0/users/{Uri.EscapeDataString(_senderMailbox)}/sendMail");
        // Check the fixed cutoff on each send, including retries. Never copy soil requests or duplicate the reviewer.
        var monitor = _config["QaEmail:MonitoringBcc"]?.Trim();
        var copyMonitor = isSurvey &&
            !string.IsNullOrEmpty(monitor) && !monitor.Equals(to, StringComparison.OrdinalIgnoreCase) &&
            DateTimeOffset.TryParse(_config["QaEmail:MonitoringUntil"], out var until) && _clock.GetUtcNow() < until;
        request.Content = JsonContent.Create(new { message = new { subject = $"QA requested by {senderName} — {report}",
            attachments = isSurvey ? new[] { SurveyQaEmail.LogoAttachment() } : [],
            bccRecipients = copyMonitor ? new[] { new { emailAddress = new { address = monitor } } } : [],
            replyTo = new[] { new { emailAddress = new { address = replyTo, name = senderName } } },
            body = new { contentType = "HTML", content }, toRecipients = new[] { new { emailAddress = new { address = to } } } }, saveToSentItems = true });
        // A credential failure happens before delivery is attempted and can safely be retried.
        try
        {
            var token = await _credential.GetTokenAsync(new TokenRequestContext(["https://graph.microsoft.com/.default"]), default);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
        }
        catch (Exception ex) when (ex is Azure.Identity.AuthenticationFailedException or HttpRequestException or OperationCanceledException)
        {
            _log.LogWarning("QA mail credential unavailable ({Type}).", ex.GetType().Name);
            return "Failed";
        }
        try
        {
            using var response = await _http.SendAsync(request);
            if (response.StatusCode == HttpStatusCode.Accepted) return "Accepted";
            _log.LogWarning("Graph returned HTTP {Status} for a QA email.", (int)response.StatusCode);
            return (int)response.StatusCode is >= 400 and < 500 && response.StatusCode != HttpStatusCode.RequestTimeout ? "Failed" : "Unconfirmed";
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            // Graph may have accepted the message before the connection was lost. Avoid duplicate sends.
            _log.LogWarning("QA email acceptance could not be confirmed ({Type}).", ex.GetType().Name);
            return "Unconfirmed";
        }
    }
}
