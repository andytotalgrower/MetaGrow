"""Final author selection and privacy review. No target text is loaded by this process."""
import hashlib
import re

from study import _work, save, load, digest
from context import library, compare
from screening import suitable
from topics import quotation
from retrieval import appropriate

def select(case,rows):
    # Favour verified writing over proximity for style. For banana, examples come from
    # its key findings because these reports lack separate non-programme sections.
    allowed=[r for r in rows if r["crop"]==case["crop"] and r["family"]==case["family"]
             and max(r["dt"],r["available"])<case["dt"] and r["examples"]]
    usable=[]
    for h in allowed:
        rank=compare(case,h)
        if rank<=0:
            continue
        for section,text,terms in h["examples"]:
            if case["family"]=="M" and section=="K":
                continue
            active=sorted(set(terms)&case["features"].keys())
            # Do not encourage reassurance where the evidence is a moisture score alone.
            active=[t for t in active if t!="moisture" or case["features"][t][0]]
            if not active or not (suitable(text) and quotation(text) and appropriate(text,case["crop"])):
                continue
            usable.append((h["preferred"],rank,h["key"],text,active[0]))
    chosen=[]
    for item in sorted(usable,reverse=True):
        if not any(any(item[i]==o[i] for i in (2,3,4)) for o in chosen):
            chosen.append(item)
            if len(chosen)==2:
                break
    return chosen

def finish():
    records=library()
    evidence=load(_work/"cases.json")
    proof=load(_work/"provenance.json")
    data=load(_work/"candidate.json")
    for entry in data:
        k=entry["slot"]
        chosen=select(evidence[k],records)
        entry["writing"]["examples"]=[r[3] for r in chosen]
        proof[k]["examples"]=[r[2] for r in chosen]
        proof[k]["preferred"]=sum(item[0] for item in chosen)
    for g in "BM":
        subset=[p for k,p in proof.items() if k.startswith(g)]
        print(g,"examples",sum(len(p["examples"]) for p in subset),
              "preferred",sum(p["preferred"] for p in subset),"visits with examples",sum(bool(p["examples"]) for p in subset))
    save(_work/"sources.json",proof)
    save(_work/"screened.json",data)
    raw=(_work/"screened.json").read_bytes()
    if re.search(rb"(?i)@|https?://|(?:visit|staff|survey|property)id|\d{7}|(?:kg|ml)/ha",raw):
        raise ValueError("Review de-identification")
    print("Screened",len(data),hashlib.sha256(raw).hexdigest())

if __name__=="__main__":
    finish()
