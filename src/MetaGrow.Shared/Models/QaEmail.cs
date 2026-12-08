namespace MetaGrow.Shared.Models;

// Only the registered recipient ID and the expected workflow version can be supplied by the browser.
public sealed record QaEmailRecipient(string Id, string Label);
public sealed record QaEmailOptions(List<QaEmailRecipient> Recipients, string? RecipientId, string? Outcome, string? Message);
public sealed record QaEmailRequest(string RecipientId, long Version);
