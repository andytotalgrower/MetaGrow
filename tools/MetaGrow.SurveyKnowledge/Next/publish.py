"""Generate a single offline comparison. IDs and draft text stay in the private output."""
import collections
import json
import re
import statistics
import sys
from html import escape
from pathlib import Path

from study import _work, _here, load, digest
from blind import fixed, lines, order
from measure import unpack
from render import table, _labels
from results import groups, summarize, changes, f1
from check import allocation

_short=("Revised","History","History + style")
_families={"B":"Banana","M":"Multi-crop"}

def ratio(n,d):
    return f"<strong>{n/d:.0%}</strong> <em>({n}/{d})</em>" if d else "—"

def comparison(cases,family):
    summary=[summarize(cases,i) for i in range(3)]
    report=[]
    review=[]
    for label,m in zip(_short,summary):
        report.append([label,ratio(*m["key"][:2]),ratio(*m["descriptive"][:2]),ratio(*m["decisions"][:2]),
                       ratio(*m["obs"][:2]),ratio(m["obs"][0],m["obs"][2]),m["words"]])
        review.append([label,ratio(m["covered"],m["priorities"]),
                       ratio(m["alias"]-m["wrong"],m["alias"]),
                       f'{100*m["flagged"]/m["reviewed"]:.1f}% <em>({m["flagged"]}/{m["reviewed"]})</em>' if m["reviewed"] else "—",
                       ratio(m["acceptable"],m["total"])])
    headers=["Version","All key topics","Descriptive keys","Decision topics","Observation coverage","Observation precision","Median words"]
    checks=["Version","Field priorities","Locations supported","Flagged lines","Minor edits or less"]
    desc=("For bananas, observation coverage combines descriptive topics across both sections. "
         if family=="B" else "For multi-crop, the agronomist and model must mention the topic in the same observation section. ")
    effect=[]
    for arm in (1,2):
        pts,lo,hi=changes(cases,lambda r:f1(r["obs"]),right=arm)
        effect.append(f"{_short[arm]} {pts:+.1f} points ({lo:+.1f} to {hi:+.1f})")
    return (f'<h3>{_families[family]} · {len(cases)} surveys</h3>'+table(headers,report)+
            f'<p class="small">{desc}Change in mean observation F1 against Revised, with paired 95% intervals. '+
            " · ".join(effect)+'.</p>'+table(checks,review)+
            f'<p class="small">Blind evidence review available for {summary[0]["total"]} of {len(cases)} surveys.</p>')

def panels(records):
    # Show the direction of change on all visits while keeping the new panel as the main test.
    all_rows=list(records.values())
    total=[]
    for i,name in enumerate(_short):
        row=summarize(all_rows,i)
        total.append([name,ratio(*row["key"][:2]),ratio(*row["obs"][:2]),
                      ratio(row["covered"],row["priorities"]),ratio(row["acceptable"],row["total"]),
                      f'{100*row["flagged"]/row["reviewed"]:.1f}% <em>({row["flagged"]}/{row["reviewed"]})</em>'])
    html=['<section><h2>Across all 104 visits</h2>',
          table(["Version","Key topics","Observation topics","Field priorities","Minor edits or less","Flagged lines"],total),
          '<p>The history version picked up more topics and used more words. The writing guide reduced the number of flagged lines but also omitted useful detail. The new sample is the main test because the original 64 reports informed the approach.</p></section>']
    groups_by_kind={(g,new):rows for g,new,rows in groups(records)}
    for fresh,label,heading in ((True,"fresh","40 new visits"),(False,"repeat","64 visits from the earlier study")):
        html.append(f'<section id="{label}"><h2>{heading}</h2>')
        if fresh:
            html.append('<p>For each survey type, read the first table against the completed report. The second checks the drafts against field evidence alone. '
                        'A priority mentioned only in a management sentence can contribute to the first table, even though the AI was instructed to withhold the management decision itself.</p>'
                        '<p class="small">Observation coverage is the share of descriptive reference topics found. Precision is the share of drafted topics also in the reference. Extra supported facts may be missing from the submitted report. Key topic agreement is a vocabulary check. It gives no credit for treatment correctness.</p>')
        else:
            html.append('<p>The earlier study informed the instructions. This group helps check consistency with familiar cases. It is a weaker test of generalisation.</p>')
        for family in "BM":
            html.append(comparison(groups_by_kind[family,fresh],family))
        if fresh:
            html.append('<p class="callout">For both survey types, the interval for the improvement in observation F1 includes zero on these new visits. The apparent gain in topic coverage is promising, but more topics also meant more draft content outside the submitted observations.</p>')
        html.append("</section>")
    return "".join(html)

