# Survey knowledge, phases 4–7

MetaGrow.Api runs a daily background job for the banana and multi-crop survey editors. The job uses fixed read-only SELECTs against totalgs. It writes the derived graph to MetaGrow SQL Server. All survey records in totalgs remain untouched. It runs independently of editing and QA and makes no OpenAI requests.

## Results on 15 December 2026

The reporting study used 8,546 historical reports after excluding every target. All 312 drafts and 104 final blind reviews returned successfully. These figures cover the full 104 visits.

| Version | Key topics in final reports | Descriptive observation topics | Evidence priorities | Minor edits or less | Flagged lines |
| --- | ---: | ---: | ---: | ---: | ---: |
| Revised | 76/293 | 279/739 | 351/512 | 17/104 | 17/697 |
| Interpretation and history | 100/293 | 318/739 | 407/512 | 43/104 | 17/765 |
| History and writing guide | 94/293 | 307/739 | 401/512 | 36/104 | 14/738 |

On the 40 new visits the history version covered 25 of 85 submitted key topics and 149 of 196 field priorities identified by the model. The blind reviewer marked 17 of 40 observational drafts as requiring minor edits or less, below the proposed 70% threshold. Both paired intervals for the change in mean observation F1 included zero on this new sample. The approach remains experimental. A model review cannot measure actual editing time or certify agronomic accuracy.

## Server refresh

### Release setup

1. Publish MetaGrow.Api with the normal Windows x64 profile. Deploy the complete output including `SurveyBuilder` and allow the service identity to execute its bundled Python runtime. Other platforms require an absolute `SurveyKnowledge__PythonPath` to a Python 3.11+ interpreter.
2. The API applies EF migration `20261215045919_AddSurveyKnowledge` to the configured MetaGrow database at startup if it is pending. The API uses that same database for refreshes and suggestion history. The [soil library](../../../docs/historical-soil-recommendations.md) uses separate tables and needs no daily refresh. Survey SQLite files and the old private refresh directory are no longer used.
3. The worker uses TgsApi.Core’s existing encrypted `TgsApiDbConnectionString`. It checks the source database is `totalgs`, requests read-only intent and runs only the [fixed SELECT queries](RefreshQueries.json). The shared login retains its existing SQL permissions. The builder receives source data and returns the derived graph through private pipes. It receives no credentials.
4. In Production, the job starts automatically if that setting is available. Other environments require `SurveyKnowledge__Enabled=true`. Set it to `false` to suspend scheduled refresh without interrupting history lookups. Keep the API process running overnight for the scheduled time. No separate scheduled task is needed.

### Storage and verification

The worker checks the Brisbane day from 05:00 onward and catches up on a later start. An exclusive SQL application lock coordinates instances. Two reads of completed survey headers must agree. The worker recomputes the profiles, checks the stream digest, compares per-visit hashes and sends only new or changed payloads to SQL Server. A correction to one visit can change the profile of a later visit. A reopened visit drops out of the graph.

The transaction verifies visit and relationship counts before committing. Failure preserves the previous graph and triggers a retry after 30 minutes. The host logs **Published verified survey graph in MetaGrow** on success. Check the most recent successful Brisbane date and counts in the MetaGrow database using the API identity.

```sql
SELECT TOP (7) Day, CompletedUtc, BananaVisits, MultiCropVisits, LinkedVisits,
       Signals, Statements, Mentions, Added, Revised, Removed
FROM SurveyKnowledgeRefreshes
ORDER BY Day DESC;
```

| MetaGrow table | Purpose |
|---|---|
| `SurveyKnowledgeVisits` | Hashed visit and property keys, dates, crop, application, hashes and prose-free observation profiles |
| `SurveyKnowledgeDetails` | Private interpretation, preferred style indicator, matched topics and screened examples |
| `SurveyKnowledgeSignals` | Visit-local block ordinals, field sources, topics and qualifiers |
| `SurveyKnowledgeStatements` | Ordered sections, classification and permitted excerpts |
| `SurveyKnowledgeMentions` | Links from statements to topics |
| `SurveyKnowledgeRefreshes` | One completion record per successful Brisbane day |

Only the first table feeds the report and editor. Historical prose stays out of prompts. Protect the SQL tables and backups as private customer information. A missing reference leaves current-visit drafting available.

### One-time conversion

For an existing installation with a verified rolling snapshot, see [the importer](../../MetaGrow.SurveyKnowledgeImport/README.md). A populated database needs no manual import at release. The frozen study excludes target reports and is unsuitable for bootstrapping.

## Design

