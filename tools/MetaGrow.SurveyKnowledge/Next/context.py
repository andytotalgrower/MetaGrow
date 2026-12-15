"""Construct screened history, a deterministic interpretation pass, then a separate writing pass."""
import collections
import datetime
import gzip
import hashlib
import json
import re
import statistics

from study import _work, load, save, panel, digest
from patterns import _stage
from retrieval import appropriate
from screening import suitable
from topics import quotation

# Remove incomplete fragments and an ambiguous interval from the new cases before every version.
_veto={"a","red","new bells are quite","looking across the block","fsb every 3 weeks","poor."}

def clean(current):
    if "Facts" in current:
        current["Facts"]=[r for r in current["Facts"] if r["Text"].lower().strip() not in _veto]
        for i,f in enumerate(current["Facts"],1):
            f["Id"]="F"+str(i)
    else:
        for key in ("photoCaptions","screenedNotes"):
            current[key]=[s for s in current[key] if s.split("] ",1)[1].strip().lower() not in _veto]
    return current

def library():
    with gzip.open(_work/"profiles.json.gz","rt",encoding="utf8") as s:
        rows=json.load(s)
    keys={r["key"] for r in rows}
    if len(keys)!=len(rows) or keys.intersection(digest([g,k]) for g,k in panel()):
        raise ValueError("Duplicate or leaked example")
    return rows

def style(rows):
    # Calculate style from the verified author's earlier observations. No identifying text is exported.
    pieces=[part for r in rows for part in r["style"] if part[0]!="K"]
    if not pieces:
        return {}
    return dict(sections=len(pieces),medianWords=statistics.median(p[1] for p in pieces),
                medianSentence=statistics.median(n for p in pieces for n in p[2]),
                markers={term:sum(term in p[3] for p in pieces) for term in
                         ("score","numbers","local","contrast","trend","stage","follow-up","uncertain")})

def fit(x,y):
    # Continuous distance applies only to identical parameter definitions. Never compare unrelated scales.
    a,b=x[3],y[3]
    similar=[min(a[p],b[p])/max(a[p],b[p]) for p in sorted(a.keys()&b.keys())]
    return (2*(x[0]==y[0])+(x[1]==y[1])+2*(x[2]!="unpaired" and x[2]==y[2])
            +(2*statistics.mean(similar) if similar else 0))

def compare(c,h):
    x,y=c["features"],h["features"]
    shared=sorted(x.keys()&y.keys())
    if not shared:
        return 0
    overlap=sum(1+fit(x[t],y[t])+3*(x[t][0] and y[t][0]) for t in shared)/len(x.keys()|y.keys())
    distance=abs(int(c["dt"][5:7])-int(h["dt"][5:7]))
    season=min(distance,12-distance)
    return overlap+0.45*(season<=1)+0.6*bool(_stage.intersection(shared))+0.3*(h["app"]==c["app"])

def history_summary(case,earlier):
    # Prior site summaries retain report topics and explicit follow-up language, never a current diagnosis.
    visits=[]
    for h in earlier:
        terms=sorted(h["links"],key=lambda t:(t not in case["features"],"K" not in h["links"][t],t))
        visits.append({"daysEarlier":(datetime.date.fromisoformat(case["dt"])-datetime.date.fromisoformat(h["dt"])).days,
                       "priorities":[t for t in terms if "K" in h["links"][t]][:6],
                       "followUpLanguage":[t for t in terms if "follow-up" in h["links"][t]][:5],
                       "otherObservedTopics":[t for t in terms if "K" not in h["links"][t]][:8]})
    return visits

def guide(case,rows):
    eligible=[r for r in rows if max(r["dt"],r["available"])<case["dt"]]
    same=[r for r in eligible if r["family"]==case["family"] and r["crop"]==case["crop"]]
    site=sorted((r for r in same if r["site"]==case["site"]),key=lambda r:(r["dt"],r["key"]),reverse=True)[:3]
    pool=[(compare(case,h),h) for h in same]
    peers=[h for score,h in sorted(pool,key=lambda v:(v[0],v[1]["dt"],v[1]["key"]),reverse=True) if score>0][:12]
    stats=[]
    for topic,current in case["features"].items():
        # Count ONCE per visit. Withhold weak comparisons and give direct evidence priority.
        candidates=[r for r in same if topic in r["features"]]
        close=[r for r in candidates if fit(current,r["features"][topic])>=4 and
               current[0]==r["features"][topic][0]]
        if len(close)<5:
            continue
        def freq(word):
            return sum(word in h["links"].get(topic,[]) for h in close)
        hits=freq("K")
        rank=2*current[0]+(hits+1)/(len(close)+3)+0.2*(current[2] in ("up","down"))
        stats.append((rank,{"topic":topic,"visits":len(close),"key":hits,
                           "observed":sum(topic in h["links"] for h in close),
                           "local":freq("local"),"broad":freq("broad"),"change":freq("trend")}))
    stats=[v for score,v in sorted(stats,key=lambda item:(-item[0],item[1]["topic"]))[:9]]
    recurring=collections.Counter(t for r in peers for t in r["links"]
                                   if "K" in r["links"][t] and t in case["features"])
    signals=dict(earlierAtProperty=history_summary(case,site),matchedVisits=len(peers),
                 priorityMentions=dict(recurring.most_common(8)),similarFieldPatterns=stats)
    # No multi-crop content in a banana case. For bananas only the aggregate writing measures transfer.
    authors=[r for r in eligible if r["preferred"]]
    prose=style(authors)
    quotes=[]
    sources=[]
    for h in sorted(peers,key=lambda h:not h["preferred"]):
        for section,phrase,terms in h["examples"]:
            if (section!="K" and set(terms)&case["features"].keys() and quotation(phrase) and suitable(phrase)
                    and appropriate(phrase,case["crop"]) and phrase not in quotes):
                quotes.append(phrase)
                sources.append(h["key"])
                break
        if len(quotes)==2:
            break
    if len(authors)<10:
        prose={}
    writing={"observationStyle":prose,"examples":quotes}
    trace={"property":[r["key"] for r in site],"peers":[r["key"] for r in peers],"examples":sources,
           "eligible":len(same),"authors":len(authors),"profiles":len(stats),
           "cutoff":max((r["available"] for r in eligible),default=None)}
    return signals,writing,trace

def prepare():
    rows=library()
    cases=load(_work/"cases.json")
    if set(cases)!=set(panel().values()):
        raise ValueError("Follow-up sample changed")
    print("Style",sum(r["preferred"] for r in rows),style(rows))
    outbound=[]
    private={}
    # Test the new sample first. No outcomes are consulted during selection or drafting.
    for slot,c in sorted(cases.items(),key=lambda pair:(int(pair[0][1:])<=64,pair[0])):
        signals,writing,proof=guide(c,rows)
        if proof["cutoff"] and proof["cutoff"]>=c["dt"]:
            raise ValueError("History too late")
        private[slot]=proof
        outbound.append(dict(slot=slot,family=slot[0],current=clean(c["current"]),history=signals,writing=writing))
    for g in "BM":
        entries=[v for k,v in private.items() if k.startswith(g)]
        print(g,len(entries),"site history",collections.Counter(len(v["property"]) for v in entries),
              "matched",sum(bool(v["peers"]) for v in entries),"patterns",sum(v["profiles"] for v in entries),
              "examples",sum(len(v["examples"]) for v in entries))
    save(_work/"provenance.json",private)
    save(_work/"candidate.json",outbound)
    print("Candidate digest",hashlib.sha256((_work/"candidate.json").read_bytes()).hexdigest())

if __name__=="__main__":
    prepare()
