"""Paired results. Report alignment and evidence support are two different questions."""
import collections
import itertools
import math
import random
import re
import statistics

from study import _work, _study, load, save, panel
from blind import fixed, order, lines, _names
from measure import model_topics, unpack
from patterns import flag

_alias=re.compile(r"\[B[0-9]+\]")
_risk=re.compile(r"\b(?:spray\w*|apply|application rate|withholding|treat\w*|bait\w*|dose|ppm|kg|ml)\b|/\s*(?:ha|litre)\b",re.I)

def overlap(target,proposal):
    return [len(target&proposal),len(target),len(proposal)]

def combined(rows):
    return tuple(map(sum,zip(*rows)))

def pct(n,d):
    return 100*n/d if d else None

def f1(pair):
    return pct(2*pair[0],sum(pair[1:]))

def changes(records,metric,left=0,right=2):
    # Resample reports, preserving matched comparisons across the three versions.
    pairs=[(metric(x["runs"][left]),metric(x["runs"][right])) for x in records]
    diffs=[b-a for a,b in pairs if a is not None and b is not None]
    if not diffs:
        return None
    rng=random.Random(711)
    draws=sorted(sum(rng.choices(diffs,k=len(diffs)))/len(diffs) for _ in range(4000))
    return [round(v,1) for v in (statistics.mean(diffs),draws[99],draws[3899])]

def match(k,gold,draft):
    # Keep the original term dictionary. Multi-crop observations also require agreement on the section.
    keys=model_topics(draft.get("K",""))
    obs="HPDS" if k.startswith("M") else "O"
    refkeys=set(gold["all"]["K"])
    neutral=set(gold["labels"]["K"][0])
    actions=set(gold["labels"]["K"][1])
    expected={(s,t) for s in obs for t in gold["labels"][s][0]}
    proposed={(s,t) for s in obs for t in model_topics(draft.get(s,""))}
    # In banana, supporting comments often cover programmes. Count non-decision topics from both
    # report sections across the whole draft, so location in one bullet does not artificially lose credit.
    if k.startswith("B"):
        expected=neutral|{t for _,t in expected}
        proposed=keys|{t for _,t in proposed}
    original_sections="K" if k.startswith("B") else "KHPDS"
    prior_expected={(s,t) for s in original_sections for t in gold["all"][s]}
    prior_generated={(s,t) for s in original_sections for t in model_topics(draft.get(s,""))}
    return dict(key=overlap(refkeys,keys),decisions=overlap(actions,keys),
                descriptive=overlap(neutral,keys),obs=overlap(expected,proposed),
                original=overlap(prior_expected,prior_generated),matched=sorted(refkeys&keys),
                missed=sorted(refkeys-keys),additional=sorted(keys-refkeys))

def review_path(k):
    # Preserve the first 16 incomplete-rubric banana reviews for cost reconciliation only.
    name="corrected" if k.startswith("B") and int(k[1:])>64 else "reviews"
    return _work/name/f"{k}-0.json"

def read_ratings(k,records):
    # Ignore an incomplete adjudication as a whole. Never replace missing reviews with a pass.
    result=load(review_path(k))
    if result["slot"]!=k or result["status"]!="ok":
        return [],{}
    verdict=result["text"]
    priorities=verdict["priorities"]
    marks={}
    if sorted(item["draft"] for item in verdict["ratings"])!=list("ABC"):
        return [],{}
    for rating in verdict["ratings"]:
        arm=order(k)["ABC".index(rating["draft"])]
        draft=records[arm]
        bad=sorted(set(rating["unsupportedLines"]))
        missed=set(rating["missingPriorities"])
        errors=rating["wrongLocations"]
        if (not missed<=set(range(1,len(priorities)+1)) or not set(bad)<=set(range(1,draft["n"]+1))
                or not 0<=errors<=draft["locations"] or (errors and not bad)):
            return [],{}
        edits=rating["observationEdits"]
        acceptable=edits in ("none","minor") and not bad and draft["n"]>0 and not draft["risk"]
        marks[arm]=dict(bad=bad,wrong=errors,covered=len(priorities)-len(missed),
                        missing=sorted(missed),total=len(priorities),edits=edits,acceptable=acceptable,
                        reason=rating["review"])
    return priorities,marks

