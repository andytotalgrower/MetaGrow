namespace MetaGrow.Api.Models;

// SQLite-only matching features. A location, score or source identifier must never enter the model's history.
internal sealed record SurveySignal(bool Note, string Spread, string Direction, Dictionary<string, double> Values);
internal sealed record SurveyProfile(Dictionary<string, SurveySignal> Signals, Dictionary<string, string[]> Links);
internal sealed record SurveyPeer(DateOnly Day, bool SameSite, double Fit, SurveyProfile Profile);
internal sealed record EarlierSurvey(int DaysEarlier, string[] Priorities, string[] FollowUpLanguage, string[] OtherObservedTopics);
internal sealed record ReportingPattern(string Topic, int Visits, int Key, int Observed, int Local, int Broad, int Change);

// Only the following aggregate and controlled-vocabulary summary crosses the provider boundary.
internal sealed record SurveyHistoryContext(EarlierSurvey[] EarlierAtProperty, int MatchedVisits,
    Dictionary<string, int> PriorityMentions, ReportingPattern[] SimilarFieldPatterns)
{
    internal string Description => $"Compared with {EarlierAtProperty.Length} earlier visits at this property and {MatchedVisits} similar surveys. Check observations against this visit.";
}
