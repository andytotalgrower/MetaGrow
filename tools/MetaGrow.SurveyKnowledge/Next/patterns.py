"""Learn from the survey material only. No raw answers, staff, notes or block names persist."""
import collections
import datetime
import gzip
import json
import re
import statistics
import sys

from study import _work, _study, panel, load, save, digest, receive
from prepare import banana, multi, screen
from topics import topics, character, sentences, quotation
from screening import suitable
from retrieval import appropriate

# Reuse the study vocabulary for model inputs. Separate report-level patterns from block claims.
_ignored={"pests","disease","deficiency"}
_stage={"flowering","fruit set","flush","harvest","bunch initiation","ratoon","nurse suckers"}
_fields={"se":"Sigatoka","ypc":"visible spot","bpc":"visible spot","ler":"leaf emergence",
         "stem":"stem decay","mite":"red spider mite","speck":"speckle","moisture":"moisture",
         "prod":"bunch size","topHand":"finger counts","bottomHand":"finger counts","scab":"scab moth"}
_qualifiers={
    "trend":r"\b(?:increas\w*|decreas\w*|compar\w*|higher|lower|last (?:visit|survey)|improv\w*|declin\w*|wors\w*|reduc\w*)\b",
    "local":r"\b(?:block\w*|patch\w*|isolated|localised|except\w*|particularly|mainly|some areas?)\b",
    "broad":r"\b(?:widespread|across|throughout|most|overall|generally|all blocks)\b",
    "follow-up":r"\b(?:still|continue\w*|ongoing|remains?|monitor\w*|follow.up|watch\w*|persist\w*|again)\b",
    "stage":r"\b(?:flower\w*|flush\w*|harvest\w*|pick\w*|fruit set|bunch initiation|matur\w*)\b",
    "score":r"\bscor(?:e|es|ed|ing)\b",
    "contrast":r"\b(?:except\w*|although|but|however|whereas|apart from)\b",
    "numbers":r"\d",
    "uncertain":r"\b(?:possible|suspect\w*|may|could|appears?|likely)\b"
}

def collect(data,training,rolling=False):
    targets={} if rolling else panel()
    groups={}
    if not training and any(k.endswith(("prose","comments")) for k in data):
        raise ValueError("Test answers in evidence pipe")
    for g in "BM":
        for row in data[g]:
            key=(g,row["id"])
            if (key in targets)==training or key in groups:
                raise ValueError("Invalid test boundary")
            groups[key]=dict(row,family=g,fields=[],notes=[],prose=[],prior=[])
        for field,batch in (("fields","fields"),("notes","plant"),("notes","notes"),
                            ("prior","prior"),("prose","prose")):
            for row in data.get(g+batch,[]):
                groups[g,row["id"]][field].append(row)
    if not training and groups.keys()!=targets.keys():
        raise ValueError("Incomplete or changed panel")
    return groups

def signature(c):
    return dict(key=digest([c["family"],c["id"]]),family=c["family"],site=digest(["site",c["farm"]]),
                crop=c["crop"],app=c["app"],dt=c["dt"],available=c["ver"][:10])

def profile(c,notes,prior):
    # Use only positive reported scores, never infer absences. Group repeated plants within each block.
    def readings(rows):
        numbers=collections.defaultdict(list)
        for row in rows:
            if c["family"]=="B":
                for label,topic in _fields.items():
                    x=row.get(label)
                    if isinstance(x,(float,int)) and x>0:
                        numbers[topic,label,row["b"]].append(x)
            elif (row.get("score") or 0)>0:
                for topic in topics(row["label"])-_ignored:
                    numbers[topic,(row["param"],row["plants"],row["label"],row["grp"]),row["b"]].append(row["score"])
        return numbers
    old=readings(prior)
    blocks={r["b"] for r in c["fields"]}
    footprint=collections.defaultdict(set)
    annotated=set()
    values=collections.defaultdict(lambda: collections.defaultdict(list))
    changes=collections.defaultdict(list)
    for (t,label,b),nums in readings(c["fields"]).items():
        footprint[t].add(b)
        values[t][str(label)].append(statistics.median(nums))
        other=old.get((t,label,b))
        if other and len(other)==len(nums):
            diff=statistics.median(nums)-statistics.median(other)
            changes[t].append((diff>0)-(diff<0))
    for row in c["fields"]:
        if row.get("rt") in ("P","M"):
            footprint["rust thrips"].add(row["b"])
    for note in notes:
        if note["b"] in blocks:
            for t in topics(note["note"])-_ignored:
                annotated.add(t)
                footprint[t].add(note["b"])
    result={}
    for t,ids in sorted(footprint.items()):
        # Only a matching feature for retrieval. A net change is never presented as field evidence.
        shifts=changes[t]
        direction="unpaired" if not shifts else ("up" if sum(shifts)>0 else "down" if sum(shifts)<0 else "mixed/flat")
        spread="single" if len(ids)==1 else ("majority" if len(ids)>len(blocks)/2 else "several")
        result[t]=[t in annotated,spread,direction,{k:statistics.median(v) for k,v in values[t].items()}]
    return result

