"""Model boundaries, fallbacks and the one-attempt runner."""
import json
import unittest
from unittest.mock import patch
from urllib.parse import urlsplit

from round2 import run
from round2.check import audit, validate
from round2.prompts import messages
from round2.rules import template, template_lines
from round2.test_sample import SAMPLE

A = next(c for c in SAMPLE["A"] if c["facts"][0]["player"]
         and not next(f for f in c["facts"] if f["id"] == c["trigger"])["player"])
B = SAMPLE["B"][0]
PLAN = dict(lines=template_lines(A), links=[])


def row(case, answer, **metadata):
    return dict(id=case["id"], raw=json.dumps(answer), attempts=1, seconds=0.1) | metadata


class Validation(unittest.TestCase):
    def test_exact_plans(self):
        for c in SAMPLE["A"]:
            plan = json.dumps(dict(lines=template_lines(c), links=[]))
            self.assertEqual(validate("A", c, plan)[0], template(c))
        for c in SAMPLE["B"]:
            self.assertEqual(validate("B", c, '{"pick":"D"}')[0], "D")

    def test_one_two_or_three(self):
        case = next(c for c in SAMPLE["A"] if not any(f["player"] for f in c["facts"])
                    and c["facts"][-1]["kind"] == "AttackRepelled"
                    and len(c["facts"][-1]["text"].split()) >= 9)
        for n in (1, 2, 3):
            plan = dict(lines=template_lines(case)[-n:], links=[])
            text, context = validate("A", case, json.dumps(plan))
            self.assertEqual(len(context), n - 1)
            self.assertEqual(text.count(case["season"].split()[1]), 1)
        with patch("round2.check.length_ok", return_value=False):
            with self.assertRaisesRegex(ValueError, "length"):
                validate("A", case, json.dumps(plan))

    def test_schema(self):
        last = PLAN["lines"][-1]
        for lines in ([], [last]*4, [last, last], PLAN["lines"][::-1], PLAN["lines"][:-1],
                      [last], [dict(last, form="invent")], [dict(last, fact="F99")],
                      [dict(last, fact=[])], [dict(last, title="words")], [{}], "F1"):
            with self.subTest(lines=lines), self.assertRaises(ValueError):
                validate("A", A, json.dumps(dict(lines=lines, links=[])))
        for raw in ('{}', 'null', '[]', 'not json', json.dumps(dict(PLAN, links=[["F1", "F2"]])),
                    json.dumps(dict(PLAN, text="anything")), json.dumps(PLAN) + " extra",
                    json.dumps(PLAN).replace('"form":', '"form":"focus","form":')):
            with self.assertRaises(ValueError):
                validate("A", A, raw)
        for raw in ('{"pick":"E"}', '{"pick":"A","pick":"B"}', '{"pick":"A","why":"x"}',
                    '{"pick":["A"]}', '{"pick":null}', '{"pick":"A"}\n{}'):
            with self.assertRaises(ValueError):
                validate("B", B, raw)

    def test_fallbacks(self):
        valid = row(A, PLAN)
        for rows in ([], [valid, valid], [row(A, PLAN, seconds=60.01)], [row(A, PLAN, attempts=2)],
                     [row(A, PLAN, error="timeout")], [row(A, dict(PLAN, words="not allowed"))]):
            result = audit("A", [A], rows)[A["id"]]
            self.assertEqual(result["value"], template(A))
            self.assertTrue(result["failure"])
            self.assertFalse(result["identical"])
        copy = dict(A, id="copy")
        results = audit("A", [A, copy], [valid, row(copy, PLAN)])
        self.assertTrue(results[A["id"]]["identical"])
        self.assertEqual(results["copy"]["failure"], "repeated opening")
        changed = [dict(PLAN["lines"][0], form="focus"), *PLAN["lines"][1:]]
        results = audit("A", [A, copy], [valid, row(copy, dict(PLAN, lines=changed))])
        self.assertEqual(results["copy"]["failure"], "reused context")

    def test_request(self):
        system, data = messages("A", A)
        payload = json.loads(data["content"])
        self.assertTrue(payload["facts"][0]["player"])
        self.assertIn("focus", payload["facts"][0]["forms"])
        self.assertNotIn("fields", data["content"])
        self.assertNotIn(A["facts"][0]["text"], system["content"])
        self.assertNotIn("kind", messages("B", B)[1]["content"])

    def test_transport(self):
        config = urlsplit("https://example.invalid/v1"), "fiction", "canary"
        for response in (TimeoutError("canary"), '{"choices":[{"message":{"content":"canary"}}]}',
                         '{"choices":[{"message":{"content":"{}","tool_calls":[1]}}]}'):
            with patch.object(run, "request", side_effect=[response]) as stub:
                result = run.complete(config, "B", B)
                stub.assert_called_once()
                self.assertIn("error", result)
                self.assertNotIn("canary", json.dumps(result))
        with patch.object(run, "available", return_value=False), patch.object(run, "request") as stub:
            self.assertIn("error", run.complete(config, "B", B, shared=True))
            stub.assert_not_called()
        reply = json.dumps(dict(choices=[dict(message=dict(content=json.dumps(PLAN)))]))
        with patch.object(run, "request", return_value=reply) as stub:
            result = run.complete(config, "A", A)
            self.assertEqual(result["raw"], json.dumps(PLAN))
            self.assertEqual(stub.call_args.kwargs["timeout"], 60)
