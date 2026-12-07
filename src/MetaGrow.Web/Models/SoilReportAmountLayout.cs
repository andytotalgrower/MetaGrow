using MetaGrow.Shared.Models;

namespace MetaGrow.Web.Models;

// Presentation-only pages keep orientation and continuation decisions out of the saved report.
public sealed record SoilReportAmountLayout(bool Landscape, List<SoilReportAmountPage> Pages)
{
    // A single unusually long paragraph may flow onto additional native print pages.
    public int PageCount => Pages.Sum(page => page.EstimatedPageCount);
}
public sealed record SoilReportAdjustment(string BlockName, SoilReportRecommendation Recommendation);
public sealed class SoilReportAmountPage(SoilReportBlock[] blocks)
{
    public SoilReportBlock[] Blocks { get; } = blocks;
    public List<SoilReportRequirement> Requirements { get; } = [];
    public List<string> Products { get; } = [];
    // Only non-zero elemental additions receive rows and a contribution heading.
    public List<string> Contributions { get; } = [];
    public bool ShowContributions => Contributions.Count > 0;
    public List<SoilReportAdjustment> Adjustments { get; } = [];
    // Effects belong to the final saved-rate page for this block group, not every product continuation.
    public bool ShowPlannedEffects { get; set; }
    internal int EstimatedPageCount { get; set; } = 1;
}
