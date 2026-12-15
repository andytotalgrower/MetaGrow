"""Prepare an inspectable payload, with all identifying local context in a separate, private manifest."""
import collections
import hashlib
import json
import math
import re
from pathlib import Path

from build import _plan, _study, _targets, cases, digest, receive, signals
from retrieval import _compact, match, readonly
# The server needs the screening rules only, without the comparison runner.
from screening import suitable
from topics import _words, sentences

# Only survey terminology and fixed observation words can leave the workstation. Unknown
# fragments are dropped whole, never silently stripping a negative or a qualifier within a sentence.
_observation = _words | set("""turning mass alive erinose feeding immature assassin side possible deficiency cluster caterpillar heavily compacted
be picked sclerotinia infection observed managed push produce beans recovering case orange fruitborer hatched egg ants
tending them lacewing larvae adult flatid ladybird juvenile blossom cottony cushion scale predatory shield caught web
nutborer rd instar amblypelta lutescens th resdy treee deop feuit dly splits feom haik setring qff trap having drop
happening ants blackberry nightshade vines pale thick rind mound cm prior level trsm drippers mono nd mostly shoots graft
southern trual young irrigated moistutr preenrt so roadside seen fsb vlock wnd sick sprinklers beetlee usual crumbly
moldable same thqt broad husk nothing reecnt rat thrips honeydew sooty mould formed vegetable today tachinid bean bsb
parasites patches pvm wilted plants behind marks bacteria plenty one chilli stung seems susceptible planted fungal
white flying along ladybird chewing virus symptoms melons square metre vine collapsed due waterlogging sq mosaic
alternaria metres holding faw snowpeas deade instars grassy younger visibly hard layer uneven minor burning podborer
beanfly earlier come warmer months nutgrass density exudates nutrient beneficial poor ofb between score predatory
mango seed powdery mildew growing ones queensland count cryptolaemus decreased cbs leptomastix bird pig lemon
borers site scirtothrips wind nursery aphid hedges anthesis felted coccid especially budding similar profile period
buds areas mistletoe lacewings limb macadamia caterpillar hoverflies life stages hedge two lutescens bee activity
heavy again practically finished late rub nutborer larvae erinose gvb relatively elevated considerable reasonable
whitefly caused banded shield ends mulch proteoid mulberry acttivity feeding coverage indication microbial vigour
thrips bwb harvested stools phosphorus bunched sized necrotic margin unknown fungus stressed because production
stress due lack feeder dying resulting potassium age open leafspots unhealthy infected fallout nymphs adults
choked evident causing fallouts sign pseudostems winter chill right left tunneling larve speckle tropical stool
erwinia had missed bell miner burrowing occational like mn b issues def everywhere associated hands incidence
likely big butt cordana spotty bleaching fringe comming bezter bells tunnel clea atring tiied nematode flare prime
bip surge what we stop ca month boron might range peak back empty weeks away initiated influenced decay affected
falllout here burn lots l optimal ground deficiency fringing stress slight persists slighlty half paddock harvested
nicely splitting trunk spreading uneven couple yellowish short chocked peel strings mainly started coloured
appearance so far necrosis common nice lush varies stethorus moistire overwet tissue fair fall army worm touch
ns lift suckered suckerd nurse trial area very brood live dead colour size most almost high enough observed
was recent moth clear any examined damage under without pest nothing visible on these red elsewhere still above
the tip to after top signs at no much how some none can only but is best small new weak end sugar cane""".split())
# Retain just the observed part of these individually screened mixed notes. All other
# treatment and location detail is excluded by default.
_fragments = {
    "red spider flare likely from misting":"Red spider flare",
    "some grub, injected late":"Some grub", "ca b def increase b":"Ca B def",
    "no trsm in railway or turkeys nest as was sprayed.":"", "ns no spray":"NS",
    "bit dry increase hrs":"Bit dry", "sunburn from prior to sunscreen application.":"Sunburn observed.",
    "remove shoots , branches from below the graft.":"Shoots and branches below the graft.",
}
_groups = {"GRO":"Growth score","DIS":"Disease score","BENE":"Beneficial score","PEST":"Pest score"}
_columns = "rating ler se ypc bpc stem rt mite speck moisture prod topHand bottomHand scab".split()

def screen(value):
    retained = []
    for part in sentences(value):
        part = _fragments.get(part.lower(),part)
        if not part or len(part)>210 or not re.fullmatch(r"[a-zA-Z0-9 ,.%?'-]+",part):
            continue
        if re.search(r"\d{4}|[a-zA-Z]\d|(?i:\b(?:block|site|row|property|farm)\s+\d)", part):
            continue
        words = re.findall("[a-z]+",part.lower())
        if words and all(w in _observation for w in words):
            retained.append(part)
    return " ".join(retained)

def number(x):
    return str(round(x,2)).removesuffix(".0") if isinstance(x,(int,float)) and math.isfinite(x) else "?"

