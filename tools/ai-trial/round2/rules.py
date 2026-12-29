"""Fixed opponents, also used for every fallback."""
import re

from round2.phrases import length_ok, render

TIERS = (
    {"SettlementCaptured", "SettlementReclaimed", "SettlementRazed", "FactionDefeated",
     "PlayerDestroyedSettlement"},
    {"WarBegan", "WarDeclared", "JoinedWar"},
    {"Rebellion", "TributaryRevolted"},
    {"Plague"},
    {"PeaceMade", "WarEnded"},
    {"KnowHowGained", "KnowHowLost"},
    {"Famine"},
    {"RoadJoined", "RoadContractDone"},
)


def rank(option):
    kind = option["kind"]
    tier = next((i for i, group in enumerate(TIERS) if kind in group), len(TIERS))
    if kind == "WarEnded" and option["text"].endswith(" was destroyed."):
        tier = 0
    deaths = 0
    if kind == "Plague":
        match = re.search(r"; (\d+) (?:people die|person dies)\.$", option["text"])
        if not match:
            raise ValueError("Unrecognised plague count")
        deaths = int(match[1])
    return not option["own"], tier, -deaths, -option["day"], option["id"]


def pick(case):
    return min(case["options"], key=rank)["id"]


def template_lines(case):
    facts = {f["id"]: f for f in case["facts"]}
    latest = sorted(facts.values(), key=lambda f: -f["order"])
    own = next((f for f in latest if f["player"]), None)
    for count in range(min(3, len(latest)), 0, -1):
        chosen = latest[:count]
        if own and own not in chosen:
            if count == 1:
                return None
            chosen[-1] = own
        lines = [dict(fact=f["id"], form="dated") for f in reversed(chosen)]
        text = render(lines, facts)
        if length_ok(text):
            return lines


def template(case):
    lines = template_lines(case)
    if lines:
        return render(lines, {f["id"]: f for f in case["facts"]})