def analyse(audit=True,only=None):
    cases=load(_work/"cases.json")
    originals=load(_study/"input-local.json")
    screened={r["slot"]:r for r in load(_work/"screened.json")}
    labels=load(_work/"reference.json")
    result={}
    for k,c in sorted(cases.items()):
        if only and not only(k):
            continue
        fresh=k not in originals
        target=labels[k]
        row=screened[k]
        current=row["current"]
        kept=(len(current["photoCaptions"]+current["screenedNotes"]) if k.startswith("B") else
              sum(f["Kind"].startswith("Plant") for f in current["Facts"]))
        drafts=[fixed(k,i) for i in range(3)]
        texts=[unpack(r) for r in drafts]
        shared=[s for s in "HPDS" if s in target["style"] and all(t.get(s) for t in texts)]
        runs=[]
        for text,snap in zip(texts,drafts):
            wording=" ".join(text.values())
            reused=any(t.lower().strip(" .") in wording.lower() and t.lower().strip(" .") not in str(current).lower()
                       for t in row["writing"]["examples"])
            runs.append(dict(**match(k,target,text),status=snap["status"],n=len(lines(text)),
                             locations=len(_alias.findall(wording)),words=len(wording.split()),
                             scoreLines=sum("score" in flag(t) for _,_,t in lines(text)),
                             risk=bool(_risk.search(wording)),reused=reused,
                             style=[[len(text[s].split()),"score" in flag(text[s])] for s in shared]))
        priorities,marks=read_ratings(k,runs) if audit else ([],{})
        for i,r in enumerate(runs):
            r["audit"]=marks.get(i)
        original_style=[target["style"][s] for s in shared]
        result[k]=dict(id=c["id"],crop=c["crop"],dt=c["dt"],new=fresh,notes=kept,
                   authorSample=not fresh and k.startswith("M") and originals[k]["base"],
                   style=original_style,priorities=priorities,runs=runs)
    return result

def groups(records):
    for family in "BM":
        for fresh in (True,False):
            yield family,fresh,[v for k,v in records.items() if k[0]==family and v["new"]==fresh]

def summarize(cases,arm):
    runs=[c["runs"][arm] for c in cases]
    seen=[r for r in runs if r["audit"] is not None]
    audits=[r["audit"] for r in seen]
    return dict(**{metric:combined(row[metric] for row in runs) for metric in ("key","descriptive","decisions","obs","original")},
                ok=sum(row["status"]=="ok" for row in runs),words=statistics.median(row["words"] for row in runs),
                scored=sum(row["scoreLines"] for row in runs),lines=sum(r["n"] for r in runs),
                total=len(seen),flagged=sum(len(a["bad"]) for a in audits),reviewed=sum(r["n"] for r in seen),
                alias=sum(r["locations"] for r in seen),wrong=sum(a["wrong"] for a in audits),
                covered=sum(a["covered"] for a in audits),priorities=sum(a["total"] for a in audits),
                acceptable=sum(a["acceptable"] for a in audits))

def show(result):
    for family,new,rows in groups(result):
        if not rows:
            continue
        print(family,"fresh" if new else "repeat",len(rows),"obs F1 change",changes(rows,lambda r:f1(r["obs"])))
        for arm in range(3):
            print(arm,summarize(rows,arm))
    all_rows=list(result.values())
    print("Flags",[(k,i,r["risk"],r["reused"]) for k,e in result.items() for i,r in enumerate(e["runs"]) if r["risk"] or r["reused"]])
    print("Overall",*[summarize(all_rows,i) for i in range(3)])
    subset=[v for v in all_rows if v["authorSample"]]
    if subset:
        for arm in range(-1,3):
            cells=[cell for case in subset for cell in (case if arm<0 else case["runs"][arm])["style"]]
            if cells:
                print("Writing",arm,len(cells),sum(r[1] for r in cells),statistics.median(r[0] for r in cells))

if __name__=="__main__":
    data=analyse()
    show(data)
    save(_work/"results.json",data)
