namespace MetaGrow.Api.Models;

/// <summary>Only safe usage metadata and generated text cross the provider adapter boundary.</summary>
public sealed record OpenAiTextResult(string Text, string Model, int InputTokens, int OutputTokens);
