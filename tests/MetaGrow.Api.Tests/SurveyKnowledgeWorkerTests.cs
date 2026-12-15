using System.Text.Json;
using MetaGrow.Api.Models;
using Metagen.Shared.Services;
using MetaGrow.Api.Services.Surveys;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace MetaGrow.Api.Tests;

/// <summary>No host startup, real database, survey editor or model. Exercise only private synthetic snapshots.</summary>
public sealed class SurveyKnowledgeWorkerTests
{
    private readonly Clock _clock = new();
    private readonly Host _host = new();
    private readonly IConfiguration _settings;
    private readonly TestStore _store = new();

    public SurveyKnowledgeWorkerTests()
    {
        _settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["SurveyKnowledge:Enabled"] = "true",
            // No server is contacted. The actual test source below has no SQL dependencies.
            ["SurveyKnowledge:PythonPath"] = OperatingSystem.IsWindows() ? null : "/usr/bin/python3"
        }).Build();
    }

    private SurveyKnowledgeWorker Worker(ISurveyKnowledgeBuilder builder) =>
        new(_store, builder, _settings, _host, _clock, NullLogger<SurveyKnowledgeWorker>.Instance);

    [Fact]
    public void Refresh_decrypts_the_existing_tgs_setting_and_limits_the_connection_to_totalgs()
    {
        // Use in-memory configuration only. Never open a connection or read the developer's environment.
        var encryption = new EncryptionService { KI = 5 };
        _settings["ConnectionStrings:DefaultConnection"] = "Server=example;Database=MetaGrow";
        Assert.Throws<InvalidOperationException>(() => SurveyKnowledgeSource.ReadOnlyConnection(_settings));
        _settings["TgsApiDbConnectionString"] = "Server=example;Database=totalgs;Password=private";
        var error = Assert.Throws<InvalidOperationException>(() => SurveyKnowledgeSource.ReadOnlyConnection(_settings));
        Assert.DoesNotContain("private", error.ToString());
        _settings["TgsApiDbConnectionString"] = encryption.Encrypt("Server=example;Database=MetaGrow");
        Assert.Throws<InvalidDataException>(() => SurveyKnowledgeSource.ReadOnlyConnection(_settings));
        _settings["TgsApiDbConnectionString"] = encryption.Encrypt("Server=example;Database=totalgs;AttachDBFilename=local.mdf");
        Assert.Throws<InvalidDataException>(() => SurveyKnowledgeSource.ReadOnlyConnection(_settings));
        _settings["TgsApiDbConnectionString"] = encryption.Encrypt(
            "Server=example;Database=totalgs;Application Intent=ReadWrite;Enlist=true;Persist Security Info=true");
        var settings = SurveyKnowledgeSource.ReadOnlyConnection(_settings);
        Assert.Equal("example", settings.DataSource);
        Assert.Equal("totalgs", settings.InitialCatalog);
        Assert.Equal(ApplicationIntent.ReadOnly, settings.ApplicationIntent);
        Assert.False(settings.Enlist);
        Assert.False(settings.PersistSecurityInfo);
    }

    [Fact]
    public void Shared_tgs_login_is_used_only_for_fixed_completed_survey_reads()
    {
        // The TGS login may also serve editors. Guard every embedded batch against accidental writes.
        var queries = SurveyKnowledgeSource.Batches().ToDictionary(p => p.Label, p => p.Query);
        Assert.Equal(13, queries.Count);
        Assert.Equal(queries["B"], queries["Bcheck"]);
        Assert.Equal(queries["M"], queries["Mcheck"]);
        foreach (var (label, sql) in queries)
        {
            Assert.Matches("^(SELECT |WITH readings AS )", sql);
            Assert.Contains(label[0] == 'B' ? "v.ReportStatusId=100" : "f.ReportStatusId=100", sql);
            Assert.Contains("<@cutoff", sql);
            Assert.DoesNotMatch(@"(?i)\b(?:insert|update|delete|alter|merge|into|exec|execute|drop|truncate|create)\b|;|\$", sql);
        }
    }

    [Fact]
    public void Production_reuses_tgs_configuration_without_additional_credentials()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection().Build();
        bool Enabled() => SurveyKnowledgeWorker.Enabled(config, _host);
        Assert.False(Enabled());
        config["TgsApiDbConnectionString"] = new EncryptionService { KI = 5 }.Encrypt("Server=example;Database=totalgs");
        Assert.True(Enabled());
        config["SurveyKnowledge:Enabled"] = "false";
        Assert.False(Enabled());
        config["SurveyKnowledge:Enabled"] = null;
        _host.EnvironmentName = "Development";
        Assert.False(Enabled());
        config["SurveyKnowledge:Enabled"] = "true";
        Assert.True(Enabled());
        config["TgsApiDbConnectionString"] = " ";
        Assert.False(Enabled());
    }

    [Fact]
    public async Task Production_worker_starts_with_the_tgs_setting_and_no_refresh_override()
    {
        // Exercise BackgroundService startup as well as Tick. The recording builder never contacts SQL.
        _settings["SurveyKnowledge:Enabled"] = null;
        _settings["TgsApiDbConnectionString"] = new EncryptionService { KI = 5 }.Encrypt("Server=example;Database=totalgs");
        _clock.Advance(TimeSpan.FromMinutes(1));
        var builder = new RecordingBuilder();
        using var worker = Worker(builder);
        await worker.StartAsync(default);
        try
        {
            await builder.Published.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(new DateOnly(2026, 12, 15), Assert.Single(builder.Days));
        }
        finally
        {
            await worker.StopAsync(default);
        }
    }

    [Fact]
    public async Task Brisbane_schedule_catches_up_skips_duplicates_and_coordinates_recycles()
    {
        var builder = new RecordingBuilder();
        var worker = Worker(builder);
        await worker.Tick(default); // 04:59 Brisbane
        Assert.Empty(builder.Days);
        _clock.Advance(TimeSpan.FromMinutes(1));
        _store.Busy = true;
        await worker.Tick(default);
        _store.Busy = false;
        Assert.Empty(builder.Days);
        await worker.Tick(default);
        Assert.Equal(new DateOnly(2026, 12, 15), Assert.Single(builder.Days));
        await Worker(builder).Tick(default);
        Assert.Single(builder.Days);
        _clock.Advance(TimeSpan.FromHours(53));
        await Worker(builder).Tick(default);
        Assert.Equal(new DateOnly(2026, 12, 17), builder.Days[1]);
        Assert.Equal(2, builder.Days.Count);
    }

    [Fact]
    public async Task Truncated_or_tampered_builder_output_cannot_be_published()
    {
        // Both a missing footer and a bad stream hash must fail before a SQL update starts.
        var lines = string.Join("\n", new[] { "B", "M" }.Select(family =>
        {
            var key = SurveyObservationHistory.Key(family, 1);
            return JsonSerializer.Serialize(new { key, family, interpretation = new { key } });
        }));
        await Assert.ThrowsAsync<InvalidDataException>(() => SurveyKnowledgeBatch.Read(new StringReader(lines), default));
        var tampered = lines + "\n" + JsonSerializer.Serialize(new { complete = "invalid", linkedB = 1, linkedM = 1, B = 1, M = 1 });
        await Assert.ThrowsAsync<InvalidDataException>(() => SurveyKnowledgeBatch.Read(new StringReader(tampered), default));
    }

    [Fact]
    public async Task Builder_pipes_both_graphs_and_retries_a_changed_snapshot_without_losing_history()
    {
        var source = new SyntheticSource();
        var worker = Worker(new SurveyKnowledgeBuilder(source, _settings));
        _clock.Advance(TimeSpan.FromHours(1));
        await worker.Tick(default);
        Assert.Equal(1, source.Calls);
        var first = Assert.IsType<SurveyKnowledgeBatch>(_store.Batch);
        Assert.Equal(2, first.Rows.Rows.Count);
        Assert.Equal(2, first.Linked);
        Assert.Equal(1, first.Bananas);
        Assert.Equal(1, first.MultiCrop);
        var key = SurveyObservationHistory.Key("B", 1);
        using var row = JsonDocument.Parse((string)first.Rows.Rows.Find(key)!["Payload"]);
        var profile = row.RootElement.GetProperty("profile").GetRawText();
        Assert.Contains("Sigatoka", profile);
        Assert.DoesNotContain("levels are low", profile);
        Assert.Equal(SurveyObservationHistory.Key("site", 5), row.RootElement.GetProperty("site").GetString());

        // Simulate a reopen between the initial header read and the final membership check.
        source.Changed = true;
        _clock.Advance(TimeSpan.FromDays(1));
        await worker.Tick(default);
        await worker.Tick(default);
        Assert.Equal(2, source.Calls);
        Assert.Same(first, _store.Batch);
        source.Changed = false;
        source.Property = 6;
        _clock.Advance(TimeSpan.FromMinutes(30));
        await worker.Tick(default);
        Assert.Equal(3, source.Calls);
        Assert.NotSame(first, _store.Batch);
        Assert.Equal(new DateOnly(2026, 12, 16), _store.Day);
        Assert.Contains(SurveyObservationHistory.Key("site", 6), (string)_store.Batch!.Rows.Rows.Find(key)!["Payload"]);
    }

    private sealed class SyntheticSource : ISurveyKnowledgeSource
    {
        public int Property { get; set; } = 5;
        public bool Changed { get; set; }
        public int Calls { get; private set; }

        public async Task CopyCompleted(TextWriter writer, DateOnly through, CancellationToken token)
        {
            Calls++;
            foreach (var (label, _) in SurveyKnowledgeSource.Batches())
            {
                var banana = label[0] == 'B';
                object[] rows = label[1..] switch
                {
                    "check" when Changed => [],
                    "" or "check" => [new { id = 1, farm = Property, app = 1, crop = banana ? "Banana" : "Avocado",
                        dt = "2026-10-05", ver = "2026-10-10" }],
                    "fields" => [new { id = 1, b = 1, label = "Aphids", score = 2, param = 1, grp = "PEST", plants = 3, se = 2 }],
                    "prose" => [new { id = 1, K = banana ? "Sigatoka levels are low." : "A few aphids were seen." }],
                    _ => []
                };
                await writer.WriteLineAsync(JsonSerializer.Serialize(new { label, rows }).AsMemory(), token);
            }
            await writer.WriteLineAsync("""{"label":"complete","rows":[]}""");
        }
    }

    // Simulate SQL's application lock and commit boundary without writing to an operational database.
    private sealed class TestStore : ISurveyKnowledgeStore
    {
        public bool Busy { get; set; }
        public DateOnly Day { get; private set; }
        public SurveyKnowledgeBatch? Batch { get; private set; }

        public async Task<bool> Refresh(DateOnly day, Func<CancellationToken, Task<SurveyKnowledgeBatch>> build, CancellationToken token)
        {
            if (Busy) return false;
            if (day <= Day) return true;
            Batch = await build(token);
            Day = day;
            return true;
        }
    }

    private sealed class RecordingBuilder : ISurveyKnowledgeBuilder
    {
        public List<DateOnly> Days { get; } = [];
        public TaskCompletionSource Published { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<SurveyKnowledgeBatch> Build(DateOnly day, CancellationToken token)
        {
            Days.Add(day);
            Published.TrySetResult();
            // Scheduling only. The separate process test exercises the graph protocol.
            return Task.FromResult<SurveyKnowledgeBatch>(null!);
        }
    }

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _utc = new(2026, 12, 14, 18, 59, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _utc;
        public void Advance(TimeSpan by) => _utc += by;
    }

    private sealed class Host : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Production;
        public string ApplicationName { get; set; } = "MetaGrow.Api.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

}
