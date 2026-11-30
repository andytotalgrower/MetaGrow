using System.Globalization;
using System.Text.Json;
using MetaGrow.Api.Data;
using MetaGrow.Shared.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace MetaGrow.Api.Services;

/// <summary>Personal overrides use Identity tokens; shared defaults use MetaGrow's template settings table.</summary>
public sealed class SoilReportSectionPreferenceStore(ApplicationDbContext _database)
{
    private const string _provider = "MetaGrow.SoilReportSections";

    public async Task<SoilReportSectionPreference> GetAsync(string userId, int templateId)
    {
        var name = templateId.ToString(CultureInfo.InvariantCulture);
        var value = await _database.UserTokens.AsNoTracking()
            .Where(item => item.UserId == userId && item.LoginProvider == _provider && item.Name == name)
            .Select(item => item.Value).SingleOrDefaultAsync();
        // A missing personal entry follows current manager defaults rather than copying them once.
        return value is null ? (await GetDefaultsAsync(templateId)).Preference : JsonSerializer.Deserialize<SoilReportSectionPreference>(value)!;
    }

    public async Task<SoilReportSectionDefaults> GetDefaultsAsync(int templateId)
    {
        var defaults = await _database.SoilReportSectionDefaults.AsNoTracking().SingleOrDefaultAsync(item => item.TemplateId == templateId);
        return defaults is null ? new() : new() { Version = defaults.Version,
            Preference = JsonSerializer.Deserialize<SoilReportSectionPreference>(defaults.PreferenceJson)! };
    }

    public async Task SaveDefaultsAsync(string userId, int templateId, SoilReportSectionDefaults change)
    {
        var defaults = await _database.SoilReportSectionDefaults.SingleOrDefaultAsync(item => item.TemplateId == templateId);
        if ((defaults?.Version ?? 0) != change.Version) throw new DbUpdateConcurrencyException("Template defaults changed. Reload before saving.");
        if (defaults is null)
        {
            defaults = new() { TemplateId = templateId };
            _database.SoilReportSectionDefaults.Add(defaults);
        }
        defaults.PreferenceJson = JsonSerializer.Serialize(change.Preference);
        defaults.Version++;
        defaults.UpdatedByUserId = userId;
        defaults.UpdatedUtc = DateTime.UtcNow;
        await _database.SaveChangesAsync();
    }

    public async Task ResetAsync(string userId, int templateId)
    {
        var token = await _database.UserTokens.FindAsync(userId, _provider, templateId.ToString(CultureInfo.InvariantCulture));
        if (token is null) return;
        _database.UserTokens.Remove(token);
        await _database.SaveChangesAsync();
    }

    public async Task SaveAsync(string userId, int templateId, SoilReportSectionPreference preference)
    {
        if (templateId <= 0 || !preference.IsValid) throw new ArgumentException("Choose a template and at least one report section.");
        var name = templateId.ToString(CultureInfo.InvariantCulture);
        var token = await _database.UserTokens.FindAsync(userId, _provider, name);
        if (token is null)
        {
            token = new IdentityUserToken<string> { UserId = userId, LoginProvider = _provider, Name = name };
            _database.UserTokens.Add(token);
        }
        token.Value = JsonSerializer.Serialize(preference);
        await _database.SaveChangesAsync();
    }
}
