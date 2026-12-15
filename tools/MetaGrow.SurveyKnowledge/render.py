"""Render a private standalone comparison. The completed prose never enters this file."""
import collections
import json
import statistics
import sys
from html import escape
from pathlib import Path

from audit import provenance, responses, verify
from build import _reference, _study, digest
from measure import _sections, _versions, fixed, load_study, order, paired, summary, unpack
from retrieval import _compact

_here=Path(__file__).resolve().parent
_labels={**_sections,"K":"Key findings","O":"Supporting observations","P":"Pests and beneficials",
         "H":"Plant health","S":"Soil moisture"}
_grades={"m":"Miss","p":"Partial","f":"Close"}
# This edition includes commentary specific to one blinded review. Never attach
# those marks or conclusions to different model outputs, even for identical visits.
_reviewed_study="434586c0b171e9aba01d037afc19c2b82182f83eece301182be7812aab0c66cd"

def reviewed():
    marks={}
    for group in "BM":
        saved=json.loads((_here/"Review"/(group+".json")).read_text("utf8"))
        for slot,record in saved.items():
            shuffled=order(slot)
            codes=[record[shuffled.index(arm)] for arm in range(4)]
            if not all(set(c)<=set(_grades) for c in codes) or len(set(map(len,codes)))!=1:
                raise ValueError("Invalid manual marks "+slot)
            marks[slot]=dict(scores=codes,note=record[-1])
    return marks

def counts(items,arm):
    return collections.Counter("".join(item["scores"][arm] for item in items))

def table(columns,rows):
    header="".join(f'<th scope="col">{c}</th>' for c in columns)
    body="".join('<tr><th scope="row">'+str(row[0])+'</th>'+"".join(f"<td>{cell}</td>" for cell in row[1:])+"</tr>" for row in rows)
    return f'<div class="scroll"><table><thead><tr>{header}</tr></thead><tbody>{body}</tbody></table></div>'

def panel(slots,metrics,marks,title):
    data=[metrics[k] for k in slots]
    reviewed_cases=[marks[k] for k in slots]
    total=sum(len(marks[k]["scores"][0]) for k in slots)
    unit="individual findings" if slots[0][0]=="B" else "key finding sections"
    rows=[]
    for idx, (name,stats) in enumerate(zip(_versions,summary(data))):
        scores=counts(reviewed_cases,idx)
        hits=scores['p']+scores['f']
        rows.append([name,scores['f'],scores['p'],scores['m'],f"<b>{hits}/{total}</b> · {hits/total:.0%}",
                     f"{stats['hits']}/{stats['expected']}",str(stats["f1"])])
    info=table(["Draft","Close","Partial","Miss","Any key match","Topic hits","Topic F1"],rows)
    n=sum(row["scored_units"]==0 for row in data)
    return (f'<h3>{escape(title)}</h3><p class="small">{len(slots)} reports · {total} {unit} · '
        f'{n} reports without a recognised reference topic</p>'+info)

def style_table(slots,metrics):
    rows=[]
    for idx,name in enumerate(("Agronomist",*_versions)):
        values=[row for k in slots for row in metrics[k]["style"][idx]]
        if values:
            rows.append([name,statistics.median(r["words"] for r in values),
                         f'{sum(r["score"] for r in values)}/{len(values)}'])
    return table(["Author or draft","Median words","Mentions field scores"],rows)

def observation_table(slots,metrics):
    # Keep each observation section separate. The combined topic score is dominated by pests.
    rows=[]
    for section in "HPDS":
        totals=[]
        for arm in range(len(_versions)):
            runs=[metrics[k]["runs"][arm] for k in slots]
            # A distinct topic counts once per survey within this section, irrespective of repetitions.
            hits,misses,other=(sum(s==section for run in runs for s,_ in run[field])
                               for field in ("found","missed","extra"))
            totals.append((hits+misses,f"{hits} / {other}"))
        rows.append([_labels[section],totals[0][0],*(pair[1] for pair in totals)])
    return table(["Observation","Reference topics",*_versions],rows)

def case_panel(slot,case,metrics,marks,proof):
    data=metrics[slot]
    category="Repeat" if data["base"] else "Independent"
    scores=marks[slot]["scores"]
    counts_text=" → ".join(str(len(c)-c.count("m")) for c in scores)
    header=f'{data["id"]} · {escape(data["crop"])}'
    heading=(f'<summary>{header}<span class="meta">{data["dt"]} · {category}</span>'
             f'<span class="tags">{counts_text} of {len(scores[0])}</span></summary>')
    rows=[]
    for idx in range(len(scores[0])):
        rows.append([f"Finding {idx+1}" if slot[0]=="B" else "Section"]+
          [f'<span class="chip {codes[idx]}">{_grades[codes[idx]]}</span>' for codes in scores])
    comparison=table(["Key review",*_versions],rows)
    topics=", ".join(escape(x['topic']) for x in case["links"])
    examples="".join(f'<li>{escape(item["example"])}</li>' for item in case["quotes"])
    history=(f'<p class="small">Linked topics from {proof["peers"]} earlier visits · {topics}</p>'
             f'<details class="inputs"><summary>Style examples · {proof["quotes"]} screened, {proof["preferred"]} from Anthony</summary><ul>{examples}</ul></details>')
    runs=[unpack(fixed(slot,i)) for i in range(4)]
    sections="KO" if slot.startswith("B") else "KHPDS"
    # Only de-identified model text and vocabulary labels. Omitted sections always remain visible.
    wording=[]
    for section in sections:
        cells=[]
        for i,draft in enumerate(runs):
            paragraphs="".join("<p>"+escape(t)+"</p>" for t in draft.get(section,"").splitlines() if t.strip())
            if not paragraphs:
                status=data["runs"][i]["status"]
                paragraphs='<span class="small">'+("Blank" if status=="ok" else escape(status))+'</span>'
            cells.append(paragraphs)
        wording.append([_labels[section],*cells])
    copies=[_versions[i] for i,g in enumerate(data["runs"]) if g["copied"]]
    caution='<p class="small">Check wording shared with an earlier example in '+", ".join(copies)+'.</p>' if copies else ""
    return (f'<details class="case" data-kind="{slot[0]}" data-group="{category}" id="s{data["id"]}">'+heading+
        f'<div class="detail"><p>{escape(marks[slot]["note"])}</p>'+comparison+history+caution+
        '<div class="drafts">'+table(["Draft section",*_versions],wording)+'</div></div></details>')

