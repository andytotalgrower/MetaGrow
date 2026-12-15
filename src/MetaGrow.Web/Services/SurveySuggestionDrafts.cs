using MetaGrow.Shared.Models;

namespace MetaGrow.Web.Services;

/// <summary>Carry one pending batch between the report and editor in the same signed-in Blazor circuit.</summary>
internal sealed class SurveySuggestionDrafts
{
    private (bool Banana, int Id, DateTime Version) _key;
    private MultiCropAiBatch? _batch;
    private string _guidance = "";
    private DateTime _expires;

    internal (MultiCropAiBatch Batch, string Guidance)? Find(MultiCropAiReviewSession session)
    {
        var request = session.Request();
        if (_batch is null || DateTime.UtcNow >= _expires || !session.IsCurrent ||
            _key != (session.IsBanana, session.SurveyId, request.Version)) return null;
        // An empty batch means everything was dismissed. Only an explicit regeneration should spend another call.
        return (_batch, _guidance);
    }

    internal void Remember(MultiCropAiReviewSession session, SurveyReportAcceptanceResult? saved = null,
        MultiCropSection[]? accepted = null)
    {
        if (session.Batch is not { } batch || !session.IsCurrent || session.GuidanceChanged) return;
        var version = saved?.Version ?? session.Request().Version;
        var key = (session.IsBanana, session.SurveyId, version);
        var receipt = saved is null ? batch.Receipt : saved.RemainingReceipt;
        if (_key != key || _batch?.Receipt != (receipt ?? "")) _expires = DateTime.UtcNow.AddHours(8);
        _key = key;
        _guidance = session.Guidance;
        // Copy editable wording only. Never retain an editor DTO, accepted report values or an old receipt after saving.
        _batch = batch with
        {
            Receipt = receipt ?? "",
            Proposals = string.IsNullOrEmpty(receipt) ? [] : session.Pending
                .Where(p => accepted?.Contains(p.Section) != true)
                .Select(p => p with { Text = session.Edits[p.Section] }).ToList()
        };
    }
}
