"""Final outbound review. Holdout answers and source identifiers never enter the pack."""
import hashlib
import json
import re
from build import _study, _targets, digest
from retrieval import _compact, readonly
from topics import character

from screening import suitable

def check():
    private = json.loads((_study/"input-local.json").read_bytes())
    pack = json.loads((_study/"input-pack.json").read_bytes())
    db = readonly(_compact)
    excluded = {digest([g,i]) for g,i in _targets}
    if len(pack)!=len(excluded) or set(private)!={p["slot"] for p in pack}:
        raise ValueError("Incorrect case set")
    for row in pack:
        current = row["current"]
        key = private[row["slot"]]
        if (row["family"],key["id"]) not in _targets:
            raise ValueError("Case substituted")
        proofs = []
        for case,visited,available,kind in key["sources"]:
            found = db.execute("SELECT family,crop,visited,available,preferred,links,examples FROM library WHERE case_key=?",(case,)).fetchone()
            if (not found or found[0]!=row["family"] or found[2:4]!=(visited,available)
                    or case in excluded or max(visited,available)>=key["dt"]
                    or (kind=="linked" and found[1]!=key["crop"]) or (kind=="preferred" and not found[4])):
                raise ValueError("Ineligible prior")
            proofs.append((kind,json.loads(found[5]),json.loads(found[6])))
        if row["family"]=="M":
            facts=[f for f in current["Facts"] if not f["Kind"].startswith("Plant note") or suitable(f["Text"])]
            for i,f in enumerate(facts,1):
                f["Id"]="F"+str(i)
            current["Facts"]=facts
        else:
            for name in ("photoCaptions","screenedNotes"):
                current[name]=[n for n in current[name] if suitable(n.split("] ",1)[1])]
        row["quotes"]=[q for q in row["quotes"] if suitable(q["example"]) and character(q["example"])=="observation"]
        for q in row["quotes"]:
            if not any(e[1:]==[q["section"],q["example"]] for kind,_,examples in proofs if kind!="linked" for e in examples):
                raise ValueError("Unmatched quotation")
        for link in row["links"]:
            if not any(kind=="linked" and link["topic"] in info and list(info[link["topic"]][0])==link["sections"] for kind,info,_ in proofs):
                raise ValueError("Unmatched association")
    db.close()
    blob=json.dumps(pack,ensure_ascii=False,separators=(",",":")).encode()
    if re.search(rb"(?i)@|https?://|(?:visit|staff|survey|property)id|\d{7}|(?:kg|ml)/ha",blob):
        raise ValueError("Unexpected input")
    dest=_study/"reviewed.json"
    with dest.open("xb") as output:
        output.write(blob)
    print("Reviewed",len(pack),len(blob),hashlib.sha256(blob).hexdigest())

if __name__=="__main__":
    check()