The trial freezes the original 64 IDs and 40 additional ones selected before reading their outcomes. The new sample uses 16 distinct banana properties and 24 distinct multi-crop properties with and without notes. It covers 2018–2024 bananas and 2024–2026 multi-crop. Ten new multi-crop visits are macadamia. This is a selected sample. Prior research may have used other visits at these properties. Keep the two panels separate.

- Phase 4 derives a deterministic evidence profile. An identical parameter, plant definition and block is required for a historical score pair. Comparable positive values are grouped within the block. A net direction is a retrieval feature only. Topic, spread, annotation, paired direction and closeness of measurement are used to count reporting patterns in groups of at least five similar reports. An observation and a key finding can share a topic without having the same meaning.
- Phase 5 filters on both the visit day and conservative recorded availability day before ranking. It retrieves summaries of up to three same-property reports of the same crop and the twelve closest same-crop profiles, with season and common stage indicators as ranking features. Follow-up wording cannot establish current persistence. Historical claims cannot be cited to support current observations.
- Phase 6 analyses written observations in verified Anthony Dove reports. It uses earlier aggregate style features for the target day, with a minimum of ten available reports. Examples are screened same-crop sentences, up to two from different visits, prioritising verified authorship. Banana examples come from descriptive key findings. The guide prefers direct observations, concise scope, useful comparisons and explicit uncertainty.
- Phase 7 compares Revised, Interpretation + history, and History + writing guide. The first condition matches the previous revised instructions. All use identical screened current evidence. All 104 target reports were excluded from the historical examples and counts. The earlier readings in current survey evidence can come from a previous completed visit without disclosing its report text. The trial uses active blocks consistent with the original extraction. The rolling archive additionally keeps retired topics.

The reference comparison uses the same vocabulary as the first trial. A dictionary match is weaker than agreement on the finding. Review all treatment-labelled topics separately. The second evaluation is a separate request to the same model with three shuffled anonymous drafts and current evidence only. It cannot establish agronomic correctness or actual editing time. A timed-out initial reviewer batch used incomplete field definitions. Its outputs were discarded. All scored banana reviews used the same measurement definitions as the authoring step. Silently retrying a paid call is prohibited by the runner’s local claim record. Validate incomplete jobs before launching a separate review.

## Reproducibility

Retain the private study folder `artifacts/survey-knowledge/followup` and original study manifests. Each output is created once. Do not redirect raw SQL output, log private survey text, or reuse the conclusion for another run. The study project uses the API adapter with response storage disabled. No application host or client UI starts.

From a private workspace with the existing original study, use a fresh follow-up directory to recreate study inputs. Use the frozen sample.json. The reserve command is only for a new sample. Capture changes in a separate study version if source snapshots have changed.

```powershell
$tool = 'tools/MetaGrow.SurveyKnowledge'
$next = "$tool/Next"
$OutputEncoding = [Text.UTF8Encoding]::new($false)
python -X utf8 -m unittest discover -s $tool
python -X utf8 -m unittest discover -s $next
& "$tool/Read-Surveys.ps1" -Mode Library -Followup | python -X utf8 "$next/patterns.py" history
& "$tool/Read-Surveys.ps1" -Mode Cases -Followup | python -X utf8 "$next/patterns.py" fields
python -X utf8 "$next/context.py"
python -X utf8 "$next/freeze.py"
```

Inspect the screened pack, quotations and digest before any approved use of the paid service. Build the original study project. The runner takes a mode, input path, reviewed SHA-256 and provider output directory. Modes `check-next` and `check-audit` validate inputs without making model calls. Modes `send-next` and `send-audit` are paid. Keep `drafts`, `reviews` and corrected new banana reviews under `corrected` separate. The two audit batches come from `blind.py fresh` and `blind.py repeat`. The fresh review was split into identical banana and multi-crop subsets for the corrected rubric. Reperform any review for changed outputs.

```powershell
& "$tool/Read-Surveys.ps1" -Mode Score -Followup | python -X utf8 "$next/reference.py"
& "$tool/Read-Surveys.ps1" -Mode Cases -Followup | python -X utf8 "$next/coverage.py"
python -X utf8 "$next/check.py"
python -X utf8 "$next/results.py"
python -X utf8 "$next/publish.py" "$PWD/artifacts/survey-knowledge/followup/comparison.html"
python -X utf8 "$next/reviewer.py" "$PWD/artifacts/survey-knowledge/followup/reviewer.html"
```

The comparison file contains the answer key for draft order. Keep it separate from the agronomist review copy until ratings are complete. The latter has no network requests or persistent storage. CSV download exports the survey ID, the three ratings, the preferred draft and the main concern. These are private internal files. When using the split reviewer inputs, run the two fresh subsets only once, place new banana results in the corrected directory and all other reviews in the reviews directory. The full new pack is retained for the audit and the review sheet.
