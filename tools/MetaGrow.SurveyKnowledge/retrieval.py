"""Create the small MetaGrow retrieval index and select strictly earlier references."""
import collections
import hashlib
import json
import re

from build import _plan, _reference, _targets, digest, file_digest
from topics import quotation
from screening import suitable

_compact = _reference.with_name("SurveyExamples.sqlite")
_crops = re.compile(r"\b(lemons?|limes?|citrus|macadamias?|lychees?|avocados?|mango(?:e?s)?|bananas?|nuts?)\b", re.I)

def appropriate(text, crop):
    allowed = {"Citrus":{"lemon","lime","citrus"}, "Macadamia":{"macadamia","nut"},
               "Banana":{"banana"},"Avocado":{"avocado"},"Mango":{"mango","mangoe"},"Lychee":{"lychee"}}
    return quotation(text) and all(w.lower().rstrip("s") in allowed.get(crop,set()) or crop=="Mixed Tree Crops"
                                  for w in _crops.findall(text))

def readonly(path):
    import sqlite3
    conn = sqlite3.connect(path.resolve().as_uri()+"?mode=ro",uri=True)
    conn.execute("PRAGMA query_only=ON")
    conn.execute("PRAGMA trusted_schema=OFF")
    return conn

def compact(source, destination, *, rolling=False):
    # The reference file is an immutable projection of the extraction. No need for graph-server infrastructure.
    db = readonly(source)
    # Keep the all-completed library ineligible for blinded tests, including those from earlier studies.
    excluded = set() if rolling else {digest([g,i]) for g,i in _targets}
    cohort=digest([] if rolling else _plan)
    if dict(db.execute("SELECT * FROM manifest"))["excluded"] != cohort:
        raise ValueError("Holdout mismatch")
    destination.parent.mkdir(parents=True, exist_ok=True)
    destination.touch(exist_ok=False)
    import sqlite3
    out = sqlite3.connect(destination)
    try:
        out.executescript("""
        CREATE TABLE library(case_key TEXT PRIMARY KEY, family TEXT, crop TEXT, app INT, site TEXT,
          visited TEXT, available TEXT, preferred INT, links TEXT, examples TEXT) WITHOUT ROWID;
        CREATE INDEX earlier ON library(family, crop, available);
        CREATE TABLE manifest(name TEXT PRIMARY KEY,value TEXT) WITHOUT ROWID;
        """)
        field = collections.defaultdict(lambda: collections.defaultdict(set))
        for key,src,topic in db.execute("SELECT DISTINCT case_key,source,topic FROM signal WHERE qualifier<>'decision'"):
            field[key][topic].add(src)
        links = collections.defaultdict(lambda: collections.defaultdict(set))
        quotes = collections.defaultdict(set)
        query = """SELECT m.case_key,m.topic,s.section,s.example,v.crop FROM mention m
                   JOIN statement s USING(case_key,ordinal) JOIN visit v USING(case_key)
                   WHERE s.kind<>'decision' AND s.section<>'C'"""
        for key,topic,section,sentence,crop in db.execute(query):
            if topic not in field[key]:
                continue
            links[key][topic].add(section)
            if sentence and appropriate(sentence,crop):
                quotes[key].add((topic,section,sentence))
        for row in db.execute("SELECT case_key,family,crop,application,site,visited,available,preferred FROM visit ORDER BY case_key"):
            key = row[0]
            if key in excluded:
                raise ValueError("Held-out visit in source")
            if links[key]:
                paired = {topic:["".join(sorted(sec)), sorted(field[key][topic])] for topic,sec in sorted(links[key].items())}
                out.execute("INSERT INTO library VALUES(?,?,?,?,?,?,?,?,?,?)",
                            (*row,json.dumps(paired),json.dumps(sorted(quotes[key]))))
        out.executemany("INSERT INTO manifest VALUES(?,?)",[
            # Use the same streamed graph digest checked by the verifier.
            ("source",file_digest(source)),
            ("excluded",cohort),("format","survey-examples-v1")])
        out.commit()
        if out.execute("PRAGMA integrity_check").fetchone()!=("ok",):
            raise ValueError("Invalid library")
        print(out.execute("""SELECT family,count(*),count(distinct crop),sum(preferred),
            sum(examples<>'[]'),sum(preferred=1 and examples<>'[]') FROM library GROUP BY family""").fetchall())
    finally:
        out.close()
        db.close()
    destination.chmod(0o444)
    print("Verified",destination.name,destination.stat().st_size,file_digest(destination))

def match(db, case, evidence):
    # Eligibility is date-strict, including the date the final wording became available.
    # Retriever sees the same screened signals as all controls, never withheld notes or outcomes.
    sources = collections.defaultdict(set)
    for _,kind,topic,qualifier in evidence:
        if qualifier!="decision":
            sources[topic].add(kind)
    peers, examples = [], {}
    selected_site = digest(["site",case["farm"]])
    family,crop,cutoff = case["family"],case["crop"],case["dt"]
    query = """SELECT case_key,crop,app,site,visited,available,preferred,links,examples
        FROM library WHERE family=? AND available<? AND visited<? AND (crop=? OR preferred=1)
        ORDER BY visited DESC,case_key"""
    for key,category,app,site,visited,available,preferred,raw,quotes in db.execute(query,(family,cutoff,cutoff,crop)):
        if key==digest([family,case["id"]]) or max(visited,available)>=cutoff:
            raise ValueError("Invalid historical context")
        data = json.loads(raw)
        common = sources.keys() & data.keys()
        if not common:
            continue
        # Shared notes and captions get priority over routine scores. Same property is a tiebreaker.
        def weight(topic):
            channels = sources[topic] & set(data[topic][1])
            return 1 + 2*bool(sources[topic]-{"reading"}) + 2*bool(channels-{"reading"}) + ("K" in data[topic][0])
        points = sum(weight(t) for t in sorted(common))
        if category==crop:
            peers.append(((points,site==selected_site,app==case.get("app"),visited,key),
                          key,visited,available,[(t,data[t][0],weight(t)) for t in sorted(common)]))
        # For unmatched crops, only use neutral language from verified preferred-author reports.
        for topic,section,excerpt in json.loads(quotes):
            if topic not in common or (category!=crop and (not preferred or _crops.search(excerpt))):
                continue
            score = (preferred,category==crop,weight(topic),points,visited,key)
            if excerpt not in examples or score>examples[excerpt][0]:
                examples[excerpt]=(score,key,visited,available,topic,section,excerpt)
    result, used, seen = [], [], set()
    for _,key,visited,available,items in sorted(peers, reverse=True):
        fresh = [item for item in sorted(items,key=lambda x:(-x[2],x[0])) if item[0] not in seen]
        if not fresh:
            continue
        for topic,sections,_ in fresh[:3]:
            result.append({"topic":topic,"sections":list(sections)})
            seen.add(topic)
        used.append([key,visited,available,"linked"])
        if len(used)>=5 or len(result)>=9:
            break
    style, represented = [], set()
    for score,key,visited,available,topic,section,excerpt in sorted(examples.values(),reverse=True):
        if topic in represented or any(x[0]==key and x[-1]!="linked" for x in used):
            continue
        style.append({"section":section,"example":excerpt})
        represented.add(topic)
        used.append([key,visited,available,"preferred" if score[0] else "other"])
        if len(style)==4:
            break
    # Apply the outbound veto at the retrieval boundary as well. Drop ambiguous
    # imperatives without substituting lower-ranked examples after review.
    return result,[item for item in style if suitable(item["example"])],used

if __name__=="__main__":
    compact(_reference,_compact)
