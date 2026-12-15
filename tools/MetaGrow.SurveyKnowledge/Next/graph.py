"""Produce the same survey graph and history profiles in a private, verified stream to MetaGrow."""
import collections
import contextlib
import hashlib
import json
import re
import sys

from study import digest
from build import cases, signals
from patterns import history
from retrieval import appropriate
from topics import character, quotation, sentences, topics, _terms

_banana={"se","ypc","bpc","ler","stem","mite","speck","moisture","prod","topHand","bottomHand","scab"}
_tags={"K","H","P","D","S","local","trend","broad","follow-up"}

def project(profile):
    # The matching key is the field definition and sampling size. Do not ship the original labels,
    # field notes, historical sentences, author flags or any grower-facing comments.
    signals={}
    for topic,(note,spread,direction,values) in profile["features"].items():
        if topic not in _terms:
            continue
        numbers={}
        for key,x in values.items():
            match=re.match(r"^\((\d+), (\d+), ",key)
            if match:
                numbers[match[1]+":"+match[2]]=x
            elif key in _banana:
                numbers[key]=x
        signals[topic]=dict(Note=note,Spread=spread,Direction=direction,Values=numbers)
    links={k:sorted(_tags.intersection(v)) for k,v in profile["links"].items() if k in _terms}
    return dict(Signals=signals,Links=links)

def validate_source(data):
    # Recheck the membership and versions after extraction before sending any replacement rows.
    for family in "BM":
        if not data[family] or data[family]!=data[family+"check"]:
            raise ValueError("Survey versions or completion status changed during refresh")
        if not data[family+"fields"] or not data[family+"prose"]:
            raise ValueError("Incomplete survey extraction")

def linked_examples(crop, readings, statements):
    # Link only matching topics in the same visit. Never publish separate programme wording.
    sources=collections.defaultdict(set)
    for _,source,topic,qualifier in readings:
        if qualifier!="decision":
            sources[topic].add(source)
    links=collections.defaultdict(set)
    quotes=set()
    for _,section,kind,sentence,terms in statements:
        if section=="C" or kind=="decision":
            continue
        for topic in terms:
            if topic in sources:
                links[topic].add(section)
                if sentence and appropriate(sentence,crop):
                    quotes.add((topic,section,sentence))
    if not links:
        return None,None
    return ({t:["".join(sorted(sections)),sorted(sources[t])] for t,sections in links.items()},
            [list(q) for q in sorted(quotes)])

def visits(data):
    validate_source(data)
    # The study prints aggregate diagnostics. Reserve stdout exclusively for the graph protocol.
    with contextlib.redirect_stdout(sys.stderr):
        profiles={p["key"]:p for p in history(data,rolling=True)}
    grouped=cases(data,True,rolling=True)
    for (family,identifier),case in sorted(grouped.items()):
        if not case.get("ver") or case["ver"][:10]<case["dt"]:
            continue
        key=digest([family,identifier])
        profile=profiles.pop(key)
        # Local ordinals replace source block identifiers. The graph never needs raw notes or names.
        index={b:i+1 for i,b in enumerate(sorted({r["b"] for r in case["fields"]}))}
        readings=[[index[b],source,t,q] for b,source,t,q in sorted(signals(case))]
        statements=[]
        for row in case["prose"]:
            for section in "KHPDSC":
                for sentence in sentences(row.get(section)):
                    terms=sorted(topics(sentence))
                    safe=sentence if section!="C" and terms and quotation(sentence) else None
                    statements.append([len(statements)+1,section,character(sentence),safe,terms])
        links,examples=linked_examples(case["crop"],readings,statements)
        yield dict(key=key,family=family,crop=case["crop"],site=profile["site"],app=case["app"],
                   visited=case["dt"],available=case["ver"][:10],preferred=any(r.get("preferred")==1 for r in case["prose"]),
                   sourceHash=digest(case),profile=project(profile),interpretation=profile,signals=readings,
                   statements=statements,links=links,examples=examples)
    if profiles:
        raise ValueError("Unmatched survey profiles")

def encode(record):
    # Stable ordering makes unchanged visits cheap to retain, even when another visit changes.
    return json.dumps(record,sort_keys=True,separators=(",",":"),allow_nan=False)

def emit(rows,writer):
    # The last line binds the entire stream, including child counts, to a successful complete extraction.
    checksum=hashlib.sha256()
    counts=dict(B=0,M=0,linkedB=0,linkedM=0,signals=0,statements=0,mentions=0)
    for row in rows:
        family=row["family"]
        counts[family]+=1
        counts["linked"+family]+=int(bool(row["links"]))
        counts["signals"]+=len(row["signals"])
        counts["statements"]+=len(row["statements"])
        counts["mentions"]+=sum(len(s[4]) for s in row["statements"])
        line=encode(row)
        checksum.update(line.encode("utf8"))
        writer.write(line+"\n")
    if not counts["linkedB"] or not counts["linkedM"]:
        raise ValueError("No linked examples")
    writer.write(encode(dict(complete=checksum.hexdigest(),**counts))+"\n")
    writer.flush()
    return counts
