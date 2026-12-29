"""End-to-end offline scoring including automatic outcomes."""
import unittest

from round2.check import audit
from round2.rules import pick, template_lines
from round2.score import ratings, summarize
from round2.sheet import prepare
from round2.test_check import row
from round2.test_sample import SAMPLE


class Scoring(unittest.TestCase):
    def test_blind(self):
        for kind in "AB":
            cases = SAMPLE[kind]
            rows = [row(c, dict(pick=pick(c)) if kind == "B" else
                        dict(lines=template_lines(c), links=[])) for c in cases[1:]]
            rows.append(row(cases[0], {"text": "canary"}))
            results = audit(kind, cases, rows)
            page, key = prepare(kind, cases, results, 12)
            self.assertEqual((page, key), prepare(kind, cases, results, 12))
            for term in ("canary", "model", "failure", "F1", "trigger", "rule="):
                self.assertNotIn(term, page)
            self.assertEqual(page.count("### Left"), 40)
            self.assertEqual(page.count("### Right"), 40)
            self.assertTrue(key[kind + "01"]["failure"])
            self.assertFalse(key[kind + "01"]["identical"])
            report = summarize(kind, key, [{}, {}])
            self.assertIn("0/40 wins, 40 against", report)
            if kind == "B":
                self.assertIn("39 automatic identical ties", report)
                self.assertIn("ties=39 losses=0 failures=1", report)

    def test_decode_sides_and_threshold(self):
        cases = SAMPLE["B"]
        rows = [row(c, dict(pick=next(k for k in "ABCD" if k != pick(c)))) for c in cases]
        results = audit("B", cases, rows)
        page, key = prepare("B", cases, results, 123)
        ballots = []
        for n in (27, 26):
            lines = []
            for i, c in enumerate(cases):
                uid = c["id"]
                side = key[uid]["model_side"]
                other = "Right" if side == "Left" else "Left"
                lines.append(f"{uid} | find={side if i < n else other} | why=recent")
            ballots.append(ratings("\n".join(lines)))
        report = summarize("B", key, ballots)
        self.assertIn("judge 1: wins=27 ties=0 losses=13 failures=0 | 27/40 wins, 13 against, bar 27/40 PASS", report)
        self.assertIn("both agree: wins=26 ties=0 losses=13 failures=0 disagreements=1", report)
        self.assertIn("bar 27/40 FAIL", report)
        with self.assertRaises(ValueError):
            summarize("B", key, [{}, ballots[1]])

    def test_reader_format(self):
        self.assertEqual(ratings("A13 | read=Left | why=plain\nB17 | find=Right | ...\nA03 | read=Tie"),
                         {"A13": "Left", "B17": "Right", "A03": "Tie"})
        for bad in ("A13 | read=Left\nA13 | read=Right", "B17 | read=Right",
                    "A41 | read=Tie", "A22 | read=Neither"):
            with self.assertRaises(ValueError):
                ratings(bad)
