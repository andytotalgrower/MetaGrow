# Import an existing survey graph into MetaGrow

This is a one-time conversion for a database with no survey graph. The API uses SQL Server for subsequent refreshes. An installation that already has a successful row in `SurveyKnowledgeRefreshes` needs no import.

The importer reads the verified rolling graph and examples identified by `src/MetaGrow.Api/App_Data/References/SurveyCurrent/current.json`, plus the matching `SurveyObservations.sqlite` in the parent directory. Keep those files private until verification completes. The older blind study files exclude some visits and cannot be used here.

From the repository root, validate the source and build the private tool.

```powershell
python -B -X utf8 tools/MetaGrow.SurveyKnowledgeImport/import_sql.py check
dotnet build tools/MetaGrow.SurveyKnowledgeImport/MetaGrow.SurveyKnowledgeImport.csproj --artifacts-path artifacts/knowledge-sql
$importer = 'artifacts/knowledge-sql/bin/MetaGrow.SurveyKnowledgeImport/debug/MetaGrow.SurveyKnowledgeImport.dll'
```

With database change approval, use the API's configured MetaGrow connection. The command refuses unrelated pending migrations and only permits the `metagrow` database. It runs independently of the application host, totalgs and OpenAI. The import checks the source digests, observation profiles and linked examples, streams the graph through a private pipe, and checks all relationships before committing. It then reads every SQL record back for comparison. A connection failure after commit can be checked by running the verification command separately.

```powershell
python -B -X utf8 tools/MetaGrow.SurveyKnowledgeImport/import_sql.py apply $importer
python -B -X utf8 tools/MetaGrow.SurveyKnowledgeImport/import_sql.py verify $importer
```

Run verification before a later daily refresh changes the graph. The source files can be retired after a successful comparison. See [server refresh](../MetaGrow.SurveyKnowledge/Next/README.md#server-refresh) for release instructions.