def flag(text):
    return [k for k,pattern in _qualifiers.items() if re.search(pattern,text,re.I)]

def report(c):
    # Never pass through prescriptions, report-wide claims or previous measurements in the candidate quotes.
    links=collections.defaultdict(set)
    examples=[]
    style=[]
    for row in c["prose"]:
        for section in "KHPDS":
            part=row.get(section) or ""
            clauses=list(sentences(part))
            if not clauses:
                continue
            if row.get("preferred"):
                style.append([section,len(part.split()),[len(s.split()) for s in clauses],flag(part)])
            for phrase in clauses:
                terms=topics(phrase)-_ignored
                kind=character(phrase)
                for t in terms:
                    # Keep decision topics locally for validation, outside suggestion history.
                    if kind!="decision":
                        links[t].add(section)
                        links[t].update(x for x in flag(phrase) if x in ("local","broad","trend","follow-up"))
                if terms and quotation(phrase) and suitable(phrase) and appropriate(phrase,c["crop"]):
                    examples.append([section,phrase,sorted(terms)])
    return dict(links={k:sorted(v) for k,v in sorted(links.items())},style=style,
                preferred=any(x.get("preferred")==1 for x in c["prose"]),examples=examples)

def history(data,*,rolling=False):
    rows=collect(data,True,rolling)
    earlier=collections.defaultdict(list)
    library=[]
    # Same property, crop and application only. Date available must precede the next visit.
    for c in sorted(rows.values(),key=lambda r:(r["dt"],r["id"])):
        if not c.get("ver") or c["ver"][:10]<c["dt"]:
            continue
        item=signature(c)
        site=earlier[item["site"],item["crop"],item["family"],item["app"]]
        start=(datetime.date.fromisoformat(c["dt"])-datetime.timedelta(days=90)).isoformat()
        previous=next((r for r in reversed(site) if start<=r["dt"]<c["dt"] and r["ver"][:10]<c["dt"]),None)
        notes=[{**r,"note":s} for r in c["notes"] if (s:=screen(r["note"])) and suitable(s)]
        item.update(features=profile(c,notes,previous["fields"] if previous else []),**report(c))
        library.append(item)
        site.append(c)
    for g in "BM":
        part=[r for r in library if r["family"]==g]
        print(g,"history",len(part),"with profiles",sum(bool(r["features"]) for r in part),
              "preferred",sum(r["preferred"] for r in part),"candidate quotes",sum(len(r["examples"]) for r in part))
    if rolling:
        return library
    with gzip.open(_work/"profiles.json.gz","xt",encoding="utf8") as out:
        json.dump(library,out,separators=(",",":"))

def fields(data,recheck=False):
    held=panel()
    old=load(_study/"input-local.json")
    samples={}
    for key,c in collect(data,False).items():
        k=held[key]
        if not c["fields"]:
            raise ValueError("No active readings "+k)
        aliases={b:f"[B{i+1}]" for i,b in enumerate(sorted({r["b"] for r in c["fields"]}))}
        kept=[{**r,"note":s} for r in c["notes"] if r["b"] in aliases and (s:=screen(r["note"])) and suitable(s)]
        args=c["fields"],kept,aliases,c["prior"]
        current=banana(*args) if k.startswith("B") else multi(c["crop"],*args)
        original={name:v for name,v in c.items() if name!="prior"}
        fingerprint=digest([original,c["prior"]])
        if k in old and (old[k]["ver"]!=c["ver"] or old[k]["snapshot"]!=fingerprint):
            raise ValueError("Original snapshot changed "+k)
        samples[k]=dict(**signature(c),id=c["id"],ver=c["ver"],notes=len(c["notes"]),kept=len(kept),
                        features=profile(c,kept,c["prior"]),current=current,snapshot=fingerprint)
    approved={e["slot"]:e["current"] for e in load(_study/"reviewed.json")}
    if any(samples[k]["current"]!=v for k,v in approved.items()):
        raise ValueError("Earlier evidence changed")
    if recheck:
        if load(_work/"cases.json")!=samples:
            raise ValueError("Inputs changed during the trial")
    else:
        save(_work/"cases.json",samples)
    print("Verified",len(samples),"including",len(approved),"original snapshots. Kept",
          sum(x["kept"] for x in samples.values()),"of",sum(x["notes"] for x in samples.values()),"field entries.")

if __name__=="__main__":
    mode=sys.argv[1]
    required=["prose"] if mode=="history" else ["prior"]
    data=receive([g+k for g in "BM" for k in ["plant","notes","fields",*required]])
    if mode=="history":
        history(data)
    else:
        fields(data,mode=="recheck")
