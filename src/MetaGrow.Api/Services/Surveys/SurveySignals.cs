using System.Text.Json;
using System.Text.RegularExpressions;
using MetaGrow.Api.Models;

namespace MetaGrow.Api.Services.Surveys;

/// <summary>Match the study's per-topic, per-block profile. These statistics only rank prior visits.</summary>
internal sealed class SurveySignals(int _blockCount)
{
    // Embed the study's fixed vocabulary so the database cannot add new words to prompts or supply regexes.
    private static readonly Dictionary<string, Regex> _terms = ReadTerms();
    private readonly Dictionary<string, HashSet<int>> _blocks = [];
    private readonly HashSet<string> _notes = [];
    private readonly Dictionary<(string Topic, string Measure, int Block), List<(double Now, double? Before)>> _scores = [];

    private static Dictionary<string, Regex> ReadTerms()
    {
        using var stream = typeof(SurveySignals).Assembly.GetManifestResourceStream("MetaGrow.SurveyTopics.json")!;
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!.Where(pair => pair.Key is not ("pests" or "disease" or "deficiency"))
            .ToDictionary(pair => pair.Key, pair => new Regex(@"\b(?:" + pair.Value + @")\b",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)));
    }

    internal static bool Recognised(string topic) => _terms.ContainsKey(topic);

    // Earlier reports can highlight a topic but must never be the only place where it appears.
    internal static bool Supported(string text, string cited) =>
        _terms.Values.All(pattern => !pattern.IsMatch(text) || pattern.IsMatch(cited));

    private void Include(int block, string topic)
    {
        if (!_blocks.TryGetValue(topic, out var blocks)) _blocks[topic] = blocks = [];
        blocks.Add(block);
    }

    public void Note(int block, string text)
    {
        foreach (var (topic, pattern) in _terms)
            if (pattern.IsMatch(text))
            {
                Include(block, topic);
                _notes.Add(topic);
            }
    }

    public void Reading(int block, string label, string measure, double? value, double? previous)
    {
        foreach (var (topic, pattern) in _terms)
            if (pattern.IsMatch(label)) Score(block, topic, measure, value, previous);
    }

    public void Score(int block, string topic, string measure, double? value, double? previous)
    {
        if (!Recognised(topic)) return;
        Include(block, topic);
        if (value is not > 0) return;
        var key = (topic, measure, block);
        if (!_scores.TryGetValue(key, out var values)) _scores[key] = values = [];
        values.Add((value.Value, previous > 0 ? previous : null));
    }

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        return (sorted[sorted.Length / 2] + sorted[(sorted.Length - 1) / 2]) / 2;
    }

    public Dictionary<string, SurveySignal> Profile()
    {
        var result = new Dictionary<string, SurveySignal>();
        foreach (var (topic, blocks) in _blocks)
        {
            var scores = _scores.Where(p => p.Key.Topic == topic).ToArray();
            var values = scores.GroupBy(p => p.Key.Measure).ToDictionary(g => g.Key,
                g => Median(g.Select(p => Median(p.Value.Select(v => v.Now)))));
            // Repeated plants share a block. Unpaired values must never imply a trend.
            var paired = scores.Where(p => p.Value.All(v => v.Before.HasValue)).ToArray();
            var delta = paired.Sum(p => Math.Sign(Median(p.Value.Select(v => v.Now)) - Median(p.Value.Select(v => v.Before!.Value))));
            var direction = paired.Length == 0 ? "unpaired" : delta > 0 ? "up" : delta < 0 ? "down" : "mixed/flat";
            var spread = blocks.Count == 1 ? "single" : blocks.Count * 2 > _blockCount ? "majority" : "several";
            result[topic] = new(_notes.Contains(topic), spread, direction, values);
        }
        return result;
    }
}
