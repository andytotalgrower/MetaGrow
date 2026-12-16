using System.Net.Http.Headers;
using System.Text;
using Metagen.Shared.Services;

namespace MetaGrow.Api.Services.SoilReports;

// Both optional report readers use the shared API client's environment and credential precedence.
internal static class SoilReportTgsConnection
{
    internal static (Uri, AuthenticationHeaderValue) Resolve(HttpClient client, ISettingsService settings)
    {
        var rootOverride = Environment.GetEnvironmentVariable("METAGROW_TGS_API_URL");
        var root = !string.IsNullOrWhiteSpace(rootOverride) ? rootOverride
            : client.BaseAddress?.AbsoluteUri ?? settings.GetEncryptedSetting("TgsApiUrl");
        var uri = new Uri(root.TrimEnd('/') + "/", UriKind.Absolute);
        var credentials = settings.GetEncryptedSetting("TgsApiGuid") + ":" + settings.GetEncryptedSetting("TgsApiEmail");
        return (uri, new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(credentials))));
    }
}
