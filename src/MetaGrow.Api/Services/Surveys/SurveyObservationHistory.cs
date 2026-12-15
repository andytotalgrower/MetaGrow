using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ApiModels;
using MetaGrow.Api.Models;
using MetaGrow.Api.Data;
using Microsoft.EntityFrameworkCore;
using System.Data.Common;

namespace MetaGrow.Api.Services.Surveys;

/// <summary>Read-only MetaGrow history. Historical reports can influence priority, never support a current claim.</summary>
public sealed class SurveyObservationHistory(ApplicationDbContext _database,
    ILogger<SurveyObservationHistory> _logger)
{
    internal const string _instructions = """
        For observations, first identify current crop stage, direct observations, exceptions and changes in matched readings.
        Give current field notes and photo captions priority. Group related observations and retain local scope and uncertainty.
        A photo caption is a local note. Separate old damage, fresh damage, trap catches, feeding marks and actual sightings.
        History is a non-citable selection aid. Earlier property topics and follow-up language do not establish persistence or resolution.
        Matched visits are earlier same-crop profiles. Counts describe how other reports discussed similar signals, never current facts.
        Use them only to check priorities. Do not mention history, its numbers, earlier findings or historical management decisions.
        Each observation must be independently supported by the cited current facts. A changed score does not establish severity or control.
        Prefer relevant observations over a list of routine measurements. No treatments, diagnoses, rates or recommendations.
        """;

    // The offline exporter hashes the standard Python JSON representation of [namespace, integer].
    internal static string Key(string scope, int id) => Convert.ToHexStringLower(SHA256.HashData(
        Encoding.UTF8.GetBytes(FormattableString.Invariant($"[\"{scope}\", {id}]"))));

    internal async Task<SurveyHistoryContext?> Find(GenericSurvey survey, SurveySignals signals, CancellationToken token)
    {
        var crop = survey is MultiCropSurvey multi ? multi.CropTypeName : "Banana";
        if (string.IsNullOrWhiteSpace(crop) || survey.PropertyId <= 0) return null;
        var current = signals.Profile();
        if (current.Count == 0) return null;
        var family = survey is BananaSurvey ? "B" : "M";
        var app = (survey as MultiCropSurvey)?.ApplicationId ?? 0;
        var site = Key("site", survey.PropertyId);
        var day = DateOnly.FromDateTime(survey.SurveyDate);
        try
        {
            var self = Key(family, survey.SurveyId);
            // This projection never joins statement text, examples or author metadata into the editor.
            var query = _database.Set<SurveyKnowledgeVisit>().AsNoTracking()
                .Where(v => v.Family == family && v.Crop == crop && v.CaseKey != self &&
                    v.Visited < day && v.Available < day && v.Available >= v.Visited)
                .OrderByDescending(v => v.Visited).ThenByDescending(v => v.CaseKey)
                .Take(20000).Select(v => new { v.SiteKey, v.ApplicationId, v.Visited, v.ProfileJson, v.Crop });
            var peers = new List<SurveyPeer>();
            await foreach (var visit in query.AsAsyncEnumerable().WithCancellation(token))
            {
                // Keep exact crop matching even if the database uses a case-insensitive collation.
                if (visit.Crop != crop) continue;
                var prior = visit.Visited;
                var profile = JsonSerializer.Deserialize<SurveyProfile>(visit.ProfileJson);
                // Skip malformed profiles without making the optional snapshot a dependency of the editor.
                if (profile?.Signals is null || profile.Links is null || prior >= day ||
                    profile.Signals.Values.Any(s => s?.Values is null) || profile.Links.Values.Any(tags => tags is null)) continue;
                var shared = current.Keys.Intersect(profile.Signals.Keys).ToArray();
                var distance = Math.Abs(day.Month - prior.Month);
                var rank = shared.Length == 0 ? 0 :
                    shared.Sum(t => 1 + Fit(current[t], profile.Signals[t]) + (current[t].Note && profile.Signals[t].Note ? 3 : 0))
                    / (current.Count + profile.Signals.Count - shared.Length)
                    + (Math.Min(distance, 12 - distance) <= 1 ? .45 : 0)
                    + (shared.Any(t => t is "flowering" or "fruit set" or "flush" or "harvest" or "bunch initiation" or "ratoon" or "nurse suckers") ? .6 : 0)
                    + (visit.ApplicationId == app ? .3 : 0);
                peers.Add(new(prior, visit.SiteKey == site, rank, profile));
            }
            return Summarise(day, current, peers);
        }
        catch (Exception error) when (error is DbException or IOException or InvalidDataException or JsonException or FormatException
            or InvalidOperationException or ArgumentException or OverflowException or UnauthorizedAccessException)
        {
            token.ThrowIfCancellationRequested();
            _logger.LogWarning("Survey history unavailable ({Reason}). Using current evidence only.", error.GetType().Name);
            return null;
        }
    }

    private static double Fit(SurveySignal now, SurveySignal old)
    {
        // Only compare identical measurements and sampling definitions.
        var similar = now.Values.Keys.Intersect(old.Values.Keys).Where(k => old.Values[k] > 0)
            .Select(k => Math.Min(now.Values[k], old.Values[k]) / Math.Max(now.Values[k], old.Values[k]));
        return (now.Note == old.Note ? 2 : 0) + (now.Spread == old.Spread ? 1 : 0)
            + (now.Direction != "unpaired" && now.Direction == old.Direction ? 2 : 0) + 2 * similar.DefaultIfEmpty().Average();
    }

    internal static SurveyHistoryContext? Summarise(DateOnly day, Dictionary<string, SurveySignal> current, List<SurveyPeer> peers)
    {
        var matched = peers.Where(p => p.Fit > 0).OrderByDescending(p => p.Fit).Take(12).ToArray();
        if (matched.Length == 0) return null;
        // Narrow even the earlier site summaries to topics seen in this visit. Never emit arbitrary database strings.
        var topics = current.Keys.Where(SurveySignals.Recognised).Order(StringComparer.Ordinal).ToArray();
        var site = peers.Where(p => p.SameSite).Take(3).Select(p =>
        {
            var relevant = topics.Where(p.Profile.Links.ContainsKey).ToArray();
            return new EarlierSurvey(day.DayNumber - p.Day.DayNumber,
                relevant.Where(t => p.Profile.Links[t].Contains("K")).Take(6).ToArray(),
                relevant.Where(t => p.Profile.Links[t].Contains("follow-up")).Take(5).ToArray(),
                relevant.Where(t => !p.Profile.Links[t].Contains("K")).Take(8).ToArray());
        }).ToArray();
        var priority = topics.ToDictionary(t => t, t => matched.Count(p => p.Profile.Links.TryGetValue(t, out var tags) && tags.Contains("K")))
            .Where(p => p.Value > 0).OrderByDescending(p => p.Value).Take(8).ToDictionary();
        var patterns = new List<ReportingPattern>();
        foreach (var topic in topics)
        {
            var close = peers.Where(p => p.Profile.Signals.TryGetValue(topic, out var old) &&
                old.Note == current[topic].Note && Fit(current[topic], old) >= 4).ToArray();
            if (close.Length < 5) continue;
            int Count(string tag) => close.Count(p => p.Profile.Links.TryGetValue(topic, out var tags) && tags.Contains(tag));
            patterns.Add(new(topic, close.Length, Count("K"), close.Count(p => p.Profile.Links.ContainsKey(topic)),
                Count("local"), Count("broad"), Count("trend")));
        }
        return new(site, matched.Length, priority, patterns.OrderByDescending(p =>
            (current[p.Topic].Note ? 2 : 0) + (p.Key + 1d) / (p.Visits + 3) +
            (current[p.Topic].Direction is "up" or "down" ? .2 : 0)).Take(9).ToArray());
    }
}
