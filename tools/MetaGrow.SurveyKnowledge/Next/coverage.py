"""Local sensitivity check. Which report topics can the screened inputs actually name?"""
import collections

from study import _work, load, save, panel, receive
from patterns import collect, fields
from measure import model_topics
from topics import numeric_topics

def coverage(data):
    fields(data,recheck=True)
    current={r["slot"]:r["current"] for r in load(_work/"screened.json")}
    cases=load(_work/"cases.json")
    labels=load(_work/"reference.json")
    slots=panel()
    out={}
    for key,c in collect(data,False).items():
        k=slots[key]
        model=current[k]
        # Only explicit notes, captions and a named measurement count. A possible match says
        # nothing about polarity, causality or whether the author used external judgement.
        if k.startswith("M"):
            usable=[f["Text"] for f in model["Facts"] if f["Kind"] not in ("Coverage","Scope")]
        else:
            usable=[s.split("] ",1)[1] for s in model["photoCaptions"]+model["screenedNotes"]]
        shown=set(cases[k]["features"])|set().union(*(model_topics(s) for s in usable))
        notes=set().union(*(model_topics(r["note"]) for r in c["notes"]))
        numeric=set().union(*(numeric_topics(k[0],r) for r in c["fields"]))
        targets=set(labels[k]["all"]["K"])
        missed=targets-shown
        out[k]={"shown":sorted(targets&shown),"screened":sorted(missed&notes),
                "otherMeasurements":sorted((missed-notes)&numeric),"unmatched":sorted(missed-notes-numeric)}
    return out

if __name__=="__main__":
    data=coverage(receive([g+t for g in "BM" for t in ("plant","notes","fields","prior")]))
    save(_work/"coverage.json",data)
    for g in "BM":
        for fresh in (True,False):
            sample=[v for k,v in data.items() if k[0]==g and (int(k[1:])>64)==fresh]
            print(g,fresh,{field:sum(len(r[field]) for r in sample) for field in sample[0]})
