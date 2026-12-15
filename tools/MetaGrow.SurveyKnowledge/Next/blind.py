"""Shuffle the three anonymous drafts independently per visit. No reference report is read here."""
import collections
import hashlib
import itertools
import re
import sys

from study import _work, load, panel, save, digest
from measure import unpack

_names=("Revised","Interpretation + history","History + writing guide")

def fixed(slot,i):
    record=load(_work/"drafts"/f"{slot}-{i}.json")
    if record["slot"]!=slot or record["arm"]!=i:
        raise ValueError("Mislabelled result")
    return record

def lines(text):
    result=[]
    for code,s in text.items():
        for line in s.splitlines():
            if line.strip():
                result.append([len(result)+1,code,line.strip()])
    return result

def order(slot):
    # Rotate the six permutations within each panel/family to limit position bias.
    group=slot[0]+("fresh" if int(slot[1:])>64 else "repeat")
    start=(65 if slot.startswith("B") else 81) if int(slot[1:])>64 else (1 if slot.startswith("B") else 21)
    sequence=sorted(itertools.permutations(range(3)),key=lambda item:digest(["20261215",group,item]))
    return sequence[(int(slot[1:])-start)%6]

def prepare(cohort):
    checked=load(_work/"screened.json")
    out=[]
    stats=collections.Counter()
    prompts=set()
    if len(checked)!=104 or {p["slot"] for p in checked}!=set(panel().values()):
        raise ValueError("Cohort changed")
    for row in checked:
        slot=row["slot"]
        if (int(slot[1:])>64)!=(cohort=="fresh"):
            continue
        drafts={}
        for label,arm in zip("ABC",order(slot)):
            run=fixed(slot,arm)
            stats[run["status"]]+=1
            prompts.add(run["fingerprint"])
            drafts[label]=lines(unpack(run))
        out.append(dict(slot=slot,family=slot[0],current=row["current"],drafts=drafts))
    if len(prompts)!=3*len(out) or re.search(r"(?i)@|https?://|(?:visit|staff|survey|property)id|\d{7}|(?:kg|ml)/ha",str(out)):
        raise ValueError("Review the anonymous pack")
    path=_work/("blinded-"+cohort+".json")
    save(path,out)
    print(stats,hashlib.sha256(path.read_bytes()).hexdigest())
    # Keep the two new groups disjoint so a family-specific review can be verified on its own.
    if cohort=="fresh":
        for family,label in (("B","banana"),("M","multi")):
            group=_work/("blinded-"+label+".json")
            save(group,[r for r in out if r["family"]==family])
            print(label,hashlib.sha256(group.read_bytes()).hexdigest())

if __name__=="__main__":
    if sys.argv[1] not in ("fresh","repeat"):
        raise ValueError("Specify fresh or repeat")
    prepare(sys.argv[1])
