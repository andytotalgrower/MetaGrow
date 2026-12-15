# MetaGrow

MetaGrow is Metagen's internal application for farm information, field and laboratory survey workflows, and agronomic reporting. It is a .NET 10 solution with an interactive server-side Blazor UI built with DevExpress Blazor components.

## Shared production setup

The common production procedure and configuration consolidation notes are in the sibling
`Metagen.Shared\tools\README.md`. Its `Initialize-MetagenProductionEnvironment.ps1`
covers all six apps, previews changes and preserves existing environment variables.
Keep this application's configuration formats and deployment steps below when using it.

## Solution structure

```text
MetaGrow/
  src/
    MetaGrow.Api/       Identity, access, approvals and report-share API
    MetaGrow.Web/       Interactive server-side Blazor application
    MetaGrow.Shared/    MetaGrow-specific filters and shared types
  tests/
    MetaGrow.Api.Tests/ API, authorization and persistence tests
    MetaGrow.Web.Tests/ UI workflow and shared-contract tests
  MetaGrow.slnx
```

The solution also references the sibling `ApiModels`, `Metagen.Shared` and `Metagen.AccountSettings.Razor` projects. Keep `Metagen.EfShared` alongside them for the shared library's own dependency. Survey and report data is provided by the separately hosted `TgsApi.Core` service. Production defaults are `https://grow.ourclientportal.com.au` for Web and `https://growapi.ourclientportal.com.au` for the API.

## Capabilities

### Application shell and access

- Metagen-branded, responsive DevExpress navigation with light and dark themes
- Registration-code onboarding, email confirmation, password reset, MFA, recovery codes and trusted devices
- Passkey sign-in and shared My Account management at `/Account/Manage`
- Role-based access for Admin, Agriculture Manager, Agronomist and Accountant users
- Dashboard summaries and approval tasks appropriate to the signed-in role

See [AUTHENTICATION.md](AUTHENTICATION.md) for the authentication architecture and role matrix.

Administration also includes a searchable crop guide library with nightly SharePoint sync and administrator outage notifications. See the [product reference library setup and recovery guide](docs/product-reference-library.md).

### User activity

Admins can open **Administration → User activity** (`/admin/user-activity`) to search by a full user ID, part of a primary or linked email address, area and inclusive Brisbane dates. The newest visits appear first. Addresses reflect the current account, so a linked address finds the whole account's activity. An address alone cannot identify which person used a shared account.

The Web app records an authorised interactive page opening, including a direct survey link or a return visit. It skips prerendering, ordinary redraws, query-only changes, public shares, account pages and denied routes. A visit does not establish that data loaded successfully or that someone edited a record. Logging failures leave the page usable and can result in missing visits.

Deploy the API with the `AddPageAccessLogs` migration before the Web app. The MetaGrow table stores the user ID, UTC timestamp, fixed page key and optional survey ID. Only the admin search resolves addresses. There is no historical backfill or automatic deletion. When adding or renaming a work page, update `AccessPage.All` and keep existing keys readable.

### Surveys and laboratory results

- Responsive multi-crop and banana survey finders with saved filters and mobile card views
- Multi-crop editing for survey details, block groups, recommendations and photos
- Banana survey editing, workflow transitions and reporting
- Sample survey workflow, including CSV-based soil survey generation and CSV laboratory-result import
- Unified current and historical laboratory-result search for soil, leaf, nematode and other result types
- Reviewed deletion workflow for sample surveys

### Reporting

- Multi-crop and banana reporting hubs with workflow-specific views
- Responsive, print-friendly reports with charts, summaries, narratives, recommendations and photos
- Browser print/save-to-PDF and generated report filenames
- PBD workbook downloads for multi-crop surveys
- Named, revocable report links with downloadable QR codes and an anonymous read-only shared-report route
- Combined soil/tissue reports, template and report-definition maintenance, and versioned peer-review/approval workflows

### Farm administration

- Farm/grower search and reporting groups
- Duplicate-property detection and dependency summaries
- Reviewed property merge and deletion workflows with role-based approvals
- Block merge workflows and live survey-change notifications from the TGS SignalR stream

## Architecture and security

`MetaGrow.Web` uses a secure, HTTP-only application cookie. API access and refresh tokens are retained server-side in an encrypted SQL-backed cache; TGS service credentials and database connections are never sent to the browser.

`MetaGrow.Api` owns ASP.NET Core Identity, refresh tokens, email mappings, report-share bearer records, and approval records for property merges, property deletions and sample-survey deletions. It validates JWTs and role requirements before executing protected operations.

The Blazor server calls `TgsApi.Core` directly for survey, farm, laboratory and report data. Anonymous shared-report requests are restricted to the survey identified by a valid, non-revoked share record.

Both applications write rolling Serilog files under `C:\Logs\MetaGrow`. Shared-report responses also disable caching and search indexing.

## Prerequisites

