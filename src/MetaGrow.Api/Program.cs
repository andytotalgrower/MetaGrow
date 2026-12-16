using System.Text;
using System.Threading.RateLimiting;
using MetaGrow.Api.Auth;
using MetaGrow.Api.Data;
using MetaGrow.Api.Services;
using MetaGrow.Api.Services.ReportReminders;
using MetaGrow.Api.Services.ProductReferences;
using MetaGrow.Api.Services.Surveys;
using MetaGrow.Api.Models;
using Metagen.Shared.Services;
using Metagen.Shared.Configuration;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Serilog;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddMetagenSharedSettings();

var libraryOptions = builder.Configuration.GetSection("ProductLibrary").Get<ProductLibraryOptions>() ?? new();
if (libraryOptions.BrisbaneHour is < 0 or > 23)
    throw new InvalidOperationException("ProductLibrary:BrisbaneHour must be between 0 and 23.");
var libraryStore = new ProductLibraryStore(Path.GetFullPath(string.IsNullOrWhiteSpace(libraryOptions.StoragePath)
    ? "App_Data/ProductLibrary" : libraryOptions.StoragePath, builder.Environment.ContentRootPath));
// Offline bootstrap runs before database initialisation, hosted jobs and mail registration.
if (args.Contains("--seed-product-library"))
{
    if (string.IsNullOrWhiteSpace(libraryOptions.LocalSourcePath))
        throw new InvalidOperationException("A local crop guide source is required for the initial seed.");
    using var lease = libraryStore.Lock();
    var seed = libraryStore.State();
    if (seed.Edition != null) throw new InvalidOperationException("A library already exists. Use the normal sync.");
    var origin = Path.GetFullPath(libraryOptions.LocalSourcePath);
    var rules = ProductLibrarySync.Directions(Path.Combine(builder.Environment.ContentRootPath, "ProductReferences", "agronomist-directions.json"));
    await ProductLibrarySync.Publish(libraryStore, seed, new LocalGuideSource(origin), origin, [], rules, DateTimeOffset.UtcNow, CancellationToken.None);
    libraryStore.Save(seed);
    Console.WriteLine($"Seeded {libraryStore.Edition(seed.Edition)!.Guides.Count} guides into {libraryStore.Root}.");
    return;
}

builder.Host.UseSerilog((context, configuration) => configuration
    .ReadFrom.Configuration(context.Configuration)
    .Enrich.FromLogContext()
    .WriteTo.File(@"C:\Logs\MetaGrow\metagrow-api-.log", rollingInterval: RollingInterval.Day,
        retainedFileCountLimit: 31, shared: true));

var bootstrapSettings = new SettingsService(builder.Configuration, new EncryptionService());
var connectionString = MetaGrowDatabase.ConnectionString(bootstrapSettings)
    ?? builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("No MetaGrow database connection is configured.");

builder.Services.AddDbContext<ApplicationDbContext>(options => options.UseSqlServer(connectionString));
builder.Services.AddIdentityCore<ApplicationUser>(options =>
{
    options.SignIn.RequireConfirmedAccount = true;
    options.Password.RequiredLength = 8;
    options.Lockout.MaxFailedAccessAttempts = 5;
    options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
    options.User.RequireUniqueEmail = true;
    options.Stores.SchemaVersion = IdentitySchemaVersions.Version3;
    options.Stores.MaxLengthForKeys = 450;
})
    .AddRoles<IdentityRole>()
    .AddEntityFrameworkStores<ApplicationDbContext>()
    .AddSignInManager()
    .AddDefaultTokenProviders();

var passkeyWebUri = new Uri(builder.Configuration["WebBaseUrl"]
    ?? throw new InvalidOperationException("WebBaseUrl must be configured for passkeys."));
var passkeyOrigin = passkeyWebUri.GetLeftPart(UriPartial.Authority);
builder.Services.Configure<IdentityPasskeyOptions>(options =>
{
    options.ServerDomain = passkeyWebUri.Host;
    options.UserVerificationRequirement = "required";
    options.ResidentKeyRequirement = "preferred";
    options.ValidateOrigin = context => ValueTask.FromResult(
        string.Equals(context.Origin, passkeyOrigin, StringComparison.OrdinalIgnoreCase));
});

