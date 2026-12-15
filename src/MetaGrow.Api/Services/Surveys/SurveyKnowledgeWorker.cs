namespace MetaGrow.Api.Services.Surveys;

/// <summary>Refresh the server's survey knowledge once per Brisbane day, including a late start after downtime.</summary>
internal sealed class SurveyKnowledgeWorker(ISurveyKnowledgeStore _store, ISurveyKnowledgeBuilder _builder,
    IConfiguration _configuration, IHostEnvironment _host,
    TimeProvider _clock, ILogger<SurveyKnowledgeWorker> _logger) : BackgroundService
{
    private static readonly TimeZoneInfo _brisbane = TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane");
    private DateTimeOffset _retryAfter;

    private DateOnly _completed;

    // Production uses the existing encrypted TGS setting. Keep non-production opt-in.
    internal static bool Enabled(IConfiguration settings, IHostEnvironment host) =>
        (settings.GetValue<bool?>("SurveyKnowledge:Enabled") ?? host.IsProduction()) &&
        !string.IsNullOrWhiteSpace(settings[SurveyKnowledgeSource._connectionSetting]);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!Enabled(_configuration, _host))
        {
            _logger.LogInformation("Server survey refresh is disabled. Check SurveyKnowledge settings and access to {Setting}.",
                SurveyKnowledgeSource._connectionSetting);
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), _clock);
        do
        {
            await Tick(stoppingToken);
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    internal async Task Tick(CancellationToken token)
    {
        var now = _clock.GetUtcNow();
        if (now < _retryAfter) return;
        var local = TimeZoneInfo.ConvertTime(now, _brisbane);
        if (local.Hour < 5) return;
        var day = DateOnly.FromDateTime(local.Date);
        if (_completed >= day) return;
        var stage = "checking MetaGrow refresh history";
        try
        {
            // A SQL transaction coordinates all API instances and marks completion only on commit.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromHours(1));
            var built = false;
            if (await _store.Refresh(day, async ct =>
            {
                stage = "reading completed reports and building the graph";
                _logger.LogInformation("Starting survey knowledge refresh for Brisbane date {Day}.", day);
                var batch = await _builder.Build(day, ct);
                stage = "publishing the verified graph to MetaGrow";
                built = true;
                return batch;
            }, timeout.Token))
            {
                _completed = day;
                if (built) _logger.LogInformation("Published verified survey graph in MetaGrow for {Day}.", day);
            }
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            // The host is shutting down. The next process will check the manifest before resuming.
        }
        catch (Exception error)
        {
            _retryAfter = _clock.GetUtcNow().AddMinutes(30);
            // Never include SQL errors, input rows, tool output or connection strings in the API log.
            _logger.LogError("Survey knowledge refresh failed while {Stage} ({Reason}). Will retry after {RetryUtc}.",
                stage, error.GetType().Name, _retryAfter);
        }
    }
}