def coverage(records):
    info=load(_work/"coverage.json")
    rows=[]
    for g in "BM":
        for new in (True,False):
            cases=[info[k] for k,v in records.items() if k.startswith(g) and v["new"]==new]
            rows.append([_families[g]+" · "+("new" if new else "repeat"),
                    *(sum(len(c[key]) for c in cases) for key in ("shown","screened","otherMeasurements","unmatched"))])
    return table(["Key topics","In inputs","Only in omitted notes¹","Other readings","No direct match"],rows)+(
        '<p class="small">¹ The omitted notes column takes precedence if the topic is also in another reading. '
        'Terms can be absent because of a different expression, an unrecognised abbreviation or information present only in the final wording.</p>')

def patterns(checked):
    legend={"K":"Key finding","broad":"Broad scope","trend":"Change","local":"Local exception"}
    names={"direct":"Note or caption","measured":"Measurements alone","majority":"Majority of blocks",
           "single":"One block","up":"Net rise","down":"Net fall"}
    rows=[]
    for g,label,kind,pairs in checked["history"]:
        rows.append([_families[g],escape(label),legend[kind]]+
                    [names[state]+" · "+ratio(n,d) for state,n,d in pairs])
    return table(["Survey","Field topic","Report language","First condition","Second condition"],rows)+(
        '<p class="small">A rise or fall is the net direction of paired positive readings within 90 days. '
        'Broad and local scope refer to language in the sentence, not a verified mapping of a sentence to a block.</p>')

def guide(records,checked):
    info=checked["style"]
    marks=info["markers"]
    head=(f'<p>In {checked["preferred"]} verified reports, {info["sections"]:,} observation sections had a median length of '
          f'{info["medianWords"]} words and a median sentence length of {info["medianSentence"]:g} words. '
          f'{marks["numbers"]} sections contained a number and {marks["score"]} used a form of the word “score”. '
          f'Local references appeared in {marks["local"]} sections and follow-up wording in {marks["follow-up"]}.</p>')
    subset=[c for c in records.values() if c["authorSample"]]
    rows=[]
    for arm in range(-1,3):
        units=[x for c in subset for x in (c if arm<0 else c["runs"][arm])["style"]]
        rows.append(["Anthony Dove" if arm==-1 else _short[arm],len(units),
                     statistics.median(x[0] for x in units) if units else "—",sum(x[1] for x in units)])
    return head+('<div class="callout">Lead with the observed condition. Name the affected area and the exception. '
                 'Keep crop stage and uncertainty when they matter. Use explicit scores only where a useful measured change or issue would otherwise be lost. '
                 'A number alone cannot establish severity, control or adequate moisture.</div>')+(
                 '<h3>Writing on Anthony’s original 16 visits</h3>')+table(["Version","Common sections","Median words","Sections using score language"],rows)+(
                 '<p class="small">Matched observation sections populated in the original and every version. The writing guide tests a bundle of directions and earlier examples. It does not isolate the effect of authorship.</p>')

def terms(values):
    return ", ".join(escape(str(t)) for t in values) or "—"

