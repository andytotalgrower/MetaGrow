using MetaGrow.Shared.Models;

namespace MetaGrow.Shared.Services;

/// <summary>Automatic advice is an unsaved review draft; existing advice and approved revisions are preserved.</summary>
public static class SoilReportAiDraftRules
{
    public static bool CanAutoFill(SoilReportDocument document) => document.Actions.Count == 0
        && document.Status is "Editing" or "Ready for QA" or "Awaiting QA";

    public static bool CanRequestSuggestions(SoilReportDocument document) => document.Status is "Editing" or "Ready for QA"
        || CanAutoFill(document);
}
