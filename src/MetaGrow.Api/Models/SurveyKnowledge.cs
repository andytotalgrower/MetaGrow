namespace MetaGrow.Api.Models;

// Only this projection is queried when drafting observations. Keys are one-way hashes of visit and site IDs.
internal sealed class SurveyKnowledgeVisit
{
    public int Id { get; set; }
    public string CaseKey { get; set; } = "";
    public string Family { get; set; } = "";
    public string Crop { get; set; } = "";
    public int ApplicationId { get; set; }
    public string SiteKey { get; set; } = "";
    public DateOnly Visited { get; set; }
    public DateOnly Available { get; set; }
    public string ProfileJson { get; set; } = "";
    public string SourceHash { get; set; } = "";
    // Includes derived features, since correcting an earlier visit can change a later comparison.
    public string ContentHash { get; set; } = "";
}

// Keep the full interpretation and screened library separate from the prose-free runtime profile.
internal sealed class SurveyKnowledgeDetail
{
    public int VisitId { get; set; }
    public bool Preferred { get; set; }
    public string InterpretationJson { get; set; } = "";
    public string? LinksJson { get; set; }
    public string? ExamplesJson { get; set; }
}

// A field signal is local to a visit and block. A matching statement topic alone cannot identify a block.
internal sealed class SurveyKnowledgeSignal
{
    public int VisitId { get; set; }
    public int Block { get; set; }
    public string Source { get; set; } = "";
    public string Topic { get; set; } = "";
    public string Qualifier { get; set; } = "";
}

internal sealed class SurveyKnowledgeStatement
{
    public int VisitId { get; set; }
    public int Ordinal { get; set; }
    public string Section { get; set; } = "";
    public string Kind { get; set; } = "";
    public string? Example { get; set; }
}

// Multiple topics can be mentioned in a single statement.
internal sealed class SurveyKnowledgeMention
{
    public int VisitId { get; set; }
    public int Ordinal { get; set; }
    public string Topic { get; set; } = "";
}

// Written in the same transaction as the graph. A failed refresh never marks the Brisbane day complete.
internal sealed class SurveyKnowledgeRefresh
{
    public DateOnly Day { get; set; }
    public DateTime CompletedUtc { get; set; }
    public int BananaVisits { get; set; }
    public int MultiCropVisits { get; set; }
    public int LinkedVisits { get; set; }
    public int Signals { get; set; }
    public int Statements { get; set; }
    public int Mentions { get; set; }
    public int Added { get; set; }
    public int Revised { get; set; }
    public int Removed { get; set; }
}
