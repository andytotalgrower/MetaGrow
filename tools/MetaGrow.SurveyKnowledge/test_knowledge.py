"""Offline regression suite. Never opens a live database or calls a provider."""
import json
import sqlite3
import tempfile
import unittest
from pathlib import Path

from build import cases, digest, export, signals, _targets
from measure import evaluate, order, unpack, paired
from prepare import banana, multi, screen, prepare
from retrieval import compact, match, readonly, appropriate
from review import suitable
from topics import character, numeric_topics, quotation, topics

def fixture():
    # The field and finding share a topic but no text asserts a block-specific recommendation.
    return {
        "M":[dict(id=2,dt="2020-01-05",ver="2020-01-06",app=1,crop="Citrus",farm=44)],
        "Mfields":[dict(id=2,b=191,label="Flush",grp="GRO",n=1)],
        "Mplant":[dict(id=2,b=191,kind="note",note="There was some leaf flush.")],
        "Mprose":[dict(id=2,H="There was some leaf flush. Email test@example.org.",
                       P="Fruit fly were seen.", K="Spray for fruit fly.",preferred=1)],
        "B":[]}

def query():
    return dict(id=100,dt="2020-02-01",app=1,crop="Citrus",farm=44,family="M")

class KnowledgeTests(unittest.TestCase):
    def test_mandatory_separation(self):
        with self.assertRaises(ValueError):
            prepare(fixture())
        with self.assertRaises(ValueError):
            cases(fixture())

    def test_frozen_set(self):
        self.assertEqual(64,len(_targets))
        self.assertEqual(20,sum(g=="B" for g,_ in _targets))
        data=fixture()
        data["M"][0]["id"]=next(i for g,i in _targets if g=="M")
        with self.assertRaises(ValueError):
            cases(data,True)

    def test_scope(self):
        case=cases(fixture(),True)["M",2]
        case["notes"].append(dict(b=952,note="BWB",kind="caption"))
        self.assertEqual({(191,"note","flush","observation"),(191,"reading","flush","measured")},signals(case))

    def test_topics(self):
        self.assertIn("Monolepta",topics("Mono swarm"))
        self.assertNotIn("Monolepta",topics("Mono"))
        self.assertNotIn("spiders",topics("Tea-red spider mite"))
        self.assertNotIn("finger counts",topics("13 hands"))
        self.assertIn("finger counts",topics("Finger counts"))
        self.assertNotIn("boron",topics("[B2]"))
        self.assertIn("boron",topics("Ca B def"))
        self.assertEqual(set(),numeric_topics("B",{"rt":"-", "se":0}))

    def test_prose(self):
        for phrase in ("Call 0400000000","Please spray.","Ask Betty.", "10 kg/ha tomorrow.", "Farm Creek has low levels."):
            self.assertFalse(quotation(phrase))
            self.assertFalse(screen(phrase))
        self.assertFalse(suitable("Increase irrigation slightly in this section."))
        self.assertFalse(suitable("Some damage in 4 Limes."))
        self.assertEqual("No beetles seen.",screen("No beetles seen."))
        self.assertEqual("negative",character("No beetles seen."))
        self.assertFalse(appropriate("Avocados are looking good.","Banana"))
        self.assertTrue(appropriate("There was some leaf flush.","Citrus"))

    def test_previous_measurements(self):
        row=dict(b=10,grp="GRO",label="Flush",plants=5,param=4,score=20,n=1)
        for prev,included in ((dict(row,score=10),True),(dict(row,score=0),False),
                              (dict(row,plants=7),False),(dict(row,param=6),False)):
            obj=multi("Citrus",[row],[],{10:"[B1]"},[prev])
            self.assertEqual(included,"previous" in obj["Facts"][0]["Text"])

    def test_repeated_plants(self):
        current=[dict(b=42,plant=1,rt="P"),dict(b=42,plant=2,rt="M")]
        result=banana(current,[],{42:"[B1]"},current[:1])
        self.assertEqual(2,result["blockTable"].count("none"))
        self.assertNotIn("42",result["blockTable"])

    def test_comparison(self):
        data=evaluate({"P":"Monolepta and aphids.","H":"Good."},{"P":"Aphids, aphids.","H":"Monolepta."})
        self.assertEqual(1,data["hits"])
        self.assertEqual(2,data["expected"])
        self.assertEqual(2,data["proposed"])
        self.assertEqual(0.5,data["f1"])
        self.assertEqual({},unpack(dict(status="validation")))
        self.assertEqual([0,1,2,3],sorted(order("B01")))
        self.assertEqual(order("B01"),order("B01"))
        self.assertEqual([0.0]*3,paired([{"runs":[data,data]}],"f1",0,1))

    def test_no_match_for_weak_evidence(self):
        with sqlite3.connect(":memory:") as db:
            db.execute("CREATE TABLE library(case_key,crop,app,site,visited,available,preferred,links,examples,family)")
            db.execute("INSERT INTO library VALUES(?,?,?,?,?,?,?,?,?,?)",
                       ("key","Citrus",1,"","2019","2019",1,'{"flush":["H",["note"]]}','[]',"M"))
            self.assertEqual(([],[],[]),match(db,query(),set()))
            self.assertEqual(([],[],[]),match(db,query(),{(1,"note","flush","decision")}))
            self.assertEqual(([],[],[]),match(db,dict(query(),family="B"),{(1,"note","flush","observation")}))

    def test_library_roundtrip(self):
        with tempfile.TemporaryDirectory() as temp:
            graph,seed=[Path(temp)/name for name in ("graph.sqlite","library.sqlite")]
            try:
                export(fixture(),graph)
                compact(graph,seed)
                with self.assertRaises(FileExistsError):
                    export(fixture(),graph)
                self.assertNotIn(b"test@example.org",graph.read_bytes())
                self.assertNotIn(b"Spray for fruit fly",graph.read_bytes())
                db=readonly(seed)
                try:
                    with self.assertRaises(sqlite3.OperationalError):
                        db.execute("DELETE FROM library")
                    sig={(1,"note","flush","observation")}
                    for day in ("2019-01-01","2020-01-05","2020-01-06"):
                        self.assertEqual(([],[],[]),match(db,dict(query(),dt=day),sig))
                    links,quotes,sources=match(db,query(),sig)
                    self.assertEqual([{"topic":"flush","sections":["H"]}],links)
                    self.assertEqual([dict(section="H",example="There was some leaf flush.")],quotes)
                    self.assertTrue(any(r[-1]=="preferred" for r in sources))
                    self.assertEqual([],match(db,dict(query(),crop="Avocado"),sig)[0])
                    with self.assertRaises(ValueError):
                        match(db,dict(query(),id=2),sig)
                finally:
                    db.close()
            finally:
                for file in (graph,seed):
                    if file.exists():
                        file.chmod(0o600)

if __name__=="__main__":
    unittest.main()
