"""Reviewed English wordings for a closed subset of saved chronicle events."""
import re
import unicodedata

from check import INTERNAL, WORD

# Reproduce the complete saved event with its original participants before
# offering a form. No substitutions from the current owner of a settlement.
# Each pair of clauses emphasizes a different subject or outcome.
PHRASES = {
    "GuestsPraised": (
        "Travellers back home in {place} speak warmly of their stay at Colony. Your name is good among {a}.",
        "travellers back in {place} spoke warmly of their stay at Colony",
        "in {place}, returning travellers spoke warmly of their stay at Colony"),
    "AttackRepelled": (
        "{a} drove off an attack by {b} on {place}.",
        "{a} repelled an attack by {b} on {place}",
        "an attack by {b} on {place} was repelled by {a}"),
    "WarBandMarches": (
        "A war band of {a} marched out of {place} against Colony.",
        "a war band of {a} marched from {place} against Colony",
        "from {place} a war band of {a} marched against Colony"),
    "SettlementRazed": (
        "{a} razed {place} of {b} to the ground.",
        "{a} razed {place} of {b}",
        "{place} of {b} was razed by {a}"),
    "SettlementCaptured": (
        "{a} conquered {place}, taking it from {b}.",
        "{a} conquered {place}, taking it from {b}",
        "{place} passed from {b} to {a} by conquest"),
    "GreatFair": (
        "A great fair in {place} ({a}) draws merchants from far and wide.",
        "a great fair in {place} ({a}) drew merchants from far and wide",
        "merchants came from far and wide to the great fair in {place} ({a})"),
    "Blight": (
        "Blight ruins the harvest of {place} ({a}). Food will be dear there.",
        "blight ruined the harvest of {place} ({a})",
        "the harvest of {place} ({a}) was lost to blight"),
    "Famine": (
        "Famine grips {place} of {a}. Its people go hungry, and food fetches high prices there.",
        "famine gripped {place} of {a} and food fetched high prices there",
        "the people of {place} ({a}) went hungry in a famine"),
    "AllianceFormed": (
        "{a} and {b} sealed an alliance.",
        "{a} and {b} formed an alliance",
        "an alliance was sealed between {a} and {b}"),
    "PeaceMade": (
        "{a} and {b} made peace.",
        "{a} and {b} made peace",
        "peace was made between {a} and {b}"),
}

UNSAFE = re.compile(r"[<>\[\]{}|\\/\x60@#]|://|\bwww\.|\w\.\w|\b[LC]\d+\b", re.I)


def safe(value):
    s = unicodedata.normalize("NFKC", value)
    return (0 < len(value) <= 128 and value == value.strip()
            and not any(unicodedata.category(c).startswith("C") or c in "\u2028\u2029" for c in value)
            and not UNSAFE.search(s) and not INTERNAL.search(s))


def clauses(fact):
    kind, text = fact["kind"], fact["text"]
    fields = fact["fields"]
    if not safe(text) or not all(safe(x) for x in fields.values()):
        return None
    a, place = fields.get("a"), fields.get("place")
    if kind in PHRASES:
        source, plain, focus = PHRASES[kind]
        if (all(k in fields for k in re.findall(r"{(\w+)}", source))
                and source.format_map(fields) == text):
            return plain.format_map(fields), focus.format_map(fields)
    # Older saves have no separate count field. Accept only the complete
    # literal emission of the typed def with decimal slots and bound names.
    elif kind == "CommissionDelivered" and place and fact["player"]:
        match = re.fullmatch(r"New Arrivals delivered (\d+ (?:jade|pemmican)) that ([\w '’-]+)"
                             + " had ordered for " + re.escape(place) + r"\.", text)
        if match and safe(match[2]):
            goods, buyer = match.groups()
            return (f"New Arrivals delivered {goods} that {buyer} had ordered for {place}",
                    f"At the request of {buyer}, New Arrivals delivered {goods} for {place}")
    elif kind == "RoadContractDone" and place and fact["player"] and "b" in fields:
        payer = fields["b"]
        match = re.fullmatch("Colony built the road that joins " + re.escape(place)
                             + r" and ([\w '’-]+), paid by " + re.escape(payer) + r"\.", text)
        if match and safe(match[1]):
            route = f"{place} and {match[1]}"
            return (f"Colony built the road between {route}, paid for by {payer}",
                    f"{payer} paid for the road Colony built between {route}")
    elif kind == "RaidEnded" and a and place and fact["player"]:
        match = re.fullmatch(r"(\d+) warriors? of " + re.escape(a) + " from " + re.escape(place)
                             + r" attacked Colony; (\d+) of them did not come back\.", text)
        if match:
            n, missing = map(int, match.groups())
            if not 0 <= missing <= n or n == 0:
                return None
            force = f"{n} warrior{'s' if n != 1 else ''} of {a} from {place}"
            if not missing:
                end = " and returned" if n == 1 else " and all returned"
            elif n == 1:
                end = " and did not return"
            else:
                end = f" and {missing} did not return"
            # A count of non-returnees says nothing about casualties.
            return (f"{force} attacked Colony{end}",
                    f"Colony was attacked by {force}" + (
                        f", of whom {missing} did not return" if n > 1 and missing
                        else ", who did not return" if missing
                        else ", who returned" if n == 1 else ", all of whom returned"))
    elif kind == "Plague" and a and place:
        match = re.fullmatch("Plague sweeps through " + re.escape(place + " of " + a)
                             + r"; (\d+) (?:people die|person dies)\.", text)
        if match:
            n = int(match[1])
            victims = f"{n} {'person' if n == 1 else 'people'}"
            return (f"plague swept through {place} of {a} and {victims} died",
                    f"{victims} died as plague swept through {place} of {a}")
    elif kind in ("SettlementGrew", "SettlementShrank") and a and place:
        change = "grown into" if kind == "SettlementGrew" else "dwindled to"
        for size in ("hamlet", "village", "town", "city"):
            if text == f"{place} of {a} has {change} a {size}.":
                past = "grew into" if kind == "SettlementGrew" else "dwindled to"
                return (f"{place} of {a} {past} a {size}",
                        f"{place} ({a}) {past} a {size}")


def forms(fact):
    pair = clauses(fact)
    if not pair:
        return {}
    day, month, _ = fact["date"].split()
    plain, focus = pair
    return {"dated": f"On {day} {month}, {plain}.",
            "focus": f"{day} {month} — {focus[0].upper()}{focus[1:]}."}


def render(lines, facts):
    # The year belongs to the whole passage. Each note spans one quadrum.
    sentences = [forms(facts[line["fact"]])[line["form"]] for line in lines]
    year = facts[lines[0]["fact"]]["date"].split()[-1]
    return f"{year} · " + " ".join(sentences)


def length_ok(text):
    return 12 <= len(WORD.findall(text)) <= 65 and len(text) <= 420
