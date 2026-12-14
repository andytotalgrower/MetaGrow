namespace MetaGrow.Api.Data;

/// <summary>One interactive page visit. Only the stable Identity ID links a visit to an account.</summary>
public sealed class PageAccessLog
{
    public long Id { get; set; }
    public DateTime AccessedUtc { get; set; }
    public string UserId { get; set; } = "";
    public string PageKey { get; set; } = "";
    public int? SurveyId { get; set; }
}
