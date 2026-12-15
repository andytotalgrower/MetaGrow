"""Daily read-only snapshot of completed surveys. No network model calls or API writes."""
import datetime
import json
import os
import tempfile
from contextlib import closing
from pathlib import Path

from study import load, receive, save, digest
from patterns import history
from audit import verify
from build import _reference, export, file_digest as sha
from retrieval import compact, readonly
from runtime import publish, _filename

_root=_reference.parent/"SurveyCurrent"
_files=("SurveyKnowledge.sqlite","SurveyExamples.sqlite")

def validate_source(data):
    for g in "BM":
        if not data[g] or data[g]!=data[g+"check"]:
            raise ValueError("Survey versions or completion status changed during refresh")
        if not data[g+"fields"] or not data[g+"prose"]:
            raise ValueError("Incomplete survey extraction")

def counts(graph):
    with closing(readonly(graph)) as conn:
        return {k:v for k,v in conn.execute("SELECT case_key,source_hash FROM visit")}

def current(root):
    # Resolve one immutable generation and verify its file digests before any use.
    meta=load(root/"current.json")
    if meta["slot"] not in ("a","b"):
        raise ValueError("Invalid active slot")
    directory=root/meta["slot"]
    # Server snapshots switch all three files together. Older desktop manifests cover the pair.
    files=(*_files,_filename) if _filename in meta["sha256"] else _files
    for name in files:
        path=directory/name
        if path.resolve().parent!=directory.resolve() or sha(path)!=meta["sha256"][name]:
            raise ValueError("Corrupt current snapshot")
    return meta

def refresh(data,root=_root,*,server_day=None):
    validate_source(data)
    root.mkdir(parents=True,exist_ok=True)
    old=current(root) if (root/"current.json").is_file() else None
    first=old is None
    # Recompute each day so corrected children and reopened reports cannot remain in training.
    profiles=history(data,rolling=True)
    # The API supplies the completed Brisbane schedule slot even if the OS runs in UTC.
    day=(server_day or datetime.date.today()).isoformat()
    with tempfile.TemporaryDirectory(dir=root) as temporary:
        stage=Path(temporary)
        graph,index=[stage/name for name in _files]
        export(data,graph,as_of=day,profiles=profiles)
        compact(graph,index,rolling=True)
        totals=verify(graph,index,rolling=True)
        if any(not part["linked"] for part in totals.values()):
            raise ValueError("Refusing to publish an empty library")
        keys=counts(graph)
        expected={digest([g,r["id"]]) for g in "BM" for r in data[g] if r.get("ver") and r["ver"][:10]>=r["dt"]}
        if keys.keys()!=expected:
            raise ValueError("Ineligible or missing visit")
        previous={} if first else counts(root/old["slot"]/_files[0])
        diff=dict(added=len(keys.keys()-previous.keys()),removed=len(previous.keys()-keys.keys()),
                  revised=sum(keys[k]!=previous[k] for k in keys.keys()&previous.keys()))
        files=_files
        if server_day:
            # Build the editor reference before activation. A failed projection never advances the schedule.
            publish(graph,stage)
            files=(*_files,_filename)
        meta=dict(asOf=day,slot="b" if old and old["slot"]=="a" else "a",
                  sha256={f:sha(stage/f) for f in files},changes=diff,
                  counts={g:[v["visits"],v["linked"]] for g,v in totals.items()})
        # Rotate two bounded slots. A crash before the final atomic manifest replace leaves the old pair active.
        out=root/meta["slot"]
        out.mkdir(exist_ok=True)
        if out.resolve().parent!=root.resolve() or out.resolve()==(root/("b" if meta["slot"]=="a" else "a")).resolve():
            raise ValueError("Unexpected snapshot directory")
        for name in files:
            path=out/name
            if path.is_symlink():
                raise ValueError("Unexpected snapshot link")
            if path.exists():
                path.chmod(0o600)
            os.replace(stage/name,path)
            path.chmod(0o444)
            if sha(path)!=meta["sha256"][name]:
                raise ValueError("Staging verification failed")
        save(stage/"current.json",meta)
        os.replace(stage/"current.json",root/"current.json")
        if current(root)!=meta:
            raise ValueError("Manifest did not validate")
        # Keep the deployable copy independent of the two private rolling slots.
        if not server_day:
            publish(out/_files[0],root.parent if root==_root else root)
        print("Daily library verified",day,meta["counts"],diff)

if __name__=="__main__":
    refresh(receive([g+k for g in "BM" for k in ["check","plant","notes","fields","prose"]]+["Bcomments"]))
