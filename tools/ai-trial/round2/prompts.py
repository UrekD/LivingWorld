"""Fresh requests with data separate from instructions."""
import json

from prompts import COMMON
from round2.phrases import forms

A = """Edit a short English chronicle. Choose a clear, memorable thread. You can
only select the supplied sentences. Do not write or modify any words.
Return {"lines":[{"fact":"F1","form":"dated"}],"links":[]} with one to three
distinct facts in increasing order of the numeric order field. The last fact
must be the supplied trigger. Include at least one player=true fact when
available. Choose one form key from each selected fact. Use focus to vary
emphasis, dated for a straightforward account. Links must be empty. No cause
or shared identity is implied by chronology. The year is added once at the
start. The final passage must be 12 to 65 words and at most 420 characters."""

B = """Choose the lead report for the colony's next world news letter. Prefer
important fresh developments and meaningful connections to recent events,
including the colony's raiders, without crowding out other neighbours.
Choose one supplied option ID. Return only {"pick":"A"} with your chosen ID."""


def messages(kind, case):
    data = {"colony": case["colony"]}
    if kind == "A":
        data.update(season=case["season"], trigger=case["trigger"], facts=[
            dict(id=f["id"], order=f["order"], player=f["player"], forms=forms(f))
            for f in case["facts"]])
    else:
        data.update(as_of=case["as_of"], facts=case["facts"], options=[
            dict(id=o["id"], date=o["date"], text=o["text"], colony_or_raider=o["own"])
            for o in case["options"]])
    return [{"role": "system", "content": COMMON + "\n" + {"A": A, "B": B}[kind]},
            {"role": "user", "content": json.dumps(data, ensure_ascii=False)}]
