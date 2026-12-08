using ApiModels;
using MetaGrow.Server;
using Metagen.Shared.Services;

namespace MetaGrow.Api.Services.SoilReports;

// Fetch only the collection points, seasons and seven observed days relevant to this request.
public sealed class BiologicalProductClimate(HttpClient _http, ISettingsService _settings, IConfiguration _configuration, IHostEnvironment _host)
{
    internal async Task<List<T>> Read<T>(string path, CancellationToken token)
    {
        try
        {
            var connection = TgsApiConnection.Resolve(_settings, _configuration, _host);
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(connection.BaseUri, path));
            request.Headers.Authorization = connection.Authorization;
            using var response = await _http.SendAsync(request, token);
            if (!response.IsSuccessStatusCode) return [];
            return await response.Content.ReadFromJsonAsync<List<T>>(token) ?? [];
        }
        catch (Exception ex) when (!token.IsCancellationRequested && ex is HttpRequestException or OperationCanceledException or InvalidOperationException or UriFormatException or System.Text.Json.JsonException)
        {
            return []; // Missing regional evidence must not remove independently supported crop directions.
        }
    }

    // Rainfall belongs to the mapped land cell. Regional calendars may come from the nearest
    // configured point within 100 km, including when the property has no recent sample GPS.
    internal sealed record Location(SiloPropertyCellDto? Cell, SiloCollectionPointDto? Calendar, string Description);

    internal static Location Locate(List<SiloCollectionPointDto> points, IEnumerable<SiloPropertyCellDto> mappings,
        int propertyId, int blockId, string kind)
    {
        var property = mappings.Where(c => c.PropertyId == propertyId).ToList();
        var block = property.Where(c => c.BlockId == blockId && c.BlockId.HasValue
            && (kind.Length == 0 || c.BlockKind == kind || kind == "mcs" && c.BlockKind == "crop")).ToList();
        if (kind == "ambiguous") block.Clear();
        var candidates = block.Count > 0 ? block : property.Where(c => c.BlockId == null).ToList();
        var cells = candidates.DistinctBy(c => (c.GridLatitude,c.GridLongitude)).ToList();
        if (cells.Count == 0) return new(null,null,"No supported SILO mapping for this block.");
        if (cells.Count > 1) return new(null,null,"Several SILO cells have evidence; this block has no unique mapping.");
        var cell = cells[0];
        var nearest = points.Select(p => (Point:p, Km:Distance((double)cell.GridLatitude,(double)cell.GridLongitude,
            (double)p.GridLatitude,(double)p.GridLongitude))).OrderBy(n => n.Km).ThenBy(n=>n.Point.RecipientId).FirstOrDefault();
        var description = FormattableString.Invariant($"{cell.Evidence} · SILO grid {cell.GridLatitude:F2}, {cell.GridLongitude:F2}");
        return nearest.Point != null && nearest.Km <= 100
            ? new(cell, nearest.Point, $"{description} · regional calendar: {nearest.Point.PropertyName} ({nearest.Km:F0} km)")
            : new(cell, null, $"{description} · no configured regional calendar within 100 km");
    }

    private static double Distance(double lat, double lon, double gridLat, double gridLon)
    {
        const double radians = Math.PI / 180;
        var h = Math.Pow(Math.Sin((gridLat - lat) * radians / 2), 2) +
            Math.Cos(lat * radians) * Math.Cos(gridLat * radians) * Math.Pow(Math.Sin((gridLon - lon) * radians / 2), 2);
        return 12742 * Math.Asin(Math.Sqrt(Math.Clamp(h, 0, 1)));
    }

    internal static string Rainfall(List<SiloDailyWeatherDto> rows, DateOnly end)
    {
        var start = end.AddDays(-6);
        var daily = rows.Where(r => r.VariableCode == "daily_rain" && r.ObservationDate >= start && r.ObservationDate <= end && r.WeatherValue >= 0)
            .GroupBy(r => r.ObservationDate).Select(g => g.MaxBy(r => r.RetrievedUtc)!.WeatherValue).ToList();
        return daily.Count == 7
            ? $"SILO recorded {daily.Sum():0.#} mm across {daily.Count(v => v > 0)} wet days, {start:d MMM yyyy}–{end:d MMM yyyy}."
            : $"Incomplete SILO rainfall coverage for {start:d MMM yyyy}–{end:d MMM yyyy} ({daily.Count}/7 days).";
    }
}
