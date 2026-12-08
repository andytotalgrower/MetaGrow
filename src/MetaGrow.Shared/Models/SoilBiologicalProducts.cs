namespace MetaGrow.Shared.Models;

public sealed record BiologicalPlanningPeriod(DateOnly From, DateOnly Through)
{
    private static readonly TimeZoneInfo _brisbane = TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane");
    // Count six calendar months from the grower's Brisbane date, including the final day.
    public static BiologicalPlanningPeriod StartingNow(DateTimeOffset now)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, _brisbane).Date);
        return new(today, today.AddMonths(6));
    }
    public string Display() => From == Through ? $"{From:d MMM yyyy}" : $"{From:d MMM yyyy} – {Through:d MMM yyyy}";
}

// Evidence is frozen at generation. Public shares receive only accepted grower wording and block scope.
public sealed record BiologicalGuideCitation(string Name, string Hash, int Page, string Excerpt);
public sealed record BiologicalEvidence(string Edition, ProductDirection Direction, DateOnly ApplicationDate,
    List<BiologicalGuideCitation> Guides, string Region, string Calendar, string Rainfall, BiologicalPlanningPeriod? PlanningPeriod = null);
public sealed record BiologicalSuggestion(Guid Id, string Product, string Crop, string Timing, List<int> LabSoilIds,
    string Text,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    BiologicalEvidence? Evidence, bool Accepted = false, BiologicalPlanningPeriod? ApplicablePeriod = null,
    List<BiologicalPlanningPeriod>? AlternativePeriods = null)
{
    // A reviewed direction applies to a product and operation on specific blocks, regardless of its wording.
    public bool MatchesDirection(string product, string timing) =>
        string.Equals(Product?.Trim(), product?.Trim(), StringComparison.OrdinalIgnoreCase) &&
        string.Equals(Timing?.Trim(), timing?.Trim(), StringComparison.OrdinalIgnoreCase);

    // Disjoint seasonal windows are alternatives for one direction. Older revisions have only the first window.
    public string DisplayDates() => ApplicablePeriod is null ? "" : string.Join(" or ",
        (AlternativePeriods ?? []).Prepend(ApplicablePeriod).Select(period => period.Display()));
}
public sealed record BiologicalRequest(Guid RevisionId, long Version, bool IncludeDismissed = false);
public sealed record BiologicalBatch(List<BiologicalSuggestion> Suggestions, string Receipt, BiologicalPlanningPeriod? PlanningPeriod = null, string? TimingNote = null);
// The review carries the decision and chosen blocks. Timing comes from the signed suggestion.
public sealed record BiologicalDecision(Guid Id, bool Accept, string Text, List<int> LabSoilIds);
// An agronomist supplies grower wording and chooses report blocks directly. Crop and authorship are resolved on save.
public sealed record ManualBiologicalProduct(string Product, string Timing, string Text, List<int> LabSoilIds);
public sealed record BiologicalReview(Guid RevisionId, long Version, string Receipt, List<BiologicalDecision> Decisions,
    ManualBiologicalProduct? ManualProduct = null);

// A saved product is addressed by its stable ID in the exact revision the agronomist reviewed.
public sealed record SavedBiologicalChange(Guid RevisionId, long Version, Guid ProductId, bool Delete,
    string? Text = null, List<int>? LabSoilIds = null);
