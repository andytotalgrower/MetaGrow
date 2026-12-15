"""Local comparison of fixed drafts and completed reports. Never exports the report text."""
import collections
import hashlib
import json
import random
import re
import statistics
import sys

from build import _study, _targets, cases, digest, receive
from topics import topics, character, sentences

_sections = dict(K="KeyFindings",H="PlantHealth",P="Pests",D="Disease",S="SoilMoisture")
_versions = ("Base","Revised","Graph","Graph + style")
# Broad headings alone are not meaningful agronomic matches.
_ignore = {"pests","disease","deficiency"}
_score = re.compile(r"\bscor(?:e|es|ed|ing)\b",re.I)
_risk = re.compile(r"\b(?:no|not seen|absent|free of|none|never|healthy|good|excellent|adequate|low|severe|under control|caused by)\b",re.I)
_prescription = re.compile(r"\b(?:apply|spray|treat|bait|should|dose|kg|ml|recommend|withholding)\b|/ha",re.I)
def unpack(snapshot):
    if snapshot["status"]!="ok":
        return {}
    txt=snapshot["text"]
    if snapshot["slot"][0]=="B":
        return {"K":"\n".join(txt["keyFindings"]),"O":"\n".join(txt["observations"])}
    return {letter:txt.get(label,"") for letter,label in _sections.items()}

def model_topics(text):
    return topics(re.sub(r"\[B\d+\]", "", text)) - _ignore

def evaluate(gold, proposals):
    # A (section, topic) counts at most once. The dictionary is frozen before generation.
    expected={(s,t) for s,v in gold.items() for t in model_topics(v)}
    generated={(s,t) for s in gold for t in model_topics(proposals.get(s,""))}
    known = expected & generated
    filled = {s for s,v in proposals.items() if s in gold and v.strip()}
    return dict(hits=len(known),expected=len(expected),proposed=len(generated),
                found=sorted(known),missed=sorted(expected-known),extra=sorted(generated-expected),
                recall=len(known)/len(expected) if expected else None,
                f1=2*len(known)/(len(expected)+len(generated)) if expected or generated else None,
                agreement=len(known)/len(generated) if generated else None,filled=len(filled),
                sections=len({s for s,_ in known}),keys=len({s for s,_ in known if s=="K"}),
                review=bool(_prescription.search(" ".join(proposals.values()))))

def fixed(slot,arm):
    r=json.loads((_study/"responses"/f"{slot}-{arm}.json").read_bytes())
    if r["slot"]!=slot or r["arm"]!=arm:
        raise ValueError("Mismatched trial record")
    return r

def load_study():
    pack=json.loads((_study/"reviewed.json").read_bytes())
    private=json.loads((_study/"input-local.json").read_bytes())
    if set(private)!={x["slot"] for x in pack} or {(k[0],v["id"]) for k,v in private.items()}!=_targets:
        raise ValueError("Sample changed")
    return pack,private

def order(slot):
    # Stable but hidden presentation order. Reviewers score the anonymous A-D columns.
    return random.Random("frozen-panel-20261215-"+slot).sample(range(4),4)

def grade(data):
    pack,meta=load_study()
    actual=cases(data)
    output={}
    for payload in pack:
        slot=payload["slot"]
        m=meta[slot]
        case=actual[slot[0],m["id"]]
        if (case["dt"],case["ver"])!=(m["dt"],m["ver"]) or not case["prose"]:
            raise ValueError("Source version changed for "+slot)
        keys="K" if slot.startswith("B") else "KHPDS"
        gold={s:"\n".join((row.get(s) or "").strip() for row in case["prose"]).strip() for s in keys}
        if any(not v for v in gold.values()):
            raise ValueError("Missing target section "+slot)
        runs=[fixed(slot,i) for i in range(4)]
        proposals=[unpack(r) for r in runs]
        metrics=[evaluate(gold,draft) for draft in proposals]
        # Keep adverse outcomes, including validation failures. Mark potential transfers for human review.
        current=json.dumps(payload["current"],ensure_ascii=False).lower()
        shared=[s for s in keys if s!="K" and all(draft.get(s) for draft in proposals)]
        style=[]
        for draft in [gold,*proposals]:
            style.append([{"words":len(draft[s].split()),"score":bool(_score.search(
                draft[s].lower().replace("score much rain","")))} for s in shared])
        quotes=[q["example"].lower().strip(" .") for q in payload["quotes"]]
        for r,draft,metric in zip(runs,proposals,metrics):
            text=" ".join(draft.values()).lower()
            metric.update(status=r["status"],copied=any(s in text and s not in current for s in quotes),
                          flags=[phrase for phrase in set(_risk.findall(text)) if phrase not in current],
                          prompt=r["promptTokens"],completion=r["completionTokens"])
            metric["flags"].sort()
        output[slot]=dict(id=m["id"],base=m["base"],crop=m["crop"],dt=m["dt"],style=style,
            target_sections=len(gold),target_items=len(case["prose"]),fingerprint=digest(gold),runs=metrics,
            decisions=sum(character(s)=="decision" for s in sentences(gold["K"])),
            scored_units=sum(len(model_topics(x))>0 for x in gold.values()))
    return output

def paired(entries, measure, left, right):
    # Resample paired visits rather than treating fields within a visit as independent data.
    values=[(e["runs"][left][measure],e["runs"][right][measure]) for e in entries]
    diffs=[b-a for a,b in values if a is not None and b is not None]
    if not diffs:
        return None
    rnd=random.Random(442)
    boot=sorted(sum(rnd.choices(diffs,k=len(diffs)))/len(diffs) for _ in range(4000))
    return [round(v*100,1) for v in (statistics.mean(diffs),boot[99],boot[3899])]

def summary(entries):
    table=[]
    for arm in range(4):
        rows=[e["runs"][arm] for e in entries]
        def mean(field):
            numbers=[r[field] for r in rows if r[field] is not None]
            return round(100*statistics.mean(numbers),1) if numbers else None
        table.append({**{k:sum(r[k] for r in rows) for k in ("hits","expected","proposed","filled","sections","keys","review","copied")},
                      **{k:mean(k) for k in ("recall","f1","agreement")}})
    return table

if __name__=="__main__":
    result=grade(receive(["Bprose","Mprose"]))
    for family in ("B","M"):
        for old in (True,False):
            subset=[v for k,v in result.items() if v["base"]==old and k[0]==family]
            print(family,"repeat" if old else "new",len(subset),"empty",sum(not v["scored_units"] for v in subset))
            for name,row in zip(_versions,summary(subset)):
                print(name,row)
            print("F1 paired vs revised",paired(subset,"f1",1,2),paired(subset,"f1",1,3))
    with (_study/"metrics.json").open("x",encoding="utf8") as f:
        json.dump(result,f,ensure_ascii=False)
