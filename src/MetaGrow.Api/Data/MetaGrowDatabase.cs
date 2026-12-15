using Metagen.Shared.Services;

namespace MetaGrow.Api.Data;

// Keep the private knowledge importers and application host on the same MetaGrow database settings.
internal static class MetaGrowDatabase
{
    internal static string? ConnectionString(ISettingsService settings)
    {
        var template = settings.GetSetting("DbTemplate");
        var server = settings.GetSetting("Server1");
        if (string.IsNullOrWhiteSpace(template) || string.IsNullOrWhiteSpace(server)) return null;

        return template
            .Replace("[SERVER]", settings.GetEncryptedSetting("Server1"))
            .Replace("[DATABASE]", settings.GetSetting("DatabaseName"))
            .Replace("[USER]", settings.GetEncryptedSetting("User1"))
            .Replace("[PASSWORD]", settings.GetEncryptedSetting("Password1"));
    }
}