builder.Services.Configure<JwtOptions>(builder.Configuration.GetSection(JwtOptions.SectionName));
var jwt = builder.Configuration.GetSection(JwtOptions.SectionName).Get<JwtOptions>() ?? new JwtOptions();
if (string.IsNullOrWhiteSpace(jwt.SigningKey) || jwt.SigningKey.Length < 64)
    throw new InvalidOperationException("Jwt:SigningKey must contain at least 64 characters.");

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
{
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidIssuer = jwt.Issuer,
        ValidateAudience = true,
        ValidAudience = jwt.Audience,
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.SigningKey)),
        ClockSkew = TimeSpan.FromSeconds(30)
    };
});
builder.Services.AddAuthorization();
builder.Services.AddScoped<ITokenService, TokenService>();
builder.Services.AddScoped<PasskeyService>();
builder.Services.AddScoped<IReportShareTokenService, ReportShareTokenService>();
// Report branding and preview opt-in use separate keys in the same account store.
builder.Services.AddScoped<UserPreferenceStore>();
builder.Services.AddScoped<SoilReportSectionPreferenceStore>();
builder.Services.AddScoped<MetaGrow.Api.Services.SoilReports.SoilReportDefinitionStore>();
builder.Services.AddScoped<MetaGrow.Api.Services.SoilReports.SoilReportService>();
// Keep the credential and reusable SDK client on the API server; report suggestions use existing revision storage.
builder.Services.AddSingleton<OpenAiResponseService>();
// Share the existing provider client. Each editor checks eligibility and validates its own evidence.
builder.Services.AddSingleton<IOpenAiResponseService>(services => services.GetRequiredService<OpenAiResponseService>());
builder.Services.AddScoped<MetaGrow.Api.Services.MultiCrop.MultiCropAiService>();
// Both survey editors resolve the verified snapshot without waiting for the scheduled rebuild.
// History uses the request-scoped, read-only projection of the MetaGrow graph.
builder.Services.AddScoped<SurveyObservationHistory>();
builder.Services.AddScoped<BananaAiService>();
builder.Services.AddSingleton<MetaGrow.Api.Services.SoilReports.SoilReportAiReceipts>();
builder.Services.AddScoped<MetaGrow.Api.Services.SoilReports.SoilReportAiActions>();
builder.Services.AddScoped<MetaGrow.Api.Services.SoilReports.SoilReportAiRateGrouping>();
builder.Services.AddScoped<MetaGrow.Api.Services.SoilReports.SoilBiologicalSuggestions>();
builder.Services.AddHttpClient<MetaGrow.Api.Services.SoilReports.BiologicalProductClimate>(client => client.Timeout = TimeSpan.FromSeconds(6))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
// Both history stores use the request's MetaGrow context. Only the verified projections are cached.
builder.Services.AddScoped<MetaGrow.Api.Services.SoilReports.ISoilReportHistoricalCaseStore, MetaGrow.Api.Services.SoilReports.SoilReportHistoricalCaseStore>();
// Approval eligibility is queried afresh; only immutable revision projections use the shared memory cache.
builder.Services.AddMemoryCache();
builder.Services.AddScoped<MetaGrow.Api.Services.SoilReports.ISoilReportApprovedHistoricalCaseStore, MetaGrow.Api.Services.SoilReports.SoilReportApprovedHistoricalCaseStore>();
builder.Services.AddScoped<MetaGrow.Api.Services.SoilReports.SoilReportHistoricalRecommendations>();

var dataProtectionKeysPath = Path.Combine(builder.Environment.ContentRootPath, "App_Data", "keys");
Directory.CreateDirectory(dataProtectionKeysPath);
builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(dataProtectionKeysPath))
    .SetApplicationName("MetaGrow.Api");

// SharePoint and outgoing mail use the same encrypted MySettings identity as Sales Dashboard.
var graphMail = new GraphMailOptions
{
    DirectoryTenantId = GraphSetting("GraphTenantId"),
    ApplicationClientId = GraphSetting("GraphClientId"),
    SecretValue = GraphSetting("GraphClientSecret"),
    EmailAddress = bootstrapSettings.GetSetting("GraphSenderMailbox")
};
string GraphSetting(string name) => string.IsNullOrWhiteSpace(bootstrapSettings.GetSetting(name))
    ? "" : bootstrapSettings.GetEncryptedSetting(name);
