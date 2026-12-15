"""Produce the bounded, prose-free reference for the MetaGrow observation service."""
import json
import os
from pathlib import Path
import re
import sqlite3
from tempfile import TemporaryDirectory
from contextlib import closing

from study import digest
from topics import _terms
from retrieval import readonly

_format="survey-observations-v1"
_filename="SurveyObservations.sqlite"
_banana={"se","ypc","bpc","ler","stem","mite","speck","moisture","prod","topHand","bottomHand","scab"}
_tags={"K","H","P","D","S","local","trend","broad","follow-up"}

def project(profile):
    # The matching key is the field definition and sampling size. Do not ship the original labels,
    # field notes, historical sentences, author flags or any grower-facing comments.
    signals={}
    for topic,(note,spread,direction,values) in profile["features"].items():
        if topic not in _terms:
            continue
        numbers={}
        for key,x in values.items():
            match=re.match(r"^\((\d+), (\d+), ",key)
            if match:
                numbers[match[1]+":"+match[2]]=x
            elif key in _banana:
                numbers[key]=x
        signals[topic]=dict(Note=note,Spread=spread,Direction=direction,Values=numbers)
    links={k:sorted(_tags.intersection(v)) for k,v in profile["links"].items() if k in _terms}
    return json.dumps(dict(Signals=signals,Links=links),separators=(",",":"),allow_nan=False)

def publish(graph,folder):
    # Build beside the destination so a verified file can be switched into place atomically.
    target=folder/_filename
    if target.is_symlink():
        raise ValueError("Invalid survey runtime destination")
    with TemporaryDirectory(dir=folder) as staging:
        dbpath=Path(staging)/_filename
        with closing(readonly(graph)) as source, closing(sqlite3.connect(dbpath)) as db:
            meta=dict(source.execute("SELECT name,value FROM manifest"))
            if meta.get("format")!="survey-current-v1" or meta.get("excluded")!=digest([]):
                raise ValueError("Only a verified all-completed snapshot can be projected")
            db.executescript("""
                CREATE TABLE manifest(format TEXT PRIMARY KEY, as_of TEXT);
                CREATE TABLE survey(case_key TEXT PRIMARY KEY, family TEXT, crop TEXT, site TEXT,
                  app INTEGER, visited TEXT, available TEXT, profile TEXT) WITHOUT ROWID;
                CREATE INDEX crop_date ON survey(family,crop,visited,available);
            """)
            db.execute("INSERT INTO manifest VALUES(?,?)",(_format,meta["asOf"]))
            rows=source.execute("""SELECT v.case_key,v.family,v.crop,v.site,v.application,v.visited,v.available,i.profile
                            FROM visit v JOIN interpretation i USING(case_key) ORDER BY v.case_key""")
            db.executemany("INSERT INTO survey VALUES(?,?,?,?,?,?,?,?)",
                           ((*row[:-1],project(json.loads(row[-1]))) for row in rows))
            db.commit()
            total=db.execute("SELECT count(*) FROM survey").fetchone()[0]
            if not total or total!=source.execute("SELECT count(*) FROM visit").fetchone()[0] or db.execute("PRAGMA integrity_check").fetchone()!=("ok",):
                raise ValueError("Incomplete survey runtime projection")
        # Windows requires clearing the destination attribute before replacement.
        if target.exists():
            target.chmod(0o600)
        try:
            os.replace(dbpath,target)
        finally:
            if target.exists():
                target.chmod(0o444)
        print("Verified observation reference",total,target.stat().st_size)

if __name__=="__main__":
    from refresh import current, _root
    publish(_root/current(_root)["slot"]/"SurveyKnowledge.sqlite",_root.parent)
