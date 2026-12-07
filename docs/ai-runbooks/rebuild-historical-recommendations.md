# Rebuild the historical recommendation database

This runbook is for an AI or developer repeating the historical recommendation compaction. It creates a small runtime database with exactly the cases the existing historical reader accepts, then replaces the application copy. It does not reclassify examples, repair identities, infer crops/products or change recommendation rates.

The compact file is now only the seed of a two-source reference library. Existing/new approved MetaGrow revisions and their final key actions are read automatically from the application database by `SoilReportApprovedHistoricalCaseStore`. Rebuilding the seed does not import, replace or delete that live knowledge. Do not append approved reports to the read-only SQLite file or alter report statuses to manufacture references. Read the automatic-growth section in `docs/historical-soil-recommendations.md` before changing retrieval.

## Boundaries and prerequisites

- Work in the `MetaGrow` repository on `master`. Read the current repository instructions and inspect `git status --short` before making changes. Coordinate concurrent work; do not reset or discard someone else's changes, and do not switch a dirty checkout to another branch.
- A user request to execute this rebuild authorises creating a compact database and replacing the application copy. Check the current conversation for that authorisation and proceed without asking again when it is already given. The initial implementation request explicitly authorised those changes. It did not authorise changing the downloaded archive or any other database.
- Never write to `totalgs`. This workflow needs no TgsApi, OpenAI, application database or application startup. Do not run MetaGrow.Api to validate it: normal application startup has unrelated database migrations/seeding.
- Keep the downloaded source intact, including its bytes, length, last-write/creation timestamps and attributes. Reads can update a filesystem's last-access timestamp; this workflow does not promise to preserve last access. Open it only through the existing read-only reader. Do not run `DELETE`, `DROP`, `VACUUM`, schema changes or an editor against it.
- The target is `src/MetaGrow.Api/App_Data/References/SoilRecommendations.sqlite`. The generated candidate and any replacement backup must stay in that same ignored directory with a filename matching `*.sqlite*` or `*.db*`. Never force-add database files to git.

The initial archive is the single `.sqlite` download named `soil_chemistry_knowledge_graph_v1_25_crm_validated_candidate_integration.sqlite` in the user's Downloads directory. Its original size is 408,641,536 bytes. Confirm the intended source each time; do not pick an arbitrary file if multiple candidates exist or treat the compact application copy as the original graph.

## Code and format

Read these before changing export rules:

- `src/MetaGrow.Api/Services/SoilReports/SoilReportHistoricalCaseStore.cs`: existing graph eligibility and read-only/cache behaviour.
- `src/MetaGrow.Api/Services/SoilReports/SoilReportHistoricalCaseStore.Compact.cs`: compact format validation.
- `src/MetaGrow.Api/Services/SoilReports/SoilReportHistoricalCaseFormat.cs`: versions and canonical case-data fingerprint.
- `src/MetaGrow.Api/Services/SoilReports/SoilReportApprovedHistoricalCaseStore.cs`: live eligibility from current approved revisions; separate from this export.
- `src/MetaGrow.Api/Services/SoilReports/SoilReportHistoricalActionSanitizer.cs` and `SoilReportHistoricalChemistry.cs`: final-writing privacy and frozen-chemistry checks.
- `tools/MetaGrow.HistoricalRecommendations`: offline export entry point and verification.
- `tests/MetaGrow.Api.Tests/SoilReportHistoricalCaseStoreTests.cs`, `SoilReportHistoricalCompactStoreTests.cs` and `SoilReportHistoricalExportTests.cs`: synthetic source, exclusion, parity, corruption and exporter safety/index checks.

The compact format is SQLite application ID `1296520008`, user version `1`, with three physical tables:

| Table | Contents |
|---|---|
| `recommendation_cases` | Existing opaque `case_id`, positive `lab_soil_id`, corrected `crop` |
| `recommendation_case_products` | Distinct product names belonging to each case |
| `recommendation_manifest` | `schema_version`, `export_rules_version`, `original_source_sha256`, `original_source_bytes`, `exported_utc`, `case_count`, `case_products_sha256` |

The schema version is `1`; the export rules version is `soil-history-cases-v1`. Case IDs are preserved exactly, not rehashed from the opaque value. Keep product/crop spelling and casing exactly as returned by the original reader. The canonical fingerprint sorts cases by case ID and product names using ordinal comparison, then hashes the shared helper's JSON projection. Do not replace this with a count-only comparison or a second independent eligibility implementation.

All three tables use `WITHOUT ROWID`: their primary keys are the storage indexes. `recommendation_cases(case_id)` supports ordered case loading and exact case lookup, `recommendation_case_products(case_id, product)` supports ordered product loading and per-case products, and `recommendation_manifest(key)` supports manifest lookup. Do not add duplicate indexes on those same columns. The current application loads and caches the whole small case projection, then performs matching in memory; crop/product/lab-ID secondary indexes would not accelerate that path.

