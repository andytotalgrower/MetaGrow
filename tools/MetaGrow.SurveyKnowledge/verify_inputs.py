"""Re-read case inputs without writing anything or issuing model calls."""
import json
from build import _study, receive
from prepare import prepare

def compare(data):
    pack,private=prepare(data)
    expected=json.loads((_study/"input-local.json").read_bytes())
    approved=json.loads((_study/"reviewed.json").read_bytes())
    if private.keys()!=expected.keys():
        raise ValueError("The sample changed")
    differences=[k for k in private if any(private[k][field]!=expected[k][field] for field in ("id","dt","ver","snapshot"))]
    if differences:
        raise ValueError("Survey or input changed at "+",".join(differences))
    if pack!=approved:
        raise ValueError("A screened input or reference selection changed")
    print("Verified",len(pack),"Complete surveys, versions, field snapshots and screened input selections.")

if __name__=="__main__":
    compare(receive([g+k for g in ("B","M") for k in ("plant","notes","fields","prior")]))
