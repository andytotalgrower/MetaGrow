"""Offline regression tests using only small invented visits."""
import copy
import io
import json
import unittest
from unittest.mock import patch

from study import panel, digest
from context import guide, clean
from freeze import select
from blind import order
from patterns import profile, collect
from results import match, read_ratings, changes
from reference import split
from graph import visits, emit, encode

def fixture():
    data={}
    for g in "BM":
        data[g]=[dict(id=i,dt="2025-10-01",ver="2025-10-04",farm=1,app=1,crop="Banana" if g=="B" else "Avocado") for i in [1,2]]
        data[g+"check"]=copy.deepcopy(data[g])
        data[g+"fields"]=[dict(id=i,b=9,label="Aphid",score=2,param=1,grp="PEST",plants=3,se=2) for i in [1,2]]
        data[g+"notes"]=[]
        data[g+"plant"]=[]
        data[g+"prose"]=[dict(id=i,K="A few aphids were seen." if g=="M" else "Sigatoka levels are low.") for i in [1,2]]
    return data

def record(i):
    return dict(key=str(i),family="M",crop="Avocado",site="S",app=3,dt=f"2025-02-{i:02d}",available=f"2025-02-{i:02d}",
                features={"aphids":[True,"single","up",{"A":2}]},preferred=True,
                links={"aphids":["K","local"]},style=[["P",6,[6],[]]],examples=[["P","A few aphids were seen.",["aphids"]]])

class Followup(unittest.TestCase):
    def test_stream_only_completes_with_two_valid_families(self):
        output=io.StringIO()
        counts=emit(visits(fixture()),output)
        rows=[json.loads(line) for line in output.getvalue().splitlines()]
        self.assertEqual(len(rows),5)
        self.assertEqual(counts["linkedB"],2)
        self.assertEqual(counts["linkedM"],2)
        self.assertIn("complete",rows[-1])
        # If extraction fails or a whole family of matches is missing, no completion marker can be consumed.
        for missing in ("Bcheck","Mfields","Bprose"):
            data=fixture()
            data[missing]=[]
            output=io.StringIO()
            with self.assertRaises(ValueError):
                emit(visits(data),output)
            self.assertNotIn("complete",output.getvalue())

    def test_target_separation(self):
        self.assertEqual(len(panel()),104)
        data=fixture()
        with self.assertRaises(ValueError):
            collect(data,False)
        data["B"][0]["id"]=next(i for g,i in panel() if g=="B")
        with self.assertRaises(ValueError):
            collect(data,True)

    def test_availability_and_scope(self):
        h=[record(i) for i in range(1,13)]
        h[4]["available"]="2025-02-21"
        h[2]["site"]="other"
        h[1]["crop"]="Other"
        c=record(7)
        signals,guide_stats,proof=guide(c,h)
        self.assertEqual(proof["property"],["6","4","1"])
        self.assertEqual(set(proof["peers"]),{"6","4","3","1"})
        self.assertFalse(signals["similarFieldPatterns"])
        self.assertFalse(guide_stats["observationStyle"])
        self.assertEqual(select(c,h)[0][2],"6")

    def test_measured_pairing(self):
        c=dict(family="B",fields=[dict(b=1,se=5),dict(b=1,se=5)])
        now=profile(c,[],[dict(b=1,se=4),dict(b=1,se=4)])
        self.assertEqual(now["Sigatoka"][:3],[False,"single","up"])
        self.assertEqual(profile(c,[],[dict(b=1,se=4)])["Sigatoka"][2],"unpaired")
        self.assertEqual(profile(c,[],[dict(b=2,se=4)])["Sigatoka"][2],"unpaired")

    def test_no_measurement_inference(self):
        c=dict(family="M",fields=[dict(b=1,label="Soil moisture",score=2,plants=4,grp="GRO",param=9)])
        a=profile(c,[],[dict(c["fields"][0],plants=2,score=1)])
        self.assertEqual(a["moisture"][2],"unpaired")
        self.assertFalse(a["moisture"][0])
        self.assertTrue(profile(c,[dict(b=1,note="Slightly dry.")],[])["moisture"][0])

    def test_frozen_screen(self):
        case={"screenedNotes":["[B1] a","[B1] Thrips seen."],"photoCaptions":[]}
        self.assertEqual(clean(case)["screenedNotes"],["[B1] Thrips seen."])

    def test_bounded_review(self):
        self.assertEqual(len({order("M"+str(i)) for i in range(81,87)}),6)
        scores=[dict(n=1,locations=1,risk=False) for _ in range(3)]
        ratings=[dict(draft=x,unsupportedLines=[],wrongLocations=0,missingPriorities=[],observationEdits="minor",review="Accurate.") for x in "ABC"]
        record=dict(status="ok",slot="M82",text=dict(priorities=["Issue"],ratings=ratings))
        with patch("results.load",return_value=record):
            self.assertTrue(read_ratings("M82",scores)[1][0]["acceptable"])
            ratings[0]["unsupportedLines"]=[2]
            self.assertFalse(read_ratings("M82",scores)[1])

    def test_separate_decisions(self):
        descriptive,actions=split("Aphids seen. Treatment for mealybug.")
        self.assertEqual(descriptive,["aphids"])
        self.assertEqual(actions,["mealybug"])
        r=match("B66",{"all":{"K":["aphids","mealybug"]},"labels":{"K":[descriptive,actions],"O":[[],[]]}},{"K":"Aphids seen."})
        self.assertEqual(r["key"],[1,2,1])
        self.assertEqual(r["obs"],[1,1,1])

    def test_withdraw_and_replace(self):
        data=fixture()
        def graph():
            return {r["key"]:r for r in visits(data)}
        first=graph()
        # A reopened survey drops out, changed wording affects its visit, and unchanged visits hash identically.
        for field in ("M","Mcheck","Mfields","Mprose"):
            data[field][1]["id"]=3
        data["Bprose"][0]["K"]="Sigatoka levels are very low."
        second=graph()
        self.assertEqual(first.keys()-second.keys(),{digest(["M",2])})
        self.assertEqual(second.keys()-first.keys(),{digest(["M",3])})
        self.assertEqual({k for k in first.keys()&second.keys() if encode(first[k])!=encode(second[k])},
                         {digest(["B",1])})
        profile=second[digest(["B",1])]["profile"]
        self.assertNotIn("Sigatoka levels are very low",encode(profile))
        self.assertEqual(set(profile),{"Signals","Links"})
        self.assertEqual(encode(second),encode(graph()))
        data["Bcheck"].pop()
        with self.assertRaises(ValueError):
            graph()

if __name__=="__main__":
    unittest.main()
