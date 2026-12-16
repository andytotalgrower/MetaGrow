using MetaGrow.Api.Data;
using MetaGrow.Shared.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace MetaGrow.Api.Services;

/// <summary>Reuses Identity's per-user key/value storage without requiring a schema migration.</summary>
public sealed class UserPreferenceStore(ApplicationDbContext _database)
{
    private const string _provider = "MetaGrow.Preferences";
    private const string _reportBrand = "ReportBrand";
    private const string _previewFeatures = "PreviewFeatures";

    // Only a saved opt-in enables previews. Reading an existing account never creates a preference.
    public async Task<bool> GetPreviewFeaturesAsync(string userId) =>
        await ReadAsync(userId, _previewFeatures) == bool.TrueString;

    public Task SavePreviewFeaturesAsync(string userId, bool enabled) =>
        WriteAsync(userId, _previewFeatures, enabled.ToString());

    public async Task<string> GetReportBrandAsync(string userId) =>
        ReportBrandPreference.Normalize(await ReadAsync(userId, _reportBrand));

    public Task SaveReportBrandAsync(string userId, string brandKey)
    {
        if (!ReportBrandPreference.IsSupported(brandKey)) throw new ArgumentException("Unsupported report brand.", nameof(brandKey));
        return WriteAsync(userId, _reportBrand, brandKey);
    }

    private Task<string?> ReadAsync(string userId, string name) =>
        _database.UserTokens.AsNoTracking()
            .Where(item => item.UserId == userId && item.LoginProvider == _provider && item.Name == name)
            .Select(item => item.Value).SingleOrDefaultAsync();

    private async Task WriteAsync(string userId, string name, string value)
    {
        var preference = await _database.UserTokens.FindAsync(userId, _provider, name);
        if (preference is null)
        {
            preference = new IdentityUserToken<string> { UserId = userId, LoginProvider = _provider, Name = name };
            _database.UserTokens.Add(preference);
        }
        preference.Value = value;
        await _database.SaveChangesAsync();
    }
}
