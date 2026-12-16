using ApiModels;
using ApiModels.MetaGrow;
using MetaGrow.Shared.Models;
using Metagen.Shared.Services;

namespace MetaGrow.Api.Services.SoilReports;

/// <summary>Attach survey photos without changing the lab inputs, recommendation hash or saved source.</summary>
public sealed class SoilReportPhotos(HttpClient client, ISettingsService settings, ILogger<SoilReportPhotos> logger)
{
    public async Task PopulateAsync(SoilReportDocument document, SoilReportSource source)
    {
        if (document.Photos is not null || document.SurveyId <= 0 || document.SurveyId != source.Survey.SurveyId) return;
        try
        {
            var (root, authorization) = SoilReportTgsConnection.Resolve(client, settings);
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(root, $"survey/sample/photo/bysurvey/{document.SurveyId}"));
            request.Headers.Authorization = authorization;
            request.Headers.UserAgent.ParseAdd("MetaGrow");
            using var response = await client.SendAsync(request);
            response.EnsureSuccessStatusCode();
            var photos = await response.Content.ReadFromJsonAsync<List<SampleSurveyItemPhoto>>();
            if (photos is not null) document.Photos = Match(document, source, photos);
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException or NotSupportedException)
        {
            // Leave null so a later opening can retry, including during a staggered API rollout.
            logger.LogWarning(error, "Could not load sample photos for survey {SurveyId}", document.SurveyId);
        }
    }

    public static List<SoilReportPhoto> Match(SoilReportDocument document, SoilReportSource source, List<SampleSurveyItemPhoto> photos)
    {
        var result = new List<SoilReportPhoto>();
        var byItem = photos.OrderBy(p => p.DisplayOrder).ThenBy(p => p.SequenceNo).ThenBy(p => p.PhotoId).ToLookup(p => p.ItemId);
        foreach (var block in document.Blocks)
        {
            // Prefer the exact frozen match, even when several samples share a block name.
            var itemId = document.SampleMatches.FirstOrDefault(match => match.LabSoilId == block.LabSoilId)?.SurveyItemId;
            if (itemId is null)
            {
                // Reports predating match snapshots can only use an unambiguous saved soil item.
                var candidates = SoilReportSampleMatcher.SoilSamples(source).Where(item =>
                    !document.NotSampled.Any(omitted => omitted.SurveyItemId == item.ItemId) &&
                    (block.BlockId > 0 ? item.BlockId == block.BlockId :
                        !string.IsNullOrWhiteSpace(block.Name) && string.Equals(item.BlockName, block.Name, StringComparison.OrdinalIgnoreCase))).ToList();
                if (candidates.Count != 1) continue;
                itemId = candidates[0].ItemId;
            }
            if (itemId <= 0) continue;
            foreach (var photo in byItem[itemId.Value])
            {
                // The legacy website accepts both raw filenames and ones already prefixed with the item ID.
                var name = photo.FileName?.Trim();
                if (string.IsNullOrEmpty(name) || name.Contains('/') || name.Contains('\\')) continue;
                var prefix = $"{itemId}.";
                if (!name.StartsWith(prefix, StringComparison.Ordinal)) name = prefix + name;
                result.Add(new(block.LabSoilId, block.Name,
                    "https://www.totalgs.com.au/SurveyImages/Sample/" + Uri.EscapeDataString(name), photo.Comments));
            }
        }
        return result;
    }
}
