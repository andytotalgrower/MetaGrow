using System.Text.Json;
using ApiModels;
using MetaGrow.Api.Models;
using MetaGrow.Api.Services.Surveys;
using MetaGrow.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace MetaGrow.Api.Tests;

/// <summary>Only synthetic visits. Check time boundaries and ensure no prior prose or unmatched topics cross into prompts.</summary>
public sealed class SurveyObservationHistoryTests : IDisposable
{
    // Exercise the application's EF mapping with an ephemeral relational provider. No database file is created.
    private readonly ApplicationDbContext _db = new(new DbContextOptionsBuilder<ApplicationDbContext>()
        .UseSqlite("Data Source=:memory:").Options);
    private readonly SurveyObservationHistory _history;
    private readonly MultiCropSurvey _survey = new()
    {
        SurveyId = 99, PropertyId = 42, CropTypeName = "Macadamia", ApplicationId = 2, SurveyDate = new(2026, 12, 1)
    };

    public SurveyObservationHistoryTests()
    {
        _db.Database.OpenConnection();
        _db.Database.EnsureCreated();
        _history = new(_db, NullLogger<SurveyObservationHistory>.Instance);
    }

    [Fact]
    public async Task Read_only_matches_require_a_current_signal_and_a_strictly_earlier_available_report()
    {
        var signals = new SurveySignals(1);
        signals.Note(1, "Aphids");
        // Note-only matches rank peers but need a comparable score to qualify for the stronger pattern count.
        signals.Score(1, "aphids", "123:10", 4, null);
        Assert.Null(await _history.Find(_survey, signals, default));
        void Insert(int id, string date = "2026-11-05", string available = "2026-11-10",
            string crop = "Macadamia", string family = "M")
        {
            _db.Add(new SurveyKnowledgeVisit
            {
                CaseKey = SurveyObservationHistory.Key(family, id), Family = family, Crop = crop,
                SiteKey = SurveyObservationHistory.Key("site", 42), ApplicationId = 2,
                Visited = DateOnly.Parse(date), Available = DateOnly.Parse(available),
                ProfileJson = JsonSerializer.Serialize(new SurveyProfile(signals.Profile(),
                    new() { ["aphids"] = ["K", "local", "follow-up", "Private text"], ["mildew"] = ["K"] }))
            });
        }
        for (var i = 1; i <= 14; i++) Insert(i);
        Insert(99);
        Insert(100, available: "2026-12-01");
        Insert(101, "2026-12-02", "2026-12-02");
        Insert(102, crop: "Avocado");
        Insert(103, family: "B");
        Insert(104, "2026-12-01", "2026-12-01");
        Insert(105, available: "2026-11-01");
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        var history = await _history.Find(_survey, signals, default);
        Assert.NotNull(history);
        Assert.Equal(3, history.EarlierAtProperty.Length);
        Assert.Equal(12, history.MatchedVisits);
        Assert.Equal(12, history.PriorityMentions["aphids"]);
        Assert.Equal(14, Assert.Single(history.SimilarFieldPatterns).Visits);
        var prompt = JsonSerializer.Serialize(history);
        Assert.DoesNotContain("Private", prompt);
        Assert.DoesNotContain("mildew", prompt);
        Assert.DoesNotContain(SurveyObservationHistory.Key("site", 42), prompt);
        Assert.Null(await _history.Find(_survey, new SurveySignals(1), default));
        Assert.Empty(_db.ChangeTracker.Entries());
    }

    [Fact]
    public async Task Unavailable_history_does_not_prevent_current_evidence_review()
    {
        var signals = new SurveySignals(3);
        signals.Note(1, "Thrips");
        await _db.Database.CloseConnectionAsync();
        Assert.Null(await _history.Find(_survey, signals, default));
    }

    public void Dispose() => _db.Dispose();
}