def render(destination):
    pack,meta=load_study()
    study=json.loads((_study/"metrics.json").read_bytes())
    factcheck=verify(_reference,_compact)
    proof=provenance()
    usage=responses()
    marks=reviewed()
    if not set(study)==set(marks)==set(meta):
        raise ValueError("Study missing cases")
    drafts=[fixed(k,i) for k in sorted(meta) for i in range(len(_versions))]
    if digest([pack,drafts,study,marks])!=_reviewed_study:
        raise ValueError("Inputs, drafts or grades changed. Review this edition before publishing.")
    if any(len(marks[k]["scores"][0])!=(e["target_items"] if k.startswith("B") else 1) for k,e in study.items()):
        raise ValueError("Review and target counts differ")
    groups={(g,old):[k for k in sorted(study) if k[0]==g and study[k]["base"]==old] for g in "BM" for old in (True,False)}
    sections=[]
    for g,title in (("B","Bananas"),("M","Multi-crop")):
        subset=[k for k in sorted(study) if k.startswith(g)]
        sections.append(f'<section id="group{g}"><h2>{title}</h2>')
        for old in (False,True):
            label="Independent sample" if not old else ("Original eight" if g=="B" else "Anthony Dove’s original 16")
            sections.append(panel(groups[g,old],study,marks,label))
        entries=[study[k] for k in groups[g,False]]
        effects=[]
        for a,b in ((0,1),(1,2),(2,3),(1,3)):
            delta,lo,hi=paired(entries,"f1",a,b)
            effects.append([_versions[b]+" vs "+_versions[a],f"{delta:+.1f}",f"{lo:+.1f} to {hi:+.1f}"])
        sections.append('<h3>Changes in topic F1 on independent reports</h3>'+table(["Comparison","Points","95% bootstrap interval"],effects))
        if g=="M":
            sections.append('<h3>Observation topics on the 28 independent visits</h3>'
                            '<p>Each pair shows <b>shared topics / additional draft topics</b>. A topic counts once per section per survey. '
                            'An additional topic may be supported by the field record even when the agronomist left it out.</p>')
            sections.append(observation_table(groups["M",False],study))
            sections.append('<p class="small">Almost all the gain over Revised came from pests and beneficials. '
                            'The graph added ten shared pest topics and five extra ones. The base version covered even more, '
                            'with twice as many extras as the graph. Soil moisture remained a gap in every version.</p>')
            sections.append("<h3>Anthony’s style</h3>"+style_table(groups["M",True],study))
            sections.append('<p class="small">The 42 observation sections were populated in the original and all four drafts. '
                            'This check tracks words such as “score” and “scored”. Anthony avoided these terms in the matched sections. '
                            'The style prompt still required scores to be labelled when used. Shorter drafts alone do not show closer style.</p>')
        sections.append("</section>")
    graph_rows=[]
    for g,label in (("B","Banana"),("M","Multi-crop")):
        d=factcheck[g]
        graph_rows.append([label,d["visits"],d["linked"],d["quoted"],d["preferred"],d["styles"]])
    graph=table(["History","Written","Linked","Candidate wording","Verified preferred author","With candidate wording"],graph_rows)
    case_html="\n".join(case_panel(p["slot"],p,study,marks,proof[p["slot"]]) for p in pack)
    page=(_here/"report.html").read_text("utf8")
    for key,value in {"PANELS":"".join(sections),"GRAPH":graph,"CASES":case_html,
        "STATUS":escape(", ".join(f"{k} {v}" for k,v in usage["statuses"].items())),
        "MODEL":escape(", ".join(usage["models"])),"TOKENS":f'{usage["inputs"]:,} input and {usage["outputs"]:,} output tokens',
        "NOTES":str(sum(m["kept"] for m in meta.values())),"TOTAL":str(sum(m["notes"] for m in meta.values())),
        "QUOTES":str(sum(p["quotes"] for p in proof.values())),"ANTHONY":str(sum(p["preferred"] for p in proof.values()))}.items():
        page=page.replace("{{"+key+"}}",value)
    if "{{" in page:
        raise ValueError("Unfilled report placeholder")
    with destination.open("x",encoding="utf8") as out:
        out.write(page)
    print(destination,len(page))

if __name__=="__main__":
    render(Path(sys.argv[1]))
