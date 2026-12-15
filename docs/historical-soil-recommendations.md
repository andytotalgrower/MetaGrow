# Historical soil recommendations for AI Suggestions

The API combines historical examples imported into MetaGrow SQL Server with current approved soil reports and their final key actions. The report, preview, Save and QA workflow stays the same.

## Imported examples

Migration `20261215052250_AddSoilKnowledge` creates three tables in MetaGrow. The import on 15 December 2026 preserved the original 58 cases across 10 crops, 17 products and 82 links.

| Table | Contents |
|---|---|
| `SoilKnowledgeSources` | One manifest with the original archive and compact export hashes, export date, format and rule versions, original size, case count and case/product fingerprint |
| `SoilKnowledgeCases` | Opaque case IDs, laboratory soil IDs and corrected crops |
| `SoilKnowledgeProducts` | Distinct product names for each case |

The source archive, contact details, attachments, historical rates, narrative and raw chemistry are excluded. The [offline tool](ai-runbooks/rebuild-historical-recommendations.md) validates the original eligibility rules and the compact export. Only that tool needs the SQLite reader.

The API reads the manifest on each lookup and caches the verified projection for up to ten minutes. A changed manifest invalidates the cache. On a cache miss the loader checks the case count, product links and canonical fingerprint before using any examples. A failed load leaves current approved reports available. The two lookups run in sequence on the same scoped database context.

The internal source kind `sqlite` and compact source hash identify the original export in signed receipts. They remain unchanged so that the same evidence produces the same context hash after migration. No report or receipt is rewritten.

## Selection and chemistry

When exporting from the original graph, the existing loader follows learning-pair → current soil sample → registry cluster → unique laboratory soil ID and recommendation-set → product links. “Current” here means the sample the historical recommendation was written for, rather than another historical/context sample within that old report. It uses corrected report crop metadata, excludes ambiguous/missing identities, and does not require training/rate-review labels to have human approval. The first compact export preserves the same 58 eligible linked cases across 10 crops and 17 product names; that is an identity check, not agronomic validation. Future exports must match their source's complete eligible-case projection, rather than assuming those counts stay fixed.

For each request, retrieval considers included soil blocks with positive reviewed recommendations and exact crop/product names (case/whitespace normalised; no guessed synonyms). It excludes all samples and approved revisions belonging to the current survey, plus same-day/future historical samples. Work is bounded to 32 current blocks and 64 candidate cases, with one authenticated TgsApi request of at most 96 distinct IDs. Candidate selection takes turns between originating reports, with at most eight candidate samples from an approved revision. This first release does not scan the entire chemistry archive for nearest neighbours.

TgsApi.Core exposes `GET /soil-reports/history/chemistry?labSoilIds=...` with a maximum of 100 IDs. It uses existing API authentication plus the requesting MetaGrow staff identity in `X-MetaGrow-Authorization`, and permits only Admin, AgricultureManager or Agronomist roles. The database operation is a parameterised SELECT with a timeout/cancellation; it changes no totalgs data or schema. No anonymous OpenAI callback or public database access is required. Chemistry is fetched per request, with a 20-second/2 MB transport bound and no cross-user cache.

Matching requires the same laboratory ID, known test-type ID and sample type, an earlier survey date, and no lab-import warning. It compares only explicit raw fields with the same method/units: pH plus at least two other independent measurement families. Missing values remain distinct from zero; invalid/non-finite readings are excluded. Alternate pH representations and ppm/meq values of the same element do not count as extra independent families. The distance limits are conservative retrieval heuristics, not agronomic targets or a claim of scientific equivalence. Unknown methods, missing old chemistry or mismatches reduce coverage rather than generating inferred values.

At most five case/product precedents enter the request, with at most two per product and two from any approved revision. Current approved data takes precedence over a legacy imported case for the same laboratory identity. Imported cases and approved reports fail independently, so the usable source can still contribute if the other is unavailable. Tgs failures fall back to report-only generation. User cancellation still cancels the operation. The popup reports how many matched examples came from approved reports and how many final-action writing examples were supplied.

