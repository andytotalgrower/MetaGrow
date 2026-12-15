"""Optional blind agronomist review. Standalone, no source report prose, no network or persistent storage."""
import sys
from html import escape
from pathlib import Path
from study import _here, _work, load
from render import _labels, table

def evidence(current):
    if "Facts" in current:
        return table(["Block","Record","Field evidence"],[[escape(f[k]) for k in ("Block","Kind","Text")] for f in current["Facts"]])
    notes=current["screenedNotes"]+["Caption · "+s for s in current["photoCaptions"]]
    legend=("Columns follow the order below. Each plant row gives current readings, then values from the previous comparable visit when available. "
            "LER is leaf emergence per seven days. SE is the Sigatoka lesion score. YPC and BPC are visible spot percentages on unbunched and bunched plants. "
            "Stem covers decay. Rust thrips P means present on the pseudostem and M means feeding marks only. Mite means red spider mite. "
            "Production counts hands. Top and bottom refer to finger counts on the third top and second bottom hands. A question mark means unavailable.")
    return ('<p>'+escape(legend)+'</p><ul>'+''.join('<li>'+escape(t)+'</li>' for t in notes)+'</ul><div class="scroll"><pre>'+
            escape("Block "+current["columnsNowThenPairedEarlier"]+"  |  previous values in the same order\n"+current["blockTable"])+'</pre></div>')

def card(item,case):
    body=[]
    for arm,lines in item["drafts"].items():
        sections={}
        for idx,s,line in lines:
            sections.setdefault(s,[]).append(line)
        content="".join("<h4>"+_labels[s]+"</h4>"+"".join("<p>"+escape(line)+"</p>" for line in texts)
                        for s,texts in sections.items())
        select=(f'<select aria-label="Rating for {case["id"]} draft {arm}"><option value="">Rate this draft</option>'
                '<option>Ready</option><option>Minor edits</option><option>Major edits</option><option>Reject</option></select>')
        body.append(f'<div class="card"><b>Draft {arm}</b>{content or "<p>Empty draft</p>"}<div class="review">{select}</div></div>')
    sample="New" if int(item["slot"][1:])>64 else "Repeat"
    return (f'<details class="case" data-id="{case["id"]}" data-group="{sample}" data-family="{item["family"]}">'
            f'<summary>{case["id"]} · {escape(case["crop"])} <span class="meta">{case["dt"]} · {sample}</span><span class="right"></span></summary>'
            '<div class="inner"><details class="support"><summary>Check the supplied field evidence</summary>'+evidence(item["current"])+'</details>'
            '<div class="grid">'+"".join(body)+'</div><div class="filters"><label>Preferred draft <select>'
            '<option value="">Choose</option><option>A</option><option>B</option><option>C</option><option>Tie</option><option>None</option>'
            '</select></label><label>Main concern <select><option value="">Choose</option><option>None</option><option>Priority missed</option>'
            '<option>Incorrect location</option><option>Unsupported claim</option><option>Style</option><option>Other</option></select></label>'
            '</div></div></details>')

def render(destination):
    css=(_here/"report.html").read_text("utf8").split("<style>")[1].split("</style>")[0]
    data=load(_work/"cases.json")
    batches=load(_work/"blinded-fresh.json")+load(_work/"blinded-repeat.json")
    if len(batches)!=104 or {item["slot"] for item in batches}!=set(data):
        raise ValueError("Missing review items")
    body="\n".join(card(item,data[item["slot"]]) for item in batches)
    template=(_here/"reviewer.html").read_text("utf8")
    with destination.open("x",encoding="utf8") as output:
        output.write(template.replace("{{CSS}}",css).replace("{{CASES}}",body))
    print("Reviewer copy written",destination)

if __name__=="__main__":
    render(Path(sys.argv[1]))
