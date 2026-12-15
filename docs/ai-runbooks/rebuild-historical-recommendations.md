# Import or verify historical soil recommendations

MetaGrow.Api reads imported historical cases from MetaGrow SQL Server and approved reports directly from the current approved revisions. New approvals need no maintenance job. The historical transfer is a one-time operation for an installation with empty soil knowledge tables. See [matching and provenance](../historical-soil-recommendations.md).

For the existing MetaGrow installation, the migration and initial import were completed on 15 December 2026. Publish the API normally without any reference database files. The old path override is unused. Keep the original downloaded graph and verified export private, outside release packages and source control. Only an older API being restored for rollback needs its old compact export at `App_Data/References/SoilRecommendations.sqlite`.

## Check the private export offline

Run these PowerShell commands from the repository root. The tool uses the same validated graph eligibility rules as the original export. It opens inputs read-only with a deadline, bounded physical table reads, disabled trusted schema and SQLite cancellation. The offline check does not load credentials.

```powershell
dotnet build tools/MetaGrow.HistoricalRecommendations/MetaGrow.HistoricalRecommendations.csproj --artifacts-path artifacts/soil-sql
$tool = (Resolve-Path -LiteralPath 'artifacts/soil-sql/bin/MetaGrow.HistoricalRecommendations/debug/MetaGrow.HistoricalRecommendations.dll').Path
$compact = (Resolve-Path -LiteralPath 'artifacts/soil-history/SoilRecommendations.sqlite').Path
dotnet $tool --check $compact
```

Review the counts and case fingerprint before continuing. An empty, malformed or unverified compact export is rejected. The original full graph is ineligible for direct import. Use the private compact archive for the initial transfer to another authorised installation. A rebuild has its own file hash even when all exported cases match.

## Verify or initialise the MetaGrow tables

Run the tool from the API directory so it resolves the API's existing encrypted MetaGrow settings. It never starts the application, accesses totalgs, calls OpenAI or modifies soil report revisions. The database must be named `metagrow`. Verify the intended installation before applying a change.

This command opens a read-only comparison against an existing import.

```powershell
Push-Location -LiteralPath 'src/MetaGrow.Api'
try {
    dotnet $tool --verify $compact
} finally {
    Pop-Location
}
```

Only with explicit database change approval, initialise empty tables using the following command. The tool allows only migration `20261215052250_AddSoilKnowledge` to be pending. Resolve any unrelated migrations separately first.

```powershell
Push-Location -LiteralPath 'src/MetaGrow.Api'
try {
    dotnet $tool --apply $compact
} finally {
    Pop-Location
}
```

The migration creates three empty tables. The importer then writes the manifest, cases and product links in one serializable transaction, checks the production projection against every field in the export before commit, and verifies the committed data again. A failed data check before commit leaves the empty schema available for a retry. A repeat invocation verifies existing data and refuses to overwrite any differences. After a connection failure, run `--verify` first. Investigate mismatches using the saved source and MetaGrow backups. Do not empty the tables or edit approvals to make verification pass.

## Rebuild a private compact export if needed

Use this only when the original archive must be reprocessed. Keep the downloaded graph unchanged. The original archive filename is `soil_chemistry_knowledge_graph_v1_25_crm_validated_candidate_integration.sqlite`. Choose the intended archive explicitly and use a new ignored output path.

```powershell
$source = Join-Path $HOME 'Downloads/soil_chemistry_knowledge_graph_v1_25_crm_validated_candidate_integration.sqlite'
New-Item -ItemType Directory -Force -Path 'artifacts/soil-history' | Out-Null
$candidate = Join-Path 'artifacts/soil-history' ("candidate-" + [guid]::NewGuid().ToString("N") + ".sqlite")
dotnet $tool --source $source --output $candidate
if ($LASTEXITCODE -ne 0) { throw 'Export failed' }
dotnet $tool --check $candidate
```

The exporter checks the original archive before and after extraction, validates SQLite integrity, foreign keys and index plans, and compares exact eligible case fingerprints. It creates a new read-only transfer file without replacing an existing export. An export with a different source hash cannot replace a populated library. Keep the verified original for rollback and signed provenance. Never add customer databases to git.

## Original transfer record

The 3 December 2026 compact export reduced the original 408,641,536 bytes to 32,768 bytes. On 15 December 2026 the SQL readback matched its manifest and all 58 cases, 10 corrected crops, 17 distinct products and 82 case/product links. These digests identify that specific transfer.

| SHA-256 | Value |
|---|---|
| Original graph | `03537af930f7ce3382e8dcf0e312ecb05318ec3204c00654e6d030dffefb8757` |
| Compact export | `2fc074f0cbb48f31c56eb8bfbca422b4f90fc3447a7bf9c7a7c90682fd4b01d5` |
| Canonical cases and products | `e5958244d7b4354fa0adab9cc6c677ff299e6ec954e165c987c2d25b40e83e0c` |
