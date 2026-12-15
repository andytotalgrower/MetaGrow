"""Offline MetaGrow reference export. Raw records travel only via the private process pipe."""
import collections
import hashlib
import json
import os
import sys
from pathlib import Path

from topics import character, numeric_topics, quotation, sentences, topics

_here = Path(__file__).resolve().parent
_study = _here.parents[1] / "artifacts" / "survey-knowledge"
# Frozen experiments are separate from the live SQL Server graph and never enter the API tree.
_reference = _study / "SurveyKnowledge.sqlite"
# The published daily builder never receives the study's frozen survey identifiers.
_server = os.environ.get("METAGROW_SURVEY_BUILD") == "rolling"
_plan = {} if _server else json.loads((_here / "evaluation.json").read_text())
_targets = {(family, id_) for arm in _plan.values() for family, ids in arm.items() for id_ in ids}

def digest(value):
    return hashlib.sha256(json.dumps(value, sort_keys=True, ensure_ascii=False).encode()).hexdigest()

def file_digest(path):
    # Stream checksums so a server refresh does not need an additional graph-sized allocation.
    with path.open("rb") as stream:
        return hashlib.file_digest(stream,"sha256").hexdigest()

def receive(required):
    data = {}
    for line in sys.stdin.buffer:
        entry = json.loads(line.decode("utf-8-sig"))
        label = entry["label"]
        if label in data:
            raise ValueError("Duplicate input batch")
        data[label] = entry["rows"]
    if not {"B","M","complete",*required} <= data.keys():
        raise ValueError("Incomplete extraction")
    return data

def cases(data, library=False, *, rolling=False):
    grouped = {}
    for family in ("B","M"):
        for record in data[family]:
            key = (family,record["id"])
            if key in grouped or (library and not rolling and key in _targets):
                raise ValueError("Duplicate or held-out report")
            grouped[key] = dict(record, family=family, fields=[], notes=[], prose=[])
        for kind, batch in (("fields","fields"),("notes","plant"),("notes","notes"),("prose","prose"),("prose","comments")):
            for row in data.get(family + batch, []):
                case = grouped.get((family,row["id"]))
                if case is None:
                    raise ValueError("Source changed during extraction")
                case[kind].append(row)
    if not library and grouped.keys() != _targets:
        raise ValueError("Blind set changed")
    return grouped

def signals(case):
    # Blocks are visit-local. An observed note is local evidence, never a farm-wide inference.
    result = set()
    included = {r["b"] for r in case["fields"]}
    for row in case["fields"]:
        for topic in numeric_topics(case["family"], row):
            result.add((row["b"],"reading",topic,"measured"))
    for row in case["notes"]:
        if row["b"] not in included:
            continue
        for sentence in sentences(row.get("note")):
            for topic in topics(sentence):
                result.add((row["b"],row["kind"],topic,character(sentence)))
    return result