- .NET 10 SDK
- Access to the DevExpress NuGet feed used by the Web project
- SQL Server or SQL Server LocalDB for Identity, approvals and the server token cache
- Sibling checkouts of `ApiModels`, `Metagen.Shared`, `Metagen.EfShared` and `Metagen.AccountSettings.Razor` at their project-reference paths
- A runnable `TgsApi.Core` instance and valid TGS service settings
- Microsoft Graph mail settings for account confirmation and password-reset email

Do not commit plaintext production credentials. The applications support encrypted values under `MySettings`; the API also requires a JWT signing key of at least 64 characters.

MetaGrow.Api uses the Sales Dashboard Graph settings in its server-side `appsettings.json` for mail and SharePoint. Under `MySettings`, the tenant ID, client ID and secret use the Sales Dashboard key-index-5 encryption convention. The sender mailbox is plain text. When rotating the Sales Dashboard secret, update the encrypted value in MetaGrow.Api and republish. TGS client defaults come from the sibling `Metagen.Shared/appsettings.Metagen.json` file copied into build and publish output.

Peer QA requests for banana, multi-crop and soil reports use the same application credential. Exchange Online must authorise the app to send from the shared mailbox `donotreply@metagen.com.au` using the mailbox-scoped `Application Mail.Send` role. Verify the mailbox with `Test-ServicePrincipalAuthorization` before release. The email names the requesting survey agronomist and uses their verified staff email for replies. Deploy MetaGrow.Api and MetaGrow.Web together. API startup applies the `AddQaEmailReceipts` migration to the MetaGrow database so the sender can reopen **QA email** to see the result or retry a rejected request.

## Configuration

Environment variables use `__` for `:`. The API and Web load the shared defaults through `AddMetagenSharedSettings`, then use their application-specific configuration.

