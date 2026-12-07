using System.Text.Json;
using MetaGrow.HistoricalRecommendations.Services;

namespace MetaGrow.HistoricalRecommendations;

/// <summary>Explicit offline maintenance entry point; never starts MetaGrow, TgsApi or a model request.</summary>
public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args.Length != 4 || args[0] != "--source" || args[2] != "--output")
        {
            Console.Error.WriteLine("Usage: --source <original-graph.sqlite> --output <new-compact.sqlite>");
            return 2;
        }
        try
        {
            var result = await new HistoricalRecommendationExporter().ExportAsync(args[1], args[3], CancellationToken.None);
            // Report counts/digests only: neither old customer data nor a case listing belongs in console logs.
            Console.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Console.Error.WriteLine($"Export failed ({error.GetType().Name}). No existing database was replaced. Check the source, output and documentation.");
            return 1;
        }
    }
}