builder.Services.AddSingleton(graphMail);
builder.Services.AddSingleton<Azure.Core.TokenCredential>(_ => GraphGuideSource.Credential(graphMail));
// QA uses the shared Graph identity and mailbox. Replies go to the survey owner.
builder.Services.AddScoped<MetaGrow.Api.Services.QaEmail.QaEmailService>();
builder.Services.AddHttpClient<MetaGrow.Api.Services.QaEmail.QaMailbox>()
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddSingleton<IGraphMailService>(_ => new GraphMailService(new HttpClient(), graphMail));
builder.Services.AddSingleton<MailQueue>();
builder.Services.AddHostedService<MailDispatcher>();
// Delivery retries and the twice-daily Brisbane digest use durable MetaGrow records.
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<ReportReminderDigest>();
builder.Services.AddScoped<ReportReminderService>();
builder.Services.AddHostedService<ReportReminderWorker>();
builder.Services.AddSingleton(libraryOptions);
builder.Services.AddSingleton(libraryStore);
builder.Services.AddScoped<ILibraryInputs, LibraryInputs>();
builder.Services.AddScoped<ProductLibraryService>();
builder.Services.AddHostedService<ProductLibraryWorker>();
// No staff session, survey editor or AI provider is used by this daily refresh.
builder.Services.AddSingleton<ISurveyKnowledgeStore>(new SurveyKnowledgeStore(connectionString));
builder.Services.AddSingleton<ISurveyKnowledgeSource, SurveyKnowledgeSource>();
builder.Services.AddSingleton<ISurveyKnowledgeBuilder, SurveyKnowledgeBuilder>();
builder.Services.AddHostedService<SurveyKnowledgeWorker>();
// A Graph download redirect carries a short-lived URL. Follow it explicitly without bearer credentials or URL logging.
builder.Services.AddHttpClient("CropGuideGraph").RemoveAllLoggers()
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });

builder.Services.AddScoped<EncryptionService>();
builder.Services.AddScoped<ISettingsService, SettingsService>();
builder.Services.AddHttpClient();
builder.Services.AddHttpClient<ITgsApiService, TgsApiService>(client =>
{
    client.Timeout = TimeSpan.FromMinutes(10);
    var developmentBaseUrl = builder.Configuration["TgsApi:DevelopmentBaseUrl"];
    if (builder.Environment.IsDevelopment() && !string.IsNullOrWhiteSpace(developmentBaseUrl))
        client.BaseAddress = new Uri(developmentBaseUrl);
});
builder.Services.AddHttpContextAccessor();
// A missing image service must not hold up the main report calculation.
builder.Services.AddHttpClient<MetaGrow.Api.Services.SoilReports.SoilReportPhotos>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(8);
    var developmentBaseUrl = builder.Configuration["TgsApi:DevelopmentBaseUrl"];
    if (builder.Environment.IsDevelopment() && !string.IsNullOrWhiteSpace(developmentBaseUrl))
        client.BaseAddress = new Uri(developmentBaseUrl);
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddHttpClient<MetaGrow.Api.Services.SoilReports.ISoilReportHistoricalChemistrySource,
    MetaGrow.Api.Services.SoilReports.TgsSoilReportHistoricalChemistrySource>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(20);
    var developmentBaseUrl = builder.Configuration["TgsApi:DevelopmentBaseUrl"];
    if (builder.Environment.IsDevelopment() && !string.IsNullOrWhiteSpace(developmentBaseUrl))
        client.BaseAddress = new Uri(developmentBaseUrl);
}) // A redirect must never forward the delegated staff header to a different host.
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    // Bound paid calls independently from sign-in and report sharing. No request bodies are used as partition keys.
    options.AddPolicy("soil-report-ai", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { Window = TimeSpan.FromMinutes(1), PermitLimit = 3, QueueLimit = 0 }));
    var permits = builder.Configuration.GetValue("RateLimiting:AuthPermitPerMinute", 10);
    options.AddPolicy("auth", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            Window = TimeSpan.FromMinutes(1), PermitLimit = permits, QueueLimit = 0
        }));
    options.AddPolicy("report-share", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            Window = TimeSpan.FromMinutes(1), PermitLimit = 30, QueueLimit = 0
        }));
});

var webOrigin = builder.Configuration["Cors:WebOrigin"];
if (!string.IsNullOrWhiteSpace(webOrigin))
    builder.Services.AddCors(options => options.AddDefaultPolicy(policy =>
        policy.WithOrigins(webOrigin).AllowAnyHeader().AllowAnyMethod()));

builder.Services.AddControllers();
builder.Services.AddOpenApi();

var app = builder.Build();
await DbSeeder.InitialiseAsync(app.Services);

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseSwaggerUI(options => options.SwaggerEndpoint("/openapi/v1.json", "MetaGrow API"));
}
else app.UseHsts();

app.UseForwardedHeaders(new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor });
app.UseHttpsRedirection();
app.UseRateLimiter();
if (!string.IsNullOrWhiteSpace(webOrigin)) app.UseCors();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.Run();

public partial class Program { }
