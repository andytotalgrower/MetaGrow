using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace MetaGrow.Api.Data;

/// <summary>Holds a survey's ordered document references until the first calculation creates a revision.</summary>
public sealed class PendingSoilReportAttachments
{
    [Key, DatabaseGenerated(DatabaseGeneratedOption.None)]
    public int SurveyId { get; set; }
    [ConcurrencyCheck]
    public long Version { get; set; }
    public string AttachmentsJson { get; set; } = "[]";
    public string UpdatedById { get; set; } = "";
    public string UpdatedBy { get; set; } = "";
    public DateTime UpdatedUtc { get; set; }
}