The runtime `SourceHash` is the hash of the actual compact file. The manifest's original hash is lineage, not a substitute for hashing the installed file. Export time can change the file hash on a repeat export even when the canonical case-data fingerprint stays identical.

## Create and verify a candidate

Run PowerShell from the repository root. Use a new candidate filename on every attempt so the exporter never overwrites an existing file.

```powershell
git branch --show-current
git status --short

$historySource = (Resolve-Path -LiteralPath (Join-Path $env:USERPROFILE 'Downloads\soil_chemistry_knowledge_graph_v1_25_crm_validated_candidate_integration.sqlite')).Path
$historyReferences = (Resolve-Path -LiteralPath 'src\MetaGrow.Api\App_Data\References').Path
$historyTarget = Join-Path $historyReferences 'SoilRecommendations.sqlite'
$historyCandidate = Join-Path $historyReferences ('SoilRecommendations.candidate-' + [Guid]::NewGuid().ToString('N') + '.sqlite')
$historySourceBefore = Get-Item -LiteralPath $historySource
$historyOriginalHash = (Get-FileHash -LiteralPath $historySource -Algorithm SHA256).Hash
$historyOriginalLength = $historySourceBefore.Length
$historyOriginalWritten = $historySourceBefore.LastWriteTimeUtc
$historyOriginalCreated = $historySourceBefore.CreationTimeUtc
$historyOriginalAttributes = $historySourceBefore.Attributes

dotnet run --project tools/MetaGrow.HistoricalRecommendations -- --source $historySource --output $historyCandidate
if ($LASTEXITCODE -ne 0) { throw 'Export failed; keep the current application database.' }
```

The console project runs only the offline export code. It reads the complete original graph using the application reader and builds a uniquely named staging file beside the requested output. It checks SQLite integrity/foreign keys, indexes and source-to-output parity through the runtime reader before publishing that staging file to the new output path. It must verify identical case IDs, laboratory IDs, corrected crops and product sets using the canonical fingerprint before reporting success. The result is read-only. Its source and output paths must differ, and the exporter rejects a pre-existing output path.

The summary includes source/compact byte sizes and SHA-256 values, canonical case-data fingerprint, case/crop/product/case-product counts, and explicit source-unchanged/cases-identical/read-only results. Preserve this aggregate evidence in the implementation report; do not substitute a guessed target size.

Check the exporter summary and verify the archive independently:

```powershell
$historySourceAfter = Get-Item -LiteralPath $historySource
if ((Get-FileHash -LiteralPath $historySource -Algorithm SHA256).Hash -ne $historyOriginalHash -or
    $historySourceAfter.Length -ne $historyOriginalLength -or
    $historySourceAfter.LastWriteTimeUtc -ne $historyOriginalWritten -or
    $historySourceAfter.CreationTimeUtc -ne $historyOriginalCreated -or
    $historySourceAfter.Attributes -ne $historyOriginalAttributes) {
    throw 'Original archive changed; do not install the candidate.'
}

$historyCandidateInfo = Get-Item -LiteralPath $historyCandidate
if (-not $historyCandidateInfo.IsReadOnly) { throw 'Verified candidate must be read-only.' }
$historyCandidateHash = (Get-FileHash -LiteralPath $historyCandidate -Algorithm SHA256).Hash
git check-ignore -- $historyCandidate
if ($LASTEXITCODE -ne 0) { throw 'Candidate is not ignored by git.' }
```

Do not print case contents, customer data or source prose into the runbook or a git-tracked report. Aggregate counts, byte sizes and fingerprints are sufficient evidence. The first graph yields 58 cases, 10 crops and 17 distinct product names. Those counts are useful for that source only; exact source-to-output comparison remains the acceptance criterion on later source versions.

Check index coverage with a read-only SQLite connection before installation. Inspect `sqlite_schema` for the three `WITHOUT ROWID` tables, and use `EXPLAIN QUERY PLAN` for the runtime's ordered case/product reads, a per-case product read and a manifest-key lookup. Full ordered reads should scan the primary-key storage without a temporary sort; selective reads should search the primary key. If queries change, inspect those exact new queries and add only indexes that support them. For example, where Python with SQLite is available:

```powershell
@'
import pathlib, sqlite3, sys
path = pathlib.Path(sys.argv[1]).resolve()
connection = sqlite3.connect(path.as_uri() + '?mode=ro', uri=True)
connection.execute('PRAGMA query_only=ON')
queries = [
    ('SELECT case_id, lab_soil_id, crop FROM recommendation_cases ORDER BY case_id', ()),
    ('SELECT case_id, product FROM recommendation_case_products ORDER BY case_id, product', ()),
    ('SELECT product FROM recommendation_case_products WHERE case_id=? ORDER BY product', ('0' * 64,)),
    ('SELECT value FROM recommendation_manifest WHERE key=?', ('schema_version',)),
]
for query, parameters in queries:
    print(query)
    print([row[3] for row in connection.execute('EXPLAIN QUERY PLAN ' + query, parameters)])
connection.close()
'@ | python -B - $historyCandidate
if ($LASTEXITCODE -ne 0) { throw 'Index verification failed; do not install the candidate.' }
```

## Test before installation

Run the relevant offline tests using an isolated output directory. Builds may need normal tooling permission to write referenced shared-project build output outside the repository; they do not need database access.

```powershell
dotnet test tests/MetaGrow.Api.Tests/MetaGrow.Api.Tests.csproj --artifacts-path output/ai-api-tests -m:1 -p:UseSharedCompilation=false --filter 'FullyQualifiedName~SoilReportHistorical'
if ($LASTEXITCODE -ne 0) { throw 'Historical lookup tests failed; do not replace the database.' }
```

When changing the reader, format, export rules or provenance, also run the API regression suite and the relevant signed-provenance tests. Tests must use synthetic/temp databases; the local customer database is for a read-only parity check through the exporter, not for destructive test fixtures.

## Install the verified candidate

Confirm the resolved candidate, target and backup paths are inside the intended reference directory before any replacement. Pause deployment or coordinate access if the application is reading the file. The runtime closes its read handles after loading; its cache notices a changed replacement timestamp. If any file is locked, leave the current file in place and retry when the reader has finished. Do not delete or truncate a live database to get around a lock.

For the existing application copy, use an exact-path file replacement with a temporary backup. Clear read-only only on the candidate/application copy immediately around this authorised replacement. Never change the downloaded source's attributes.

```powershell
$historyBackup = Join-Path $historyReferences ('SoilRecommendations.previous-' + [Guid]::NewGuid().ToString('N') + '.sqlite')
foreach ($historyReplacementPath in @($historyTarget, $historyCandidate, $historyBackup)) {
    if ([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($historyReplacementPath)) -ne $historyReferences) {
        throw 'Replacement path is outside the reference directory.'
    }
}
if (-not (Test-Path -LiteralPath $historyTarget -PathType Leaf)) { throw 'Expected current database is missing; inspect before installing.' }

$historyPreviousAttributes = [IO.File]::GetAttributes($historyTarget)
$historyPreviousHash = (Get-FileHash -LiteralPath $historyTarget -Algorithm SHA256).Hash
try {
    [IO.File]::SetAttributes($historyTarget, $historyPreviousAttributes -band (-bnot [IO.FileAttributes]::ReadOnly))
    [IO.File]::SetAttributes($historyCandidate, ([IO.File]::GetAttributes($historyCandidate) -band (-bnot [IO.FileAttributes]::ReadOnly)))
    [IO.File]::Replace($historyCandidate, $historyTarget, $historyBackup)
}
finally {
    if (Test-Path -LiteralPath $historyTarget -PathType Leaf) {
        [IO.File]::SetAttributes($historyTarget, ([IO.File]::GetAttributes($historyTarget) -bor [IO.FileAttributes]::ReadOnly))
    }
}

if ((Get-FileHash -LiteralPath $historyTarget -Algorithm SHA256).Hash -ne $historyCandidateHash) {
    throw 'Installed bytes differ from the verified candidate; preserve the backup for recovery.'
}
if (-not (Get-Item -LiteralPath $historyTarget).IsReadOnly) { throw 'Installed database is not read-only.' }
git check-ignore -- $historyTarget
if ($LASTEXITCODE -ne 0) { throw 'Installed database is not ignored by git.' }
```

Verify the original archive again using the before/after checks above. Once the installed file is byte-identical to the parity-verified candidate and all archive/read-only/git checks pass, remove only the exact temporary backup to avoid retaining another full-size runtime copy. Keep the original download.

```powershell
if (Test-Path -LiteralPath $historyBackup -PathType Leaf) {
    [IO.File]::SetAttributes($historyBackup, ([IO.File]::GetAttributes($historyBackup) -band (-bnot [IO.FileAttributes]::ReadOnly)))
    Remove-Item -LiteralPath $historyBackup
}
Get-Item -LiteralPath $historyTarget | Select-Object Name, Length, IsReadOnly
git diff --check
git status --short
git branch --show-current
```

