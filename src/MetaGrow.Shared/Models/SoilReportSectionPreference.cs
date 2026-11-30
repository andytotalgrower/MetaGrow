namespace MetaGrow.Shared.Models;

/// <summary>Stable section keys for personal template preferences, independent of QA revisions.</summary>
public enum SoilReportSection
{
    Cover = 0, Summary = 1, StatusOverview = 2, BlockResults = 3, RequiredAmounts = 4,
    BalanceRecommendations = 5, History = 6, SugarInputs = 7, IndividualBlockDetails = 8, Notes = 9
}

/// <summary>Presentation choices only; source values, material selection and approved revisions are never edited.</summary>
public sealed class SoilReportSectionPreference
{
    private static readonly (SoilReportSection Key, string Label)[] _sections = [
        (SoilReportSection.Cover, "Cover"), (SoilReportSection.Summary, "Report summary and key actions"),
        (SoilReportSection.StatusOverview, "Status overview"), (SoilReportSection.BlockResults, "Block results"),
        (SoilReportSection.RequiredAmounts, "Theoretical elemental requirements"),
        (SoilReportSection.BalanceRecommendations, "Soil balance recommendations"),
        (SoilReportSection.History, "Historical farm averages"), (SoilReportSection.SugarInputs, "Sugarcane allowable inputs"),
        (SoilReportSection.IndividualBlockDetails, "Individual block details"), (SoilReportSection.Notes, "Notes and application guidance")];
    // The manager page and personal selector share the same ordered section catalogue.
    public static IReadOnlyList<(SoilReportSection Key, string Label)> Sections => _sections;
    // The standard report includes every main section; individual detail pages are optional.
    public List<SoilReportSection> HiddenSections { get; set; } = [SoilReportSection.IndividualBlockDetails];

    public bool Includes(SoilReportSection section) => !HiddenSections.Contains(section);
    public void SetIncluded(SoilReportSection section, bool include)
    {
        HiddenSections.RemoveAll(item => item == section);
        if (!include) HiddenSections.Add(section);
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsValid => HiddenSections is not null && HiddenSections.All(Enum.IsDefined)
        && Enum.GetValues<SoilReportSection>().Any(Includes);
}

/// <summary>Versioned shared defaults prevent a stale manager screen from overwriting a newer save.</summary>
public sealed class SoilReportSectionDefaults
{
    public long Version { get; set; }
    public SoilReportSectionPreference Preference { get; set; } = new();
}
