"""One-time bootstrap from the verified rolling graph. Never open totalgs or expose data on the console."""
import contextlib
import datetime
import json
import os
from pathlib import Path
import subprocess
import sys

_repo=Path(__file__).resolve().parents[2]
_api=_repo/"src/MetaGrow.Api"
_source=_api/"App_Data/References"
sys.path.insert(0,str(_repo/"tools/MetaGrow.SurveyKnowledge/Next"))
os.environ["METAGROW_SURVEY_BUILD"]="rolling"

from graph import emit, linked_examples, project
from build import file_digest
from retrieval import readonly
from audit import verify

def rows(directory,reference,day):
    # Only read the active full-cohort snapshot. Older study exports deliberately exclude held-out surveys.
    with contextlib.ExitStack() as stack:
        graph,library,observations=[stack.enter_context(contextlib.closing(readonly(path))) for path in
            (directory/"SurveyKnowledge.sqlite",directory/"SurveyExamples.sqlite",reference)]
        if observations.execute("PRAGMA integrity_check").fetchone()!=("ok",):
            raise ValueError("Invalid observation library")
        if observations.execute("SELECT * FROM manifest").fetchall()!=[("survey-observations-v1",day)]:
            raise ValueError("Observation library date or format mismatch")
        metadata=dict(graph.execute("SELECT name,value FROM manifest"))
        if metadata["format"]!="survey-current-v1" or metadata["asOf"]!=day:
            raise ValueError("Incorrect source generation")
        profiles=dict(observations.execute("SELECT case_key,profile FROM survey"))
        examples={key:(json.loads(links),json.loads(quotes)) for key,links,quotes in
                  library.execute("SELECT case_key,links,examples FROM library")}
        for key,family,crop,app,site,visited,available,preferred,source,interpretation in graph.execute(
                "SELECT v.*,i.profile FROM visit v JOIN interpretation i USING(case_key) ORDER BY case_key"):
            profile=json.loads(profiles.pop(key))
            interpretation=json.loads(interpretation)
            if profile!=project(interpretation):
                raise ValueError("Observation projection mismatch")
            readings=list(graph.execute("SELECT block,source,topic,qualifier FROM signal WHERE case_key=? ORDER BY 1,2,3,4",(key,)))
            mentions={}
            for ordinal,topic in graph.execute("SELECT ordinal,topic FROM mention WHERE case_key=? ORDER BY ordinal,topic",(key,)):
                mentions.setdefault(ordinal,[]).append(topic)
            statements=[[*s,mentions.get(s[0],[])] for s in graph.execute(
                "SELECT ordinal,section,kind,example FROM statement WHERE case_key=? ORDER BY ordinal",(key,))]
            links,quotes=examples.pop(key,(None,None))
            if (links,quotes)!=linked_examples(crop,readings,statements):
                raise ValueError("Screened examples do not match the graph")
            yield dict(key=key,family=family,crop=crop,site=site,app=app,visited=visited,available=available,
                       preferred=bool(preferred),sourceHash=source,profile=profile,interpretation=interpretation,
                       signals=readings,statements=statements,links=links,examples=quotes)
        if profiles or examples:
            raise ValueError("Unmatched visits in the observation or example library")

def main():
    if sys.argv[1:]!=["check"] and not (len(sys.argv)==3 and sys.argv[1] in ("apply","verify")):
        raise ValueError("Expected check or apply/verify with the built importer DLL")
    root=_source/"SurveyCurrent"
    manifest=json.loads((root/"current.json").read_text())
    day=datetime.date.fromisoformat(manifest["asOf"]).isoformat()
    if manifest["slot"] not in ("a","b"):
        raise ValueError("Invalid active generation")
    directory=root/manifest["slot"]
    for name in ("SurveyKnowledge.sqlite","SurveyExamples.sqlite"):
        if file_digest(directory/name)!=manifest["sha256"][name]:
            raise ValueError("Source checksum mismatch")
    totals=verify(directory/"SurveyKnowledge.sqlite",directory/"SurveyExamples.sqlite",rolling=True)
    if any(manifest["counts"][g]!=[totals[g]["visits"],totals[g]["linked"]] for g in "BM"):
        raise ValueError("Source counts do not match the manifest")
    source=rows(directory,_source/"SurveyObservations.sqlite",day)
    if sys.argv[1]=="check":
        with open(os.devnull,"w") as discard:
            print(day,emit(source,discard))
        return

    # Send verified records directly through a private pipe. A failed read never writes the final checksum.
    dll=Path(sys.argv[2]).resolve(strict=True)
    if dll.name!="MetaGrow.SurveyKnowledgeImport.dll":
        raise ValueError("Unexpected importer")
    with subprocess.Popen(["dotnet",str(dll),sys.argv[1],day],cwd=_api,stdin=subprocess.PIPE,
                          text=True,encoding="utf8") as child:
        with child.stdin as pipe:
            emit(source,pipe)
        if child.wait()!=0:
            raise SystemExit(child.returncode)

if __name__=="__main__":
    main()