def detail(slot,c,screened):
    flags=[]
    if not c["notes"]:
        flags.append("sparse")
    if any(r["audit"] and r["audit"]["bad"] for r in c["runs"]):
        flags.append("flag")
    delta=c["runs"][1]["key"][0]-c["runs"][0]["key"][0]
    if delta:
        flags.append("gain" if delta>0 else "loss")
    group="new" if c["new"] else "old"
    sample="New" if c["new"] else "Repeat"
    tags=(" "+'<span class="tag">Check evidence</span>' if "flag" in flags else "")
    if c["authorSample"]:
        group+=" preferred"
        sample="Anthony"
    title=(f'<details class="case" data-family="{slot[0]}" data-samples="{group}" data-flags="{" ".join(flags)}" id="s{c["id"]}">'
           f'<summary>{c["id"]} · {escape(c["crop"])}<span class="meta">{sample} · {c["dt"]} · {c["notes"]} notes or captions</span>{tags}'
           f'<span class="right meta">Key topics matched &nbsp; {" → ".join(str(r["key"][0]) for r in c["runs"])} of {c["runs"][0]["key"][1]}</span></summary>')
    history=screened["history"]
    current=screened["current"]
    if slot.startswith("B"):
        snippets=current["screenedNotes"]+["Caption "+v for v in current["photoCaptions"]]
    else:
        snippets=[r["Block"]+" "+r["Kind"]+" · "+r["Text"] for r in current["Facts"] if r["Kind"].startswith("Plant")]
    kept="".join("<li>"+escape(s)+"</li>" for s in snippets)
    context="".join(f'<li>{x["daysEarlier"]} days earlier · priority terms {terms(x["priorities"])} · follow-up terms {terms(x["followUpLanguage"])}</li>'
                    for x in history["earlierAtProperty"])
    context_html=('<details class="support"><summary>Screened notes, history and reviewer priorities</summary>'
        f'<h4>Current notes and captions</h4><ul>{kept}</ul>' if kept else
        '<details class="support"><summary>Screened notes, history and reviewer priorities</summary><p>No current notes or captions passed screening.</p>')
    context_html+=f'<h4>Earlier property visits</h4><ul>{context}</ul>' if context else '<p>No earlier eligible visit for this property and crop.</p>'
    context_html+=(f'<p>{history["matchedVisits"]} comparable visits. Priorities mentioned in matches included {terms(history["priorityMentions"].keys())}.</p>'
                   f'<h4>Earlier writing examples</h4><p>{terms(screened["writing"]["examples"])}</p>'
                   '<h4>Independent request to the same model · field priorities</h4><ol>'+
                   "".join("<li>"+escape(t)+"</li>" for t in c["priorities"])+"</ol></details>")
    cards=[]
    for i,r in enumerate(c["runs"]):
        audit=r["audit"]
        text=unpack(fixed(slot,i))
        previous=None
        body=""
        for number,s,line in lines(text):
            if s!=previous:
                body+='<h4>'+_labels[s]+'</h4>'
                previous=s
            label=' class="alert"' if audit and number in audit["bad"] else ""
            body+=f'<p{label}><span class="number">{number} · </span>{escape(line)}</p>'
        if not body:
            body="<p>No verified lines available.</p>"
        if audit:
            opinion=(f'<p class="meta">Suggested edits · {escape(audit["edits"])} · {audit["covered"]}/{audit["total"]} field priorities</p>'
                     f'<p>{escape(audit["reason"])}</p>')
        else:
            opinion="<p>Incomplete or invalid review excluded from evidence rates.</p>"
        alias="ABC"[order(slot).index(i)]
        cards.append(f'<div class="card"><b>{_short[i]}</b> <span class="meta">· Draft {alias}</span>{body}<div class="review"><p>Key topics shared · {terms(r["matched"])}</p>'
                     f'<p>Key topics missed · {terms(r["missed"])}</p>{opinion}</div></div>')
    return title+'<div class="inner">'+context_html+'<div class="grid">'+"".join(cards)+'</div></div></details>'

