namespace MetaGrow.Shared.Models;

/// <summary>Stable section keys for personal template preferences, independent of QA revisions.</summary>
public enum SoilReportSection
{
    Cover = 0, Summary = 1, StatusOverview = 2, BlockResults = 3, RequiredAmounts = 4,
    BalanceRecommendations = 5, History = 6, SugarInputs = 7, IndividualBlockDetails = 8, Notes = 9,
    BiologicalProducts = 10, Photos = 11, SupportingDocuments = 12
}

/// <summary>Presentation choices only; source values, material selection and approved revisions are never edited.</summary>
public sealed class SoilReportSectionPreference : System.Text.Json.Serialization.IJsonOnDeserializing, System.Text.Json.Serialization.IJsonOnDeserialized
{
    private static readonly (SoilReportSection Key, string Label)[] _sections = [
        (SoilReportSection.Cover, "Cover"), (SoilReportSection.Summary, "Report summary and key actions"),
        (SoilReportSection.BalanceRecommendations, "Soil balance recommendations"),
        (SoilReportSection.BiologicalProducts, "Biological Products"),
        (SoilReportSection.StatusOverview, "Status overview"), (SoilReportSection.BlockResults, "Block results"),
        (SoilReportSection.RequiredAmounts, "Theoretical elemental requirements"),
        (SoilReportSection.History, "Historical farm averages"), (SoilReportSection.SugarInputs, "Sugarcane allowable inputs"),
        (SoilReportSection.IndividualBlockDetails, "Individual block details"), (SoilReportSection.Notes, "Notes and application guidance"),
        (SoilReportSection.Photos, "Survey photos"),
        (SoilReportSection.SupportingDocuments, "Supporting documents")];
    // The manager page and personal selector share the same ordered section catalogue.
    public static IReadOnlyList<(SoilReportSection Key, string Label)> Sections => _sections;
    // The standard report includes every main section; individual detail pages are optional.
    public List<SoilReportSection> HiddenSections { get; set; } = [SoilReportSection.IndividualBlockDetails];
    // Planned effect belongs beneath the balancing table. Older saved preferences include it by default.
    public bool ShowPlannedEffect { get; set; } = true;
    // Older preference JSON has no order: its initializer retains the established report sequence.
    public List<SoilReportSection> SectionOrder { get; set; } = _sections.Select(section => section.Key).ToList();

    // Earlier clients also saved the original default as an explicit list. Upgrade that exact
    // sequence once, preserving custom orders and any subsequent decision to move the section back.
    public int OrderVersion { get; set; } = 2;
    void System.Text.Json.Serialization.IJsonOnDeserializing.OnDeserializing() => OrderVersion = 0;
    void System.Text.Json.Serialization.IJsonOnDeserialized.OnDeserialized()
    {
        if (OrderVersion >= 2) return;
        var biological = SoilReportSection.BiologicalProducts;
        var balancing = SoilReportSection.BalanceRecommendations;
        // Version zero ended at Notes. Future section additions must not change that comparison.
        if (OrderVersion == 0 && SectionOrder?.SequenceEqual(Enum.GetValues<SoilReportSection>().Where(section => section <= SoilReportSection.Notes)) == true)
            SectionOrder = _sections.Select(section => section.Key).ToList();
        // Biological products previously followed balancing wherever it moved and inherited its visibility.
        var index = SectionOrder?.IndexOf(balancing) ?? -1;
        if (SectionOrder is not null && index >= 0 && !SectionOrder.Contains(biological))
            SectionOrder.Insert(index + 1, biological);
        if (HiddenSections?.Contains(balancing) == true && !HiddenSections.Contains(biological))
            HiddenSections.Add(biological);
        OrderVersion = 2;
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<SoilReportSection> OrderedSections => new[] { SoilReportSection.Cover }
        .Concat(SectionOrder.Where(section => section != SoilReportSection.Cover && Enum.IsDefined(section)))
        .Concat(_sections.Select(section => section.Key)).Distinct().ToArray();

    // The cover is mandatory and always first, including previously saved preferences that hid it.
    public bool Includes(SoilReportSection section) => section == SoilReportSection.Cover || !HiddenSections.Contains(section);
    public void SetIncluded(SoilReportSection section, bool include)
    {
        HiddenSections.RemoveAll(item => item == section);
        if (!include && section != SoilReportSection.Cover) HiddenSections.Add(section);
    }

    public void Move(SoilReportSection section, int direction)
    {
        var order = OrderedSections.ToList();
        var index = order.IndexOf(section);
        var target = index + Math.Sign(direction);
        if (section == SoilReportSection.Cover || index < 1 || target < 1 || target >= order.Count) return;
        (order[index], order[target]) = (order[target], order[index]);
        SectionOrder = order;
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsValid => HiddenSections is not null && HiddenSections.All(Enum.IsDefined)
        && _sections.Any(section => !HiddenSections.Contains(section.Key))
        && SectionOrder is not null && SectionOrder.All(Enum.IsDefined)
        && SectionOrder.Count == SectionOrder.Distinct().Count();
}

/// <summary>Versioned shared defaults prevent a stale manager screen from overwriting a newer save.</summary>
public sealed class SoilReportSectionDefaults
{
    public long Version { get; set; }
    public SoilReportSectionPreference Preference { get; set; } = new();
}