Keep source/tooling/tests/documentation changes on `master`, and retain the database solution item and git exclusions. `git status` must not list the database, its candidate, journals or backups. Publishing MetaGrow.Api now includes the exact compact application file at `App_Data/References/SoilRecommendations.sqlite` automatically, with read-only output; deploy the complete publish artifact. Other SQLite files, source archives, candidates, backups and journals remain excluded from publishing. The API content-root default and `MetaGrow__HistoricalRecommendationsPath` override remain unchanged.

The publishing workspace needs the verified compact file even though it is ignored by git. A fresh checkout/CI agent must obtain the compact artifact or run this rebuild first; publishing fails clearly if the file is absent. Do not fix that failure by committing the database or publishing the original full graph. The read-only publish handling lives in `src/MetaGrow.Api/Build/HistoricalRecommendations.Publish.targets`; it clears only an older output copy immediately before replacement/cleanup and restores read-only on finished output. Recheck clean publish, repeat publish and replacement of stale output after changing those hooks, including the Visual Studio FolderProfile path. Ordinary builds/tests leave the source file read-only and do not copy it into their output.

The publish change was verified with clean and repeat `dotnet publish` runs, replacement of a stale read-only test artifact, and clean/repeat Visual Studio `FolderProfile` publishing through the SDK's `Build /p:DeployOnBuild=true` pipeline. Both the intermediate and final folder copies were read-only and byte-identical to the 32 KiB source. Missing-source and source/destination-collision probes failed as intended without changing the source. Inspect published `App_Data/References` for exactly `SoilRecommendations.sqlite`; never include rebuild candidates, journals or the original archive. The runtime/source database remained ignored by git and unchanged.

## Failure recovery and future changes

- If export, integrity, parity or tests fail, do not replace the current application file. Inspect the code/schema/source version; do not loosen identity checks until counts happen to match.
- If replacement fails before success, restore the application copy's read-only attribute and leave the archive untouched. Inspect target/candidate/backup existence before doing anything else; `File.Replace` consumes the candidate only on success.
- If installed verification fails, preserve the backup. Confirm its hash equals `$historyPreviousHash` before restoring that exact known previous file within the reference directory. Set the restored application copy read-only again and verify its installed hash equals `$historyPreviousHash` before deleting any failed candidate. Never use an unverified database as a recovery source.
- When the source corpus changes, export again from the full original graph with the current reader. Cases excluded before may become usable after source identity corrections; the compact database intentionally cannot reconstruct omitted source evidence by itself.
- To add historical narratives, rates, different eligibility rules or additional data, change and version the relevant format/export rules and tests deliberately. The archive retains those materials; the compact file is only the current feature's projection.
- Runtime provenance hashes will change when the file changes. Saved AI provenance remains attached to its original signed context and is not rewritten by compaction.

Record the source/output byte sizes, source/compact SHA-256 values, exact-case parity result, aggregate counts, test results, source-unchanged/read-only checks and branch in the implementation report. Do not claim success from file size or equal row counts alone.

## Initial completed conversion: 3 December 2026

The first conversion and replacement completed on `master`. Only the application copy was replaced; the original download was preserved. The temporary previous application copy was removed after installed verification so the runtime directory did not retain another full-size database.

| Verification | Result |
|---|---|
| Original size | 408,641,536 bytes (389.71 MiB) |
| Installed compact size | 32,768 bytes (32 KiB) |
| Exact source-to-compact case equality | Passed |
| Cases / corrected crops / distinct products | 58 / 10 / 17 |
| Case/product links | 82 |
| SQLite integrity, foreign keys and index verification | Passed |
| Original hash, length, last-write/creation timestamps and attributes | Unchanged |
| Installed hash equals verified candidate | Passed |
| Installed file read-only and ignored by git | Passed |
| API regression tests | 330 passed |
| Branch | `master` |

Fingerprints for that initial archive/export:

```text
Original source SHA-256:
03537af930f7ce3382e8dcf0e312ecb05318ec3204c00654e6d030dffefb8757

Installed compact SHA-256:
2fc074f0cbb48f31c56eb8bfbca422b4f90fc3447a7bf9c7a7c90682fd4b01d5

Canonical case/product SHA-256:
e5958244d7b4354fa0adab9cc6c677ff299e6ec954e165c987c2d25b40e83e0c
```

The verified ordered case/product queries scanned primary-key table storage without temporary sorting. The per-case product query used `SEARCH recommendation_case_products USING PRIMARY KEY (case_id=?)`; manifest lookup used `SEARCH recommendation_manifest USING PRIMARY KEY (key=?)`. Those checks support the initial three primary keys; no redundant secondary indexes were needed.

These fingerprints identify this completed run, not hardcoded acceptance values for a newer archive or a new export timestamp. Repeat the complete source-to-output verification every time.
