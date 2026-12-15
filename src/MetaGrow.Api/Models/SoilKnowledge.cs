namespace MetaGrow.Api.Models;

/// <summary>The single verified import retains both file digests and the storage-independent case digest.</summary>
internal sealed record SoilKnowledgeSource
{
    public int Id { get; init; } = 1;
    public required string SourceHash { get; init; }
    public required string CaseProductsHash { get; init; }
    public required int CaseCount { get; init; }
    public required int SchemaVersion { get; init; }
    public required string ExportRulesVersion { get; init; }
    public required DateTimeOffset ExportedUtc { get; init; }
    public required string OriginalSourceHash { get; init; }
    public required long OriginalSourceBytes { get; init; }
}

/// <summary>Only the original opaque identity, laboratory link and corrected crop are needed for matching.</summary>
internal sealed class SoilKnowledgeCase
{
    public int SourceId { get; init; } = 1;
    public required string CaseId { get; init; }
    public required int LabSoilId { get; init; }
    public required string Crop { get; init; }
}

/// <summary>Prior product use is a precedent only. Rates and report narrative are excluded.</summary>
internal sealed class SoilKnowledgeProduct
{
    public required string CaseId { get; init; }
    public required string Product { get; init; }
}
