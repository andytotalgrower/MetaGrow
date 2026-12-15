namespace MetaGrow.Api.Services.Surveys;

/// <summary>Refresh the server's survey knowledge once per Brisbane day, including a late start after downtime.</summary>
internal sealed class SurveyKnowledgeWorker(SurveyKnowledgeStore _store, ISurveyKnowledgeBuilder _builder,
    TimeProvider _clock, ILogger<SurveyKnowledgeWorker> _logger) : BackgroundService
{
    private static readonly TimeZoneInfo _brisbane = TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane");
    private DateTimeOffset _retryAfter;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_store.Enabled)
        {
            _logger.LogInformation("Server survey refresh is disabled. Check SurveyKnowledge settings and ConnectionStrings__SurveyKnowledgeReadOnly.");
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
        var stage = "checking private storage";
        try
        {
            token.ThrowIfCancellationRequested();
            FileStream lease;
            try { lease = _store.Lock(); }
            catch (IOException error) when ((error.HResult & 0xffff) is 11 or 32 or 33) { return; }
            using var held = lease;
            // Persist success in the activated manifest. A recycle or second worker cannot duplicate a completed run.
            if (_store.Current() is { } previous && previous.Day >= day) return;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromHours(1));
            stage = "reading completed reports and building the graph";
            _logger.LogInformation("Starting read-only survey knowledge refresh for Brisbane date {Day}.", day);
            await _builder.Build(_store.Root, day, timeout.Token);
            stage = "confirming publication";
            if (_store.Current()?.Day != day) throw new InvalidDataException("Incomplete survey knowledge generation.");
            _logger.LogInformation("Published verified survey graph, examples and observation reference for {Day}.", day);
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
