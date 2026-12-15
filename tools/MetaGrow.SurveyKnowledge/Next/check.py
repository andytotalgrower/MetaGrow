"""Recompute all inputs from the private snapshots and verify the exact drafts seen by the reviewer."""
import collections
import hashlib
from study import _work, digest, load, panel, save
from blind import fixed, order, lines
from context import clean, guide, library, style
from freeze import select
from measure import unpack
from results import review_path

def verify_inputs():
    current=load(_work/"cases.json")
    proof=load(_work/"sources.json")
    pack=load(_work/"screened.json")
    if len(pack)!=104 or {r["slot"] for r in pack}!=set(panel().values()):
        raise ValueError("Invalid sample")
    rows=library()
    for p in pack:
        k=p["slot"]
        target=current[k]
        if p["current"]!=clean(target["current"]):
            raise ValueError("Current evidence mismatch "+k)
        signals,writing,trace=guide(target,rows)
        chosen=select(target,rows)
        writing["examples"]=[r[3] for r in chosen]
        trace.update(examples=[r[2] for r in chosen],preferred=sum(item[0] for item in chosen))
        if p["writing"]!=writing or p["history"]!=signals or trace!=proof[k]:
            raise ValueError("Retrieval mismatch "+k)
        if trace["cutoff"] and trace["cutoff"]>=target["dt"]:
            raise ValueError("Historical cutoff violation "+k)
    print("Reproduced history and screened inputs for all cases.")
    return pack,rows

def allocation(pack):
    runs=[]
    samples={}
    for batch in ("fresh","repeat"):
        for item in load(_work/("blinded-"+batch+".json")):
            k=item["slot"]
            if k in samples or set(item)!={"family","slot","current","drafts"}:
                raise ValueError("Invalid blinded pack")
            samples[k]=item
    if set(samples)!={r["slot"] for r in pack}:
        raise ValueError("Missing reviews")
    for family,filename,count in [("B","banana",16),("M","multi",24)]:
        split=load(_work/("blinded-"+filename+".json"))
        if len(split)!=count or any(r!=samples[r["slot"]] or r["family"]!=family for r in split):
            raise ValueError("Split changed the drafts")
    for p in pack:
        k=p["slot"]
        drafts=[fixed(k,i) for i in range(3)]
        for label,arm in zip("ABC",order(k)):
            if samples[k]["drafts"][label]!=lines(unpack(drafts[arm])) or samples[k]["current"]!=p["current"]:
                raise ValueError("Reviewer evidence changed "+k)
        runs.extend(drafts)
        runs.append(load(review_path(k)))
    if len({r["fingerprint"] for r in runs})!=len(runs):
        raise ValueError("Duplicate job")
    # Include the cost of the superseded reviews without letting them affect scores.
    superseded=[load(path) for path in (_work/"reviews").glob("B*-0.json") if int(path.name[1:-7])>64]
    return dict(statuses=dict(collections.Counter(r["status"] for r in runs)),superseded=len(superseded),
                models=dict(collections.Counter(r["model"] for r in runs)),
                inputs=sum(r["promptTokens"] for r in runs+superseded),outputs=sum(r["completionTokens"] for r in runs+superseded),
                draftDigest=digest(runs))

def comparisons(rows):
    stats=[]
    # Each topic may be linked to more than one statement. Count each visit only once per pattern.
    for g,term,marker,first,second in [
        ("B","rust thrips","K","direct","measured"),
        ("B","Sigatoka","trend","up","down"),
        ("B","red spider mite","K","majority","single"),
        ("M","spotting bug","broad","majority","single"),
        ("M","mealybug","trend","up","down"),
        ("M","moisture","local","direct","measured")]:
        source=[r for r in rows if r["family"]==g and term in r["features"]]
        values=[]
        for state in (first,second):
            subset=[r for r in source if (state=="direct" and r["features"][term][0]) or
                    (state=="measured" and not r["features"][term][0]) or state in r["features"][term][1:3]]
            values.append([state,sum(marker in r["links"].get(term,[]) for r in subset),len(subset)])
        stats.append([g,term,marker,values])
    return stats

if __name__=="__main__":
    pack,rows=verify_inputs()
    summary=dict(style=style(rows),history=comparisons(rows),sourceReports=len(rows),
                 preferred=sum(r["preferred"] for r in rows),**allocation(pack))
    print(summary)
    save(_work/"checked.json",summary)
