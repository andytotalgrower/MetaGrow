namespace MetaGrow.Api.Data;

/// <summary>Shared template presentation defaults live in MetaGrow; no totalgs object is modified.</summary>
public sealed class SoilReportSectionDefault
{
    public int TemplateId { get; set; }
    public string PreferenceJson { get; set; } = "{}";
    public long Version { get; set; }
    public string UpdatedByUserId { get; set; } = "";
    public DateTime UpdatedUtc { get; set; }
}