| Setting | Application | Purpose |
|---|---|---|
| `MySettings__DbTemplate` | API and Web | Plain database connection template |
| `MySettings__DatabaseName` | API and Web | Plain database name; checked-in settings use `metagrow` |
| `MySettings__Server1`, `MySettings__User1`, `MySettings__Password1` | API and Web | Encrypted SQL host, login and password, decrypted by `SettingsService` |
| `ConnectionStrings__DefaultConnection` | API and Web | Fallback only when the encrypted template/server configuration is absent; does not override populated `MySettings` |
| `TgsApiDbConnectionString` | API only | Reuses TgsApi.Core’s existing encrypted `totalgs` setting for the daily survey refresh at 05:00 Brisbane time. Production enables the job when the API can read this setting. |
| `SurveyKnowledge__Enabled` | API only | Optional override for the daily SQL Server refresh. The graph lives in the existing MetaGrow database. See [setup and verification](tools/MetaGrow.SurveyKnowledge/Next/README.md#server-refresh). |
| `Jwt__SigningKey` | API | Private signing key of at least 64 characters |
| `Jwt__Issuer`, `Jwt__Audience` | API | Defaults `MetaGrow.Api` and `MetaGrow.Web`; access/refresh lifetimes default to 15 minutes/7 days |
| `Api__BaseUrl` | Web | MetaGrow API address, including the correct local or hosted origin |
| `WebBaseUrl` | API | Web origin for confirmation/recovery links and passkey validation |
| `TgsApi__DevelopmentBaseUrl` | API and Web | Development TGS URL, currently `https://localhost:7095/` |
| `MySettings__TgsApiUrl`, `MySettings__TgsApiGuid`, `MySettings__TgsApiEmail` | API and Web | Optional encrypted overrides for the shared TGS defaults |
| `MySettings__GraphTenantId`, `MySettings__GraphClientId`, `MySettings__GraphClientSecret`, `MySettings__GraphSenderMailbox` | API | Optional overrides for the published Sales Dashboard Graph settings. The first three values are encrypted. The mailbox defaults to `donotreply@metagen.com.au`. |
| `Mfa__Required`, `Mfa__Issuer` | API | Authenticator policy and issuer; MFA defaults to required |
| `Cors__WebOrigin` | API | Optional allowed browser origin; ordinary Web/API calls run server-to-server |
| `RateLimiting__AuthPermitPerMinute` | API | Per-client authentication request limit, default 10 |

Use the same database settings in API and Web: the Web cache and API Identity data share this application database. A machine-level `ConnectionStrings__DefaultConnection` alone will not redirect a host whose encrypted `MySettings` are already populated. Restart Visual Studio or the hosting process after changing environment variables.

### Staff report reminders

MetaGrow.Api runs the digest daily at approximately 6:30 am and 3:30 pm Brisbane time. It uses the configured Graph mailbox and links to the signed-in reports under `WebBaseUrl`. Keep the API running across both slots. On IIS, enable application preload and configure the application pool to stay running through idle periods.

After deploying the Web and API and applying the `ReportDeliveryReminders` MetaGrow migration, enable a preview with `ReportReminders__Enabled=true` and `ReportReminders__PreviewRecipient` set to the test mailbox. Only that mailbox receives the preview. Clear the preview address to begin live delivery to confirmed primary addresses of Admins, Agriculture Managers and Agronomists. Email is disabled by default.

The first enabled live poll establishes the soil cutoff at exactly seven days before launch. Preview has a separate cutoff. Each digest includes soil revisions that entered their current QA or delivery stage on or after that cutoff, and all outstanding banana and multi-crop surveys in those stages. The subject and body show only stages with outstanding work. When both queues are empty, the scheduled email says “There is nothing awaiting action.” Failed recipients retry within the current slot. After downtime the API sends the latest eligible slot.

**Mark sent to client** records delivery performed by staff. On a soil report it records the approved revision and updates Chemistry on the linked Sample survey. Changes from the survey finder or editor also update the approved revision. The report shows a pending status if Chemistry is unavailable or still requires lab work or QA. The API retries pending updates even with reminder email disabled.

## Accounts and passkeys

Registration requires an active MetaGrow TGS code with recognised role names and a configured Graph sender. The API rejects signup when Graph mail is unconfigured; queued mail delivery is handled separately. Confirm the address, sign in and complete the configured MFA flow. No application user or default password is seeded.

My Account uses `Metagen.AccountSettings.Razor`. Users can manage authenticator/recovery settings and add, rename or delete up to ten passkeys. The login page supports an email hint or discoverable credentials. Passkeys require device user verification and are bound to the configured `WebBaseUrl`; localhost and hosted credentials are separate. The API keeps single-use ceremony state for five minutes in process, so a ceremony must finish on the same API instance.

## Run locally

From the MetaGrow repository, start the TGS API first, then the MetaGrow API and Web app in separate terminals:

```powershell
dotnet build MetaGrow.slnx
dotnet run --project ..\TgsApi.Core\TgsApi.Core.csproj --launch-profile https
dotnet run --project src\MetaGrow.Api\MetaGrow.Api.csproj --launch-profile https
dotnet run --project src\MetaGrow.Web\MetaGrow.Web.csproj
```

Development endpoints:

| Service | URL |
| --- | --- |
| MetaGrow Web | `https://localhost:7207` |
| MetaGrow API | `https://localhost:7222` |
| TGS API | `https://localhost:7095` |
| MetaGrow API OpenAPI UI | `https://localhost:7222/swagger` |

The development settings point the Web app to the local MetaGrow and TGS APIs. Outside Development, the applications use their configured API URLs and encrypted TGS settings.

The API applies its EF Core migrations and ensures the four application roles exist when it starts, including outside Development. The Web app creates `dbo.TokenCache` when required. Starting either host can therefore write to the selected application database; it is not a read-only connection test.

### Database migrations

`MetaGrow.Api` is the sole owner of its Identity, approval and report-sharing database schema. Changes to that schema must be represented by a checked-in EF Core migration and are applied by the API at startup:

```powershell
cd src\MetaGrow.Api
dotnet ef migrations add DescriptiveMigrationName
dotnet ef migrations has-pending-model-changes
```

Do not create a second release script for the same MetaGrow-owned schema change. Changes to the separate TotalGS operational database—tables, stored procedures, outbox objects and survey data—belong in the `Database-totalgs` repository and must include both the individual object definition and a repeatable release script. MetaGrow EF migrations must never contain TotalGS objects. Database writes need the explicit approval required by the development instructions; never execute changes against `totalgs` from this work.

## Deployment and persistent state

Deploy API and Web to their separate hosts, with `Api:BaseUrl` pointing to the API root and `WebBaseUrl` to the Web origin. Keep each host's `App_Data/keys` directory across deployments; API and Web have distinct Data Protection application names. The SQL token cache is also required for sessions to survive Web restarts.

Provision write access to `C:\Logs\MetaGrow`, the key directories and the application database objects used at startup. Deploy compatible TgsApi.Core/ApiModels changes and separately reviewed operational SQL before enabling features that depend on them. The TGS real-time listener reconnects and requests a catch-up notification; the Web host needs server-to-server access to that hub as well as the normal TGS API endpoints.

## Further documentation

- [Authentication architecture and role matrix](AUTHENTICATION.md)
- [Soil and tissue reports and revision workflow](docs/soil-reports.md)
- [Historical soil examples in MetaGrow SQL Server](docs/historical-soil-recommendations.md)
- [Soil/tissue report definitions](docs/soil-report-definitions.md)
- [Soil test template manager](docs/soil-test-template-manager.md)
- [Block merge design](docs/block-merge-plan.md)

Hosting, migrations and configuration are defined in [API Program.cs](src/MetaGrow.Api/Program.cs), [Web Program.cs](src/MetaGrow.Web/Program.cs) and [DbSeeder.cs](src/MetaGrow.Api/Data/DbSeeder.cs). Design notes may describe additional planned work; use the implementation when checking what is available.

## Tests

Run the complete suite from the repository root:

```powershell
dotnet test MetaGrow.slnx
```

The API tests cover role contracts, persistence, report shares and approval endpoints. The Web tests cover authentication contracts, responsive layouts, filters, reporting, property workflows, sample workflows and laboratory-result presentation.
