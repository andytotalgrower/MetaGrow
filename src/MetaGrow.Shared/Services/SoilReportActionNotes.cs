using System.Text.RegularExpressions;
using MetaGrow.Shared.Models;

namespace MetaGrow.Shared.Services;

/// <summary>Present the common product-table direction once without editing reviewed advice or receipts.</summary>
public static class SoilReportActionNotes
{
    public const string _productTableNote = "Refer to the product recommendations table for the applicable blocks and rates.";

    // Remove only a standalone navigation sentence. Preserve rates, product names, conditions and human-written instructions.
    private static readonly Regex _tableDirection = new(
        @"(?:^|(?<=[.!?]))\s*(?:please\s+)?(?:see|refer to|consult) the product recommendations table(?: for (?:the )?(?:(?:applicable|specific|individual|affected|relevant|exact|block-specific|application|blocks?|rates?|recommendations?|details|and)\b[ ,]*)+)?(?:[.!](?=\s|$)|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static string DisplayText(SoilReportAction action)
    {
        if (action.AiSource is null || !_tableDirection.IsMatch(action.Text)) return action.Text;
        var compact = _tableDirection.Replace(action.Text, "").Trim();
        return compact.Length == 0 ? action.Text : compact;
    }

    public static bool Applies(SoilReportDocument document, IEnumerable<SoilReportAction> actions)
    {
        if (!document.Options.IncludeSoil) return false;
        var products = document.ReportedBlocks.SelectMany(block => block.Recommendations)
            .Where(item => item.Rate > 0 && !string.IsNullOrWhiteSpace(item.Product))
            .Select(item => item.Product).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return products.Length > 0 && actions.Any(action => action.AiSource is { } source &&
            (_tableDirection.IsMatch(action.Text) || source.Evidence.Any(item =>
                item.Contains("Reviewed soil recommendation:", StringComparison.OrdinalIgnoreCase) ||
                item.Contains("Reviewed-rate overview for ", StringComparison.OrdinalIgnoreCase))
             || products.Any(product => Regex.IsMatch(action.Title + " " + action.Text,
                 $@"(?<!\w){Regex.Escape(product)}(?!\w)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))));
    }
}