def banana(rows, notes, aliases, prior):
    # Never mix plant counts or pool repeated block summaries as independent observations.
    before = collections.defaultdict(list)
    now = collections.defaultdict(list)
    for r in prior:
        before[r["b"]].append(r)
    for r in rows:
        now[r["b"]].append(r)
    def values(row):
        fields = []
        for k in _columns:
            value = row.get(k)
            if k=="rt":
                fields.append(value if value in ("M","P") else "-")
            elif k=="rating" and (not value or not 0<value<=10):
                fields.append("?")
            elif k in ("prod","topHand","bottomHand","moisture") and value==0:
                fields.append("?")
            else:
                fields.append(number(value))
        return " ".join(fields)
    table = []
    for block, rr in now.items():
        old = {r["plant"]:r for r in before[block]}
        comparable = len(rr)==len(old)==len(before[block]) and set(old)=={r["plant"] for r in rr}
        for row in rr:
            previous = values(old[row["plant"]]) if comparable else "none"
            table.append(aliases[block].strip("[]")+" "+values(row)+" "+previous)
    payload = {"columnsNowThenPairedEarlier":" ".join(_columns),"blockTable":"\n".join(table),
               "scope":"One line per plant record. A repeated alias belongs to the same block. Count distinct blocks. Compare only unambiguous pairs. Do not calculate new averages."}
    for kind,label in (("note","screenedNotes"),("caption","photoCaptions")):
        payload[label]=[aliases[n["b"]]+" "+n["note"] for n in notes if n["kind"]==kind]
    return payload

def multi(crop, rows, notes, aliases, prior):
    facts=[]
    def add(block,kind,text):
        facts.append(dict(Id="F"+str(len(facts)+1),Block=block,Kind=kind,Text=text))
    def signature(row):
        return tuple(row.get(k) for k in ("b","param","plants","grp","label"))
    old = {signature(row):row.get("score") for row in prior}
    for note in notes:
        kind = "Plant note "+str(note.get("plant",0))
        if note["kind"]=="caption":
            kind += " (photo caption)"
        add(aliases[note["b"]],kind,note["note"])
    coverage=collections.defaultdict(set)
    for row in rows:
        label=row["label"]
        if not re.fullmatch("[A-Za-z ()-]{2,70}",label):
            raise ValueError("Unreviewed parameter")
        current,previous=row.get("score"),old.get(signature(row))
        if current is not None and current>0:
            text=label+" report score "+number(current)
            if previous is not None and previous>0:
                text+=", previous score "+number(previous)
        else:
            text=label+" positive entries on "+str(row["n"])+" plants"
        kind="Moisture score" if "moisture" in label.lower() else _groups.get(row["grp"],"Reading")
        add(aliases[row["b"]],kind,text)
        coverage[label].add(row["b"])
    for label,blocks in sorted(coverage.items()):
        if len(blocks)>1:
            add("Survey","Coverage",f"{label} had positive readings in {len(blocks)} blocks.")
    add("Survey","Scope",f"{len(aliases)} blocks with recorded evidence. Do not infer full coverage.")
    return {"Crop":crop,"Sections":["KeyFindings","PlantHealth","Pests","Disease","SoilMoisture"],"Facts":facts}

def prepare(data):
    if any("prose" in k or "comments" in k for k in data):
        raise ValueError("Answers are never permitted in a test input batch")
    grouped = cases(data)
    db = readonly(_compact)
    if dict(db.execute("SELECT name,value FROM manifest"))["excluded"]!=digest(_plan):
        raise ValueError("Library excluded different targets")
    prior = collections.defaultdict(list)
    for g in ("B","M"):
        for r in data[g+"prior"]:
            prior[g,r["id"]].append(r)
    pack, private = [], {}
    for index, (family,key) in enumerate(sorted(_targets)):
        c = grouped[family,key]
        rows = c["fields"]
        if not rows:
            raise ValueError("No readings for "+str(key))
        aliases={b:f"[B{i+1}]" for i,b in enumerate(sorted({r["b"] for r in rows}))}
        screened=[]
        for r in c["notes"]:
            snippet=screen(r["note"])
            if snippet and suitable(snippet) and r["b"] in aliases:
                screened.append({**r,"note":snippet})
        current = (banana(rows,screened,aliases,prior[family,key]) if family=="B"
                   else multi(c["crop"],rows,screened,aliases,prior[family,key]))
        evidence=signals({**c,"notes":screened})
        links,quotes,used=match(db,c,evidence)
        slot=family+str(index+1).zfill(2)
        pack.append(dict(slot=slot,family=family,current=current,links=links,quotes=quotes))
        private[slot]=dict(id=key,dt=c["dt"],ver=c["ver"],crop=c["crop"],site=digest(["site",c["farm"]]),
                           author=digest(["author",c.get("staff")]),base=key in _plan["original"][family],
                           notes=len(c["notes"]),kept=len(screened),paired=len(prior[family,key]),sources=used,
                           snapshot=digest([c,prior[family,key]]))
    db.close()
    return pack,private

if __name__=="__main__":
    pack,private=prepare(receive([g+k for g in ("B","M") for k in ("plant","notes","fields","prior")]))
    _study.mkdir(parents=True,exist_ok=True)
    for name,obj in (("pack",pack),("local",private)):
        blob=json.dumps(obj,ensure_ascii=False,separators=(",",":")).encode()
        with (_study/("input-"+name+".json")).open("xb") as file:
            file.write(blob)
        print(name,len(blob),hashlib.sha256(blob).hexdigest())
    for g in ("B","M"):
        sub=[row for row in pack if row["family"]==g]
        print(g,len(sub),"linked",sum(bool(x["links"]) for x in sub),"quotes",sum(bool(x["quotes"]) for x in sub),
              "preferred",sum(any(y[-1]=="preferred" for y in private[x["slot"]]["sources"]) for x in sub))
