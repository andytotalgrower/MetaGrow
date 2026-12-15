using System.Text.Json;

namespace MetaGrow.Api.Services.Surveys;

/// <summary>One private directory per library. A single manifest selects a complete, verified generation.</summary>
internal sealed class SurveyKnowledgeStore(IConfiguration _configuration, IHostEnvironment _host)
{
    internal const string _reference = "SurveyObservations.sqlite";
    // Non-production hosts opt in explicitly. A production deployment enables the worker with its dedicated login.
    internal bool Enabled => _configuration.GetValue<bool?>("SurveyKnowledge:Enabled")
        ?? (_host.IsProduction() && !string.IsNullOrWhiteSpace(_configuration.GetConnectionString("SurveyKnowledgeReadOnly")));

    // The Windows folder publish cleans its destination. Keep both rotating slots and the lease outside that tree.
    internal string Root
    {
        get
        {
            var path = _configuration["SurveyKnowledge:StoragePath"];
            if (string.IsNullOrWhiteSpace(path))
                path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "MetaGrow", "SurveyKnowledge");
            if (!Path.IsPathFullyQualified(path)) throw new InvalidDataException("Use an absolute survey knowledge path.");
            var full = Path.GetFullPath(path);
            var relative = Path.GetRelativePath(_host.ContentRootPath, full);
            if (relative == ".." || Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(full)) is null ||
                (!Path.IsPathRooted(relative) && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)))
                throw new InvalidDataException("Use a dedicated private survey directory outside the application.");
            return full;
        }
    }

    internal FileStream Lock()
    {
        Directory.CreateDirectory(Root);
        // This also coordinates overlapping IIS processes on recycle and instances using the same file share.
        return new FileStream(Path.Combine(Root, "refresh.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    internal (DateOnly Day, string Reference)? Current()
    {
        var root = Root;
        var manifest = Path.Combine(root, "current.json");
        if (!File.Exists(manifest)) return null;
        using var stream = new FileStream(manifest, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        using var json = JsonDocument.Parse(stream);
        var data = json.RootElement;
        // Only literal slot names can select files. Paths read from a manifest are never accepted.
        if (!data.TryGetProperty("slot", out var selected) || selected.GetString() is not ("a" or "b") ||
            !data.TryGetProperty("asOf", out var stamp) ||
            !DateOnly.TryParseExact(stamp.GetString(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var day))
            throw new InvalidDataException("Invalid survey snapshot manifest.");
        var directory = Path.Combine(root, selected.GetString()!);
        foreach (var name in new[] { "SurveyKnowledge.sqlite", "SurveyExamples.sqlite", _reference })
            if (!File.Exists(Path.Combine(directory, name))) return null;
        return (day, Path.Combine(directory, _reference));
    }

    internal string ObservationPath()
    {
        // Resolve on every review. Never hold an old database open across a slot switch.
        if ((Enabled || !string.IsNullOrWhiteSpace(_configuration["SurveyKnowledge:StoragePath"])) && Current() is { } active)
            return active.Reference;
        var seed = _configuration["MetaGrow:SurveyObservationsPath"];
        return Path.Combine(_host.ContentRootPath, string.IsNullOrWhiteSpace(seed)
            ? "App_Data/References/SurveyObservations.sqlite" : seed);
    }
}
