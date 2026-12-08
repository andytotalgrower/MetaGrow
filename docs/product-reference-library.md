# Crop guide reference library

Open **Administration → References → Product reference library** in MetaGrow. Agronomists, agriculture managers and admins can search by crop, filename, product or page text. Open a result to read the original PDF at the cited page. Admins can maintain directions, request a sync, reconnect a SharePoint folder and review a large removal.

## Maintain agronomist directions

Under **Agronomist directions**, use **Add direction** or the pencil beside a timing. Enter the product, crop, timing, instruction and source, then select **Save direction**. Product, crop and timing together identify a direction. Each change immediately publishes a new edition with the same PDFs and catalogue. Earlier editions retain their wording.

Edits are saved in the persistent library and work while the guide source is offline. The nightly sync carries admin wording forward, including changes to a product, crop or timing, and continues to import updates to untouched packaged directions. If someone publishes another edition while the editor is open, refresh and review the current wording before saving again.

## What gets published

MetaGrow.Api scans PDFs under **Sales → Shared Documents → Marketing Toolkit → 01 Resources By Crop**, including subfolders. A complete edition contains the original PDFs, searchable text by page, the names and codes from the TgsApi Metagen product catalogue, and agronomist directions. The initial packaged directions come from `src/MetaGrow.Api/ProductReferences/agronomist-directions.json`. Catalogue membership identifies a product. Crop, timing and application guidance come from the cited documents and directions. Image-only guides are searchable by filename and folder and open as PDFs. There is no OCR.

On a successful scan, new PDF bytes are stored by SHA-256. Identical PDFs share storage. Edits to guides, the catalogue or the agronomist directions produce a new edition. Previous editions remain readable by edition ID and PDF hash. Soil report reviewers can request Evergrow and Setbest suggestions from the current edition.

## Review biological products on a soil report

On an editable soil report, use **Biological Products → Add product** to search the current reference library by product name. A single published agronomist direction fills in the timing and grower instructions. When there are several directions, choose the crop and timing that apply. Select the blocks and edit the wording before saving. Products without a published direction start with blank instructions. If the library is empty or unavailable, staff can enter the product manually. The tick saves the completed entry immediately in a new revision. The bin discards the unsaved entry. Shared and printed reports show the section only when it contains accepted products.

The section automatically checks for suggestions when the report has no accepted products. Automatic checks respect saved dismissals. **Refresh suggestions** rechecks previously dismissed products using current evidence and skips accepted product timings on their saved blocks. The planning period runs from today in Brisbane through the same date six months later, or the last day of that month if shorter. Each card shows the eligible dates, with separate windows presented as alternatives. Crop identity and ancestry come from the report and its captured survey catalogue. Staff review notes and pending suggestions stay off shared and printed reports.

Evergrow requires a cane-specific direction and a matching regional calendar window for the individual operation. Planting, side-dressing and ratoon fertiliser are checked separately. Growing, harvest and crush dates alone cannot establish any of those operations. When no Evergrow timing qualifies, the review explains which windows were missing or outside the planning period. Setbest requires a potato or tree crop and a flowering or setting direction. If that phase has a regional window, the card is limited to its overlap with the planning period. If its window is unknown, the agronomist must verify the stage in the field before accepting.

On the staff report, admins, agriculture managers and agronomists can expand **Evidence** to see the frozen direction, relevant PDF pages, regional calendar and rainfall for the seven complete days preceding today. Shared links and print copies omit this evidence for every viewer. MetaGrow looks up the report property and block in the TgsApi SILO map. Rainfall comes from the mapped 0.05-degree cell. A configured point up to 100 km from that cell can supply the regional calendar. An ambiguous multi-cell block remains unassigned. The staff review identifies the source and any missing calendar. Rainfall provides context. When OpenAI is configured it selects between source-backed wording options. The original instruction is the fallback.

Review the suggested dates and select the applicable blocks. **Edit** changes grower wording, **Accept** includes it, and **Dismiss** excludes it. Each acceptance or dismissal immediately saves a new report revision. Remaining suggestions keep their draft wording and block selections. Unreviewed blocks can be suggested again. Print and shared reports show accepted wording, blocks and the dates captured at review. Earlier revisions retain their original content.

## Configure the published API

