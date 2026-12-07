using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using ApiModels.MetaGrow;
using Metagen.Shared.Services;

namespace MetaGrow.Api.Services.SoilReports;

/// <summary>Fetches raw history only for the sample IDs selected from the local recommendation corpus.</summary>
public interface ISoilReportHistoricalChemistrySource
{
    Task<IReadOnlyList<SoilReportLabSample>> GetAsync(IReadOnlyCollection<int> labSoilIds,
        string accessToken, CancellationToken cancellationToken);
}

/// <summary>Uses the same encrypted API credentials and delegated staff token as the shared report client.</summary>
public sealed class TgsSoilReportHistoricalChemistrySource : ISoilReportHistoricalChemistrySource
{
    private const int _maxResponseBytes = 2 * 1024 * 1024;
    private static readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web);
    private readonly HttpClient _client;
    private readonly Uri _rootUri;
    private readonly AuthenticationHeaderValue _authorization;

    public TgsSoilReportHistoricalChemistrySource(HttpClient client, ISettingsService settings)
    {
        _client = client;
        // Match TgsApiService precedence, including the host's optional local development BaseAddress.
        var rootOverride = Environment.GetEnvironmentVariable("METAGROW_TGS_API_URL");
        var root = !string.IsNullOrWhiteSpace(rootOverride) ? rootOverride
            : client.BaseAddress?.AbsoluteUri ?? settings.GetEncryptedSetting("TgsApiUrl");
        _rootUri = new Uri(root.TrimEnd('/') + "/", UriKind.Absolute);
        var credentials = settings.GetEncryptedSetting("TgsApiGuid") + ":" + settings.GetEncryptedSetting("TgsApiEmail");
        _authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(credentials)));
    }

    public async Task<IReadOnlyList<SoilReportLabSample>> GetAsync(IReadOnlyCollection<int> labSoilIds,
        string accessToken, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(labSoilIds);
        cancellationToken.ThrowIfCancellationRequested();
        if (labSoilIds.Count == 0) return [];
        if (labSoilIds.Count > 100 || labSoilIds.Any(id => id <= 0))
            throw new ArgumentException("Supply at most 100 positive laboratory soil IDs.", nameof(labSoilIds));
        ArgumentException.ThrowIfNullOrWhiteSpace(accessToken);
        var ids = labSoilIds.Distinct().Order().ToArray();
        var requestedIds = ids.ToHashSet();
        var query = string.Join("&", ids.Select(id => "labSoilIds=" + id.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(_rootUri, "soil-reports/history/chemistry?" + query));
        request.Headers.Authorization = _authorization;
        request.Headers.TryAddWithoutValidation("X-MetaGrow-Authorization", "Bearer " + accessToken);
        request.Headers.UserAgent.ParseAdd("MetaGrow");

        // Bound this optional enrichment independently of the shared client's long report-calculation timeout.
        // Credentials, response bodies and old customer metadata must never be included in logs or errors.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException("Historical soil chemistry is unavailable from TgsApi.Core.", null, response.StatusCode);
        await response.Content.LoadIntoBufferAsync(_maxResponseBytes, timeout.Token);
        await using var content = await response.Content.ReadAsStreamAsync(timeout.Token);
        var samples = await JsonSerializer.DeserializeAsync<List<SoilReportLabSample>>(content, _jsonOptions, timeout.Token)
            ?? throw new InvalidOperationException("Historical soil chemistry returned an invalid response.");
        // JSON can explicitly null otherwise non-nullable DTO members. Reject it here so optional history
        // falls back safely instead of passing a malformed record into the chemistry matcher.
        if (samples.Any(sample => sample is null || sample.Values is null || sample.Metadata is null
            || sample.SampleType is null || sample.LabCrop is null || sample.ImportWarning is null
            || sample.BlockName is null || sample.SampleReference is null || sample.LabName is null
            || sample.Values.Keys.Any(string.IsNullOrWhiteSpace) || sample.Metadata.Keys.Any(string.IsNullOrWhiteSpace)))
            throw new InvalidOperationException("Historical soil chemistry returned an invalid response.");
        if (samples.Count > ids.Length || samples.Any(sample => !requestedIds.Contains(sample.LabSoilId))
            || samples.Select(sample => sample.LabSoilId).Distinct().Count() != samples.Count)
            throw new InvalidOperationException("Historical soil chemistry returned unexpected laboratory soil IDs.");
        return samples;
    }
}
