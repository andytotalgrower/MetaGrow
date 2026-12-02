using System.Text.Json;
using MetaGrow.Shared.Models;

namespace MetaGrow.Shared.Services;

/// <summary>Both API-side AI application and browser review preserve all saved advice, material choices and hidden overrides.</summary>
public static class SoilReportDraftFactory
{
    public static SoilReportEdit Create(SoilReportDocument document, long version) => new()
    {
        ExpectedRevisionId = document.Id, ExpectedVersion = version,
        Actions = JsonSerializer.Deserialize<List<SoilReportAction>>(JsonSerializer.Serialize(document.Actions))!,
        Options = JsonSerializer.Deserialize<SoilReportOptions>(JsonSerializer.Serialize(document.Options))!,
        ExcludedLabSoilIds = document.Blocks.Where(block => block.Excluded).Select(block => block.LabSoilId).ToList(),
        Overrides = document.Blocks.SelectMany(block => block.Recommendations.Where(item => item.Overridden)
            .Select(item => new SoilReportOverride { LabSoilId = block.LabSoilId, Product = item.Product, Rate = item.Rate, Reason = item.Reason })).ToList()
    };
}