def method(records,sources,checked):
    kept=sum(c["notes"] for c in records.values())
    total=sum(v["notes"] for v in load(_work/"cases.json").values())
    return f"""<ul>
<li>All {checked["sourceReports"]:,} eligible historical visits were separated from the 104 target surveys. The new group included 16 banana properties and 24 multi-crop properties. Twelve surveys had neither notes nor captions before screening. Older banana visits and a concentration of macadamia in the new group limit generalisation.</li>
<li>Earlier records required both visit and recorded modification dates before the test day. Screened field entries used in the comparison totalled {kept} of {total}. Measurements from earlier visits were paired where possible. Test answers never entered the model requests. No image files, real block names, names of people or treatment instructions were supplied. Individual historical edits cannot always be reconstructed.</li>
<li>{sum(len(p["property"])==3 for p in sources.values())} surveys had three eligible earlier property reports, {sum(0<len(p["property"])<3 for p in sources.values())} had one or two, and {sum(not p["property"] for p in sources.values())} had none. Only report topic summaries were used for property history. Matching favoured similar field conditions, crop stage indicators and season. The style arm used {sum(len(p["examples"]) for p in sources.values())} examples, including {sum(p["preferred"] for p in sources.values())} verified preferred-author examples. Aggregate style statistics were restricted by date.</li>
<li>A fixed dictionary counts distinct topics per visit and section. The decision filter is lexical. A topic is counted as a decision topic only if it occurred exclusively in sentences flagged as management. Matching a topic does not imply matching the decision. F1 combines coverage and precision. Intervals use 4,000 paired report resamples. These are exploratory intervals and do not account for repeated authors.</li>
<li>A separate, blinded request reviewed three drafts in rotated order against current evidence alone. It assessed up to five field priorities per visit, marked unsupported or overreaching lines and counted unsupported block references. Locations are explicit alias occurrences. Flagged lines may contain several claims. This rate is a screening measure, not the precise factual error rate. “Minor edits or less” requires a non-empty draft, no flagged lines or treatment terms and a favourable AI rating.</li>
<li>One run per condition. The reviewer and writer used the same model. Neither the evidence check nor the vocabulary comparison substitutes for an agronomist reading the survey. Scores here use different units from the earlier shuffled key-finding grades.</li>
<li>The first banana evidence review omitted some column definitions and incorrectly flagged terms such as red spider mite. A network timeout interrupted that batch. The final evaluation uses the complete field definitions for both banana groups. Earlier ratings were discarded. The writing comparison excludes one colloquial use of “score” about rainfall in survey 53811.</li>
<li>Model {terms(checked["models"].keys())}. API response storage disabled. Recorded usage, including available counts from the superseded reviews, was {checked["inputs"]:,} input and {checked["outputs"]:,} output tokens. Timed-out requests can have unknown usage. No output was saved to a survey.</li></ul>"""

def publish(destination):
    records=load(_work/"results.json")
    checked=load(_work/"checked.json")
    sources=load(_work/"sources.json")
    pack=load(_work/"screened.json")
    if allocation(pack)["draftDigest"]!=checked["draftDigest"]:
        raise ValueError("Drafts changed since validation")
    # The front page interprets this frozen panel. Refuse to reuse it for a later generation.
    headline=[summarize([r for r in records.values() if r["new"]],i) for i in range(3)]
    if ([(r["key"][0],r["key"][1],r["covered"],r["priorities"],r["acceptable"]) for r in headline]
            !=[(18,85,131,196,8),(25,85,149,196,17),(25,85,141,196,11)]
            or [headline[1][k] for k in ("reviewed","flagged","alias","wrong")]!=[251,3,407,3]):
        raise ValueError("Update the narrative for the changed study")
    cases={p["slot"]:p for p in pack}
    body="\n".join(detail(k,records[k],cases[k]) for k in sorted(records,key=lambda k:(not records[k]["new"],k[0],int(k[1:]))))
    content=(_here/"report.html").read_text("utf8")
    for key,text in dict(CONCLUSION=(_here/"conclusion.html").read_text("utf8"),
                         PANELS=panels(records),CASES=body,COVERAGE=coverage(records),PATTERNS=patterns(checked),
                         GUIDE=guide(records,checked),METHOD=method(records,sources,checked)).items():
        content=content.replace("{{"+key+"}}",text)
    if "{{" in content or re.search(r"https?://|[\w.]+@[\w.]+\.[a-z]+",content):
        raise ValueError("Check content")
    with destination.open("x",encoding="utf8") as out:
        out.write(content)
    print("Written",destination,len(content))

if __name__=="__main__":
    publish(Path(sys.argv[1]))
