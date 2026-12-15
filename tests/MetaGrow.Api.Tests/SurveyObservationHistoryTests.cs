using System.Text.Json;
using ApiModels;
using MetaGrow.Api.Models;
using MetaGrow.Api.Services.Surveys;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace MetaGrow.Api.Tests;

/// <summary>Only synthetic visits. Check time boundaries and ensure no prior prose or unmatched topics cross into prompts.</summary>
public sealed class SurveyObservationHistoryTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.sqlite");
    private readonly SurveyObservationHistory _history;
    private readonly MultiCropSurvey _survey = new()
    {
        SurveyId = 99, PropertyId = 42, CropTypeName = "Macadamia", ApplicationId = 2, SurveyDate = new(2026, 12, 1)
    };

    public SurveyObservationHistoryTests()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["MetaGrow:SurveyObservationsPath"] = _file }).Build();
        _history = new(config, new Host(), NullLogger<SurveyObservationHistory>.Instance);
    }

    [Fact]
    public void Read_only_matches_require_a_current_signal_and_a_strictly_earlier_available_report()
    {
        var signals = new SurveySignals(1);
        signals.Note(1, "Aphids");
        // Note-only matches rank peers but need a comparable score to qualify for the stronger pattern count.
        signals.Score(1, "aphids", "123:10", 4, null);
        Assert.Null(_history.Find(_survey, signals, default));
        Assert.False(File.Exists(_file));
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _file, Pooling = false }.ToString()))
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE manifest(format TEXT);
                INSERT INTO manifest VALUES('survey-observations-v1');
                CREATE TABLE survey(case_key TEXT PRIMARY KEY, family TEXT, crop TEXT, site TEXT, app INTEGER,
                                    visited TEXT, available TEXT, profile TEXT);
                """;
            cmd.ExecuteNonQuery();

            void Insert(int id, string date = "2026-11-05", string available = "2026-11-10",
                string crop = "Macadamia", string family = "M")
            {
                cmd.Parameters.Clear();
                cmd.CommandText = "INSERT INTO survey VALUES($case,$family,$crop,$site,2,$date,$available,$profile)";
                cmd.Parameters.AddWithValue("$case", SurveyObservationHistory.Key(family, id));
                cmd.Parameters.AddWithValue("$family", family);
                cmd.Parameters.AddWithValue("$crop", crop);
                cmd.Parameters.AddWithValue("$site", SurveyObservationHistory.Key("site", 42));
                cmd.Parameters.AddWithValue("$date", date);
                cmd.Parameters.AddWithValue("$available", available);
                cmd.Parameters.AddWithValue("$profile", JsonSerializer.Serialize(new SurveyProfile(signals.Profile(),
                    new() { ["aphids"] = ["K", "local", "follow-up", "Private text"], ["mildew"] = ["K"] })));
                cmd.ExecuteNonQuery();
            }
            for (var i = 1; i <= 14; i++) Insert(i);
            Insert(99);
            Insert(100, available: "2026-12-01");
            Insert(101, "2026-12-02", "2026-12-02");
            Insert(102, crop: "Avocado");
            Insert(103, family: "B");
            Insert(104, "2026-12-01", "2026-12-01");
        }
        var before = File.ReadAllBytes(_file);
        var history = _history.Find(_survey, signals, default);
        Assert.NotNull(history);
        Assert.Equal(3, history.EarlierAtProperty.Length);
        Assert.Equal(12, history.MatchedVisits);
        Assert.Equal(12, history.PriorityMentions["aphids"]);
        Assert.Equal(14, Assert.Single(history.SimilarFieldPatterns).Visits);
        var prompt = JsonSerializer.Serialize(history);
        Assert.DoesNotContain("Private", prompt);
        Assert.DoesNotContain("mildew", prompt);
        Assert.DoesNotContain(SurveyObservationHistory.Key("site", 42), prompt);
        Assert.Null(_history.Find(_survey, new SurveySignals(1), default));
        Assert.Equal(before, File.ReadAllBytes(_file));
    }

    [Fact]
    public void Unreadable_history_does_not_prevent_manual_or_current_evidence_review()
    {
        var signals = new SurveySignals(3);
        signals.Note(1, "Thrips");
        File.WriteAllText(_file, "invalid reference");
        Assert.Null(_history.Find(_survey, signals, default));
        Assert.Equal("invalid reference", File.ReadAllText(_file));
    }

    public void Dispose() => File.Delete(_file);

    private sealed class Host : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Testing";
        public string ApplicationName { get; set; } = "MetaGrow.Api.Tests";
        public string ContentRootPath { get; set; } = Path.GetTempPath();
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
