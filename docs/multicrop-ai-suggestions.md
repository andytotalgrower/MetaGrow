# Banana and multi-crop report suggestions

## Reviewing suggestions on the report

Opening a private **In progress** report or editor with active blocks and eligible blank sections starts a review in the background. Only current survey evidence can trigger drafting. Shared links, print views and surveys at QA or later never start a review. Drafts stay out of printed and shared reports.

1. Check the suggested wording and expand **Supporting survey facts** on each card. **Review suggestions** opens the detailed review on the report, where you can add guidance and regenerate.
2. Use the pencil to edit and the cross to cancel your edit. The bin dismisses a draft without saving anything.
3. The tick **saves the selected wording immediately** and refreshes the report. Multi-crop also offers **Accept all eligible observations**. Key findings and flagged observations need individual approval. Banana observations always require individual approval and banana Key findings stay manual.

The report and editor share one temporary review for the same survey and version during navigation in the same browser session. After a partial report save, outstanding drafts remain available only if their supporting evidence still matches. Switching surveys, reloading the browser or opening another tab can start a new review.

## Using the editor

1. Open **Suggestions** beside Detailed agronomist comments for bananas or Key findings for multi-crop. Manual editing can continue during automatic generation. Existing text takes priority, including text entered during the request. Either legacy banana comment protects the entire observation section. Banana Key findings stay manual. Either multi-crop Key findings entry protects that whole section.
2. Optionally enter **Agronomist guidance** and choose **Regenerate**. Include current priorities or checks that are missing from the field notes. Guidance is temporary. Do not enter contact details or confidential identifiers.
3. Review the source facts, edit the draft lines, accept a section or dismiss it. Banana observations require individual review. Multi-crop **Accept all eligible observations** skips Key Findings, Disease and any section requiring individual confirmation. Verify sightings versus damage, severity, moisture and local exceptions. Enter the actual treatment programme yourself.
4. Accepted text fills empty editor fields only. **Save changes** persists it with the other editor changes. **Submit for QA** uses the same save before the existing workflow transition. Unaccepted proposals never reach the saved report, printing, sharing or QA. Generation and acceptance do not change status.

A normal save ends the review for that version. Request new suggestions explicitly for any remaining gaps. Reloading the editor can generate another draft. An error leaves manual editing available. If the readings, coverage or survey version change after acceptance, recheck the field data before saving. Remove staged suggestions before changing the original coverage, survey date or agronomist. When a review expires or the saved survey changes, preserve any unsaved manual edits before reloading.

## How history informs observations

- Both views use selected field readings, field notes and screened photo captions. A photo caption is a local note. Images, filenames, URLs and earlier report sentences stay out of the request. The optional guidance field is for current facts.
- The read-only lookup selects up to three earlier completed reports at the same property for that crop. It sends only topics also evident now, including whether they were a priority or mentioned for follow-up. It excludes the current survey, visits on or after the survey date, and reports whose recorded availability is on or after that date.
- It ranks earlier surveys of that crop by shared topics, notes, affected blocks, comparable scores, direction, stage, season and application. Up to twelve close visits supply priority counts. Separate per-topic counts describe how agronomists reported comparable patterns when at least five visits qualify. These counts do not measure pest prevalence or confirm a diagnosis.
- A single earlier completed visit within 90 days can supply a matched comparison for the same block. Sample sizes and measurements must be compatible. A rust thrips feeding mark alone cannot support a claim that live insects are present. A decline in a score alone cannot establish control.
- The provider receives controlled topic summaries and counts separately from current evidence IDs. A draft must cite current facts. Reviewers see the supporting evidence and a summary of history use. Missing history allows current-evidence drafting.
- Multi-crop Key findings retain their original instructions and evidence. When both Key findings and observations need drafting, the API runs two independent provider calls concurrently and returns one review. Banana drafting uses one call.

## Evidence and safeguards

- MetaGrow.Api checks the signed-in staff member and **In progress** status. It reloads the saved editor and field sheet. Only selected active blocks and current field definitions contribute. A missing cell or a zero cannot establish absence.
- Multi-crop plant notes use field ID 0. Growth uses the last recorded plant. The latest completed visit in the preceding 90 days must match the property, application and crop. A prior score needs a matching block, plant count, metric, label and scale. Saved action priorities are eligible only for Key findings when all referenced blocks are included.
- Banana scores use a fixed set of fields. Plant medians describe positive entries only. Finger-count exclusions affect finger counts alone. The application leaves earlier finger counts out because the earlier field sheet lacks that visit's exclusions.
- The existing server-side OpenAI adapter, timeouts, no-storage request setting and paid-request limiter are shared with soil reports. Observation requests may also include the history summary described above. Block aliases are resolved locally. Free text is screened for known names and contact details. This cannot reliably remove every identifier in arbitrary prose.
- The API validates the structured response, requested sections, evidence references, aliases and numerical claims. It filters unsupported absences, treatment wording and unsubstantiated live-stage findings. These checks cannot validate every agronomic statement. A person reviews the wording before use.
- Eight-hour protected receipts bind the actor, survey, original sections and source fingerprint. Checks run after generation, before acceptance and before saving. The fingerprint includes field rows and note versions because mobile changes can occur independently of the survey header. Core rechecks the exact version, In Progress status and each accepted section for blank text under the existing transaction lock before it writes or audits an edit. A first mobile upload uses creation time until its first edit.
- Multi-crop uses the existing survey editor storage and audit path. Private API logs record generation and save metadata, including the generation ID, model, prompt version, source hash and edited indicators. No model prompt, raw response or report prose is logged by this feature. Multi-crop has no soil-style immutable report revision history.

## Deployment and verification

Build against the updated ApiModels contracts. Deploy TgsApi.Core first so it recognises the report-only save and checks blank fields under lock. Then deploy MetaGrow.Api followed by MetaGrow.Web. No changes to customer report templates are needed.

The EF migration `20261215045919_AddSurveyKnowledge` creates six tables in MetaGrow SQL Server. Existing deployments can import the last verified survey files once. New installations populate history at the first daily refresh. MetaGrow.Api uses the existing encrypted `TgsApiDbConnectionString` for fixed completed-survey SELECT queries against `totalgs`. It uses the normal MetaGrow application connection for graph storage. There is no SQL release for `totalgs`.

In Production the API checks for a refresh at 05:00 Brisbane time and catches up on a later start. The report and editor read the latest committed observation profiles from MetaGrow. They use current evidence alone when no history is available. No survey SQLite files, ProgramData folder or separate connection setting are required. [Soil examples](historical-soil-recommendations.md) use separate MetaGrow tables and are independent of this job. See [server setup and verification](../tools/MetaGrow.SurveyKnowledge/Next/README.md#server-refresh).

Use the existing soil-report OpenAI configuration in the API host. The refresh makes no OpenAI calls. The API and Web tests use synthetic field data and model responses.