def export(data, dest, *, as_of=None, profiles=None):
    # Only the dedicated rolling exporter supplies a date. A study always keeps its frozen exclusions.
    rolling=as_of is not None
    grouped = cases(data, True, rolling=rolling)
    if not grouped:
        raise ValueError("No cases")
    # A new offline file only. Never migrate or replace an existing application database.
    dest.parent.mkdir(parents=True,exist_ok=True)
    dest.touch(exist_ok=False)
    # Only the frozen offline experiment still uses SQLite.
    import sqlite3
    db = sqlite3.connect(dest)
    try:
        db.executescript("""
        PRAGMA foreign_keys=ON;
        PRAGMA temp_store=MEMORY;
        CREATE TABLE visit(case_key TEXT PRIMARY KEY, family TEXT, crop TEXT, application INTEGER,
          site TEXT, visited TEXT, available TEXT, preferred INTEGER, source_hash TEXT) WITHOUT ROWID;
        CREATE TABLE signal(case_key TEXT REFERENCES visit, block INTEGER, source TEXT, topic TEXT, qualifier TEXT,
          PRIMARY KEY(case_key,block,source,topic,qualifier)) WITHOUT ROWID;
        CREATE TABLE statement(case_key TEXT REFERENCES visit, ordinal INTEGER, section TEXT, kind TEXT,
          example TEXT, PRIMARY KEY(case_key,ordinal)) WITHOUT ROWID;
        CREATE TABLE mention(case_key TEXT, ordinal INTEGER, topic TEXT, PRIMARY KEY(case_key,ordinal,topic),
          FOREIGN KEY(case_key,ordinal) REFERENCES statement) WITHOUT ROWID;
        CREATE TABLE manifest(name TEXT PRIMARY KEY, value TEXT) WITHOUT ROWID;
        CREATE INDEX visit_match ON visit(family,crop,available);
        CREATE INDEX mentions_by_topic ON mention(topic,case_key);
        CREATE INDEX signals_by_topic ON signal(topic,case_key);
        -- Same topic within the same visit is a candidate link, never evidence of block attribution.
        CREATE VIEW paired AS SELECT DISTINCT m.case_key,m.ordinal,m.topic,s.source FROM mention m
          JOIN signal s ON m.case_key=s.case_key AND m.topic=s.topic WHERE s.qualifier<>'decision';
        """)
        for (family, identifier), case in sorted(grouped.items()):
            if not case.get("ver") or case["ver"][:10] < case["dt"]:
                continue
            casekey = digest([family,identifier])
            preferred = any(row.get("preferred")==1 for row in case["prose"])
            db.execute("INSERT INTO visit VALUES(?,?,?,?,?,?,?,?,?)", (
                casekey,family,case["crop"],case.get("app"),digest(["site",case["farm"]]),
                case["dt"],case["ver"][:10],int(preferred),digest(case)))
            index = {key:i+1 for i,key in enumerate(sorted({r["b"] for r in case["fields"]}))}
            db.executemany("INSERT INTO signal VALUES(?,?,?,?,?)", (
                (casekey,index[b],src,topic,q) for b,src,topic,q in sorted(signals(case))))
            j = 0
            for row in case["prose"]:
                for section in "KHPDSC":
                    for sentence in sentences(row.get(section)):
                        j += 1
                        terms = topics(sentence)
                        # C is the separate banana programme. Count, but never release, its prose.
                        safe = sentence if section!="C" and terms and quotation(sentence) else None
                        db.execute("INSERT INTO statement VALUES(?,?,?,?,?)",
                                   (casekey,j,section,character(sentence),safe))
                        db.executemany("INSERT INTO mention VALUES(?,?,?)",
                                       ((casekey,j,t) for t in sorted(terms)))
        if rolling:
            # Profiles hold comparable measurements and reporting patterns. They are never copied into the API.
            db.execute("CREATE TABLE interpretation(case_key TEXT PRIMARY KEY REFERENCES visit, profile TEXT) WITHOUT ROWID")
            db.executemany("INSERT INTO interpretation VALUES(?,?)",
                           ((p["key"],json.dumps(p,separators=(",",":"))) for p in profiles))
            if db.execute("SELECT count(*) FROM visit").fetchone()!=db.execute("SELECT count(*) FROM interpretation").fetchone():
                raise ValueError("Incomplete rolling profiles")
        db.executemany("INSERT INTO manifest VALUES(?,?)",[
            ("format","survey-current-v1" if rolling else "survey-knowledge-v1"),
            ("excluded",digest([] if rolling else _plan)),("asOf",as_of or "2026-12-15"),
            ("input_rows",json.dumps({k:len(v) for k,v in data.items()})),
            ("rules",hashlib.sha256((_here/"topics.py").read_bytes()).hexdigest())])
        db.commit()
        if db.execute("PRAGMA integrity_check").fetchone()!=("ok",) or db.execute("PRAGMA foreign_key_check").fetchone():
            raise ValueError("Invalid export")
        for family in ("B","M"):
            print(family,db.execute("""SELECT count(*), count(distinct crop),count(distinct site),sum(preferred),
              sum(exists(select 1 from signal s where s.case_key=v.case_key)),
              sum(exists(select 1 from statement s where s.case_key=v.case_key and example is not null))
              FROM visit v WHERE family=?""",(family,)).fetchone())
    finally:
        db.close()
    dest.chmod(0o444)
    print("Verified",dest.name,dest.stat().st_size,file_digest(dest))

if __name__ == "__main__":
    export(receive(["Bprose","Bcomments","Mprose","Bplant","Mplant","Bnotes","Mnotes","Bfields","Mfields"]),
           _reference if len(sys.argv)==1 else Path(sys.argv[1]))
