using System.Net;

namespace MetaGrow.Api.Services.QaEmail;

/// <summary>Shared reviewer invitation for banana and multi-crop surveys.</summary>
internal static class SurveyQaEmail
{
    private const string _logoId = "qa-logo@metagen.com.au";
    private const string _font = "'Segoe UI',Arial,sans-serif";

    // Graph resolves the cid reference inside the message, even when remote images are blocked.
    internal static Dictionary<string, object> LogoAttachment()
    {
        using var logo = typeof(SurveyQaEmail).Assembly.GetManifestResourceStream("MetaGrow.QaLogo.png")
            ?? throw new InvalidOperationException("The embedded QA logo is missing.");
        using var bytes = new MemoryStream();
        logo.CopyTo(bytes);
        return new()
        {
            ["@odata.type"] = "#microsoft.graph.fileAttachment",
            ["name"] = "metagen.png",
            ["contentType"] = "image/png",
            ["contentId"] = _logoId,
            ["isInline"] = true,
            ["contentBytes"] = Convert.ToBase64String(bytes.ToArray())
        };
    }

    internal static string Render(string sender, string recipient, string reportNumber, string property, string link)
    {
        // A survey without a property name still needs a useful heading.
        var hasProperty = !string.IsNullOrWhiteSpace(property);
        var heading = WebUtility.HtmlEncode(hasProperty ? property : reportNumber);
        var subtitle = hasProperty ? WebUtility.HtmlEncode(reportNumber) : "";
        var requester = WebUtility.HtmlEncode(sender);

        // Inline styles and presentation tables survive email clients that strip stylesheets.
        // Classic Outlook needs a fixed-width wrapper and cell padding around the link.
        return $"""
            <!doctype html>
            <html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"></head>
            <body style="margin:0;background:#eef3f7">
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0" bgcolor="#eef3f7">
              <tr><td align="center" style="padding:28px 10px">
                <!--[if mso]><table role="presentation" width="600" cellpadding="0" cellspacing="0"><tr><td><![endif]-->
                <table role="presentation" width="100%" cellpadding="0" cellspacing="0" bgcolor="#ffffff"
                       style="max-width:600px;border:1px solid #dce5ec;border-radius:10px;border-spacing:0">
                  <tr><td bgcolor="#304254" style="padding:20px 5%;border-radius:9px 9px 0 0">
                    <table role="presentation" width="100%" cellpadding="0" cellspacing="0">
                      <tr>
                        <td style="font-family:{_font};color:white"><img src="cid:{_logoId}" width="144" alt="Metagen" style="display:block;border:0"></td>
                        <td align="right" style="font-family:{_font};color:white;font-size:18px;font-weight:600">MetaGrow</td>
                      </tr>
                    </table>
                  </td></tr>
                  <tr><td align="left" style="padding:29px 5.5% 30px;font-family:{_font};color:#26394b;font-size:16px;line-height:24px;overflow-wrap:anywhere">
                    <div style="font-size:13px;line-height:20px;letter-spacing:1.5px;font-weight:bold;color:#006da5">QA REQUEST</div>
                    <h1 style="margin:4px 0 0;font-size:26px;line-height:34px;color:#203649">{heading}</h1>
                    <div style="color:#50657a">{subtitle}</div>
                    <p style="margin:23px 0 16px">Hi {WebUtility.HtmlEncode(recipient)},</p>
                    <p style="margin:0 0 21px">Could you please review this report and complete QA in MetaGrow at your earliest convenience?</p>
                    <table role="presentation" cellpadding="0" cellspacing="0">
                      <tr><td bgcolor="#007cba" align="center" style="border-radius:6px;mso-padding-alt:11px 24px">
                        <a href="{WebUtility.HtmlEncode(link)}" style="display:inline-block;padding:11px 24px;font-family:{_font};font-size:16px;line-height:24px;font-weight:600;color:#ffffff;text-decoration:none">Open report in MetaGrow</a>
                      </td></tr>
                    </table>
                    <p style="margin:21px 0 0">Thanks,<br><strong style="font-weight:600">{requester}</strong></p>
                  </td></tr>
                  <tr><td align="left" bgcolor="#f8fafc" style="border-top:1px solid #e0e8ee;border-radius:0 0 9px 9px;padding:16px 5.5%;font-family:{_font};font-size:14px;line-height:21px;color:#52677a">
                    Questions about the report? Reply to this email to contact {requester}.
                  </td></tr>
                </table>
                <!--[if mso]></td></tr></table><![endif]-->
              </td></tr>
            </table>
            </body></html>
            """;
    }
}
