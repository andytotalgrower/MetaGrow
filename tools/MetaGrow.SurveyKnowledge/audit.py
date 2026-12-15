"""Independent read-only checks of the two SQLite exports and frozen trial manifest."""
import collections
import hashlib
import json
from pathlib import Path

from build import _targets, _study, _reference, _plan, digest, file_digest
from retrieval import _compact, readonly
from screening import suitable
from topics import quotation

def verify(library,compact, *, rolling=False):
    catalog=readonly(library)
    seed=readonly(compact)
    summary={}
    # Daily libraries cover all eligible reports and cannot be used in the frozen comparison.
    excluded=set() if rolling else {digest([g,i]) for g,i in _targets}
    try:
        for kind,conn in (("graph",catalog),("seed",seed)):
            if conn.execute("PRAGMA integrity_check").fetchone()!=("ok",) or conn.execute("PRAGMA foreign_key_check").fetchone():
                raise ValueError("Invalid SQLite file")
            meta=dict(conn.execute("SELECT name,value FROM manifest"))
            if meta["excluded"]!=digest([] if rolling else _plan):
                raise ValueError("Wrong exclusion manifest")
            if kind=="seed" and meta["source"]!=file_digest(library):
                raise ValueError("The library and compact index are from different snapshots")
            if kind=="graph" and meta["rules"]!=hashlib.sha256(Path(__file__).with_name("topics.py").read_bytes()).hexdigest():
                raise ValueError("The dictionary changed")
            table="visit" if kind=="graph" else "library"
            if any(row[0] in excluded for row in conn.execute("SELECT case_key FROM "+table)):
                raise ValueError("An excluded survey reached the library")
        for g in ("B","M"):
            visits,sites,preferred=catalog.execute("SELECT count(*),count(distinct site),sum(preferred) FROM visit WHERE family=?",(g,)).fetchone()
            linked,quoted,styles=seed.execute("""SELECT count(*),sum(examples<>'[]'),sum(preferred=1 AND examples<>'[]')
                                              FROM library WHERE family=?""",(g,)).fetchone()
            edges=dict(catalog.execute("SELECT source,count(*) FROM signal JOIN visit USING(case_key) WHERE family=? GROUP BY source",(g,)))
            by_type=dict(catalog.execute("SELECT kind,count(*) FROM statement JOIN visit USING(case_key) WHERE family=? GROUP BY kind",(g,)))
            summary[g]=dict(visits=visits,sites=sites,preferred=preferred,linked=linked,quoted=quoted,
                            styles=styles,edges=edges,statements=by_type)
    finally:
        catalog.close()
        seed.close()
    return summary

def provenance():
    # Offline evaluation code is deliberately absent from the API release.
    from measure import load_study
    pack,private=load_study()
    db=readonly(_compact)
    excluded={digest([g,i]) for g,i in _targets}
    result={}
    try:
        for row in pack:
            slot=row["slot"]
            case=private[slot]
            lookup=[]
            for key,observed,available,kind in case["sources"]:
                family,crop,dt,version,preferred,links,examples=db.execute(
                    "SELECT family,crop,visited,available,preferred,links,examples FROM library WHERE case_key=?",(key,)).fetchone()
                if (family!=slot[0] or key in excluded or (observed,available)!=(dt,version)
                        or max(observed,available)>=case["dt"] or (kind=="linked" and crop!=case["crop"])):
                    raise ValueError("Unsafe history selection")
                lookup.append((kind,preferred,json.loads(links),json.loads(examples),crop))
            for item in row["links"]:
                if not any(kind=="linked" and item["topic"] in links and
                           item["sections"]==list(links[item["topic"]][0]) for kind,_,links,_,_ in lookup):
                    raise ValueError("No link proof")
            verified=0
            for q in row["quotes"]:
                text=q["example"]
                if not quotation(text) or not suitable(text):
                    raise ValueError("Unscreened quotation")
                origins=[bool(preferred) for kind,preferred,_,examples,_ in lookup if kind!="linked"
                         and any(ex[1:]==[q["section"],text] for ex in examples)]
                if not origins:
                    raise ValueError("No quotation proof")
                verified+=int(any(origins))
            result[slot]=dict(links=len(row["links"]),quotes=len(row["quotes"]),preferred=verified,
                              peers=sum(src[0]=="linked" for src in lookup))
    finally:
        db.close()
    return result

def responses():
    from measure import load_study, fixed, unpack
    pack,private=load_study()
    models=collections.Counter()
    statuses=collections.Counter()
    seen=set()
    total_in=total_out=0
    for slot in sorted(private):
        previous=None
        for arm in range(4):
            r=fixed(slot,arm)
            fingerprint=r["fingerprint"]
            if fingerprint in seen:
                raise ValueError("Repeated input fingerprint")
            seen.add(fingerprint)
            statuses[r["status"]]+=1
            models[r["model"]]+=1
            if r["status"]=="ok":
                unpack(r)
                if previous is not None and r["promptTokens"]<=previous:
                    raise ValueError(f"Non-increasing input size for {slot}")
                previous=r["promptTokens"]
            total_in+=r["promptTokens"]
            total_out+=r["completionTokens"]
    return dict(statuses=statuses,models=models,inputs=total_in,outputs=total_out,distinct=len(seen))

if __name__=="__main__":
    report=verify(_reference,_compact)
    print(report)
    sources=provenance()
    for g in "BM":
        rows=[v for k,v in sources.items() if k[0]==g]
        print(g,"links",sum(x["links"] for x in rows),"quotes",sum(x["quotes"] for x in rows),
              "preferred",sum(x["preferred"] for x in rows),"reports with preferred",sum(x["preferred"]>0 for x in rows))
    n=len(list((_study/"responses").glob("*.json")))
    if n==4*len(_targets):
        print(responses())
    else:
        print(n,"of",4*len(_targets),"response records available")
