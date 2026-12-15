# MetaGrow survey knowledge study

See [the follow-up study and daily refresh](Next/README.md) for phases 4–7. The original two SQLite files remain frozen for the work described below. The current graph is a separate, rotating snapshot.

This directory covers historical extraction, a read-only reference library and a four-version retrospective experiment. It does not register services in the API, change the editor, alter QA, save suggestions or schedule a job. It uses the same deployment pattern as the soil reference export. The files are installation-local. The API project only explicitly publishes its soil seed.

## Findings from 15 December 2026

The historical library contained 659 banana and 7,927 multi-crop reports after excluding 64 test visits. The compact index retained 501 and 7,468 respectively. All 256 drafts returned successfully. These are counts of key findings with **at least partial** agreement in a shuffled AI review. The banana unit is a single finding. The multi-crop unit is the combined key findings section per survey.

| Sample | Base | Revised | Graph | Graph + style |
| --- | ---: | ---: | ---: | ---: |
| 12 independent banana | 17/47 | 21/47 | 24/47 | 20/47 |
| 8 original banana | 11/35 | 17/35 | 16/35 | 17/35 |
| 28 independent multi-crop | 14/28 | 13/28 | 13/28 | 13/28 |
| 16 original Anthony Dove multi-crop | 5/16 | 4/16 | 4/16 | 1/16 |

The graph alone had no close key matches. Only three ratings across all versions were close, including the same banana finding in two drafts. The trial excluded management instructions and prioritised evidence that could be shared safely. Its scores cannot establish overall report accuracy. The independent changes in mean topic F1 from Revised to Graph were +5.9 points for banana and +1.5 for multi-crop. Both exploratory 95% intervals included zero.

Keep this offline. Have agronomists assess observation sections separately. The style version still used score language in 30 of 42 comparable observations against zero for the preferred author. Test explicit capture of inspection priorities, crop stage and block exceptions. Preserve management decisions for the agronomist.

## Data and interpretation

The fixed extract covers completed records through 15 December 2026. It uses status 100, written banana key findings and multi-crop reports with at least one populated report section. It omits administrative fields and binary media. The extraction reads totalgs via the existing TgsApi connection and performs only fixed SELECTs. Private text is piped directly to Python. Never print, redirect or log the raw extract. The historical database retains hashes, compact field and report topic associations, dates, lexical flags and screened example sentences. Treat the local files and the comparison as internal data. A site hash is pseudonymous, not an access control.

The graph has four kinds of records.

| Table | Meaning |
| --- | --- |
| visit | Survey family, crop, application, pseudonymous site, source fingerprint, visit and availability dates and verified preferred-author flag |
| signal | A visit-local block, field source, topic and lexical qualifier |
| statement | Section, ordinal, lexical category and optional screened sentence |
| mention | Topic attached to an agronomist statement |

The paired view joins the two sides by survey and topic. This is an association. It does not establish which plant, reading or block motivated a report-wide decision. Ambiguous text can be indexed as a topic without being eligible to quote. Raw quantities are kept out of historical examples. The matching index prioritises current notes and captions over routine readings, with ties resolved by site, application and recency. It does not infer thresholds or match precise score distributions. Negative, uncertain and management wording requires care. The lexical categories are imperfect and are not agronomic labels.

A prior must have both a visit date and a recorded modification date before the target day. This is a conservative availability proxy. The survey stores do not have the same immutable approval snapshots as soil reports. Later changes to individual readings and captions can be impossible to reconstruct. The export is a point-in-time study. Use the review gate for every outbound pack. Never supply stored sentences directly to a model. A few phrases in the candidate library are screened out at retrieval or review.

## Reproduction

Run from the MetaGrow repository root using PowerShell 7, .NET 10 build support, a built sibling TgsApi.Core Debug net10.0 output and Python 3.11+ with the standard library. Use a private workspace. Existing connection settings are loaded from the local environment. Never store a key in these files. Use a clean study directory for a new experiment. Outputs are created exclusively and are not overwritten.

