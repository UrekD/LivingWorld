"""Offline checks for both rule opponents and the frozen input."""
import json
import unittest

from round2.freeze import HERE, SEED, evidence, logged_events, round_one
from round2.phrases import forms, length_ok, safe
from round2.rules import pick, template

SAMPLE = json.loads((HERE / "situations.json").read_text(encoding="utf-8"))


class Sample(unittest.TestCase):
    def test_held_out(self):
        old = round_one()
        self.assertEqual(SAMPLE["seed"], SEED)
        for k in "AB":
            cases = SAMPLE[k]
            self.assertEqual([c["id"] for c in cases], [f"{k}{i:02}" for i in range(1, 41)])
            self.assertFalse(old.intersection(e for c in cases for e in evidence(c)))
            keys = [tuple(sorted(evidence(c) if k == "A" else evidence(c)[-4:])) for c in cases]
            self.assertEqual(len(set(keys)), 40)

    def test_offers_and_template(self):
        for case in SAMPLE["A"]:
            facts = case["facts"]
            self.assertEqual(facts, sorted(facts, key=lambda f: not f["player"]))
            self.assertEqual(len(set(evidence(case))), len(facts))
            ordered = sorted(facts, key=lambda f: f["order"])
            self.assertEqual(ordered[-1]["id"], case["trigger"])
            self.assertTrue(3 <= len(facts) <= 6)
            text = template(case)
            self.assertTrue(length_ok(text))
            self.assertIn(forms(ordered[-1])["dated"], text)
            self.assertEqual(text.count(case["season"].split()[1]), 1)
            if facts[0]["player"]:
                self.assertTrue(any(forms(f)["dated"] in text for f in facts if f["player"]))
            for f in facts:
                self.assertTrue(f["date"].endswith(case["season"]))
                self.assertEqual(set(forms(f)), {"dated", "focus"})
                for phrase in forms(f).values():
                    self.assertNotIn(" 1 warriors ", phrase)
                    self.assertNotIn(" 1 people ", phrase)
                    self.assertNotIn("record", phrase)

    def test_role_binding(self):
        fact = next(f for c in SAMPLE["A"] for f in c["facts"] if f["kind"] == "AttackRepelled")
        a, b = fact["fields"]["a"], fact["fields"]["b"]
        self.assertFalse(forms(dict(fact, fields=dict(fact["fields"], a=b, b=a))))
        self.assertFalse(forms(dict(fact, text=fact["text"] + " More.")))
        for name in ("<b>Foo", "http://foo", "a\n", "a\u202e", "F12", "Faction_7", "a"*129):
            self.assertFalse(safe(name))

    def test_length_boundaries(self):
        for n in (11, 12, 65, 66):
            self.assertEqual(length_ok(" ".join(["word"] * n)), 12 <= n <= 65)
        self.assertTrue(length_ok("a " * 11 + "x" * 398))
        self.assertFalse(length_ok("a " * 11 + "x" * 399))

    def test_agreement(self):
        fact = dict(kind="Plague", fields=dict(a="League", place="Ford"),
                    date="2 Jugust 5500", text="Plague sweeps through Ford of League; 1 people die.")
        self.assertIn("1 person died", forms(fact)["dated"])
        raid = dict(fact, kind="RaidEnded", player=True,
                    text="1 warriors of League from Ford attacked Colony; 1 of them did not come back.")
        self.assertIn("1 warrior of League from Ford attacked Colony and did not return", forms(raid)["dated"])
        self.assertFalse(forms(dict(raid, text=raid["text"].replace("1 of them", "2 of them"))))

    def test_menus(self):
        for c in SAMPLE["B"]:
            self.assertTrue(1 <= len(c["facts"]) <= 6)
            self.assertEqual([o["id"] for o in c["options"]], list("ABCD"))
            self.assertEqual(len({o["text"] for o in c["options"]}), 4)
            self.assertIn(pick(c), list("ABCD"))
        self.assertTrue(any(o["own"] for c in SAMPLE["B"] for o in c["options"]))

    def test_news_rule(self):
        def option(kind, day=1, own=False, dead=4):
            return dict(kind=kind, own=own, day=day,
                        text=f"Plague sweeps through Ford of League; {dead} people die.")

        def first(*options):
            return pick(dict(options=[dict(o, id=k) for o, k in zip(options, "ABCD")]))

        tiers = ["SettlementCaptured", "WarDeclared", "Rebellion", "Plague",
                 "PeaceMade", "KnowHowGained", "Famine", "RoadJoined", "SettlementFounded"]
        for high, low in zip(tiers, tiers[1:]):
            self.assertEqual(first(option(low, 60), option(high, 59)), "B")
        self.assertEqual(first(option("SettlementRazed"), option("RoadJoined", own=True)), "B")
        self.assertEqual(first(option("Plague", 2), option("Plague", dead=40)), "B")
        self.assertEqual(first(option("WarDeclared", 59), option("WarDeclared", 60)), "B")
        self.assertEqual(first(option("Famine"), option("Famine")), "A")
        destroyed = dict(option("WarEnded"), text="The war is over: League was destroyed.")
        self.assertEqual(first(option("WarDeclared"), destroyed), "B")

    def test_log_match(self):
        text = "Ford and Reed made peace."
        log = ("[LivingWorld:chronicle] LW_StoryBegins: start\n"
               f"[LivingWorld:chronicle] LW_PeaceMade: {text}\n"
               "[LivingWorld:census] follow day=3 id=10 def=LW_PeaceMade category=Diplomacy "
               "fa=2 fb=3 queued townPinnable=False\n"
               f"[LivingWorld:letter] day=5 World news: News • {text}\n")
        self.assertTrue(logged_events(log, set())[0]["printed"])
        self.assertFalse(logged_events(log.rstrip() + " extra", set())[0]["printed"])
        self.assertFalse(logged_events(log.replace("day=5", "day=10"), set())[0]["printed"])
        self.assertFalse(logged_events(log, {("1 Jugust 5500", text)}))
        self.assertFalse(logged_events(log + "[LivingWorld:chronicle] LW_PeaceMade: other", set()))
