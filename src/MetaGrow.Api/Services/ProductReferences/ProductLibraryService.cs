using System.Net;
using ApiModels.MetaGrow;
using MetaGrow.Api.Data;
using MetaGrow.Api.Models;
using MetaGrow.Shared.Models;
using Metagen.Shared.Services;
using Microsoft.EntityFrameworkCore;

namespace MetaGrow.Api.Services.ProductReferences;

/// <summary>Host-bound inputs are separate from publication so outages can be exercised without live mail or a database.</summary>
internal interface ILibraryInputs
{
    Task<(IProductGuideSource Source, string Origin)> Connect(LibraryState state, CancellationToken token);
    Task<List<ReferenceProduct>> Catalogue(CancellationToken token);
    Task Notify(LibraryNotice notice, CancellationToken token);
}

internal sealed class LibraryInputs(ProductLibraryOptions _options, IHttpClientFactory _clients, IServiceProvider _services,
    ApplicationDbContext _db, IGraphMailService _mail, IConfiguration _config) : ILibraryInputs
{
    public async Task<(IProductGuideSource Source, string Origin)> Connect(LibraryState state, CancellationToken token)
    {
        if (state.Connection is null && _options.LocalSourcePath.Length > 0)
            return (new LocalGuideSource(_options.LocalSourcePath), Path.GetFullPath(_options.LocalSourcePath));
        var http = _clients.CreateClient("CropGuideGraph");
        var credential = GraphGuideSource.Credential(_options);
        state.Connection ??= _options.DriveId.Length > 0 && _options.FolderId.Length > 0
            ? new(_options.DriveId, _options.FolderId)
            : await GraphGuideSource.Resolve(http, credential, _options.SharePointFolderUrl, token);
        return (new GraphGuideSource(http, credential, state.Connection), state.Connection.DriveId + "/" + state.Connection.FolderId);
    }

    public async Task<List<ReferenceProduct>> Catalogue(CancellationToken token)
    {
        // Resolve inside the recorded attempt so broken TgsApi settings also trigger an incident.
        var rows = await _services.GetRequiredService<ITgsApiService>().GetUnleashedProducts();
        token.ThrowIfCancellationRequested();
        var products = rows?.Where(p => !string.IsNullOrWhiteSpace(p.Id) && !string.IsNullOrWhiteSpace(p.Name))
            .Select(p => new ReferenceProduct(p.Id!, p.Code ?? "", p.Name!)).DistinctBy(p => p.Id).ToList();
        if (products is not { Count: > 0 }) throw new InvalidDataException("The TgsApi product catalogue was unavailable or empty.");
        return products;
    }

    public async Task Notify(LibraryNotice notice, CancellationToken token)
    {
        if (!_mail.IsConfigured) throw new InvalidOperationException("Admin email is not configured.");
        var admins = await _db.Users.AsNoTracking().Where(u => u.EmailConfirmed && u.Email != null && u.Email != "" &&
            _db.UserRoles.Any(ur => ur.UserId == u.Id && _db.Roles.Any(r => r.Id == ur.RoleId && r.Name == MetaGrowRoles.Admin)))
            .Select(u => u.Email!).Distinct().ToListAsync(token);
        if (admins.Count == 0) throw new InvalidOperationException("No confirmed MetaGrow administrator email addresses are available.");
        var url = new Uri(new Uri(_config["WebBaseUrl"]!), "admin/product-library");
        var subject = notice.Recovered ? "MetaGrow crop guide sync recovered" : "MetaGrow crop guide sync failed";
        var body = $"<p>{WebUtility.HtmlEncode(notice.Message)}</p><p>Last successful sync (UTC): {notice.LastGood?.ToString("u") ?? "none yet"}.</p>" +
            $"<p><a href=\"{WebUtility.HtmlEncode(url.AbsoluteUri)}\">Open the product reference library to check the source or reconnect it</a>.</p>";
        await _mail.SendMailAsync(admins, subject, body, cancellationToken: token);
    }
}

internal sealed class ProductLibraryService(ProductLibraryStore _store, ILibraryInputs _inputs, ProductLibraryOptions _options,
    IWebHostEnvironment _host, TimeProvider _clock, ILogger<ProductLibraryService> _logger)
{
    private static readonly TimeZoneInfo _brisbane = TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane");
    internal static DateTimeOffset NextNight(DateTimeOffset now, int hour)
    {
        var today = TimeZoneInfo.ConvertTime(now, _brisbane).Date.AddHours(hour);
        var next = new DateTimeOffset(today, _brisbane.GetUtcOffset(today));
        return next <= now ? next.AddDays(1).ToUniversalTime() : next.ToUniversalTime();
    }

    internal async Task Tick(CancellationToken token)
    {
        FileStream lease;
        try { lease = _store.Lock(); }
        catch (IOException e) when ((e.HResult & 0xffff) is 11 or 32 or 33) { return; }
        using var held = lease;
        var state = _store.State();
        var now = _clock.GetUtcNow();
        if (state.NextAttempt <= now)
        {
            state.LastAttempt = now;
            try
            {
                var (source, origin) = await _inputs.Connect(state, token);
                var products = await _inputs.Catalogue(token);
                var rules = ProductLibrarySync.Directions(Path.Combine(_host.ContentRootPath, "ProductReferences", "agronomist-directions.json"));
                await ProductLibrarySync.Publish(_store, state, source, origin, products, rules, now, token);
                if (state.Failures > 0) state.Notices.Add(new(true, now, now, "The crop guides and product catalogue have synchronised successfully."));
                state.Failures = 0; state.Problem = null;
                state.NextAttempt = NextNight(_clock.GetUtcNow(), _options.BrisbaneHour);
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                // Avoid placing provider response bodies, authenticated URLs or credentials in email/status.
                state.Problem = ex switch {
                    DirectoryNotFoundException => "The synced crop guide folder could not be found.",
                    UnauthorizedAccessException => "The crop guide source or library storage denied access.",
                    HttpRequestException http => $"The source request failed ({http.StatusCode?.ToString() ?? "connection error"}).",
                    Azure.Identity.AuthenticationFailedException => "The SharePoint application could not sign in. Check its identity and site access.",
                    InvalidDataException data => data.Message,
                    _ => $"The guide sync did not complete ({ex.GetType().Name})."
                };
                state.Failures++;
                state.NextAttempt = now.AddMinutes(state.Failures == 1 ? 2 : 30);
                if (state.Failures == 1) state.Notices.Add(new(false, now, state.LastGood, state.Problem));
                _logger.LogWarning("Product library scan failed. {Reason}", state.Problem);
            }
            _store.Save(state);
        }
        // Preserve incident ordering and retry undelivered mail even when the nightly scan is not due.
        while (state.Notices.Count > 0)
        {
            await _inputs.Notify(state.Notices[0], token);
            state.Notices.RemoveAt(0);
            _store.Save(state);
        }
    }
}

internal sealed class ProductLibraryWorker(IServiceScopeFactory _scopes, ILogger<ProductLibraryWorker> _logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try
            {
                await using var scope = _scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<ProductLibraryService>().Tick(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                // Only log the exception type; mail providers may include private responses in their messages.
                _logger.LogError("Product library background work will retry ({Error}).", ex.GetType().Name);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