```powershell
$tool = 'tools/MetaGrow.SurveyKnowledge'
$study = 'artifacts/survey-knowledge'
$OutputEncoding = [Text.UTF8Encoding]::new($false)
python -X utf8 -m unittest discover -s $tool -v
dotnet build "$tool/MetaGrow.SurveyKnowledge.csproj" --artifacts-path "$study/build"
```

For a fresh private workspace without the reference files, create the two read-only files under the existing ignored MetaGrow reference directory. The frozen exclusion list in evaluation.json applies at extraction and selection. Use a new staged pair of files for any future refresh. Keep the old pair until the replacement passes the integrity, provenance and selection checks. No database or library refresh is triggered by ordinary report viewing.

```powershell
& "$tool/Read-Surveys.ps1" -Mode Library | python -X utf8 "$tool/build.py"
python -X utf8 "$tool/retrieval.py"
& "$tool/Read-Surveys.ps1" -Mode Cases | python -X utf8 "$tool/prepare.py"
python -X utf8 "$tool/review.py"
python -X utf8 "$tool/audit.py"
```

The two default filenames are SurveyKnowledge.sqlite and SurveyExamples.sqlite. A separate candidate can be produced by passing a new path to build.py and calling retrieval.compact with that source and a new destination. The audit.verify function accepts the two candidate paths. No in-place database migration is needed. The original experiment excludes the same 64 reports permanently. A different test cohort requires a new evaluation plan, date review, re-extraction and new blinded grades.

Before any paid calls, independently review the actual wording, field labels, crops and quotations in reviewed.json. The SHA-256 protects against changes after review. Only the local pack has slot IDs. The service receives the current object plus the appropriate references for that version. The runner uses the existing MetaGrow OpenAiResponseService with storage disabled and the current multi-crop validator. No web host starts. Locally saved de-identified drafts under artifacts support auditing, they are never copied into survey records.

```powershell
$runner = "$study/build/bin/MetaGrow.SurveyKnowledge/debug/MetaGrow.SurveyKnowledge.dll"
# Supply the digest recorded during independent review. Check has no service calls.
dotnet $runner check "$study/reviewed.json" $reviewedDigest "$study/responses"
```

The send mode has the same arguments as check. It issues paid external requests and was used only for this approved study. It creates a claim before each request and resumes only with matching input fingerprints. A claim without a result means the outcome is unknown. Reconcile it before considering a retry. Empty sections and validator rejections stay in the results.

## Scoring

The Review directory contains the study-specific shuffled scores and short review notes. For a new run, assign new marks from the actual output, in the presentation order defined by measure.order. Do not reuse these grades for another generation. One character per banana finding or combined multi-crop key section gives close (f), partial (p) or missed (m). Include all versions, even blanks. No treatment credit is given for identifying a different pest or routine score. Keep the full reference reports local. The scoring command rechecks completion and timestamps before using the answers.

```powershell
python -X utf8 "$tool/audit.py"
& "$tool/Read-Surveys.ps1" -Mode Cases | python -X utf8 "$tool/verify_inputs.py"
& "$tool/Read-Surveys.ps1" -Mode Score | python -X utf8 "$tool/measure.py"
python -X utf8 "$tool/render.py" "$study/comparison.html"
```

The report template includes case-specific conclusions. The renderer checks the digest of the screened inputs, saved drafts, metrics and marks before using them. Update the conclusions, the grades and the reviewed digest together for any future comparison.

The dictionary diagnostic compares distinct topics in the same section. It recognises only the defined vocabulary. A term match can still have the wrong polarity, location or severity. A correct additional detail may be absent from the agronomist reference. The paired intervals are exploratory and do not account for similarity between different properties managed by one agronomist. The preferred-author style version also includes an extra writing instruction. It cannot isolate the author’s influence alone.

The follow-up covers phases 4–7 offline. Before live use, recheck source eligibility on refresh, exclude withdrawn or superseded examples, retain provenance, preserve In Progress gating, restrict acceptance to blank sections and keep treatment choices with the agronomist.
