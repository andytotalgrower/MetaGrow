using System.Net;
using System.Text;
using MetaGrow.Api.Services.SoilReports;
using Metagen.Shared.Services;

namespace MetaGrow.Api.Tests;

/// <summary>Verify the optional history transport using in-memory HTTP responses only.</summary>
public sealed class SoilReportHistoricalChemistrySourceTests
{
    [Fact]
    public async Task Exact_id_read_preserves_nulls_and_uses_api_and_delegated_user_credentials()
    {
        using var handler = new ResponseHandler("""
            [{"labSoilId":20,"values":{"BoronPpm":null,"ChloridePpm":0},"metadata":{"BoronPpm":null}}]
            """);
        using var client = new HttpClient(handler) { BaseAddress = new("https://localhost/") };
        var source = new TgsSoilReportHistoricalChemistrySource(client, new Settings());

        var sample = Assert.Single(await source.GetAsync([20, 10, 20], "test-user", default));

        Assert.Null(sample.Values["BoronPpm"]);
        Assert.Equal(0, sample.Values["ChloridePpm"]);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, sample.Metadata["BoronPpm"].ValueKind);
        Assert.EndsWith("/soil-reports/history/chemistry?labSoilIds=10&labSoilIds=20", handler._uri!.AbsoluteUri);
        Assert.Equal("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("test-guid:test-email")), handler._apiAuthorization);
        Assert.Equal("Bearer test-user", handler._userAuthorization);
    }

    [Fact]
    public async Task Empty_invalid_and_cancelled_requests_never_send_http()
    {
        using var handler = new ResponseHandler("[]");
        using var client = new HttpClient(handler) { BaseAddress = new("https://localhost/") };
        var source = new TgsSoilReportHistoricalChemistrySource(client, new Settings());
        Assert.Empty(await source.GetAsync([], "test-user", default));
        await Assert.ThrowsAsync<ArgumentException>(() => source.GetAsync([0], "test-user", default));
        await Assert.ThrowsAsync<ArgumentException>(() => source.GetAsync(Enumerable.Range(1, 101).ToArray(), "test-user", default));
        await Assert.ThrowsAsync<ArgumentException>(() => source.GetAsync([1], "", default));
        await Assert.ThrowsAsync<OperationCanceledException>(() => source.GetAsync([1], "test-user", new CancellationToken(true)));
        Assert.Equal(0, handler._calls);
    }

    [Theory]
    [InlineData("[{\"labSoilId\":21}]")]
    [InlineData("[{\"labSoilId\":20},{\"labSoilId\":20}]")]
    [InlineData("null")]
    [InlineData("[null]")]
    [InlineData("[{\"labSoilId\":20,\"values\":null}]")]
    [InlineData("[{\"labSoilId\":20,\"metadata\":null}]")]
    [InlineData("[{\"labSoilId\":20,\"sampleType\":null}]")]
    [InlineData("[{\"labSoilId\":20,\"labCrop\":null}]")]
    [InlineData("[{\"labSoilId\":20,\"importWarning\":null}]")]
    [InlineData("[{\"labSoilId\":20,\"values\":{\"\":1}}]")]
    public async Task Mismatched_duplicate_or_missing_response_sets_are_rejected(string json)
    {
        using var client = new HttpClient(new ResponseHandler(json)) { BaseAddress = new("https://localhost/") };
        var source = new TgsSoilReportHistoricalChemistrySource(client, new Settings());
        await Assert.ThrowsAsync<InvalidOperationException>(() => source.GetAsync([20], "test-user", default));
    }

    [Fact]
    public async Task Error_bodies_are_not_propagated_and_responses_have_a_size_limit()
    {
        using var errorClient = new HttpClient(new ResponseHandler("private server data", HttpStatusCode.Forbidden))
            { BaseAddress = new("https://localhost/") };
        var errorSource = new TgsSoilReportHistoricalChemistrySource(errorClient, new Settings());
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => errorSource.GetAsync([20], "test-user", default));
        Assert.Equal(HttpStatusCode.Forbidden, error.StatusCode);
        Assert.DoesNotContain("private server data", error.Message);
        Assert.DoesNotContain("test-user", error.Message);

        // Buffering is bounded even if an unexpected deployment returns an excessive archive response.
        using var largeClient = new HttpClient(new ResponseHandler(new string(' ', 2 * 1024 * 1024 + 1)))
            { BaseAddress = new("https://localhost/") };
        var largeSource = new TgsSoilReportHistoricalChemistrySource(largeClient, new Settings());
        await Assert.ThrowsAsync<HttpRequestException>(() => largeSource.GetAsync([20], "test-user", default));
    }

    private sealed class ResponseHandler(string _json, HttpStatusCode _status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public int _calls;
        public Uri? _uri;
        public string? _apiAuthorization;
        public string? _userAuthorization;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            _calls++;
            Assert.Equal(HttpMethod.Get, request.Method);
            _uri = request.RequestUri;
            _apiAuthorization = request.Headers.Authorization?.ToString();
            _userAuthorization = Assert.Single(request.Headers.GetValues("X-MetaGrow-Authorization"));
            return Task.FromResult(new HttpResponseMessage(_status) { Content = new StringContent(_json, Encoding.UTF8, "application/json") });
        }
    }

    private sealed class Settings : ISettingsService
    {
        public string GetSetting(string key) => throw new InvalidOperationException("Use the existing encrypted settings contract.");
        public string GetEncryptedSetting(string key) => key switch
        {
            "TgsApiGuid" => "test-guid", "TgsApiEmail" => "test-email", "TgsApiUrl" => "https://localhost/",
            _ => throw new InvalidOperationException("Unexpected setting")
        };
    }
}
