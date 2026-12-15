"""Private paths and frozen cohorts for the follow-up. No application startup."""
import json
import sys
from pathlib import Path

_here=Path(__file__).resolve().parent
sys.path.insert(0,str(_here.parent))
from build import _study, _targets, _server, digest, receive

_work=_study/"followup"
# Server builds have a separate, private storage root and no writable study directory.
if not _server:
    _work.mkdir(parents=True,exist_ok=True)

def save(file,data):
    # Refuse to replace an earlier run or accidentally merge cohorts.
    with file.open("x",encoding="utf8") as stream:
        json.dump(data,stream,ensure_ascii=False,separators=(",",":"))

def load(file):
    return json.loads(file.read_bytes())

def panel():
    extra=load(_here/"sample.json")
    earlier=load(_study/"input-local.json")
    slots={(k[0],m["id"]):k for k,m in earlier.items()}
    if slots.keys()!=_targets:
        raise ValueError("Original cohort missing")
    for group,n in (("B",16),("M",24)):
        if len(set(extra[group]))!=n:
            raise ValueError("Invalid sample")
        for i,key in enumerate(extra[group]):
            if (group,key) in slots:
                raise ValueError("Overlapping panels")
            slots[group,key]=group+str(65+i+(16 if group=="M" else 0))
    return slots
