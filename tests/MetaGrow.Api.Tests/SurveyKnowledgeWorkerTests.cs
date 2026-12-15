using System.Text.Json;
using ApiModels;
using MetaGrow.Api.Services.Surveys;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace MetaGrow.Api.Tests;

/// <summary>No host startup, real database, survey editor or model. Exercise only private synthetic snapshots.</summary>
public sealed class SurveyKnowledgeWorkerTests : IDisposable
{
    private readonly DirectoryInfo _temporary = Directory.CreateTempSubdirectory("survey-worker-");
    private readonly Clock _clock = new();
    private readonly Host _host = new();
    private readonly IConfiguration _settings;
    private readonly SurveyKnowledgeStore _store;

    public SurveyKnowledgeWorkerTests()
    {
        _settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["SurveyKnowledge:Enabled"] = "true",
            ["SurveyKnowledge:StoragePath"] = _temporary.FullName,
            // No server is contacted. The actual test source below has no SQL dependencies.
            ["SurveyKnowledge:PythonPath"] = OperatingSystem.IsWindows() ? null : "/usr/bin/python3"
        }).Build();
        _store = new(_settings, _host);
    }

    private SurveyKnowledgeWorker Worker(ISurveyKnowledgeBuilder builder) =>
        new(_store, builder, _clock, NullLogger<SurveyKnowledgeWorker>.Instance);

    [Fact]
    public void Dedicated_source_and_fixed_read_only_batches_only()
    {
        Assert.Throws<InvalidOperationException>(() => SurveyKnowledgeSource.ReadOnlyConnection(null));
        Assert.Throws<InvalidDataException>(() => SurveyKnowledgeSource.ReadOnlyConnection("Server=example;Database=MetaGrow"));
        var settings = SurveyKnowledgeSource.ReadOnlyConnection("Server=example;Database=totalgs;Application Intent=ReadWrite");
        Assert.Equal(ApplicationIntent.ReadOnly, settings.ApplicationIntent);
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
    public void Production_with_a_dedicated_connection_enables_refresh_and_requires_private_storage()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection().Build();
        var store = new SurveyKnowledgeStore(config, _host);
        Assert.False(store.Enabled);
        config["ConnectionStrings:SurveyKnowledgeReadOnly"] = "Server=example;Database=totalgs";
        Assert.True(store.Enabled);
        config["SurveyKnowledge:StoragePath"] = Path.Combine(_host.ContentRootPath, "wwwroot", "data");
        Assert.Throws<InvalidDataException>(() => store.Root);
        _host.EnvironmentName = "Development";
        Assert.False(store.Enabled);
    }

    [Fact]
    public async Task Brisbane_schedule_catches_up_skips_duplicates_and_coordinates_recycles()
    {
        var builder = new RecordingBuilder();
        var worker = Worker(builder);
        await worker.Tick(default); // 04:59 Brisbane
        Assert.Empty(builder.Days);
        _clock.Advance(TimeSpan.FromMinutes(1));
        using (_store.Lock()) await worker.Tick(default);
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
    public async Task Actual_builder_activates_all_three_files_and_retries_a_changed_snapshot_without_losing_history()
    {
        var source = new SyntheticSource();
        var worker = Worker(new SurveyKnowledgeBuilder(source, _settings));
        var history = new SurveyObservationHistory(_settings, _host, NullLogger<SurveyObservationHistory>.Instance);
        _clock.Advance(TimeSpan.FromHours(1));
        await worker.Tick(default);
        Assert.Equal(1, source.Calls);
        var first = _store.Current();
        Assert.NotNull(first);
        Assert.Equal(new DateOnly(2026, 12, 15), first.Value.Day);
        Assert.Equal(first.Value.Reference, _store.ObservationPath());
        Assert.True(new FileInfo(first.Value.Reference).IsReadOnly);
        var current = new BananaSurvey { SurveyId = 20, SurveyDate = new DateTime(2026, 12, 18), PropertyId = 5 };
        var signals = new SurveySignals(1);
        signals.Note(1, "Sigatoka");
        Assert.Single(history.Find(current, signals, default)!.EarlierAtProperty);

        // Simulate a reopen between the initial header read and the final membership check.
        source.Changed = true;
        _clock.Advance(TimeSpan.FromDays(1));
        await worker.Tick(default);
        await worker.Tick(default);
        Assert.Equal(2, source.Calls);
        Assert.Equal(first, _store.Current());
        source.Changed = false;
        source.Property = 6;
        _clock.Advance(TimeSpan.FromMinutes(30));
        await worker.Tick(default);
        Assert.Equal(3, source.Calls);
        Assert.NotEqual(first.Value.Reference, _store.ObservationPath());
        Assert.Equal(new DateOnly(2026, 12, 16), _store.Current()!.Value.Day);
        Assert.Empty(history.Find(current, signals, default)!.EarlierAtProperty);
        Assert.True(File.Exists(first.Value.Reference));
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

    // Minimal manifests isolate schedule tests from the actual subprocess test above.
    private sealed class RecordingBuilder : ISurveyKnowledgeBuilder
    {
        public List<DateOnly> Days { get; } = [];
        public async Task Build(string root, DateOnly day, CancellationToken token)
        {
            Days.Add(day);
            var folder = Directory.CreateDirectory(Path.Combine(root, "a"));
            foreach (var name in new[] { "SurveyKnowledge.sqlite", "SurveyExamples.sqlite", "SurveyObservations.sqlite" })
                await File.WriteAllTextAsync(Path.Combine(folder.FullName, name), "synthetic", token);
            await File.WriteAllTextAsync(Path.Combine(root, "current.json"), JsonSerializer.Serialize(new { slot = "a", asOf = day }), token);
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

    public void Dispose()
    {
        // The generated SQLite files are deliberately read-only on Windows.
        foreach (var file in _temporary.EnumerateFiles("*", SearchOption.AllDirectories)) file.IsReadOnly = false;
        _temporary.Delete(recursive: true);
    }
}