1. Set `ProductLibrary__StoragePath` to a persistent directory **outside the deployment directory**. Give the API service account read/write access and include the whole directory in backups. Multiple API workers must use the same directory on storage supporting exclusive file locks and atomic same-directory replacement. The development default is `App_Data/ProductLibrary` under MetaGrow.Api. The working library is excluded from git and publish output.
2. Use the configured Sales SharePoint folder URL. The published API uses the Sales Dashboard identity from `MySettings:GraphTenantId`, `GraphClientId` and `GraphClientSecret`. The same identity handles nightly sync, folder reconnection and Graph mail. Grant it the Microsoft Graph `Sites.Selected` application permission with admin consent and a read grant on the Sales site. Mail uses `MySettings:GraphSenderMailbox` and requires permission to send as `donotreply@metagen.com.au`.
3. The first cloud sync resolves the URL to a drive ID and folder item ID. Ordinary renames and moves within the same drive can then be followed. To provision by IDs instead, set both `ProductLibrary__DriveId` and `ProductLibrary__FolderId` before the first sync. To operate from a synced directory instead, configure `ProductLibrary__LocalSourcePath` and ensure the API account can read and hydrate the PDFs. A saved cloud connection takes precedence.
4. Use the normal MetaGrow TgsApi settings for catalogue reads, shared Graph mail settings for notifications, and the published `WebBaseUrl` for links in emails. Recipients are MetaGrow users in the Admin role with confirmed email addresses. Keep the API host running overnight (including IIS app pool availability).
5. Open the library after deployment. Check the last good copy, guide and catalogue counts, search for a known crop, and open a cited page. **Manage sync → Sync now** queues a check for the next worker minute. The page shows the current step and the number of guides processed. The last published edition stays searchable during the scan. Keep the page open or return later to see the result.

## Nightly sync and recovery

The API first reads `ProductReferences/agronomist-directions.json` from its content root. If the file or its directory was omitted from deployment, it uses the same starter directions embedded in the API. Admin edits still take precedence when an edition is published. For a missing local file or directory during sync, the admin page identifies the operation and the API log records the filesystem error.

The first scan runs when the API starts with a new or overdue library. Subsequent scans run at **2 am Brisbane time** by default. Override the hour with `ProductLibrary__BrisbaneHour` (0–23). Missed runs are picked up on restart. A failed attempt queues a failure email, retries after two minutes, then every thirty minutes during the same outage. The first successful scan after the outage queues one recovery email. Queued notifications survive restarts and are retried in order. Delivery uses the existing Graph sender.

An unavailable source, empty PDF inventory, unreadable PDF, mid-scan source change or unavailable catalogue keeps the previous edition current. If half or more of the previous guides disappear, admins see the missing filenames. After checking the folder, they can approve those particular removals or reconnect to a replacement folder. A different candidate inventory requires a fresh review. Empty inventories cannot replace a good edition.

If the Sales folder moves to another site or library, grant the API identity read access at the new location, then use **Manage sync → Reconnect folder** and paste the new Metagen SharePoint folder link. Reconnecting preserves the existing store and its historical editions.

## Bootstrap or restore

For an offline seed, run the following from `src/MetaGrow.Api` with an empty destination. The seed command exits before application startup and database initialisation. It copies and indexes the local PDFs and includes the packaged agronomist directions. The first normal sync adds the live product catalogue.

```powershell
$env:ProductLibrary__LocalSourcePath = 'C:\Users\AndyEllis\Metagen\Sales - Documents\Marketing Toolkit\01 Resources By Crop'
$env:ProductLibrary__StoragePath = 'D:\MetaGrowData\ProductLibrary'
dotnet run --no-launch-profile -- --seed-product-library
```

To use the workstation seed on a server, copy its entire completed library to the server's storage path while both workers are stopped. Leave the server's local source setting empty to use SharePoint. To restore after storage loss, restore `state.json`, `editions` and `objects` together from the same backup. Historical citations depend on their original edition files and objects. This feature adds no database tables.
## Automatic SILO mapping

Run `Database-totalgs/sql/ReleaseScripts/Release_20261208_SiloMapping.sql` in totalgs, then deploy TgsApi.Core and MetaGrow.Api with their updated ApiModels dependency. The release installs the read-only procedure `dbo.SiloMappingEvidenceGet`. TgsApi needs permission to execute it and read its existing registered KML storage.

TgsApi starts with the last successful local snapshot, or the embedded 8 December 2026 review covering 199 active properties. It rebuilds the mapping on startup and every 24 hours, retrying after an hour on failure. Set `SiloMapping__CacheDirectory` to a persistent folder writable by the TgsApi service account if the deployment replaces its content directory. The default is `App_Data/SiloMapping`. Snapshots are replaced atomically. The refresh does not create SILO recipients, send emails or change farm records.

Registered block boundaries take precedence. The refresh checks polygon centroids against the SILO land grid and rejects outlines reused across properties. For field GPS, it excludes shared pins (rounded to 0.001 degrees), requires a property-linked block, and looks for at least 100 metres of within-cell movement on visits at least seven days apart. Repeated samples at the same pin on the same block can also qualify without movement. They need dates at least seven days apart and an independent mapped boundary or a compact moving banana or multi-crop survey within one kilometre on the same property. A solitary repeated pin cannot establish its own location. GPS footprints spanning more than 25 km cannot establish a GPS-only property mapping. A single verified cell can supply the property fallback. Multiple cells require evidence that identifies the report block. The confirmed Ingham locality supplies the fallback for RFC Agri Services.

The land mask uses the valid Australian 0.05-degree cells in the public SILO maximum-temperature grid for 3 January 2018. A week of rainfall is complete only when the mapped cell has seven distinct observations. The separate 100 km limit applies to regional calendars. [SILO gridded data](https://longpaddock.qld.gov.au/silo/gridded-data/)
