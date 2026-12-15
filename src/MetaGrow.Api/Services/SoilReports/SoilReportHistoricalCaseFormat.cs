using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MetaGrow.Api.Models;

namespace MetaGrow.Api.Services.SoilReports;

/// <summary>Shared bounds, eligibility version and fingerprint for the offline export and MetaGrow.</summary>
public static class SoilReportHistoricalCaseFormat
{
    public const int _maximumCases = 5_000;
    public const int _maximumRows = 100_000;
    public const int _applicationId = 1296520008;
    public const int _schemaVersion = 1;
    public const string _exportRulesVersion = "soil-history-cases-v1";

    public static string Fingerprint(IEnumerable<SoilReportHistoricalCase> cases)
    {
        // Keep IDs, corrected crops and product casing exactly as selected by the legacy reader. Stable sorting
        // removes storage/query ordering, while any change to a case's actual content changes this digest.
        var canonical = cases.OrderBy(item => item.CaseId, StringComparer.Ordinal).Select(item => new
        {
            item.CaseId, item.LabSoilId, item.Crop,
            Products = item.Products.Order(StringComparer.Ordinal).ToArray()
        });
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(canonical)))).ToLowerInvariant();
    }
}
