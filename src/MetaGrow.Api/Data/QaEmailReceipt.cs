namespace MetaGrow.Api.Data;

/// <summary>One peer handoff per submission, including failures that can be retried without resubmitting.</summary>
public sealed class QaEmailReceipt
{
    public string Kind { get; set; } = "";
    public int SurveyId { get; set; }
    public long Version { get; set; }
    public string SenderId { get; set; } = "";
    public string RecipientId { get; set; } = "";
    public string RecipientEmail { get; set; } = "";
    public string Outcome { get; set; } = "";
    public DateTime UpdatedUtc { get; set; }
}
