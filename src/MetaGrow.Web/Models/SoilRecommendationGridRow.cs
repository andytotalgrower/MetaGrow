namespace MetaGrow.Web.Models;

/// <summary>One editable product row, or a calculated contribution row, in the report-only draft.</summary>
public sealed class SoilRecommendationGridRow
{
    public string Product { get; init; } = "";
    public bool IsContribution { get; init; }
    public string Key => (IsContribution ? "contribution:" : "product:") + Product;
    public Dictionary<int, SoilRecommendationGridCell> Cells { get; } = [];
}

/// <summary>Original values remain available for undo and never change the frozen report document.</summary>
public sealed class SoilRecommendationGridCell
{
    public int LabSoilId { get; init; }
    public string Product { get; init; } = "";
    public double CalculatedRate { get; init; }
    public double OriginalRate { get; init; }
    public bool OriginallyOverridden { get; init; }
    public double Rate { get; internal set; }
    public bool RestoreCalculated { get; internal set; }
    // Optional client-facing text is separate from the batch audit-only review note.
    public string Reason { get; set; } = "";
    public bool Changed => Rate != OriginalRate || RestoreCalculated && OriginallyOverridden;
}
