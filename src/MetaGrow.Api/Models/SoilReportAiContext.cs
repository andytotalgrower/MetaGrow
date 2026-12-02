namespace MetaGrow.Api.Models;

/// <summary>The provider receives aliases and report facts, never the original source snapshot or staff identities.</summary>
public sealed record SoilReportAiFact(string Id, string Block, string Text);

public sealed class SoilReportAiContext
{
    public string Hash { get; init; } = "";
    public List<SoilReportAiFact> Facts { get; init; } = [];
    public Dictionary<string, string> BlockNames { get; init; } = [];
}
