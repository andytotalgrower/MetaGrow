"""Select different sites with and without notes. No outcomes enter the sampling frame."""
from collections import Counter
from study import _study, _here, _targets, load, receive, save, digest

def reserve(data):
    old=load(_study/"input-local.json")
    sample={}
    for group,n in (("B",16),("M",24)):
        past={r["site"] for slot,r in old.items() if slot.startswith(group)}
        # Many banana sites have older surveys only. Give each visit at least one year of potential history.
        start="2018-01-01" if group=="B" else "2024-01-01"
        pool=[r for r in data[group] if r["dt"]>=start and (group,r["id"]) not in _targets]
        selected=[]
        # Seek all three strata, rotate crops and favour recent visits. Require a distinct site per family.
        while len(selected)<n:
            strata=([0,1,2,1] if group=="B" else [0,1,2,1,0,1])[len(selected)%(4 if group=="B" else 6)]
            crops=Counter(r["crop"] for r in selected)
            pick=min(pool,key=lambda r:(r["notes"]!=strata, digest(["site",r["farm"]]) in past,
                      crops[r["crop"]],-int(r["dt"][:4]),digest(["20261215",r["id"]])))
            selected.append(pick)
            pool=[r for r in pool if r["farm"]!=pick["farm"]]
        sample[group]=[r["id"] for r in selected]
        print(group,len(data[group]),len(selected),Counter(r["notes"] for r in selected),
              Counter(r["crop"] for r in selected),min(r["dt"] for r in selected),max(r["dt"] for r in selected),
              "new sites",sum(digest(["site",r["farm"]]) not in past for r in selected))
    save(_here/"sample.json",sample)
    print("Frozen selection",digest(sample))

if __name__=="__main__":
    reserve(receive([]))
