"""Offline regression tests using only small invented visits."""
import copy
import datetime
from contextlib import closing
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

from study import panel, digest, load
from context import guide, clean
from freeze import select
from blind import order
from patterns import profile, collect
from results import match, read_ratings, changes
from reference import split
from refresh import refresh, current, counts, validate_source
from audit import verify
from retrieval import readonly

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
    def test_failed_server_projection_never_advances_the_active_generation(self):
        # Simulate an output failure after the graph and examples already passed their checks.
        with tempfile.TemporaryDirectory() as folder:
            root=Path(folder)
            refresh(fixture(),root,server_day=datetime.date(2026,12,15))
            good=current(root)
            self.assertEqual(set(good["sha256"]),{"SurveyKnowledge.sqlite","SurveyExamples.sqlite","SurveyObservations.sqlite"})
            with patch("refresh.publish",side_effect=OSError("No space")):
                with self.assertRaises(OSError):
                    refresh(fixture(),root,server_day=datetime.date(2026,12,16))
            self.assertEqual(current(root),good)
            self.assertEqual(good["asOf"],"2026-12-15")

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
        with tempfile.TemporaryDirectory() as folder:
            root=Path(folder)
            data=fixture()
            refresh(data,root)
            first=current(root)
            self.assertEqual(first["changes"]["added"],4)
            # Simulate a reopen, a new completed survey and a correction. No real source data is touched.
            for field in ("M","Mcheck","Mfields","Mprose"):
                data[field][1]["id"]=3
            data["Bprose"][0]["K"]="Sigatoka levels are very low."
            refresh(data,root)
            second=current(root)
            self.assertEqual(second["changes"],dict(added=1,removed=1,revised=1))
            self.assertNotEqual(first["slot"],second["slot"])
            live=root/second["slot"]
            self.assertNotIn(digest(["M",2]),counts(live/"SurveyKnowledge.sqlite"))
            # The API snapshot also withdraws reopened cases and carries no original observation wording.
            with closing(readonly(root/"SurveyObservations.sqlite")) as db:
                rows=dict(db.execute("SELECT case_key,profile FROM survey"))
                self.assertNotIn(digest(["M",2]),rows)
                self.assertIn(digest(["M",3]),rows)
                self.assertNotIn("Sigatoka levels are very low",rows[digest(["B",1])])
                self.assertEqual(set(json.loads(rows[digest(["B",1])])),{"Signals","Links"})
            with self.assertRaises(ValueError):
                verify(live/"SurveyKnowledge.sqlite",live/"SurveyExamples.sqlite")
            refresh(data,root)
            self.assertFalse(any(current(root)["changes"].values()))
            before=current(root)
            data["Bcheck"].pop()
            with self.assertRaises(ValueError):
                refresh(data,root)
            self.assertEqual(current(root),before)

if __name__=="__main__":
    unittest.main()
