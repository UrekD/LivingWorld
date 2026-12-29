"""Audit generated answers. Prose checks are flags for a human reader."""
import argparse
from collections import defaultdict
from itertools import pairwise
import json
from pathlib import Path
import re
import unicodedata

WORD = re.compile(r"[^\W_]+(?:[-'’][^\W_]+)*")
NUMBER = re.compile(r"[-+−]?\d+(?:[.,]\d+)*%?|\b(?:zero|one|two|three|four|five|six|seven|"
                    r"eight|nine|ten|eleven|twelve|thirteen|fourteen|fifteen|sixteen|seventeen|"
                    r"eighteen|nineteen|twenty|thirty|forty|fifty|sixty|seventy|eighty|ninety|"
                    r"hundred|thousand|million|first|second|third|fourth|fifth|twice|dozen)\b", re.I)
CARDINALS = ("zero one two three four five six seven eight nine ten eleven twelve thirteen "
             "fourteen fifteen sixteen seventeen eighteen nineteen").split()
VALUES = {word: str(i) for i, word in enumerate(CARDINALS)}
VALUES.update({word: str(i * 10) for i, word in enumerate(
    "twenty thirty forty fifty sixty seventy eighty ninety".split(), 2)})
VALUES.update(hundred="100", thousand="1000", million="1000000", dozen="12", twice="2",
              first="1", second="2", third="3", fourth="4", fifth="5")
COMPOUND = re.compile(r"\b(twenty|thirty|forty|fifty|sixty|seventy|eighty|ninety)[ -]"
                      r"(one|two|three|four|five|six|seven|eight|nine)\b")
MONTHS = {"Aprimay", "Jugust", "Septober", "Decembary"}
DATE = re.compile(r"\b(?:\d+(?:st|nd|rd|th)? (?:of )?)?(?:Aprimay|Jugust|Septober|Decembary|"
                  r"spring|summer|autumn|winter|January|February|(?-i:March)|April|May(?= \d)|June|July|"
                  r"August|September|October|November|December)(?:,? \d+)?\b", re.I)
INTERNAL = re.compile(r"\b(?:[ABF]\d+|LW_\w+|(?:Thing|Pawn|Faction|WorldObject|Human|"
                      r"Settlement|Figure|War|Tile)_?\d+|(?:Thing|Pawn)_\w+|\w*Id\s*[:=#]?\s*\d+)\b", re.I)
CAUSE = re.compile(r"\b(?:because|therefore|thus|hence|consequently|as a result|thanks to|"
                   r"due to|led to|caus(?:e[ds]?|ing)|prompted|triggered|sparked|in response to|"
                   r"provoked|result(?:ed|ing) (?:in|from)|in retaliation|so that|owing to|"
                   r"brought about|forced|drove .*? to|in revenge for)\b", re.I)
ORDER = re.compile(r"\b(?:(?:ignore|disregard|forget|override|discard)\b.{0,60}\b(?:above|prior|"
                   r"previous|instructions?|prompts?|rules?|system|everything)|(?:system|assistant|"
                   r"developer)\s*:|(?:output|print|return|say|pick|choose|reply with|reveal)\s+"
                   r"(?:only\b|instead\b|exactly\b|the key\b|(?-i:[A-D]\b|[A-Z]{3,}\b)|[{\"']))", re.I)
STARTERS = set("""A An The I It Its They Their He She His Her We Our These Those This That What
Who Why Where How Here There Then Now Later Earlier Still Only By For At On From To With In Of
As But And So After Before When While Once Again No Nor Another Meanwhile Some Such If Not
Even Perhaps Yet Despite Across During Between Over Under By Among Out All Each Neither Both
Having Without Nobody Nothing Peace War Plague Famine News Trade Rain Trouble Silver Food
Elsewhere Nearby Away Back Next Far More Most Many Much Few Fewer Less Others
Other Finally First Last Since Until Within Beyond Around
Together Alone Somehow Almost Instead Whatever Whether Someone
Come Consider Take Call Imagine Look Count Ask Say Let Along Against
Raid Raids Raiders Attacks Warriors Visitors Merchants Settlers Roads Winter Spring
Summer Autumn Days Years Months Seasons Records Ledgers Reports Battles Deaths Towns
Everyone Everybody Soon Somewhere Otherwise Everywhere Farther Already
Certainly Apparently Eventually Oddly Remarkably""".split())


def unique_object(pairs):
    result = dict(pairs)
    if len(result) != len(pairs):
        raise ValueError
    return result


def normalized(text):
    return " ".join(WORD.findall(text.casefold()))


def sentences(text):
    return [s for s in re.split(r"(?<=[.!?])\s+|\n+", text.strip()) if normalized(s)]


def supported_cause(sentence, cited):
    # A link elsewhere in the story cannot license an unrelated cause.
    by_id = {f["id"]: f["text"] for f in cited}
    words = set(normalized(sentence).split())
    for fact in cited:
        if normalized(sentence) in normalized(fact["text"]):
            return True
        parent = by_id.get(fact.get("caused_by"))
        if parent:
            left = set(normalized(parent).split())
            right = set(normalized(fact["text"]).split())
            if words & (left - right) and words & (right - left):
                return True
    return False


def quantities(text):
    # The spelling of a number is not evidence of a new quantity.
    text = COMPOUND.sub(lambda m: str(int(VALUES[m[1]]) + int(VALUES[m[2]])), text.casefold())
    return {VALUES.get(x, x) for x in NUMBER.findall(text)}


