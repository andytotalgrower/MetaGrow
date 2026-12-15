using System.Diagnostics;
using MetaGrow.Api.Models;
using System.Text;

namespace MetaGrow.Api.Services.Surveys;

internal interface ISurveyKnowledgeBuilder
{
    Task<SurveyKnowledgeBatch> Build(DateOnly day, CancellationToken token);
}

/// <summary>Run the existing verified graph builder in an isolated child, independent of staff sessions and OpenAI.</summary>
internal sealed class SurveyKnowledgeBuilder(ISurveyKnowledgeSource _source, IConfiguration _configuration) : ISurveyKnowledgeBuilder
{
    public async Task<SurveyKnowledgeBatch> Build(DateOnly day, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var tools = Path.Combine(AppContext.BaseDirectory, "SurveyBuilder");
        var python = _configuration["SurveyKnowledge:PythonPath"];
        if (string.IsNullOrWhiteSpace(python)) python = Path.Combine(tools, "python", "python.exe");
        var entry = Path.Combine(tools, "Next", "server.py");
        if (!Path.IsPathFullyQualified(python) || !File.Exists(python) || !File.Exists(entry))
            throw new FileNotFoundException("Missing survey builder or interpreter.");
        var start = new ProcessStartInfo(python)
        {
            WorkingDirectory = tools, UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardInput = true, StandardInputEncoding = new UTF8Encoding(false),
            RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8, RedirectStandardError = true
        };
        // The child receives no connection string, API key, user site packages or ambient Python configuration.
        start.Environment.Clear();
        foreach (var variable in new[] { "SystemRoot", "WINDIR", "TEMP", "TMP", "TMPDIR" })
            if (Environment.GetEnvironmentVariable(variable) is { } value) start.Environment[variable] = value;
        foreach (var arg in new[] { "-I", "-S", "-B", "-X", "utf8", entry })
            start.ArgumentList.Add(arg);

        using var child = Process.Start(start) ?? throw new InvalidOperationException("Survey builder did not start.");
        // The builder consumes the full input before producing any rows. Drain private diagnostics separately.
        var errors = child.StandardError.BaseStream.CopyToAsync(Stream.Null);
        try
        {
            await _source.CopyCompleted(child.StandardInput, day, token);
            await child.StandardInput.FlushAsync(token);
            child.StandardInput.Close();
            var batch = await SurveyKnowledgeBatch.Read(child.StandardOutput, token);
            await child.WaitForExitAsync(token);
            if (child.ExitCode != 0) throw new InvalidDataException("Survey builder rejected the snapshot.");
            return batch;
        }
        finally
        {
            // Wait for termination before releasing the cross-process lease, even on cancellation or timeout.
            if (!child.HasExited) child.Kill(entireProcessTree: true);
            await child.WaitForExitAsync(CancellationToken.None);
            await errors;
        }
    }
}
