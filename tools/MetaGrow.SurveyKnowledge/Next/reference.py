"""Local answer key. Only controlled topic labels, style statistics and counts leave this pipe."""
from collections import defaultdict
import re
import sys

from study import _work, _study, digest, load, receive, save, panel
from topics import sentences, character
from measure import model_topics

def split(text):
    # Decision-labelled topics are scored in the all-keys check, separately from observable issues.
    observations=set()
    actions=set()
    for sentence in sentences(text):
        labels=model_topics(sentence)
        if character(sentence)=="decision":
            actions.update(labels)
        else:
            observations.update(labels)
    return sorted(observations),sorted(actions-observations)

def key(data):
    cases=load(_work/"cases.json")
    checked=load(_study/"metrics.json")
    planned=panel()
    out={}
    for g in "BM":
        by_id=defaultdict(list)
        for p in data[g+"prose"]:
            by_id[p["id"]].append(p)
        supporting={v["id"]:v["C"] for v in data["Bcomments"]}
        for c in data[g]:
            k=planned[g,c["id"]]
            local=cases[k]
            if (local["ver"],local["dt"],local["site"])!=(c["ver"],c["dt"],digest(["site",c["farm"]])):
                raise ValueError("Test case changed "+k)
            rows=by_id[c["id"]]
            fields="KHPDS" if g=="M" else "K"
            gold={s:"\n".join((row.get(s) or "").strip() for row in rows).strip() for s in fields}
            if k in checked and digest(gold)!=checked[k]["fingerprint"]:
                raise ValueError("Reference version changed "+k)
            if not gold["K"]:
                raise ValueError("Missing key "+k)
            if g=="B":
                gold["O"]=supporting[c["id"]]
            out[k]={"labels":{s:split(t) for s,t in gold.items()},
                    "all":{s:sorted(model_topics(t)) for s,t in gold.items()},
                    "units":[split(r["K"]) for r in rows if r.get("K")],
                    # Use the same colloquial rainfall exclusion as the previous blinded study.
                    "style":{s:[len(t.split()),bool(re.search(r"\bscor(?:e|es|ed|ing)\b",
                              t.lower().replace("score much rain","")))] for s,t in gold.items() if t},
                    "fingerprint":digest(gold)}
    if set(out)!=set(cases):
        raise ValueError("Incomplete answers")
    return out

if __name__=="__main__":
    data=key(receive(["Bcomments","Bprose","Mprose"]))
    for g in "BM":
        entries=[r for k,r in data.items() if k.startswith(g)]
        print(g,len(entries),"key topics",sum(len(r["all"]["K"]) for r in entries),
              "observable key topics",sum(len(r["labels"]["K"][0]) for r in entries),
              "decision only",sum(len(r["labels"]["K"][1]) for r in entries))
    if "verify" in sys.argv:
        if digest(data)!=digest(load(_work/"reference.json")):
            raise ValueError("Answers changed")
    else:
        if (_work/"labels.json").exists():
            before=load(_work/"labels.json")
            # Split produces tuples in memory and JSON arrays on disk. Compare the canonical representation.
            if any(row["fingerprint"]!=before[k]["fingerprint"] or digest(row["labels"])!=digest(before[k]["labels"]) for k,row in data.items()):
                raise ValueError("The source reference changed")
        save(_work/"reference.json",data)
