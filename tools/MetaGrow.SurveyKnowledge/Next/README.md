# Survey knowledge, phases 4–7

MetaGrow.Api runs a daily background job for the banana and multi-crop survey editors. The job uses fixed read-only SELECTs against totalgs. It rebuilds private SQLite files on the server and makes no changes to surveys or SQL Server databases. It runs independently of editing and QA and makes no OpenAI requests.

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

1. Publish MetaGrow.Api with the normal Windows x64 profile and deploy the complete output, including `SurveyBuilder`. The build packages the [Python runtime](https://www.nuget.org/packages/python/3.15.3) alongside the scripts. The service identity needs permission to execute it. There is no scheduled PowerShell task, desktop dependency or separate interpreter installation on Windows x64. Other platforms require an absolute `SurveyKnowledge__PythonPath` to a Python 3.11+ interpreter with SQLite.
2. Set the API-only secret `ConnectionStrings__SurveyKnowledgeReadOnly` to a SQL Server connection string with database `totalgs`. Use a dedicated identity with read-only access to the tables in [the fixed query list](RefreshQueries.json) and access to the two existing survey score functions. Keep the actual connection string out of Git, logs and Web settings. The client requests read-only intent. SQL permissions enforce the access boundary. The worker has no fallback to an application or migration connection.
3. Provision `%ProgramData%\MetaGrow\SurveyKnowledge` on Windows or set `SurveyKnowledge__StoragePath` to a dedicated absolute path outside the application and any public web directory. Give the API identity modify access there and restrict other access to authorised administrators. Allow space for two complete generations, a staging copy and temporary SQLite work. For multiple instances use the same private directory with shared file locking and atomic rename support.
4. In Production the dedicated connection enables the worker automatically. Other environments require `SurveyKnowledge__Enabled=true`. Set it to `false` to suspend the job. Keep the API process running overnight for the scheduled time. If IIS starts it later that day, the worker checks for a missed refresh immediately. Restart the API after changing settings.

### Schedule and verification

The worker checks the Brisbane date every minute from 05:00 onward. It takes an exclusive lease, then rechecks the active manifest. A successful generation for the day survives restarts. The extraction checks membership and header versions again after reading the details. The API pipes the batches directly to the isolated builder and keeps credentials and raw output out of the child environment and logs.

The builder stages and checks `SurveyKnowledge.sqlite`, `SurveyExamples.sqlite` and `SurveyObservations.sqlite` before atomically replacing `current.json`. The editor reads only the observation file in the selected slot. Each refresh includes newly completed reports, withdraws reopened surveys and recomputes corrected entries. An interrupted build leaves the prior generation in use. Failures are logged and retried after 30 minutes during the daily window. The build timeout is one hour.

After release, check the MetaGrow.Api log for **Published verified survey graph** and confirm the manifest has today's Brisbane date, nonzero counts for B and M, and all three hashes. The following PowerShell check reads the files only. Substitute the configured storage path if needed.

```powershell
$root = Join-Path $env:ProgramData 'MetaGrow\SurveyKnowledge'
$active = Get-Content -LiteralPath (Join-Path $root 'current.json') -Raw | ConvertFrom-Json
$active | Select-Object asOf,slot,counts,changes
foreach ($file in 'SurveyKnowledge.sqlite','SurveyExamples.sqlite','SurveyObservations.sqlite') {
    $path = Join-Path $root $active.slot $file
    if ((Get-FileHash -LiteralPath $path).Hash -ne $active.sha256.$file) { throw "Checksum mismatch for $file" }
    Get-Item -LiteralPath $path | Select-Object Name,Length,IsReadOnly
}
```

The API can use its read-only release copy until the first successful refresh. The production path then takes precedence over the initial copy, including an initial copy set with `MetaGrow__SurveyObservationsPath`. No redeploy is needed to pick up a later generation.

## Offline study and release seed

The desktop automation is paused. The optional local rebuild remains available for offline analysis. Run it from the MetaGrow repository root with PowerShell 7, the TgsApi.Core Debug assembly, its configured environment and Python 3.11 or newer.

```powershell
& .\tools\MetaGrow.SurveyKnowledge\Next\Refresh-Surveys.ps1
$root = 'src/MetaGrow.Api/App_Data/References/SurveyCurrent'
$active = Get-Content -LiteralPath (Join-Path $root 'current.json') -Raw | ConvertFrom-Json
Get-ChildItem -LiteralPath (Join-Path $root $active.slot) | Select-Object Name,Length,IsReadOnly
```

The manifest identifies slot a or b, date, hashes, changes and counts. Each family has two counts, total written visits then visits in the compact index. The inactive slot is the previous pair. The first refresh starts a full snapshot. Later refreshes recompute the complete membership so reopened reports and corrected child records can be reflected. A changed projection can also affect the number of revisions. A lease prevents overlapping runs. The source membership and timestamps must agree before and after extraction. The update checks both databases and atomically switches the pair's manifest, then builds and verifies the read-only editor file separately. A failed staging run leaves the last valid pair in use. A changed child record without a parent timestamp cannot be detected mid-read and is picked up at the next rebuild.

Eligible reports have status 100, a visit date through the local day, usable written content and a valid recorded availability date. Old multi-crop blocks retain topic membership in the daily graph even if the block is now inactive. Numeric scores are omitted for retired definitions. The archive includes pseudonymous site and survey keys, field signals, statements, topic links, screened sentences and a per-visit interpretation profile. A profile has comparable measurements, evidence distribution, stages and historical language markers. The compact index includes a historical graph checksum. The subject-level data and both slots stay outside Git and the web root. Restrict filesystem access to authorised staff.

### Optional initial reference

The daily refresh builds `src/MetaGrow.Api/App_Data/References/SurveyObservations.sqlite` from the verified active graph. The file contains pseudonymous keys, dates, crop and application, numerical measurements, controlled topic names and reporting tags. Keep it server-side. Its replacement is atomic and a failed rebuild leaves the last editor file in place. Run the following from the repository root to rebuild just this file from an existing verified snapshot without contacting SQL Server or OpenAI.

```powershell
python -X utf8 tools/MetaGrow.SurveyKnowledge/Next/runtime.py
```

The API publish copies the read-only editor file when present. Both local SurveyCurrent slots, the original graph and the examples stay private. A missing or unreadable reference leaves the current-visit evidence available. The rolling graph includes former test reports and must be kept separate from blind trials.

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
