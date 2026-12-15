using MetaGrow.Shared.Models;

namespace MetaGrow.Api.Models;

// Current facts use aliases. Optional history is kept separate so only these facts can be cited.
internal sealed record MultiCropAiFact(string Id, string Block, string Kind, string Text);
internal sealed record MultiCropAiContext(string Crop, MultiCropSection[] Sections,
    Dictionary<string, string> Blocks, List<MultiCropAiFact> Facts, List<string> Checks, bool HasPreviousScores = false);

// Receipts bind selected sections to a specific staff member and source without retaining grower copy in logs.
internal sealed record MultiCropAiReceipt(int SurveyId, string Actor, DateTime Version, string SourceHash, int? PreviousId,
    Guid Generation, string Model, string Prompt, Dictionary<MultiCropSection, string> TextHashes,
    MultiCropSection[]? IndividualReview = null);