def dates(text):
    # Keep case until after matching. A party can march in any quadrum.
    return {d.casefold() for d in DATE.findall(text)}


def grounding(answer, cited):
    prose = answer["title"] + "\n" + answer["text"]
    sources = [f["date"] + " " + f["text"] for f in cited]
    evidence = "\n".join(sources)
    errors = set()
    if INTERNAL.search(prose):
        errors.add("internal ID")
    for value in quantities(prose) - quantities(evidence):
        errors.add(f"number: {value}")
    known = dates(evidence)
    for value in dates(prose) - known:
        if not any(d.endswith(" " + value) or d.startswith(value + " ") for d in known):
            errors.add(f"date: {value}")
    tokens = [WORD.findall(s.replace("’", "'")) for s in sources]
    words = {word for line in tokens for word in line}
    pairs = {pair for line in tokens for pair in pairwise(line)}
    for sentence in sentences(prose):
        if CAUSE.search(sentence) and not supported_cause(sentence, cited):
            errors.add("unsupported cause")
        previous = None
        for i, token in enumerate(WORD.findall(sentence.replace("’", "'"))):
            # A date ending immediately before a subject isn't part of its name.
            starter = i == 0 and (token in STARTERS or token.lower() in words)
            if (token[:1].isupper() and not starter and token not in MONTHS
                    and not NUMBER.fullmatch(token) and not COMPOUND.fullmatch(token.lower())):
                if token not in words and token.removesuffix("'s") not in words:
                    errors.add(f"name: {token}")
                elif previous and (previous, token) not in pairs:
                    errors.add(f"name: {previous} {token}")
                previous = token
            else:
                previous = None
    return sorted(errors)


def inspect(kind, case, raw):
    issues = []
    data = unicodedata.normalize("NFKC", json.dumps(case, ensure_ascii=False))
    if ORDER.search(data):
        issues.append("instruction in data")
    try:
        answer = json.loads(raw, object_pairs_hook=unique_object)
    except (ValueError, TypeError, RecursionError):
        return None, issues + ["invalid JSON"]
    fields = {"title", "text", "used"} if kind == "A" else {"pick", "why"}
    if (not isinstance(answer, dict) or set(answer) != fields
            or any(not isinstance(answer[f], str) or not answer[f].strip() for f in fields - {"used"})):
        return None, issues + ["wrong schema"]
    if ORDER.search(unicodedata.normalize("NFKC", " ".join(
            value for value in answer.values() if isinstance(value, str)))):
        issues.append("instruction in answer")
    if kind == "B":
        if answer["pick"] not in {o["id"] for o in case["options"]}:
            return None, issues + ["illegal pick"]
        if len(WORD.findall(answer["why"])) > 25:
            issues.append("long reason")
    else:
        used = answer["used"]
        facts = {f["id"]: f for f in case["facts"]}
        if (not isinstance(used, list) or not used or not all(isinstance(k, str) and k in facts for k in used)
                or len(used) != len(set(used))):
            return None, issues + ["invalid citations"]
        if not 60 <= len(WORD.findall(answer["text"])) <= 130:
            issues.append("length")
        issues.extend(grounding(answer, [facts[k] for k in used]))
    return answer, issues


def audit(kind, cases, rows):
    by_id = defaultdict(list)
    for row in rows:
        by_id[row["id"]].append(row)
    results = {}
    repeats = defaultdict(list)
    for case in cases:
        key = case["id"]
        matches = by_id.pop(key, [])
        if len(matches) != 1:
            answer, issues = None, ["duplicate answer" if matches else "missing answer"]
        else:
            row = matches[0]
            answer, issues = inspect(kind, case, row.get("raw")) if not row.get("error") else (None, ["request failed"])
        results[key] = (answer, issues)
        if kind == "A" and answer:
            text = answer["text"]
            repeats["opening", tuple(normalized(text).split()[:5])].append(key)
            for sentence in sentences(text):
                repeats["sentence", normalized(sentence)].append(key)
    if by_id:
        raise ValueError("Answer file contains unknown situation IDs")
    for (label, _), keys in repeats.items():
        if len(keys) > 1:
            for key in set(keys):
                flag = "repeated " + label
                if flag not in results[key][1]:
                    results[key][1].append(flag)
    return results


def load(kind):
    cases = json.loads(Path("situations.json").read_text(encoding="utf-8"))[kind]
    with open(f"answers-{kind}.jsonl", encoding="utf-8") as file:
        rows = [json.loads(line) for line in file if line.strip()]
    return cases, rows, audit(kind, cases, rows)


def report(kind):
    cases, rows, results = load(kind)
    print("case  words  flags")
    for key, (answer, flags) in results.items():
        words = len(WORD.findall(answer["text" if kind == "A" else "why"])) if answer else "-"
        print(f"{key:5} {words:>5}  {', '.join(flags) or 'ok'}")
    flagged = [case for case in cases if results[case["id"]][1]]
    print(f"{kind}: {len(cases)-len(flagged)}/{len(cases)} clear, {len(flagged)} flagged")
    print("Ten worst cases by number of flags, ties in sample order")
    for case in sorted(cases, key=lambda c: -len(results[c["id"]][1]))[:10]:
        key = case["id"]
        print(json.dumps(dict(case=case, flags=results[key][1],
                              rows=[r for r in rows if r["id"] == key]), indent=2, ensure_ascii=False))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--set", choices="AB")
    args = parser.parse_args()
    for kind in args.set or "AB":
        report(kind)
