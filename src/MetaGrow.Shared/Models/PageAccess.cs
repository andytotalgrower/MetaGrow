using ApiModels.MetaGrow;

namespace MetaGrow.Shared.Models;

// Only these page identifiers can be written. URLs, query strings, page titles and user input
// can contain customer details or credentials and must never become part of the access history.
public sealed record AccessPage(string Area, string Title)
{
    public static IReadOnlyDictionary<string, AccessPage> All { get; } = new Dictionary<string, AccessPage>
    {
        ["Home"] = new("Home", "Dashboard"),
        ["Banana"] = new("Banana surveys", "Survey list"),
        ["BananaEditor"] = new("Banana surveys", "Edit survey"),
        ["BananaFields"] = new("Banana surveys", "Field data"),
        ["BananaPhotos"] = new("Banana surveys", "Photos"),
        ["BananaReport"] = new("Banana surveys", "Survey report"),
        ["MultiCrop"] = new("Multi-crop surveys", "Survey list"),
        ["MultiCropEditor"] = new("Multi-crop surveys", "Edit survey"),
        ["MultiCropFields"] = new("Multi-crop surveys", "Field data"),
        ["MultiCropPhotos"] = new("Multi-crop surveys", "Photos"),
        ["MultiCropBlockGroups"] = new("Multi-crop surveys", "Block groups"),
        ["MultiCropRecommendationEditor"] = new("Multi-crop surveys", "Recommendations"),
        ["MultiCropReport"] = new("Multi-crop surveys", "Survey report"),
        ["Samples"] = new("Sample surveys", "Survey list"),
        ["SampleWorkspacePlaceholder"] = new("Sample surveys", "Edit survey"),
        ["SampleImportPlaceholder"] = new("Sample surveys", "Import results"),
        ["SampleLabResults"] = new("Sample surveys", "Lab results"),
        ["SampleSoilSurveyGenerator"] = new("Sample surveys", "Generate surveys from CSV"),
        ["HistoricalSoilResults"] = new("Sample surveys", "Legacy soil data"),
        ["SoilReport"] = new("Sample surveys", "Survey report"),
        ["SoilReports"] = new("Sample surveys", "Soil and tissue reports"),
        ["SoilTestTemplates"] = new("Sample surveys", "Test templates"),
        ["BananaReports"] = new("Banana reports", "Finger count comparison"),
        ["BananaWeekly"] = new("Banana reports", "Weekly averages"),
        ["MultiCropReports"] = new("Multi-crop reports", "PBD matrix"),
        ["MultiCropHistory"] = new("Multi-crop reports", "History"),
        ["MultiCropTemplates"] = new("Multi-crop reports", "Templates"),
        ["Farms"] = new("Farms/Growers", "Farm setup"),
        ["DuplicateFarms"] = new("Farms/Growers", "Duplicate farms"),
        ["ReportingGroups"] = new("Farms/Growers", "Reporting groups"),
        ["SiloWeather"] = new("Climate", "Weather and crop calendars"),
        ["Admin"] = new("Administration", "Administration"),
        ["ActionLists"] = new("Administration", "Actions list"),
        ["CropTypes"] = new("Administration", "Crop types"),
        ["MultiCropSetup"] = new("Administration", "Multi-crop survey setup"),
        ["ProductLibrary"] = new("Administration", "Product reference library"),
        ["SoilReportDefaults"] = new("Administration", "Soil report defaults"),
        ["SoilReportDefinitions"] = new("Administration", "Soil and tissue report definitions"),
        ["UserActivity"] = new("Administration", "User activity")
    };

    // Search boundaries and the admin grid use the same calendar regardless of host time zone.
    public static TimeZoneInfo Brisbane { get; } = TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane");
}

/// <summary>The API supplies both the user ID and timestamp from its authenticated request.</summary>
public sealed record PageVisit(string PageKey, int? SurveyId = null);

// Continue from the last visible visit so new arrivals cannot shift rows between pages.
public sealed record VisitCursor(DateTime AccessedUtc, long Id);
public sealed record PageAccessSearch(string? User = null, string? Area = null,
    DateOnly? From = null, DateOnly? To = null, VisitCursor? Before = null);
public sealed record PageAccessRow(long Id, DateTime AccessedUtc, string UserId, MetaGrowUserEmailDto[] Emails,
    string Area, string Page, int? SurveyId);
public sealed record PageAccessResults(PageAccessRow[] Rows, VisitCursor? Next);