## Automatic growth from approved reports

The live part of the library uses the existing MetaGrow database's immutable `SoilReportRevisions.SourceJson` and `DocumentJson` snapshots. On every AI lookup it joins `SoilReportStates.Status = Approved` and `CurrentRevisionId` to the same survey's exact revision. It deliberately does not trust `DocumentJson.Status`, which was frozen before approval and may still say Ready for QA. Existing approved reports are available immediately; a new approval is available on the next lookup. New approvals need no refresh or import job.

Returning a report to editing or replacing its current revision removes its old examples from subsequent lookups automatically. Only immutable, sanitized revision projections are cached for ten minutes; approval eligibility is always checked afresh, including when multiple API instances share the same application database. New approved knowledge survives releases because its authoritative snapshots remain in MetaGrow's database.

Each eligible case retains its approved revision identity, corrected crop, original Tgs laboratory sample link and final positive product recommendations. Valid blocks with a final no-product decision are retained too, so a duplicate legacy case cannot resurrect a removed product; they do not supply a product precedent. The original raw chemistry used by that revision is fingerprinted; matching rejects the example if Tgs has since changed those raw measurements, method, sample type or date. Current-report facts remain the authority for any new recommendation.

The final saved key-action title/text is retained as a report-wide writing example, with manual, AI-edited or AI-reviewed origin. Unaccepted proposals are not part of a saved revision. Known identities, contacts, old block/sample labels and aliases are redacted; numerical prescriptions and IDs are withheld. The sanitizer reads final title/text, never old AI proposal text or provenance evidence. Report-wide actions are not assigned to a specific matched block. Up to eight complete actions across matching approved reports fit within a 24,000-character historical context budget; oversized examples are omitted instead of truncating qualifications. Repeated AI wording is not independent agronomic evidence.

Accepted suggestions retain signed internal source kind, approved revision/survey identity and action origin alongside their case and chemistry fingerprints. Those identifiers are not sent to OpenAI, and public sharing removes the entire AI source. Later withdrawal of an example does not rewrite the provenance of advice already saved; it affects future lookups.

## What reaches OpenAI and the report

For imported examples the model receives only current crop/product names and names of comparable chemistry fields. Matching approved MetaGrow reports additionally provide clearly labelled, sanitized final-action writing examples. Historical source IDs, raw snapshots, filenames and rates are not supplied. The original corpus's ambiguous rate extraction is deliberately not used to prescribe or group rates.

Historical facts may help prioritise, organise and phrase existing recommendations. They cannot establish current deficiencies, authorise new products/rates/timings, or prove outcomes. Every suggestion must cite current report evidence; historical/guidance facts alone are rejected. Numerical claims must be present in cited current report facts. Historical redaction placeholders are rejected in generated grower-facing advice.

Accepted suggestions retain signed internal provenance: opaque case ID, source SHA-256, matched chemistry digest, crop/product, measurement keys and retrieval time. The historical context digest is separate from the current report fingerprint, so normal Save validation requires no repeat history lookup and still rejects changed report inputs or forged client metadata. Public report sharing removes the entire AI source, including historical provenance.

## Deployment and verification

Deploy the current MetaGrow.Api package against the migrated MetaGrow database. Publishing requires no local reference files. The API no longer reads `MetaGrow__HistoricalRecommendationsPath`. A previous release's `App_Data/References/SoilRecommendations.sqlite` is unused after cutover. Keep a private copy for any rollback to a file-based version. The existing Tgs chemistry endpoint remains unchanged.

For an empty installation, the EF migration creates the schema. Restore the existing MetaGrow backup or follow the [one-time import instructions](ai-runbooks/rebuild-historical-recommendations.md) to populate historical cases. An empty library still allows current approved reports. No scheduled import or changes to totalgs are required.

Tests use isolated databases, synthetic exports and mocked chemistry. They compare evidence hashes before and after import, exercise rollback, re-import protection, manifest cache invalidation and priority of approved reports. No model call is needed to verify the transfer.
