namespace MetaGrow.Web.Models;

/// <summary>These states describe planned nutrient coverage, never a predicted future laboratory result.</summary>
public enum SoilReportPlannedEffectStatus
{
    Under,
    Met,
    Over,
    WithinRange,
    Direction,
    Unavailable,
    // An untreated nutrient has no planned change, independently of its measured soil status.
    NoApplication
}

/// <summary>A compact row uses the same block order as the recommendations immediately above it.</summary>
public sealed record SoilReportPlannedEffectRow(string Key, string Label, IReadOnlyList<SoilReportPlannedEffectCell> Cells);

/// <summary>Keep the complete explanation with each displayed value for accessible details and printed review.</summary>
public sealed record SoilReportPlannedEffectCell
{
    public int LabSoilId { get; init; }
    public SoilReportPlannedEffectStatus Status { get; init; }
    public string Text { get; init; } = "";
    public string Detail { get; init; } = "";
    public double? CoveragePercent { get; init; }
    public double? Required { get; init; }
    public double? Supplied { get; init; }
    public double? Remaining { get; init; }
    public double? Excess { get; init; }
    public double? Current { get; init; }
    public double? Target { get; init; }
    public double? Minimum { get; init; }
    public double? Maximum { get; init; }
    public string MeasureLabel { get; init; } = "";
}
